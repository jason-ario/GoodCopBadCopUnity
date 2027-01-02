using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Day 5 gate disturbance. Server-authoritative scene NetworkBehaviour; every client renders the
/// task and marker from the replicated <see cref="Phase"/>.
///
/// Flow (started by <see cref="Day_05"/> once the morning announcement finishes):
/// <list type="number">
/// <item><b>Ringing</b>: <see cref="IDailyTask.TriggerDailyTask"/> spawns a crowd of cultists at
/// <see cref="_crowdAnchor"/>: a leader front and centre nearest the gate, the rest in a widening
/// wedge behind them, and one at the bell who keeps swatting it; each swat
/// swings and rings the <see cref="CultBell"/> on every peer. The "Gate Disturbance" task and a
/// marker over the leader guide the player there.</item>
/// <item><b>Talking</b>: talking to any cultist starts the recruitment dialogue, spoken by the
/// leader. The bell falls silent. Backing out of the conversation resumes the ringing.</item>
/// <item><b>Dispersed</b>: once the dialogue finishes the bell stays silent, the task completes
/// (clock-out is no longer blocked by it) and the crowd turns and walks off down the road
/// (towards <see cref="_walkAwayPoint"/>), despawning after <see cref="_despawnAfterWalkSeconds"/>.
/// The phase stays Dispersed until <see cref="ResetEventServer"/> so it can't restart that day.</item>
/// </list>
/// </summary>
public partial class CultGateEvent : NetworkBehaviour, IDailyTask
{
    public enum CultGatePhase : byte
    {
        Idle,
        Ringing,
        Talking,
        Dispersed,
    }

    public static CultGateEvent Instance { get; private set; }

    /// <summary>Server. Fired once the recruitment dialogue has finished.</summary>
    public static event Action OnRecruitmentCompleteServer;

    // ── Inspector ────────────────────────────────────────────────────────────

    [Header("Crowd")]
    [Tooltip("Cultist character prefab (must be a registered network prefab with a SuspectCharacter).")]
    [SerializeField] private SuspectCharacter _cultistPrefab;
    [Tooltip("Cultist look variants (e.g. male and female members). When set, the ringer and crowd are drawn from this list in a shuffled, evenly mixed order; otherwise the single cultist prefab is used. Each must be a registered network prefab.")]
    [SerializeField] private SuspectCharacter[] _cultistPrefabVariants;
    [Tooltip("Total cultists, including the leader and the bell ringer.")]
    [SerializeField, Min(1)] private int _cultistCount = 7;
    [Tooltip("Centre of the crowd. Its forward (blue axis) is the direction the crowd faces (towards the gate).")]
    [SerializeField] private Transform _crowdAnchor;
    [Tooltip("Side-to-side gap (m) between cultists in the same row.")]
    [SerializeField] private float _crowdSpacing = 2.2f;
    [Tooltip("Front-to-back gap (m) between the leader and each row behind them.")]
    [SerializeField] private float _crowdRowSpacing = 1.7f;
    [SerializeField] private float _crowdJitter = 0.3f;
    [SerializeField] private float _crowdYawJitter = 15f;
    [SerializeField] private float _cultistMarkerHeight = 2.3f;

    [Header("Leader")]
    [Tooltip("Optional prefab for the leader so they stand out (must also be a registered network prefab). Falls back to the cultist prefab.")]
    [SerializeField] private SuspectCharacter _leaderPrefab;
    [Tooltip("How far (m) in front of the crowd anchor, towards the gate, the leader stands.")]
    [SerializeField] private float _leaderForwardOffset = 1.2f;

    [Header("Bell Ringer")]
    [SerializeField] private CultBell _bell;
    [Tooltip("Horizontal distance (m) from the bell's centre where the ringer stands.")]
    [SerializeField] private float _ringerDistanceFromBell = 0.9f;
    [SerializeField] private string _swatTrigger = "Swat";
    [Tooltip("Seconds from the swat trigger to the hand hitting the bell.")]
    [SerializeField] private float _swatImpactDelay = 0.5f;
    [Tooltip("Seconds between swats (random in range).")]
    [SerializeField] private Vector2 _ringInterval = new Vector2(2.2f, 3.0f);
    [SerializeField] private float _firstRingDelay = 1.5f;

    [Header("Recruitment Dialogue")]
    [SerializeField] private ScriptedDialogue _recruitmentDialogue;
    [SerializeField] private float _dialogueParticipantRadius = 10f;

