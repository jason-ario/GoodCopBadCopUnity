using UnityEngine;

/// <summary>
/// Runtime-only (non-networked) companion added by <see cref="LampDayEvent"/> to every spawned
/// procession villager on every peer. Never put this on a prefab.
///
/// <list type="bullet">
/// <item>Takes over the villager's Talk interaction (<see cref="ISuspectTalkOverride"/>) so that
/// talking to any villager while the procession is gathering asks the server to start the march.</item>
/// <item>Server-side health and mutant aggro (<see cref="IMutantTarget"/>). Player weapons never
/// hurt villagers (<see cref="SuspectCharacter.TakeDamage"/> only flinches world NPCs); only mutant
/// melee hits drain this health.</item>
/// <item>Attaches the local, purely cosmetic torch prop to the right hand.</item>
/// </list>
/// </summary>
public class LampDayVillager : MonoBehaviour, ISuspectTalkOverride, IMutantTarget
{
    private LampDayEvent _owner;
    private SuspectCharacter _character;
    private float _health;
    private bool _dead;
    private GameObject _torch;

    public SuspectCharacter Character => _character;
    public bool IsDead => _dead;

    // ── Server-only flock data (driven by LampDayEvent) ───────────────────────

    /// <summary>Metres behind the procession's lead point this villager loosely trails.</summary>
    public float AlongOffset { get; set; }
    /// <summary>Signed sideways offset (m) from the path centre line.</summary>
    public float LateralOffset { get; set; }
    /// <summary>Personal walking-pace multiplier (some walk a little faster, some slower).</summary>
    public float SpeedFactor { get; set; } = 1f;
    /// <summary>Seed for this villager's slow Perlin wander around its flock slot.</summary>
    public float NoiseSeed { get; set; }
    /// <summary>Seconds after the march starts before this villager sets off.</summary>
    public float StartDelay { get; set; }
    /// <summary>Next time (server clock) this villager's NavMesh destination is refreshed.</summary>
    public float NextRepathTime { get; set; }
    /// <summary>True once this villager has reached its standing position at the bonfire.</summary>
    public bool ReachedFinalSpot { get; set; }
    /// <summary>Standing position at the bonfire, valid once the procession has arrived.</summary>
    public Vector3 FinalSpot { get; set; }
    /// <summary>Smoothed ground height for the off-NavMesh fallback mover.</summary>
    public float SmoothedGroundY { get; set; } = float.NaN;
    /// <summary>Current planar speed (m/s) when moved by the off-NavMesh fallback mover.</summary>
    public float ManualSpeed { get; set; }

    /// <summary>True while the walk animation is on (server, with hysteresis so it never flickers).</summary>
    public bool IsMovingAnim { get; set; }
    /// <summary>Time (server clock) the walk animation last toggled.</summary>
    public float LastAnimToggleTime { get; set; } = -10f;

    // ── Local cosmetic animation state (every peer) ───────────────────────────

    private const string TorchLayerName = "Torch Hold";
    private const float TorchLayerBlendSpeed = 3f;

    private Animator[] _animators = System.Array.Empty<Animator>();
    private int[] _torchLayers = System.Array.Empty<int>();
    private float _animSpeedBase = 1f;
    private float _referenceWalkSpeed = 1.1f;
    private float _torchWeight;
    private float _torchTargetWeight = 1f;
    private Vector3 _lastPos;
    private float _smoothedSpeed;
    private bool _phaseRandomised;

    public void Init(LampDayEvent owner, SuspectCharacter character, float maxHealth, bool isServer)
    {
        _owner = owner;
        _character = character;
        _health = Mathf.Max(1f, maxHealth);
        _dead = false;

        if (isServer)
            MutantTargetRegistry.Register(this);

        // Every peer rolls its own cosmetic pace so the crowd never walks in lock-step.
        _animSpeedBase = Random.Range(0.88f, 1.12f);
        _lastPos = transform.position;
        CacheAnimators();
    }

    /// <summary>Local. The march speed the walk cycle is tuned for; animator speed scales around it.</summary>
    public void SetReferenceWalkSpeed(float speed) => _referenceWalkSpeed = Mathf.Max(0.1f, speed);

