using UnityEngine;

/// <summary>
/// Runtime-only (non-networked) companion added by <see cref="LampDayEvent"/> to every spawned
/// procession villager on every peer. Never put this on a prefab.
///
/// <list type="bullet">
/// <item>Takes over the villager's Talk interaction (<see cref="ISuspectTalkOverride"/>) so that
/// talking to any villager while the procession is gathering asks the server to start the march,
/// and talking to one at the bonfire plays that villager's own bonfire chat.</item>
/// <item>Attaches the local, purely cosmetic torch prop to the right hand.</item>
/// </list>
/// Villagers can be attacked during the march.
/// </summary>
public partial class LampDayVillager : TorchBearer, ISuspectTalkOverride, IMutantTarget
{
    private LampDayEvent _owner;
    private SuspectCharacter _character;

    public SuspectCharacter Character => _character;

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
    public float BlockedSeconds { get; set; }
    /// <summary>Standing position at the bonfire, valid once the procession has arrived.</summary>
    public Vector3 FinalSpot { get; set; }
    /// <summary>Smoothed ground height for the off-NavMesh fallback mover.</summary>
    public float SmoothedGroundY { get; set; } = float.NaN;
    /// <summary>Current planar speed (m/s) when moved by the off-NavMesh fallback mover.</summary>
    public float ManualSpeed { get; set; }

    // ── Server-only bonfire hangout data ──────────────────────────────────────

    /// <summary>This villager's own spot at the bonfire; shuffles wander around it, never away from it.</summary>
    public Vector3 HomeSpot { get; set; }
    /// <summary>Index (into the event's villager list) of the neighbour this villager chats with, or -1.</summary>
    public int PartnerIndex { get; set; } = -1;
    /// <summary>Server clock time of the next look-around (fire / neighbour / nearby player).</summary>
    public float NextGlanceTime { get; set; }
    /// <summary>Server clock time of the next chance to shuffle a step or two around the home spot.</summary>
    public float NextShuffleTime { get; set; }
    /// <summary>True while a player is talking to this villager at the bonfire.</summary>
    public bool IsChatting { get; set; }

    /// <summary>True while the walk animation is on (server, with hysteresis so it never flickers).</summary>
    public bool IsMovingAnim { get; set; }
    /// <summary>Time (server clock) the walk animation last toggled.</summary>
    public float LastAnimToggleTime { get; set; } = -10f;

    // ── Local cosmetic animation state (every peer) ───────────────────────────

    private const string TorchLayerName = "Torch Hold";
    private const int UnresolvedLayer = -2;
    private const float TorchLayerBlendSpeed = 3f;

    private Animator[] _animators = System.Array.Empty<Animator>();
    private int[] _torchLayers = System.Array.Empty<int>();
    private float _animSpeedBase = 1f;
    private float _referenceWalkSpeed = 1.1f;
    private float _torchWeight;
    private const float ContactDelay = .52f;
    private float _reactionStart = float.NegativeInfinity;
    private float _counterAt;
    private float _counterReach;
    private MutantEnemy _counterTarget;
    private float _fear;
    private AudioSource _song;
    public Transform MutantTargetTransform => transform;
    public bool IsMutantTargetAlive => _owner && _owner.Phase == LampDayEvent.LampDayPhase.Marching &&
        _character && _character.IsSpawned && !_character.IsDead;

    private void OnDestroy() => MutantTargetRegistry.Unregister(this);

    public void TakeMutantHit(float damage, Vector3 hitPoint)
    {
        if (!IsMutantTargetAlive || !_character.IsServer) return;
        _character.PlayHarmlessHitReaction(hitPoint);
        var attacker = _owner.Attacker;
        _counterTarget = attacker ? attacker.GetComponent<MutantEnemy>() : null;
        // Parry the incoming limb. Large mutants can reach a resident from several metres away.
        _counterReach = attacker ? Vector3.Distance(attacker.position, transform.position) + .35f : 0;
        _owner.ReactToHitRpc(_character.NetworkObjectId, _counterReach);
        _counterAt = Time.time + ContactDelay;
    }

    internal void ReactToHit(float reach)
    {
        _reactionStart = Time.time;
        _counterReach = reach;
    }

    internal void DefendServer(MutantEnemy enemy, float dt)
    {
        Vector3 offset = enemy.transform.position - transform.position;
        offset.y = 0;
        if (offset.sqrMagnitude > .01f && offset.sqrMagnitude < 100f)
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(offset), 225f * dt);

        if (!_counterTarget || Time.time < _counterAt) return;
        bool sameTarget = _counterTarget == enemy;
        _counterTarget = null;
        if (!sameTarget || (enemy.transform.position - transform.position).sqrMagnitude > _counterReach * _counterReach ||
            Vector3.Dot(transform.forward, offset.normalized) < .6f) return;

        var impact = enemy.transform.position + Vector3.up * 1.15f;
        if (Physics.Linecast(transform.position + Vector3.up * 1.15f, impact, out var hit,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
            !hit.collider.transform.IsChildOf(transform) &&
            !hit.collider.transform.IsChildOf(enemy.transform)) return;
        enemy.TakeResidentCounterhit(Vector3.MoveTowards(transform.position + Vector3.up * 1.5f, impact, 1.2f));
    }

    internal AudioSource SetSong(AudioClip clip)
    {
        _song = gameObject.AddComponent<AudioSource>();
        _song.playOnAwake = false;
        _song.dopplerLevel = 0;
        _song.clip = clip;
        _song.loop = true;
        _song.spatialBlend = 1f;
        _song.minDistance = 9f;
        _song.maxDistance = 45f;
        _song.rolloffMode = AudioRolloffMode.Linear;
        _song.volume = 0;
        return _song;
    }