    [Header("Walk Away")]
    [Tooltip("Where the crowd heads once the recruitment dialogue ends (down the road). If unassigned, they walk " +
             "Walk Away Fallback Distance metres straight back, opposite the crowd anchor's forward.")]
    [SerializeField] private Transform _walkAwayPoint;
    [SerializeField] private float _walkAwayFallbackDistance = 35f;
    [Tooltip("Seconds after the dialogue ends before the crowd turns and starts walking.")]
    [SerializeField] private float _walkAwayDelay = 1f;
    [Tooltip("Random per-cultist extra start delay (s), so they don't all set off in lockstep.")]
    [SerializeField] private float _walkAwayStagger = 0.6f;
    [Tooltip("Straight-line distance (m) each cultist walks away from the gate before switching to NavMesh pathing. " +
             "The NavMesh patch the crowd stands on (inside the gate's blocker volume) isn't connected to the road, " +
             "so pathing straight from there ends after a few metres and the crowd stalls.")]
    [SerializeField, Min(0f)] private float _walkAwayExitDistance = 7.5f;
    [Tooltip("Seconds to turn around before walking off.")]
    [SerializeField, Min(0f)] private float _walkAwayTurnDuration = 0.4f;
    [Tooltip("Walking speed (m/s) down the road. The route is computed once on the NavMesh and followed directly " +
             "(no NavMeshAgent), so cultists can't jam into each other's avoidance and stall.")]
    [SerializeField, Min(0.1f)] private float _walkAwaySpeed = 1.5f;
    [Tooltip("How fast (degrees/s) a cultist turns at each corner of the route.")]
    [SerializeField, Min(10f)] private float _walkAwayCornerTurnSpeed = 300f;
    [Tooltip("Safety timeout (s) after the crowd starts walking: anyone who hasn't reached the walk-away point " +
             "by then is despawned. Cultists normally despawn individually as they arrive.")]
    [SerializeField] private float _despawnAfterWalkSeconds = 45f;

    [Header("Placement")]
    [SerializeField] private float _navMeshSampleRadius = 2f;
    [SerializeField] private float _groundRayHeight = 20f;
    [Tooltip("How far (m) above/below the sampled NavMesh point to look for the real ground. The baked NavMesh " +
             "can sit noticeably above the terrain, which makes cultists float.")]
    [SerializeField, Min(0.05f)] private float _navGroundTolerance = 0.5f;
    [SerializeField] private LayerMask _groundMask = ~0;

    // ── Replicated state ─────────────────────────────────────────────────────

    private readonly NetworkVariable<CultGatePhase> _phase = new NetworkVariable<CultGatePhase>(CultGatePhase.Idle);
    private readonly NetworkVariable<ulong> _ringerId = new NetworkVariable<ulong>(0UL);
    private readonly NetworkVariable<ulong> _leaderId = new NetworkVariable<ulong>(0UL);
    private NetworkList<ulong> _cultistIds;

    public CultGatePhase Phase => _phase.Value;
    public bool IsActive => _phase.Value != CultGatePhase.Idle;

    // ── Server state ─────────────────────────────────────────────────────────

    private readonly List<SuspectCharacter> _cultists = new List<SuspectCharacter>();
    private SuspectCharacter _ringer;
    private SuspectCharacter _leader;
    private Quaternion _leaderRestRotation;
    private Coroutine _ringRoutine;
    private bool _completed;

    // ── Local (every peer) state ─────────────────────────────────────────────

    private GateDisturbanceThreat _threat;
    private Transform _markedTarget;
    private bool _cultistSetupDirty;

    // ── IDailyTask ───────────────────────────────────────────────────────────

    string IDailyTask.DailyTaskId => "Day5CultGateDisturbance";
    public event Action OnDailyTaskCompleted;

    void IDailyTask.TriggerDailyTask() => BeginServer();

    // ── Lifecycle ────────────────────────────────────────────────────────────

    private void Awake()
    {
        Instance = this;
        _cultistIds = new NetworkList<ulong>();
        _sentries = new NetworkList<SentryState>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _phase.OnValueChanged += OnPhaseChanged;
        _ringerId.OnValueChanged += OnRingerChanged;
        _leaderId.OnValueChanged += OnRingerChanged;
        _cultistIds.OnListChanged += OnCultistListChanged;

        _cultistSetupDirty = true;
        ApplyPhaseLocal(_phase.Value);
    }