    private void CacheAnimators()
    {
        var anims = new System.Collections.Generic.List<Animator>();
        var layers = new System.Collections.Generic.List<int>();
        foreach (Animator a in GetComponentsInChildren<Animator>(true))
        {
            if (a == null || a.runtimeAnimatorController == null) continue;
            anims.Add(a);
            layers.Add(a.GetLayerIndex(TorchLayerName));
        }
        _animators = anims.ToArray();
        _torchLayers = layers.ToArray();

        bool anyTorchLayer = false;
        foreach (int l in _torchLayers) anyTorchLayer |= l >= 0;
        if (!anyTorchLayer)
            Debug.LogWarning($"[LampDayVillager] '{name}' has no '{TorchLayerName}' animator layer — torch will be held in the default pose.", this);
    }

    private void Update()
    {
        // Torch hold: blend the right-arm layer in on every animator that has it.
        _torchWeight = Mathf.MoveTowards(_torchWeight, _dead ? 0f : _torchTargetWeight, TorchLayerBlendSpeed * Time.deltaTime);

        // Pace: scale each villager's animator by its own rolled base and its actual ground speed,
        // so feet roughly match the stride and nobody's cycle lines up with their neighbour's.
        Vector3 pos = transform.position;
        Vector3 delta = pos - _lastPos;
        delta.y = 0f;
        _lastPos = pos;
        float dt = Mathf.Max(Time.deltaTime, 0.0001f);
        float instSpeed = delta.magnitude / dt;
        if (instSpeed > 10f) instSpeed = _smoothedSpeed; // teleport / warp guard
        _smoothedSpeed = Mathf.Lerp(_smoothedSpeed, instSpeed, 1f - Mathf.Exp(-4f * dt));

        float speedMul = _smoothedSpeed > 0.25f
            ? Mathf.Clamp(_smoothedSpeed / _referenceWalkSpeed, 0.8f, 1.3f)
            : 1f;

        for (int i = 0; i < _animators.Length; i++)
        {
            Animator a = _animators[i];
            if (a == null || !a.isActiveAndEnabled) continue;

            a.speed = _dead ? 1f : _animSpeedBase * speedMul;
            if (_torchLayers[i] >= 0) a.SetLayerWeight(_torchLayers[i], _torchWeight);
        }

        // One-off: start each villager's idle at a random point in its cycle.
        if (!_phaseRandomised)
        {
            _phaseRandomised = true;
            foreach (Animator a in _animators)
            {
                if (a == null || !a.isActiveAndEnabled || a.IsInTransition(0)) continue;
                AnimatorStateInfo s = a.GetCurrentAnimatorStateInfo(0);
                a.Play(s.fullPathHash, 0, Random.value);
            }
        }
    }

    /// <summary>
    /// Local. Parents the torch prop to the right hand. Size and offset are in world metres and are
    /// independent of the rig's bone scale (imported rigs carry large bone scales, which made the
    /// torch huge). Each LateUpdate the torch is re-seated in the fist and kept close to upright.
    /// </summary>
    /// <param name="gripOffset">Offset (m) from the palm grip point, in the hand bone's axes.</param>
    /// <param name="worldScale">World scale of the torch prefab (1 = authored size).</param>
    /// <param name="gripHeight">Height (m, in authored torch units) up the handle where the fist holds it.</param>
    /// <param name="handFollow">0 = torch always vertical, 1 = torch rigidly follows the hand's tilt.</param>
    public void AttachTorch(GameObject torchPrefab, Vector3 gripOffset, float worldScale, float gripHeight, float handFollow)
    {
        if (torchPrefab == null || _torch != null) return;

        Transform hand = FindRightHand(out Transform knuckle);
        if (hand == null)
        {
            Debug.LogWarning($"[LampDayVillager] '{name}' has no humanoid right-hand bone; torch skipped.", this);
            return;
        }

        _hand = hand;
        _knuckle = knuckle;
        _gripOffset = gripOffset;
        _torchScale = Mathf.Max(0.01f, worldScale);
        _gripHeight = gripHeight;
        _handFollow = Mathf.Clamp01(handFollow);

        _torch = Instantiate(torchPrefab, hand);
        float boneScale = Mathf.Max(0.0001f, Mathf.Abs(hand.lossyScale.x));
        _torch.transform.localScale = Vector3.one * (_torchScale / boneScale);
        foreach (Collider c in _torch.GetComponentsInChildren<Collider>(true))
            c.enabled = false;
        SeatTorch();
    }