    protected override void LateUpdate()
    {
        if (IsSinger) PerformSong();
        if (_fear > 0 && Time.deltaTime > 0 && _character && !_character.HasDeathPose)
        {
            foreach (var a in _animators)
            {
                if (!a || !a.isActiveAndEnabled || !a.isHuman || a.speed == 0) continue;
                var chest = a.GetBoneTransform(HumanBodyBones.Chest);
                var head = a.GetBoneTransform(HumanBodyBones.Head);
                var arm = a.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                var elbow = a.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                var hand = a.GetBoneTransform(HumanBodyBones.LeftHand);
                var threat = _owner.Attacker;
                // Recoil into guard, then drive the free hand forward, keeping the torch upright.
                float age = Time.time - _reactionStart;
                float recoil = Mathf.Clamp01(Mathf.Min(age / .09f, (.4f - age) / .31f));
                float strike = threat && (threat.position - transform.position).sqrMagnitude <= _counterReach * _counterReach
                    ? Mathf.SmoothStep(0, 1, Mathf.Min((age - .32f) / .2f, (.86f - age) / .34f)) : 0;
                var spine = a.GetBoneTransform(HumanBodyBones.Spine);
                if (spine) spine.Rotate(-19 * recoil + 11 * strike, 14 * (strike - recoil), -7 * recoil, Space.Self);
                bool point = age > .86f && threat && _character.NetworkObjectId % 3 == 1 &&
                    Vector3.Dot(transform.forward, threat.position - transform.position) > 0;
                if (chest) chest.Rotate(transform.right, _fear * (point ? 8 : 22), Space.World);
                if (head) head.Rotate(transform.right, _fear * (point ? -6 : 10), Space.World);
                if (!arm || !elbow || !hand || !head) continue;
                Vector3 aim = point ? threat.position + Vector3.up : head.position - transform.right * .22f + transform.forward * .14f;
                Vector3 reach = point ? aim - arm.position : transform.forward - transform.up * .6f;
                if (strike > 0)
                {
                    aim = Vector3.Lerp(aim, threat.position + transform.up * 1.15f, strike);
                    reach = Vector3.Lerp(reach, (aim - arm.position).normalized, strike);
                }
                arm.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(elbow.position - arm.position, reach), _fear) * arm.rotation;
                elbow.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(hand.position - elbow.position, aim - elbow.position), _fear) * elbow.rotation;
            }
        }
        base.LateUpdate();
    }
    private Vector3 _lastPos;
    private float _smoothedSpeed;
    private bool _phaseRandomised;

    public void Init(LampDayEvent owner, SuspectCharacter character, bool isServer)
    {
        _owner = owner;
        _character = character;
        if (isServer)
        {
            character.SetImmuneToDamage(true);
            MutantTargetRegistry.Register(this);
        }

        // Every peer rolls its own cosmetic pace so the crowd never walks in lock-step.
        _animSpeedBase = Random.Range(0.96f, 1.04f);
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
            // Hidden mutant variants have no live controller until their mesh is enabled.
            layers.Add(a.isActiveAndEnabled ? a.GetLayerIndex(TorchLayerName) : UnresolvedLayer);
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
        bool marching = _character && !_character.HasDeathPose && _owner && _owner.Phase == LampDayEvent.LampDayPhase.Marching;
        var attacker = marching ? _owner.Attacker : null;
        bool danger = attacker && (attacker.position - transform.position).sqrMagnitude < 20f * 20f;
        bool shaken = _owner && _owner.Shaken;
        _fear = Mathf.MoveTowards(_fear, danger ? 1 : shaken ? .54f : 0, Time.deltaTime * (danger ? 3 : 1.5f));
        if (_song)
        {
            bool performing = marching || (_owner && _owner.Phase == LampDayEvent.LampDayPhase.Arrived);
            if (performing && !_song.isPlaying && Time.timeScale > 0)
            {
                _song.time = _owner.SongOffset;
                _song.Play();
            }
            bool sing = performing && !shaken && !attacker && !(DialogueManager.Instance && DialogueManager.Instance.IsSpeaking);
            _song.volume = Mathf.MoveTowards(_song.volume, sing ? .42f : 0, Time.deltaTime * .55f);
            if (!performing && _song.volume == 0 && _song.isPlaying) _song.Stop();
        }
        // Torch hold: blend the right-arm layer in on every animator that has it.
        _torchWeight = Mathf.MoveTowards(_torchWeight, HasTorch && _character && !_character.HasDeathPose ? 1f : 0f, TorchLayerBlendSpeed * Time.deltaTime);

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
            ? Mathf.Clamp(_smoothedSpeed / _referenceWalkSpeed, 0.72f, 1.28f)
            : 1f;

        for (int i = 0; i < _animators.Length; i++)
        {
            Animator a = _animators[i];
            if (a == null || !a.isActiveAndEnabled) continue;

            a.speed = _animSpeedBase * speedMul;
            if (_torchLayers[i] == UnresolvedLayer) _torchLayers[i] = a.GetLayerIndex(TorchLayerName);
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

    // ── ISuspectTalkOverride (local, interacting client) ──────────────────────

    public bool TryHandleTalk(SuspectCharacter character)
    {
        if (_owner == null) return true;
        _owner.RequestTalkToVillager(character);
        return true;
    }
}

/// <summary>Shared local hand prop. Dialogue and locomotion stay with the event-specific companion.</summary>
public abstract class TorchBearer : MonoBehaviour
{
    private GameObject _torch;
    public bool HasTorch => _torch != null;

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
            Debug.LogWarning($"[TorchBearer] '{name}' has no humanoid right-hand bone; torch skipped.", this);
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

    protected virtual void LateUpdate()
    {
        SeatTorch();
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
}
