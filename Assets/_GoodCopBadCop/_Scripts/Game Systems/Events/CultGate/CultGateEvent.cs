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
public class CultGateEvent : NetworkBehaviour, IDailyTask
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
    [Tooltip("Seconds after the crowd starts walking before every cultist is despawned.")]
    [SerializeField] private float _despawnAfterWalkSeconds = 10f;

    [Header("Placement")]
    [SerializeField] private float _navMeshSampleRadius = 2f;
    [SerializeField] private float _groundRayHeight = 20f;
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

        if (_cultistPrefab == null || _crowdAnchor == null)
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

    private void SpawnCrowdServer()
    {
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

            _ringer = SpawnCultistServer(_cultistPrefab, ringerPos, ringerRot, "Bell Ringer");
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
            SuspectCharacter leaderPrefab = _leaderPrefab != null ? _leaderPrefab : _cultistPrefab;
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
                SpawnCultistServer(_cultistPrefab, pos, rot, $"Cultist {spawnedCount}");
            }
        }
    }

    private SuspectCharacter SpawnCultistServer(SuspectCharacter prefab, Vector3 pos, Quaternion rot, string label)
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

        go.AddComponent<CultGateCultist>().Init(this, character);
        _cultists.Add(character);
        _cultistIds.Add(netObj.NetworkObjectId);
        return character;
    }

    private Vector3 SnapToGround(Vector3 pos)
    {
        if (NavMesh.SamplePosition(pos, out NavMeshHit navHit, _navMeshSampleRadius, NavMesh.AllAreas))
            return navHit.position;

        Vector3 origin = pos + Vector3.up * _groundRayHeight;
        if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, _groundRayHeight * 2f, _groundMask, QueryTriggerInteraction.Ignore))
            return hit.point;

        return pos;
    }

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

    [ServerRpc(RequireOwnership = false)]
    private void RequestTalkServerRpc(ulong cultistNetId, ServerRpcParams rpcParams = default)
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
            Vector3 dest = SnapToGround(target + side * lateral);
            StartCoroutine(WalkOffCultist(c, dest, UnityEngine.Random.Range(0f, Mathf.Max(0f, _walkAwayStagger))));
        }

        yield return new WaitForSeconds(Mathf.Max(0f, _despawnAfterWalkSeconds));

        if (_phase.Value != CultGatePhase.Dispersed) yield break;
        DespawnCrowdServer();
        Debug.Log("[CultGateEvent] The crowd has walked off down the road and been despawned.");
    }

    private IEnumerator WalkOffCultist(SuspectCharacter c, Vector3 dest, float delay)
    {
        if (delay > 0f) yield return new WaitForSeconds(delay);
        if (c == null || !c.IsSpawned) yield break;

        DOTween.Kill(c.transform);
        if (c.lookAnimator != null) c.lookAnimator.SetLookTarget(null);

        c.SetLocomotionState(true);
        c.NavigateTo(dest, () =>
        {
            if (c != null) c.SetLocomotionState(false);
        });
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

            if (!no.TryGetComponent(out CultGateCultist _))
            {
                SuspectCharacter character = no.GetComponent<SuspectCharacter>();
                if (character == null) continue;
                no.gameObject.AddComponent<CultGateCultist>().Init(this, character);
            }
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