    private Transform _hand;
    private Transform _knuckle;
    private Vector3 _gripOffset;
    private float _torchScale = 1f;
    private float _gripHeight;
    private float _handFollow;

    private void LateUpdate()
    {
        if (!_dead) SeatTorch();
    }

    /// <summary>Puts the handle in the fist (palm centre) and stands the torch up, after animation.</summary>
    private void SeatTorch()
    {
        if (_torch == null || _hand == null) return;

        Vector3 palm = _knuckle != null ? Vector3.Lerp(_hand.position, _knuckle.position, 0.75f) : _hand.position;
        Vector3 handDir = _knuckle != null ? (_knuckle.position - _hand.position) : _hand.up;

        // The hand's "up" when making a fist around a vertical handle is roughly perpendicular to
        // the wrist→knuckle line; let the torch lean a little with it so it isn't robotic.
        Vector3 handUp = Vector3.ProjectOnPlane(Vector3.up, handDir.normalized);
        if (handUp.sqrMagnitude < 0.0001f) handUp = Vector3.up;
        Vector3 up = Vector3.Slerp(Vector3.up, handUp.normalized, _handFollow).normalized;

        Vector3 fwd = Vector3.ProjectOnPlane(transform.forward, up);
        if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.ProjectOnPlane(transform.right, up);
        Quaternion rot = Quaternion.LookRotation(fwd.normalized, up);

        Transform t = _torch.transform;
        t.rotation = rot;
        t.position = palm + _hand.rotation * _gripOffset - up * (_gripHeight * _torchScale);
    }

    /// <summary>Local. Turns the torch's lights/particles on or off (e.g. when the villager dies).</summary>
    public void SetTorchLit(bool lit)
    {
        if (_torch == null) return;
        foreach (Light l in _torch.GetComponentsInChildren<Light>(true)) l.enabled = lit;
        foreach (ParticleSystem ps in _torch.GetComponentsInChildren<ParticleSystem>(true))
        {
            if (lit) ps.Play(true);
            else ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }
    }

    private Transform FindRightHand(out Transform knuckle)
    {
        knuckle = null;
        foreach (Animator a in GetComponentsInChildren<Animator>(false))
        {
            if (a == null || !a.isHuman || a.avatar == null) continue;
            Transform hand = a.GetBoneTransform(HumanBodyBones.RightHand);
            if (hand == null) continue;
            knuckle = a.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
            if (knuckle == null) knuckle = a.GetBoneTransform(HumanBodyBones.RightIndexProximal);
            return hand;
        }
        return null;
    }

    // ── ISuspectTalkOverride (local, interacting client) ──────────────────────

    public bool TryHandleTalk(SuspectCharacter character)
    {
        if (_owner == null || _dead) return true;
        _owner.RequestStartMarchFromVillager(character);
        return true;
    }

    // ── IMutantTarget (server) ────────────────────────────────────────────────

    public Transform MutantTargetTransform => transform;
    public bool IsMutantTargetAlive => !_dead && _character != null;

    public void TakeMutantHit(float damage, Vector3 hitPoint)
    {
        if (_dead || _character == null) return;

        _health -= Mathf.Max(0f, damage);
        _character.PlayFlinch();

        if (_health <= 0f)
        {
            _dead = true;
            MutantTargetRegistry.Unregister(this);
            _owner?.NotifyVillagerKilledServer(this);
        }
    }

    /// <summary>Local. Marks dead on clients (from the server's broadcast) so the torch goes out.</summary>
    public void MarkDeadLocal()
    {
        _dead = true;
        SetTorchLit(false);
        foreach (Animator a in _animators)
            if (a != null) a.speed = 1f;
    }

    private void OnDestroy()
    {
        MutantTargetRegistry.Unregister(this);
    }
}