    public override void OnNetworkDespawn()
    {
        ClearGrove();
        _phase.OnValueChanged -= OnPhaseChanged;
        _ringerId.OnValueChanged -= OnRingerChanged;
        _leaderId.OnValueChanged -= OnRingerChanged;
        _cultistIds.OnListChanged -= OnCultistListChanged;
        ClearLocalUi();
        base.OnNetworkDespawn();
    }

    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        ClearLocalUi();
        base.OnDestroy();
    }

    private void Update()
    {
        if (IsSpawned) UpdateGrove();
        if (_cultistSetupDirty)
            ResolveCultistsLocal();
    }

    // =========================================================================
    // Server: start / reset
    // =========================================================================

    /// <summary>Server. Spawns the crowd and starts the bell ringing.</summary>
    public void BeginServer()
    {
        if (!IsServer) return;
        if (_phase.Value != CultGatePhase.Idle || _cultists.Count > 0)
        {
            Debug.LogWarning("[CultGateEvent] BeginServer ignored: the gate disturbance is already running.");
            return;
        }

        _completed = false;

        if (!HasAnyCultistPrefab() || _crowdAnchor == null)
        {
            Debug.LogError("[CultGateEvent] Missing cultist prefab or crowd anchor — completing the task so the day isn't blocked.", this);
            CompleteDailyTask();
            return;
        }

        SpawnCrowdServer();
        if (_cultists.Count == 0)
        {
            CompleteDailyTask();
            return;
        }

        _phase.Value = CultGatePhase.Ringing;
        StartRinging(_firstRingDelay);
        Debug.Log($"[CultGateEvent] Gate disturbance started with {_cultists.Count} cultists.");
    }

    /// <summary>Server. Despawns the crowd and returns to Idle (end of shift / day change / debug).</summary>
    public void ResetEventServer()
    {
        if (!IsServer) return;

        StopAllCoroutines();
        _ringRoutine = null;

        DespawnCrowdServer();
        _phase.Value = CultGatePhase.Idle;
        if (IsSpawned) ResetBellClientRpc();
    }

    /// <summary>Server. Despawns every cultist without changing the phase.</summary>
    private void DespawnCrowdServer()
    {
        foreach (SuspectCharacter c in _cultists)
        {
            if (c == null) continue;
            c.StopNavigation();
            DOTween.Kill(c.transform);
            NetworkObject no = c.GetComponent<NetworkObject>();
            if (no != null && no.IsSpawned) no.Despawn(true);
        }
        _cultists.Clear();
        _ringer = null;
        _leader = null;

        _cultistIds.Clear();
        _ringerId.Value = 0UL;
        _leaderId.Value = 0UL;
    }

    private void CompleteDailyTask()
    {
        if (_completed) return;
        _completed = true;
        OnDailyTaskCompleted?.Invoke();
    }

    // =========================================================================
    // Server: crowd spawn
    // =========================================================================

    private readonly List<SuspectCharacter> _cultistPrefabBag = new List<SuspectCharacter>();

    private bool HasAnyCultistPrefab()
    {
        if (_cultistPrefab != null) return true;
        if (_cultistPrefabVariants == null) return false;
        foreach (SuspectCharacter p in _cultistPrefabVariants)
            if (p != null) return true;
        return false;
    }

    /// <summary>
    /// Server. Fills the bag with one prefab per crowd slot: the variants are repeated round-robin
    /// (so counts stay balanced, e.g. 4/3 for 7) and then the whole list is shuffled, so men and
    /// women land in random spots across the wedge instead of alternating in columns.
    /// </summary>
    private void PrepareCultistPrefabBag(int slots)
    {
        _cultistPrefabBag.Clear();
        if (_cultistPrefabVariants == null) return;

        var variants = new List<SuspectCharacter>();
        foreach (SuspectCharacter p in _cultistPrefabVariants)
            if (p != null) variants.Add(p);
        if (variants.Count == 0) return;

        int offset = UnityEngine.Random.Range(0, variants.Count); // which variant gets the extra one
        for (int i = 0; i < slots; i++)
            _cultistPrefabBag.Add(variants[(i + offset) % variants.Count]);

        for (int i = _cultistPrefabBag.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            (_cultistPrefabBag[i], _cultistPrefabBag[j]) = (_cultistPrefabBag[j], _cultistPrefabBag[i]);
        }
    }

    /// <summary>Server. Next rank-and-file cultist prefab; falls back to <see cref="_cultistPrefab"/>.</summary>
    private SuspectCharacter NextCultistPrefab()
    {
        if (_cultistPrefabBag.Count == 0) return _cultistPrefab;

        SuspectCharacter next = _cultistPrefabBag[_cultistPrefabBag.Count - 1];
        _cultistPrefabBag.RemoveAt(_cultistPrefabBag.Count - 1);
        return next;
    }

    // The gate actors despawn after recruitment. Retain their actual prefab order for dusk.
    private readonly List<SuspectCharacter> _morning = new();

    internal string[] CaptureRoster() => _morning.ConvertAll(p => p.name).ToArray();

    internal void RestoreRoster(string[] names)
    {
        _morning.Clear();
        if (names == null) return;
        foreach (var key in names)
        {
            var prefab = _leaderPrefab && _leaderPrefab.name == key ? _leaderPrefab :
                FindCultist(key);
            if (prefab) _morning.Add(prefab);
        }
    }

    internal SuspectCharacter FindCultist(string key) =>
        _cultistPrefab && _cultistPrefab.name == key ? _cultistPrefab :
        _cultistPrefabVariants == null ? null : Array.Find(_cultistPrefabVariants, p => p && p.name == key);

    internal List<SuspectCharacter> VigilRoster()
    {
        if (_morning.Count == _cultistCount && _morning.Count >= 2)
            return new List<SuspectCharacter>(_morning);

        // Direct dusk starts and saves from before the roster was recorded.
        var result = new List<SuspectCharacter>();
        if (!_leaderPrefab || !HasAnyCultistPrefab()) return result;
        PrepareCultistPrefabBag(_cultistCount - 1);
        result.Add(NextCultistPrefab());
        result.Add(_leaderPrefab);
        while (result.Count < _cultistCount) result.Add(NextCultistPrefab());
        return result;
    }

    private void SpawnCrowdServer()
    {
        _morning.Clear();
        // One prefab per non-leader slot (the leader has its own prefab when assigned).
        PrepareCultistPrefabBag(Mathf.Max(1, _cultistCount - (_leaderPrefab != null ? 1 : 0)));
        Vector3 anchorPos = _crowdAnchor.position;
        Vector3 forward = Vector3.ProjectOnPlane(_crowdAnchor.forward, Vector3.up).normalized;
        if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;
        Vector3 right = Vector3.Cross(Vector3.up, forward);

        // Ringer first: beside the bell, facing it.
        if (_bell != null)
        {
            Vector3 bellCenter = _bell.BellCenter;
            Vector3 toCrowd = anchorPos - bellCenter;
            toCrowd.y = 0f;
            if (toCrowd.sqrMagnitude < 0.001f) toCrowd = -forward;
            Vector3 ringerPos = bellCenter + toCrowd.normalized * _ringerDistanceFromBell;
            ringerPos = SnapToGround(new Vector3(ringerPos.x, anchorPos.y, ringerPos.z));

            Vector3 face = bellCenter - ringerPos;
            face.y = 0f;
            Quaternion ringerRot = face.sqrMagnitude > 0.001f ? Quaternion.LookRotation(face.normalized) : Quaternion.LookRotation(forward);

            _ringer = SpawnCultistServer(NextCultistPrefab(), ringerPos, ringerRot, "Bell Ringer");
            if (_ringer != null) _ringerId.Value = _ringer.NetworkObjectId;
        }
        else
        {
            Debug.LogWarning("[CultGateEvent] No CultBell assigned — the crowd will gather without a bell ringer.", this);
        }

        // The leader: front and centre, closest to the gate, squarely facing it.
        int remaining = Mathf.Max(0, _cultistCount - (_ringer != null ? 1 : 0));
        Vector3 leaderBase = anchorPos + forward * _leaderForwardOffset;
        if (remaining > 0)
        {
            _leaderRestRotation = Quaternion.LookRotation(forward);
            SuspectCharacter leaderPrefab = _leaderPrefab != null ? _leaderPrefab : NextCultistPrefab();
            _leader = SpawnCultistServer(leaderPrefab, SnapToGround(leaderBase), _leaderRestRotation, "Leader");
            if (_leader != null)
            {
                _leaderId.Value = _leader.NetworkObjectId;
                remaining--;
            }
        }

        // The rest: a widening wedge behind the leader (2, then 3, then 4 … per row), so the
        // leader sits at the tip nearest the gate. A short last row is centred.
        float spacing = Mathf.Max(0.5f, _crowdSpacing);
        float rowSpacing = Mathf.Max(0.5f, _crowdRowSpacing);
        int spawnedCount = 0;

        for (int row = 1; spawnedCount < remaining; row++)
        {
            int slotsInRow = row + 1;
            int inRow = Mathf.Min(slotsInRow, remaining - spawnedCount);

            for (int s = 0; s < inRow; s++)
            {
                float lateral = (s - (inRow - 1) * 0.5f) * spacing + UnityEngine.Random.Range(-_crowdJitter, _crowdJitter);
                float back = row * rowSpacing + UnityEngine.Random.Range(-_crowdJitter, _crowdJitter);
                Vector3 pos = SnapToGround(leaderBase + right * lateral - forward * back);

                Quaternion rot = Quaternion.LookRotation(forward) *
                                 Quaternion.Euler(0f, UnityEngine.Random.Range(-_crowdYawJitter, _crowdYawJitter), 0f);

                spawnedCount++;
                SpawnCultistServer(NextCultistPrefab(), pos, rot, $"Cultist {spawnedCount}");
            }
        }
    }

    private SuspectCharacter SpawnCultistServer(SuspectCharacter prefab, Vector3 pos, Quaternion rot, string label)
    {
        var character = SpawnMemberServer(prefab, pos, rot, label);
        if (!character) return null;
        _morning.Add(prefab);
        character.gameObject.AddComponent<CultGateCultist>().Init(this, character);
        _cultists.Add(character);
        _cultistIds.Add(character.NetworkObjectId);
        return character;
    }

    internal SuspectCharacter SpawnMemberServer(SuspectCharacter prefab, Vector3 pos, Quaternion rot, string label)
    {
        GameObject go = Instantiate(prefab.gameObject, pos, rot);
        go.name = $"Gate {label} ({prefab.name})";
        SuspectController.Instance?.InjectLegacyDependencies(go);

        NetworkObject netObj = go.GetComponent<NetworkObject>();
        SuspectCharacter character = go.GetComponent<SuspectCharacter>();
        if (netObj == null || character == null)
        {
            Debug.LogError($"[CultGateEvent] Cultist prefab '{prefab.name}' is missing a NetworkObject or SuspectCharacter.", this);
            Destroy(go);
            return null;
        }

        go.GetComponent<MutantEnemy>()?.DisableAutoInit();
        netObj.Spawn(true);
        character.InitializeClean();

        return character;
    }

    /// <summary>
    /// Standing spot for a cultist: the physical ground right under <paramref name="pos"/>, keeping its
    /// XZ. Standing cultists have their NavMeshAgent disabled, so they don't need the NavMesh — and the
    /// baked NavMesh at the gate is unreliable for placement (it hovers ≈19 cm above the terrain and has
    /// a hole where the delivery truck stood at bake time, which used to shove the crowd to one side).
    /// Falls back to the NavMesh only when there's no ground close by.
    /// </summary>
    private Vector3 SnapToGround(Vector3 pos)
    {
        if (TryGetPhysicalGround(pos, _navGroundTolerance * 3f, out Vector3 ground))
            return ground;
        return SnapToNavMesh(pos);
    }

    /// <summary>Walk target: the nearest NavMesh point (dropped onto the physical ground when close).</summary>
    private Vector3 SnapToNavMesh(Vector3 pos)
    {
        if (NavMesh.SamplePosition(pos, out NavMeshHit navHit, _navMeshSampleRadius, NavMesh.AllAreas))
            return TryGetPhysicalGround(navHit.position, _navGroundTolerance, out Vector3 ground) ? ground : navHit.position;

        return TryGetPhysicalGround(pos, _groundRayHeight, out Vector3 hitPoint) ? hitPoint : pos;
    }

    /// <summary>
    /// The highest non-trigger ground surface within <paramref name="tolerance"/> metres above or
    /// below <paramref name="pos"/>. Casts from just above, so huge volumes the point already sits
    /// inside (e.g. the checkpoint gate's tall blocker box) are ignored.
    /// </summary>
    private bool TryGetPhysicalGround(Vector3 pos, float tolerance, out Vector3 ground)
    {
        ground = pos;
        Vector3 origin = pos + Vector3.up * tolerance;
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, _groundHits, tolerance * 2f, _groundMask, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = _groundHits[i];
            if (h.collider == null || h.collider.GetComponentInParent<SuspectCharacter>() != null) continue;
            if (h.distance < best) { best = h.distance; ground = h.point; }
        }
        return best < float.MaxValue;
    }

    private readonly RaycastHit[] _groundHits = new RaycastHit[16];

    // =========================================================================
    // Server: bell ringing
    // =========================================================================

    private void StartRinging(float initialDelay)
    {
        StopRinging();
        if (_ringer == null) return;
        _ringRoutine = StartCoroutine(RingLoop(initialDelay));
    }

    private void StopRinging()
    {
        if (_ringRoutine != null) StopCoroutine(_ringRoutine);
        _ringRoutine = null;
    }

    private IEnumerator RingLoop(float initialDelay)
    {
        if (initialDelay > 0f) yield return new WaitForSeconds(initialDelay);

        while (_phase.Value == CultGatePhase.Ringing && _ringer != null)
        {
            _ringer.FireAnimatorTrigger(_swatTrigger);

            float impact = Mathf.Max(0f, _swatImpactDelay);
            yield return new WaitForSeconds(impact);
            if (_phase.Value != CultGatePhase.Ringing) yield break;

            StrikeBellClientRpc(UnityEngine.Random.Range(0.85f, 1.1f));

            float interval = UnityEngine.Random.Range(Mathf.Min(_ringInterval.x, _ringInterval.y), Mathf.Max(_ringInterval.x, _ringInterval.y));
            yield return new WaitForSeconds(Mathf.Max(0.1f, interval - impact));
        }

        _ringRoutine = null;
    }

    [ClientRpc]
    private void StrikeBellClientRpc(float intensity)
    {
        if (_bell != null) _bell.Strike(intensity);
    }

    [ClientRpc]
    private void ResetBellClientRpc()
    {
        if (_bell != null) _bell.ResetBell();
    }

    // =========================================================================
    // Talk → recruitment dialogue
    // =========================================================================

    /// <summary>Local (interacting client). Called by <see cref="CultGateCultist.TryHandleTalk"/>.</summary>
    public void RequestTalkFromCultist(SuspectCharacter character)
    {
        if (character == null || _phase.Value != CultGatePhase.Ringing) return;
        RequestTalkServerRpc(character.NetworkObjectId);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestTalkServerRpc(ulong cultistNetId, RpcParams rpcParams = default)
    {
        if (_phase.Value != CultGatePhase.Ringing) return;

        SuspectCharacter talked = _cultists.Find(c => c != null && c.NetworkObjectId == cultistNetId);
        if (talked == null) return;

        // The leader is the crowd's spokesperson (falls back to the ringer, then whoever was talked to).
        SuspectCharacter speaker = _leader != null ? _leader : _ringer != null ? _ringer : talked;

        ScriptedDialogueRunner runner = ScriptedDialogueRunner.Instance;
        if (runner == null || _recruitmentDialogue == null ||
            _recruitmentDialogue.nodes == null || _recruitmentDialogue.nodes.Length == 0)
        {
            Debug.LogWarning("[CultGateEvent] No ScriptedDialogueRunner or recruitment dialogue — dispersing without dialogue.", this);
            FinishRecruitmentServer();
            return;
        }

        if (!runner.CanStartSpeakerSequenceNow(speaker)) return;

        ulong talkerClientId = rpcParams.Receive.SenderClientId;
        _phase.Value = CultGatePhase.Talking;
        StopRinging();
        FaceTowardsServer(speaker.transform, GetPlayerTransform(talkerClientId));

        runner.PlayDialogue(
            speaker,
            _recruitmentDialogue,
            onComplete: FinishRecruitmentServer,
            lockOutsidePlayers: true,
            initialParticipantClientId: talkerClientId,
            joinByInteractionOnly: true,
            allowParticipantExit: true,
            hideNonParticipantUI: false,
            participantRadius: _dialogueParticipantRadius,
            useWorldDialogueCamera: true,
            onAbandoned: OnRecruitmentAbandonedServer);
    }

    private void OnRecruitmentAbandonedServer()
    {
        if (_phase.Value != CultGatePhase.Talking) return;

        // Everyone backed out: the leader faces the gate again and the ringer turns back to the bell.
        if (_leader != null)
            _leader.transform.DORotateQuaternion(_leaderRestRotation, 0.4f);

        if (_ringer != null && _bell != null)
        {
            Vector3 face = _bell.BellCenter - _ringer.transform.position;
            face.y = 0f;
            if (face.sqrMagnitude > 0.001f)
                _ringer.transform.DORotateQuaternion(Quaternion.LookRotation(face.normalized), 0.4f);
        }

        _phase.Value = CultGatePhase.Ringing;
        StartRinging(1f);
    }

    private void FinishRecruitmentServer()
    {
        if (_phase.Value == CultGatePhase.Dispersed || _phase.Value == CultGatePhase.Idle) return;

        StopRinging();
        _phase.Value = CultGatePhase.Dispersed;
        CompleteDailyTask();
        OnRecruitmentCompleteServer?.Invoke();
        Debug.Log("[CultGateEvent] Recruitment dialogue finished — the bell is silent.");

        StartCoroutine(WalkAwayRoutine());
    }

    /// <summary>
    /// Server. The crowd turns its back on the gate and walks off down the road, keeping its
    /// side-to-side spread, then everyone is despawned after <see cref="_despawnAfterWalkSeconds"/>.
    /// The phase stays <see cref="CultGatePhase.Dispersed"/> so the event can't restart today.
    /// </summary>
    private IEnumerator WalkAwayRoutine()
    {
        if (_walkAwayDelay > 0f) yield return new WaitForSeconds(_walkAwayDelay);

        Vector3 anchorPos = _crowdAnchor != null ? _crowdAnchor.position : transform.position;
        Vector3 forward = _crowdAnchor != null ? Vector3.ProjectOnPlane(_crowdAnchor.forward, Vector3.up).normalized : transform.forward;
        if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;

        Vector3 target = _walkAwayPoint != null ? _walkAwayPoint.position : anchorPos - forward * _walkAwayFallbackDistance;
        Vector3 away = target - anchorPos;
        away.y = 0f;
        Vector3 awayDir = away.sqrMagnitude > 0.001f ? away.normalized : -forward;
        Vector3 side = Vector3.Cross(Vector3.up, awayDir);

        foreach (SuspectCharacter c in _cultists)
        {
            if (c == null) continue;
            float lateral = Vector3.Dot(c.transform.position - anchorPos, side);
            Vector3 dest = SnapToNavMesh(target + side * lateral);
            Vector3 exit = SnapToGround(c.transform.position + awayDir * _walkAwayExitDistance);
            StartCoroutine(WalkOffCultist(c, exit, dest, UnityEngine.Random.Range(0f, Mathf.Max(0f, _walkAwayStagger))));
        }

        yield return new WaitForSeconds(Mathf.Max(0f, _despawnAfterWalkSeconds));

        if (_phase.Value != CultGatePhase.Dispersed) yield break;
        DespawnCrowdServer();
        Debug.Log("[CultGateEvent] The crowd has walked off down the road and been despawned.");
    }

    /// <summary>
    /// Server. Turns the cultist around, walks it straight off the gate's isolated NavMesh patch to
    /// <paramref name="exit"/>, then follows the NavMesh route down the road to <paramref name="dest"/>
    /// and despawns it there.
    /// The route is computed once and followed by moving the transform directly instead of handing
    /// the cultist to its NavMeshAgent: with seven agents converging on a narrow road, agent avoidance
    /// left some of them pinned short of their destination, and <see cref="SuspectCharacter.NavigateTo"/>
    /// waits for arrival indefinitely — so they stood still until the safety timeout.
    /// </summary>
    private IEnumerator WalkOffCultist(SuspectCharacter c, Vector3 exit, Vector3 dest, float delay)
    {
        if (delay > 0f) yield return new WaitForSeconds(delay);
        if (c == null || !c.IsSpawned) yield break;

        DOTween.Kill(c.transform);
        c.StopNavigation();
        NavMeshAgent agent = c.GetComponent<NavMeshAgent>();
        if (agent != null && agent.enabled) agent.enabled = false;
        if (c.lookAnimator != null) c.lookAnimator.SetLookTarget(null);

        List<Vector3> route = BuildWalkAwayRoute(exit, dest);

        Vector3 face = route[0] - c.transform.position;
        face.y = 0f;
        if (face.sqrMagnitude > 0.001f && _walkAwayTurnDuration > 0f)
        {
            yield return c.transform.DORotateQuaternion(Quaternion.LookRotation(face.normalized), _walkAwayTurnDuration)
                .SetEase(Ease.InOutSine).WaitForCompletion();
            if (c == null || !c.IsSpawned) yield break;
        }

        c.SetLocomotionState(true);

        foreach (Vector3 waypoint in route)
        {
            while (true)
            {
                if (c == null || !c.IsSpawned) yield break;

                Transform t = c.transform;
                Vector3 pos = t.position;
                Vector3 flatTo = new Vector3(waypoint.x - pos.x, 0f, waypoint.z - pos.z);
                float flatDist = flatTo.magnitude;
                if (flatDist <= 0.05f) break;

                Vector3 dir = flatTo / flatDist;
                t.rotation = Quaternion.RotateTowards(t.rotation, Quaternion.LookRotation(dir),
                    _walkAwayCornerTurnSpeed * Time.deltaTime);

                Vector3 next = pos + dir * Mathf.Min(flatDist, _walkAwaySpeed * Time.deltaTime);
                next.y = TryGetPhysicalGround(next, _navGroundTolerance, out Vector3 ground)
                    ? ground.y
                    : Mathf.MoveTowards(pos.y, waypoint.y, _walkAwaySpeed * Time.deltaTime);
                t.position = next;

                yield return null;
            }
        }

        DespawnCultistServer(c);
    }

    /// <summary>
    /// Waypoints for one cultist's walk-away: the straight exit off the gate patch, then the corners
    /// of the NavMesh route from there to <paramref name="dest"/>, ending at <paramref name="dest"/>.
    /// A partial or missing NavMesh route still ends with a straight leg to the destination, so the
    /// walk always finishes.
    /// </summary>
    private List<Vector3> BuildWalkAwayRoute(Vector3 exit, Vector3 dest)
    {
        var route = new List<Vector3> { exit };

        if (NavMesh.SamplePosition(exit, out NavMeshHit startHit, Mathf.Max(_navMeshSampleRadius, 3f), NavMesh.AllAreas))
        {
            var path = new NavMeshPath();
            if (NavMesh.CalculatePath(startHit.position, dest, NavMesh.AllAreas, path) &&
                path.status != NavMeshPathStatus.PathInvalid)
            {
                Vector3[] corners = path.corners;
                for (int i = 1; i < corners.Length; i++)
                    route.Add(corners[i]);
            }
        }

        Vector3 last = route[route.Count - 1];
        if (new Vector2(last.x - dest.x, last.z - dest.z).sqrMagnitude > 0.01f)
            route.Add(dest);
        return route;
    }

    /// <summary>Server. Despawns one cultist (e.g. on reaching the walk-away point).</summary>
    private void DespawnCultistServer(SuspectCharacter c)
    {
        if (c == null) return;
        _cultists.Remove(c);
        NetworkObject no = c.GetComponent<NetworkObject>();
        if (no != null)
        {
            _cultistIds.Remove(no.NetworkObjectId);
            if (_ringerId.Value == no.NetworkObjectId) _ringerId.Value = 0UL;
            if (_leaderId.Value == no.NetworkObjectId) _leaderId.Value = 0UL;
        }
        if (c == _ringer) _ringer = null;
        if (c == _leader) _leader = null;

        c.StopNavigation();
        DOTween.Kill(c.transform);
        if (no != null && no.IsSpawned) no.Despawn(true);
    }

    private static Transform GetPlayerTransform(ulong clientId)
    {
        if (NetworkManager.Singleton != null &&
            NetworkManager.Singleton.ConnectedClients.TryGetValue(clientId, out NetworkClient client) &&
            client.PlayerObject != null)
            return client.PlayerObject.transform;
        return null;
    }

    private static void FaceTowardsServer(Transform who, Transform target)
    {
        if (who == null || target == null) return;
        Vector3 dir = target.position - who.position;
        dir.y = 0f;
        if (dir.sqrMagnitude > 0.001f)
            who.DORotateQuaternion(Quaternion.LookRotation(dir.normalized), 0.4f);
    }

    // =========================================================================
    // Debug
    // =========================================================================

    /// <summary>Debug: restart the disturbance from scratch. Server-only.</summary>
    public void DebugRestart()
    {
        if (!IsServer) return;
        ResetEventServer();
        BeginServer();
    }

    // =========================================================================
    // Local (every peer): cultist adoption, task, marker
    // =========================================================================

    private void OnCultistListChanged(NetworkListEvent<ulong> _) => _cultistSetupDirty = true;

    private void OnRingerChanged(ulong previous, ulong current) => _cultistSetupDirty = true;

    private void OnPhaseChanged(CultGatePhase previous, CultGatePhase current)
    {
        _cultistSetupDirty = true;
        ApplyPhaseLocal(current);

        if (current == CultGatePhase.Dispersed && previous != CultGatePhase.Idle)
            UIController.Instance?.ShowQueuedNotification(Loc.N("The bell has stopped ringing"));
    }

    /// <summary>Adds the talk companion to every replicated cultist on this peer. Retries until all have spawned here.</summary>
    private void ResolveCultistsLocal()
    {
        if (NetworkManager.Singleton == null || NetworkManager.Singleton.SpawnManager == null) return;

        bool allResolved = true;
        var spawned = NetworkManager.Singleton.SpawnManager.SpawnedObjects;

        for (int i = 0; i < _cultistIds.Count; i++)
        {
            if (!spawned.TryGetValue(_cultistIds[i], out NetworkObject no) || no == null)
            {
                allResolved = false;
                continue;
            }

            if (!no.TryGetComponent(out CultGateCultist companion))
            {
                SuspectCharacter character = no.GetComponent<SuspectCharacter>();
                if (character == null) continue;
                companion = no.gameObject.AddComponent<CultGateCultist>();
                companion.Init(this, character);
            }

            // The replicated list is in spawn order on every peer. Select alternating
            // crowd members only before dispersal, when removals start shifting indices.
            if ((_phase.Value == CultGatePhase.Ringing || _phase.Value == CultGatePhase.Talking)
                && i >= 2 && i % 2 == 0 && no.NetworkObjectId != _ringerId.Value
                && no.NetworkObjectId != _leaderId.Value)
                companion.CarryTorch(LampDayEvent.Instance);
        }

        ApplyTalkStateLocal();
        RefreshMarkerLocal();
        _cultistSetupDirty = !allResolved;
    }

    private void ApplyTalkStateLocal()
    {
        bool canTalk = _phase.Value == CultGatePhase.Ringing;
        var spawned = NetworkManager.Singleton != null ? NetworkManager.Singleton.SpawnManager?.SpawnedObjects : null;
        if (spawned == null) return;

        for (int i = 0; i < _cultistIds.Count; i++)
            if (spawned.TryGetValue(_cultistIds[i], out NetworkObject no) && no != null &&
                no.TryGetComponent(out SuspectCharacter c))
                c.SetDialogueInteractionDisabled(!canTalk);
    }

    private void ApplyPhaseLocal(CultGatePhase phase)
    {
        switch (phase)
        {
            case CultGatePhase.Ringing:
            case CultGatePhase.Talking:
                if (_threat == null)
                {
                    _threat = new GateDisturbanceThreat();
                    TaskRegistry.Instance?.AddThreat(_threat);
                }
                _threat.SetStep(phase == CultGatePhase.Talking ? GateDisturbanceThreat.Step.Talking : GateDisturbanceThreat.Step.Investigate);
                break;

            default:
                if (_threat != null)
                {
                    _threat.SetStep(GateDisturbanceThreat.Step.Dispersed);
                    TaskRegistry.Instance?.RemoveThreat(_threat);
                    _threat = null;
                }
                break;
        }

        ApplyTalkStateLocal();
        RefreshMarkerLocal();
    }

    /// <summary>Arrow over the leader (or the bell ringer if there's no leader) while the bell is ringing.</summary>
    private void RefreshMarkerLocal()
    {
        Transform want = null;
        if (_phase.Value == CultGatePhase.Ringing)
            want = LocalSpokespersonTransform();

        if (want == _markedTarget) return;

        if (_markedTarget != null) TutorialMarkerManager.Instance?.Unmark(_markedTarget);
        _markedTarget = want;
        if (_markedTarget != null) TutorialMarkerManager.Instance?.Mark(_markedTarget, _cultistMarkerHeight);
    }

    private Transform LocalSpokespersonTransform()
    {
        var spawned = NetworkManager.Singleton != null ? NetworkManager.Singleton.SpawnManager?.SpawnedObjects : null;
        if (spawned == null) return null;

        if (_leaderId.Value != 0UL && spawned.TryGetValue(_leaderId.Value, out NetworkObject leader) && leader != null)
            return leader.transform;

        if (_ringerId.Value != 0UL && spawned.TryGetValue(_ringerId.Value, out NetworkObject ringer) && ringer != null)
            return ringer.transform;

        for (int i = 0; i < _cultistIds.Count; i++)
            if (spawned.TryGetValue(_cultistIds[i], out NetworkObject no) && no != null)
                return no.transform;

        return null;
    }

    private void ClearLocalUi()
    {
        if (_threat != null)
        {
            TaskRegistry.Instance?.RemoveThreat(_threat);
            _threat = null;
        }
        if (_markedTarget != null)
        {
            TutorialMarkerManager.Instance?.Unmark(_markedTarget);
            _markedTarget = null;
        }
    }
}
