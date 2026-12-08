using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Splines;

/// <summary>
/// Day 5 "Lamp Day" procession (first part of the Bonfire Trial). Server-authoritative scene
/// NetworkBehaviour; every client renders tasks/markers from the replicated <see cref="Phase"/>.
///
/// Flow (driven by <see cref="Day_05"/> at Dusk):
/// <list type="number">
/// <item><b>Dusk</b>: <see cref="IDailyTask.TriggerDailyTask"/> spawns N living residents at the
/// start of <see cref="_path"/> (torches in hand), then rings HQ's call after a short delay.</item>
/// <item><b>Ringing → CallActive</b>: answering plays HQ's "chaperone the procession" call, which
/// mentions the gate key left in the postbox.</item>
/// <item><b>FetchKey</b>: "Get the Gate Key" task, arrow on the postbox. Interacting with it puts a
/// must-use key (can't be thrown, placed or stowed) in the player's hands.</item>
/// <item><b>UnlockGate</b>: "Use Key on Gate" task, arrow on the padlocked gate. Unlocking it (key or
/// any scripted unlock) moves on. If the key is lost, it goes back in the postbox.</item>
/// <item><b>Gathering</b>: "Go to the Lamp Day Festival" task. Talking to any villager plays a short
/// line, then the march starts.</item>
/// <item><b>Marching</b>: the crowd walks the spline as a loose flock — each villager trails a
/// moving lead point on its own NavMeshAgent with a random lane, pace, start delay and slow wander.
/// Mutant waves spawn beside the
/// path at set progress points and go for the nearest villager or player. The crowd halts while
/// attackers are close. Villagers die only from mutant hits.</item>
/// <item><b>Arrived</b>: each survivor walks to a final standing position around the bonfire and
/// <see cref="OnProcessionArrivedServer"/> fires (hook for the next part of the event).</item>
/// </list>
/// If every villager dies the phase becomes <see cref="LampDayPhase.Failed"/> and
/// <see cref="OnProcessionFailedServer"/> fires.
/// </summary>
public class LampDayEvent : NetworkBehaviour, IDailyTask
{
    public enum LampDayPhase : byte
    {
        Idle,
        Ringing,
        CallActive,
        Gathering,
        Marching,
        Arrived,
        Failed,
        // Appended (not inserted) so existing values keep their numbers.
        FetchKey,   // after HQ's call: take the gate key from the postbox
        UnlockGate, // key in hand: use it on the padlocked gate
    }

    [Serializable]
    public class MutantWave
    {
        [Tooltip("March progress (0 = start of the spline, 1 = bonfire) at which this wave spawns.")]
        [Range(0f, 1f)] public float triggerProgress = 0.3f;
        [Min(1)] public int count = 2;
    }

    public static LampDayEvent Instance { get; private set; }

    /// <summary>Server. Fired once the procession reaches the bonfire (survivors walking to their marks).</summary>
    public static event Action OnProcessionArrivedServer;

    /// <summary>Server. Fired if every villager is killed during the march.</summary>
    public static event Action OnProcessionFailedServer;

    // ── Inspector ────────────────────────────────────────────────────────────

    [Header("Path")]
    [Tooltip("Procession route. Knot 0 is where the crowd spawns; the last knot is the bonfire.")]
    [SerializeField] private SplineContainer _path;
    [Tooltip("Bonfire centre. Villagers face it once in position; also the centre of the fallback ring.")]
    [SerializeField] private Transform _bonfire;
    [Tooltip("Final standing positions, one per villager (assigned in spawn order). Extra villagers fall back to a ring around the bonfire.")]
    [SerializeField] private Transform[] _standingPositions;
    [SerializeField] private float _fallbackRingRadius = 6f;

    [Header("Villagers")]
    [SerializeField, Min(1)] private int _villagerCount = 8;
    [Tooltip("Used to pad the crowd when there aren't enough living residents (and in solo test runs with an empty run record).")]
    [SerializeField] private SuspectCharacter[] _fallbackVillagerPrefabs;
    [Tooltip("Never picked as villagers (e.g. the Accused and the Elder).")]
    [SerializeField] private SuspectData[] _excludedSuspects;
    [Tooltip("Allow the same fallback prefab to appear more than once if there still aren't enough villagers.")]
    [SerializeField] private bool _allowDuplicateFallback = true;
    [Tooltip("Mutant melee damage a villager can take before dying.")]
    [SerializeField] private float _villagerHealth = 100f;

    [Header("Crowd (Flock) & Movement")]
    [Tooltip("Pace (m/s) of the procession's lead point. Villagers loosely trail it on their own NavMeshAgents.")]
    [SerializeField] private float _marchSpeed = 1.1f;
    [Tooltip("Total sideways spread (m) of the crowd across the path.")]
    [SerializeField] private float _crowdWidth = 7f;
    [Tooltip("Average front-to-back gap (m) between consecutive villagers. The crowd's length is roughly count × this.")]
    [SerializeField] private float _crowdSpacing = 2.4f;
    [Tooltip("NavMeshAgent avoidance radius (m) while in the procession — villagers keep about twice this apart.")]
    [SerializeField] private float _personalSpaceRadius = 0.9f;
    [Tooltip("How far (m) each villager drifts sideways around its slot over time.")]
    [SerializeField] private float _wanderLateral = 1.2f;
    [Tooltip("How far (m) each villager drifts forwards/backwards around its slot over time.")]
    [SerializeField] private float _wanderAlong = 1.5f;
    [Tooltip("Seconds for one slow wander cycle. Higher = lazier drifting.")]
    [SerializeField] private float _wanderPeriod = 9f;
    [Tooltip("± fraction of personal walking pace (0.12 = some walk 12% faster, some 12% slower).")]
    [SerializeField, Range(0f, 0.4f)] private float _speedVariance = 0.12f;
    [Tooltip("Speed multiplier a villager uses to catch up when it falls well behind its slot.")]
    [SerializeField] private float _catchUpMultiplier = 1.6f;
    [Tooltip("Villagers set off up to this many seconds after the march starts, so they don't all step at once.")]
    [SerializeField] private float _maxStartDelay = 1.6f;
    [Tooltip("Seconds between NavMesh destination refreshes per villager (randomised ±20%).")]
    [SerializeField] private float _repathInterval = 0.35f;
    [Tooltip("The lead point slows, then waits, when the crowd's average distance from its slots exceeds this (m).")]
    [SerializeField] private float _crowdLagTolerance = 4f;

    [Header("Grounding")]
    [Tooltip("Ground probes start this far (m) above the path point and cast down, so hills well above/below the spline still resolve.")]
    [SerializeField] private float _groundRayHeight = 60f;
    [Tooltip("How far (m) a ground point may be from the NavMesh and still be snapped onto it.")]
    [SerializeField] private float _groundSnapDistance = 4f;
    [SerializeField] private LayerMask _groundMask = ~0;

    [Header("Torches")]
    [Tooltip("Non-networked visual prop held in each villager's right fist on every peer.")]
    [SerializeField] private GameObject _torchPrefab;
    [Tooltip("World scale of the torch prefab, independent of the rig's bone scale (1 = authored size, ~0.65 m tall).")]
    [SerializeField] private float _torchWorldScale = 1.1f;
    [Tooltip("Height (authored torch units) up the handle where the fist grips it.")]
    [SerializeField] private float _torchGripHeight = 0.2f;
    [Tooltip("0 = torch always perfectly vertical, 1 = rigidly follows the hand's tilt.")]
    [SerializeField, Range(0f, 1f)] private float _torchHandFollow = 0.15f;
    [Tooltip("Extra offset (m) from the palm grip point, in the hand bone's axes.")]
    [SerializeField] private Vector3 _torchGripOffset = Vector3.zero;

    [Header("Mutant Attacks")]
    [SerializeField] private GameObject[] _mutantPrefabs;
    [SerializeField] private MutantWave[] _mutantWaves =
    {
        new MutantWave { triggerProgress = 0.25f, count = 2 },
        new MutantWave { triggerProgress = 0.55f, count = 3 },
        new MutantWave { triggerProgress = 0.8f,  count = 2 },
    };
    [Tooltip("Spawn this far (m) ahead of the leader along the path...")]
    [SerializeField] private float _spawnAheadDistance = 18f;
    [Tooltip("...and this far (m) off to one side of it.")]
    [SerializeField] private float _spawnSideDistance = 14f;
    [SerializeField] private float _spawnStaggerSeconds = 0.6f;
    [Tooltip("The crowd stops walking while any attacking mutant is within this radius of it.")]
    [SerializeField] private float _haltRadius = 22f;

    [Header("HQ Call")]
    [SerializeField] private float _callDelaySeconds = 4f;
    [Tooltip("Optional authored call. Leave empty to use the lines below.")]
    [SerializeField] private ScriptedDialogue _hqCallDialogue;
    [SerializeField, LocalizeField, TextArea(2, 4)] private string[] _hqCallLines =
    {
        "Inspector, HQ. Tonight is Lamp Day. The villagers are holding their lantern procession to the [[bonfire]].",
        "Mutants are active out there. We need you to go and chaperone them, and make sure they're safe from any threats.",
        "The back gate is padlocked. We left the key in the [[postbox]] outside. Grab it and let yourself out.",
    };
    [SerializeField] private float _phoneMarkerClearance = 0.2f;

    [Header("Gate Key")]
    [Tooltip("Mailbox HQ leaves the gate key in after the call. Leave empty (or the lock below) to skip the key steps.")]
    [SerializeField] private PostBox _keyPostBox;
    [Tooltip("Key item spawned from the postbox (e.g. _Data/Pickups/Key.asset).")]
    [SerializeField] private PickableItemData _gateKeyItem;
    [Tooltip("Padlock on the gate out to the festival. The key is given this padlock's Lock ID.")]
    [SerializeField] private LockController _gateLock;
    [SerializeField] private float _postBoxMarkerClearance = 0.2f;
    [SerializeField] private float _gateMarkerClearance = 0.3f;

    [Header("Start Of March")]
    [Tooltip("Optional authored line the talked-to villager says before the march. Leave empty to use the lines below.")]
    [SerializeField] private ScriptedDialogue _startMarchDialogue;
    [SerializeField, LocalizeField, TextArea(2, 4)] private string[] _startMarchLines =
    {
        "So the inspectors came after all. Good.",
        "Keep your light close. We walk to the fire together.",
    };
    [SerializeField] private float _startDialogueParticipantRadius = 10f;
    [SerializeField] private float _villagerMarkerHeight = 2.3f;

    [Header("Day Flow")]
    [Tooltip("TEMP until the bonfire trial is implemented: completes this IDailyTask on arrival/failure so sleep isn't blocked forever.")]
    [SerializeField] private bool _completeDailyTaskOnArrival = true;

    // ── Replicated state ─────────────────────────────────────────────────────

    private readonly NetworkVariable<LampDayPhase> _phase = new NetworkVariable<LampDayPhase>(LampDayPhase.Idle);
    private readonly NetworkVariable<int> _aliveCount = new NetworkVariable<int>(0);
    private readonly NetworkVariable<int> _totalCount = new NetworkVariable<int>(0);
    private readonly NetworkVariable<int> _mutantsRemaining = new NetworkVariable<int>(0);
    private NetworkList<ulong> _villagerIds;
    private NetworkList<ulong> _deadVillagerIds;

    public LampDayPhase Phase => _phase.Value;

    // ── Server state ─────────────────────────────────────────────────────────

    private readonly List<LampDayVillager> _villagers = new List<LampDayVillager>();
    private readonly List<MutantEnemy> _escortMutants = new List<MutantEnemy>();
    private readonly Dictionary<MutantEnemy, Action> _mutantHandlers = new Dictionary<MutantEnemy, Action>();
    private int _nextWave;
    private float _leaderDistance;
    private float _marchStartTime;
    private bool _startDialogueRunning;
    private ScriptedDialogue _runtimeHqCall;
    private ScriptedDialogue _runtimeStartMarch;
    private ulong _gateKeyNetId;

    // Arc-length lookup table for the spline (world space), rebuilt on spawn.
    private const int PathSamples = 256;
    private readonly Vector3[] _samplePos = new Vector3[PathSamples + 1];
    private readonly float[] _sampleDist = new float[PathSamples + 1];
    private float _pathLength;

    // ── Local (every peer) state ─────────────────────────────────────────────

    private AnswerPhoneThreat _answerPhoneThreat;
    private ScriptedObjectiveThreat _fetchKeyThreat;
    private ScriptedObjectiveThreat _unlockGateThreat;
    private ChaperoneProcessionThreat _chaperoneThreat;
    private Transform _markedTarget;
    private bool _villagerSetupDirty;

    // ── IDailyTask ───────────────────────────────────────────────────────────

    string IDailyTask.DailyTaskId => "Day5LampDayProcession";
    public event Action OnDailyTaskCompleted;

    void IDailyTask.TriggerDailyTask() => BeginServer();

    // ── Lifecycle ────────────────────────────────────────────────────────────

    private void Awake()
    {
        Instance = this;
        _villagerIds = new NetworkList<ulong>();
        _deadVillagerIds = new NetworkList<ulong>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _phase.OnValueChanged += OnPhaseChanged;
        _aliveCount.OnValueChanged += OnCountChanged;
        _totalCount.OnValueChanged += OnCountChanged;
        _mutantsRemaining.OnValueChanged += OnCountChanged;
        _villagerIds.OnListChanged += OnVillagerListChanged;
        _deadVillagerIds.OnListChanged += OnVillagerListChanged;

        // Late join: snap to the current phase and adopt any already-spawned villagers.
        _villagerSetupDirty = true;
        ApplyPhaseLocal(_phase.Value);
    }

    public override void OnNetworkDespawn()
    {
        _phase.OnValueChanged -= OnPhaseChanged;
        _aliveCount.OnValueChanged -= OnCountChanged;
        _totalCount.OnValueChanged -= OnCountChanged;
        _mutantsRemaining.OnValueChanged -= OnCountChanged;
        _villagerIds.OnListChanged -= OnVillagerListChanged;
        _deadVillagerIds.OnListChanged -= OnVillagerListChanged;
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
        if (_villagerSetupDirty)
            ResolveVillagersLocal();

        if (!IsServer) return;

        switch (_phase.Value)
        {
            case LampDayPhase.FetchKey:   TickFetchKeyServer(); break;
            case LampDayPhase.UnlockGate: TickUnlockGateServer(); break;
            case LampDayPhase.Marching: TickMarchServer(Time.deltaTime); break;
            case LampDayPhase.Arrived:  TickArrivalServer(Time.deltaTime); break;
        }

        if (_villagers.Count > 0)
            UpdateLocomotionAnimServer();
    }

    // =========================================================================
    // Server: start / reset
    // =========================================================================

    /// <summary>Server. Spawns the procession at the start of the spline and rings HQ's call.</summary>
    public void BeginServer()
    {
        if (!IsServer) return;
        if (_phase.Value != LampDayPhase.Idle || _villagers.Count > 0)
        {
            Debug.LogWarning("[LampDayEvent] BeginServer ignored: the procession is already running.");
            return;
        }

        if (_path == null || _path.Spline == null || _path.Spline.Count < 2)
        {
            Debug.LogError("[LampDayEvent] No procession spline (needs at least 2 knots) — completing the task so the day isn't blocked.", this);
            CompleteDailyTask();
            return;
        }

        BuildPathTable();
        SpawnVillagersServer();
        StartCoroutine(RingCallAfterDelay());
    }

    /// <summary>Server. Despawns everything this event spawned and returns to Idle (day change / debug).</summary>
    public void ResetEventServer()
    {
        if (!IsServer) return;

        StopAllCoroutines();

        foreach (var pair in _mutantHandlers)
            if (pair.Key != null) pair.Key.OnRemovedFromPlay -= pair.Value;
        _mutantHandlers.Clear();

        foreach (MutantEnemy m in _escortMutants)
        {
            if (m == null) continue;
            NetworkObject no = m.GetComponent<NetworkObject>();
            if (no != null && no.IsSpawned) no.Despawn(true);
        }
        _escortMutants.Clear();

        foreach (LampDayVillager v in _villagers)
        {
            if (v == null) continue;
            MutantTargetRegistry.Unregister(v);
            NetworkObject no = v.GetComponent<NetworkObject>();
            if (no != null && no.IsSpawned) no.Despawn(true);
        }
        _villagers.Clear();

        _keyPostBox?.ClearScriptedItemServer();
        DespawnGateKeyServer();

        _villagerIds.Clear();
        _deadVillagerIds.Clear();
        _aliveCount.Value = 0;
        _totalCount.Value = 0;
        _mutantsRemaining.Value = 0;
        _nextWave = 0;
        _leaderDistance = 0f;
        _startDialogueRunning = false;
        _phase.Value = LampDayPhase.Idle;
    }

    private void CompleteDailyTask()
    {
        OnDailyTaskCompleted?.Invoke();
    }

    // =========================================================================
    // Server: villager selection + spawn
    // =========================================================================

    private void SpawnVillagersServer()
    {
        List<SuspectCharacter> prefabs = PickVillagerPrefabs();
        if (prefabs.Count == 0)
        {
            Debug.LogError("[LampDayEvent] No villager prefabs available (no living residents and no fallback prefabs).", this);
            return;
        }

        // Loose, asymmetric flock: each villager trails the lead point by a jittered amount and
        // takes a random sideways lane. NavMeshAgent avoidance sorts out any overlap.
        float spacing = Mathf.Max(0.3f, _crowdSpacing);
        float halfWidth = Mathf.Max(0f, _crowdWidth) * 0.5f;
        var alongOffsets = new float[prefabs.Count];
        var lateralOffsets = new float[prefabs.Count];
        float maxAlong = 0f;
        for (int i = 0; i < prefabs.Count; i++)
        {
            alongOffsets[i] = Mathf.Max(0f, i * spacing + UnityEngine.Random.Range(-0.45f, 0.45f) * spacing);
            lateralOffsets[i] = UnityEngine.Random.Range(-halfWidth, halfWidth);
            maxAlong = Mathf.Max(maxAlong, alongOffsets[i]);
        }

        // The rear-most villager starts exactly on knot 0, so the whole crowd stands at the start of the spline.
        _leaderDistance = Mathf.Min(maxAlong, _pathLength);

        for (int i = 0; i < prefabs.Count; i++)
        {
            Vector3 pos = GetFlockGoal(alongOffsets[i], lateralOffsets[i], 0f, 0f, out Vector3 tangent);
            Quaternion rot = Quaternion.LookRotation(tangent);

            GameObject go = Instantiate(prefabs[i].gameObject, pos, rot);
            go.name = $"LampDay Villager {i} ({prefabs[i].name})";
            SuspectController.Instance?.InjectLegacyDependencies(go);

            NetworkObject netObj = go.GetComponent<NetworkObject>();
            SuspectCharacter character = go.GetComponent<SuspectCharacter>();
            if (netObj == null || character == null)
            {
                Debug.LogError($"[LampDayEvent] Villager prefab '{prefabs[i].name}' is missing a NetworkObject or SuspectCharacter.", this);
                Destroy(go);
                continue;
            }

            go.GetComponent<MutantEnemy>()?.DisableAutoInit();
            netObj.Spawn(true);
            character.InitializeClean();

            LampDayVillager villager = go.AddComponent<LampDayVillager>();
            villager.Init(this, character, _villagerHealth, isServer: true);
            villager.SetReferenceWalkSpeed(_marchSpeed);
            villager.AlongOffset = alongOffsets[i];
            villager.LateralOffset = lateralOffsets[i];
            villager.SpeedFactor = 1f + UnityEngine.Random.Range(-_speedVariance, _speedVariance);
            villager.NoiseSeed = UnityEngine.Random.Range(0f, 1000f);
            AttachTorchTo(villager);
            EnableAgentServer(villager, pos);
            _villagers.Add(villager);
            _villagerIds.Add(netObj.NetworkObjectId);
        }

        _totalCount.Value = _villagers.Count;
        _aliveCount.Value = _villagers.Count;
        Debug.Log($"[LampDayEvent] Spawned {_villagers.Count} procession villagers at the start of the path.");
    }

    /// <summary>
    /// Living residents only: skips killed, legacy-mutant, replacement, fully-mutated and
    /// quarantined records plus <see cref="_excludedSuspects"/>. Shuffled, then padded from
    /// <see cref="_fallbackVillagerPrefabs"/>.
    /// </summary>
    private List<SuspectCharacter> PickVillagerPrefabs()
    {
        int day = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 5;
        var excluded = new HashSet<SuspectData>(_excludedSuspects ?? Array.Empty<SuspectData>());
        var picks = new List<SuspectCharacter>();

        if (SuspectRunRecords.Instance != null)
        {
            foreach (SuspectRecord r in SuspectRunRecords.Instance.Records)
            {
                if (r == null || r.SuspectData == null || r.SuspectData.CharacterPrefab == null) continue;
                if (excluded.Contains(r.SuspectData)) continue;
                if (r.isKilled || r.isLegacyMutant || r.isReplacement || r.IsFullyMutated) continue;
                if (r.IsOnQuarantineCooldown(day)) continue;
                if (!picks.Contains(r.SuspectData.CharacterPrefab))
                    picks.Add(r.SuspectData.CharacterPrefab);
            }
        }

        Shuffle(picks);
        if (picks.Count > _villagerCount)
            picks.RemoveRange(_villagerCount, picks.Count - _villagerCount);

        var fallback = new List<SuspectCharacter>();
        if (_fallbackVillagerPrefabs != null)
            foreach (SuspectCharacter p in _fallbackVillagerPrefabs)
                if (p != null && !fallback.Contains(p)) fallback.Add(p);
        Shuffle(fallback);

        foreach (SuspectCharacter p in fallback)
        {
            if (picks.Count >= _villagerCount) break;
            if (!picks.Contains(p)) picks.Add(p);
        }

        if (_allowDuplicateFallback && fallback.Count > 0)
            for (int i = 0; picks.Count < _villagerCount; i++)
                picks.Add(fallback[i % fallback.Count]);

        return picks;
    }

    private static void Shuffle<T>(List<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    // =========================================================================
    // Server: HQ call
    // =========================================================================

    private IEnumerator RingCallAfterDelay()
    {
        yield return new WaitForSeconds(_callDelaySeconds);

        if (Telephone.Instance == null)
        {
            Debug.LogWarning("[LampDayEvent] No Telephone.Instance — skipping HQ's call and going straight to the procession.");
            _phase.Value = LampDayPhase.Gathering;
            yield break;
        }

        _phase.Value = LampDayPhase.Ringing;
        Telephone.Instance.TriggerScriptedCall(OnCallAnsweredServer);
    }

    private void OnCallAnsweredServer()
    {
        _phase.Value = LampDayPhase.CallActive;
        StartCoroutine(PlayCallAfterGrab());
    }

    private IEnumerator PlayCallAfterGrab()
    {
        Telephone.Instance?.SetHangUpLocked(true);

        // Let the phone-grab-to-ear animation finish first (TriggerScriptedCall's guidance).
        yield return new WaitForSeconds(2f);

        ScriptedDialogue call = _hqCallDialogue != null ? _hqCallDialogue : BuildRuntimeDialogue(ref _runtimeHqCall, _hqCallLines, "LampDayHQCall (Runtime)");
        if (ScriptedDialogueRunner.Instance == null || call == null)
        {
            OnCallDialogueComplete();
            yield break;
        }

        ScriptedDialogueRunner.Instance.PlayMegaphoneDialogue(
            call,
            onComplete: OnCallDialogueComplete,
            unlocked: true,
            speakerNameOverride: "HQ",
            speakerColorOverride: Color.white,
            useAlternateVoice: false,
            useTelephoneAudioSource: true);
    }

    private void OnCallDialogueComplete()
    {
        if (Telephone.Instance != null)
        {
            Telephone.Instance.NotifyScriptedCallCompleted();
            Telephone.Instance.HangUpCurrentCaller();
        }

        if (_phase.Value == LampDayPhase.CallActive || _phase.Value == LampDayPhase.Ringing)
            BeginGateKeyStepsServer();
    }

    // =========================================================================
    // Server: gate key (postbox → padlocked gate)
    // =========================================================================

    private bool GateNeedsKey => _keyPostBox != null && _gateKeyItem != null && _gateLock != null && _gateLock.IsLocked;

    /// <summary>Server. After HQ's call: key in the postbox, or straight to the festival if the gate is already open.</summary>
    private void BeginGateKeyStepsServer()
    {
        if (!GateNeedsKey)
        {
            _phase.Value = LampDayPhase.Gathering;
            return;
        }

        PlaceGateKeyInPostBoxServer();
    }

    private void PlaceGateKeyInPostBoxServer()
    {
        _gateKeyNetId = 0;
        _keyPostBox.PlaceScriptedItemServer(_gateKeyItem, Loc.N("Take key"), ConfigureGateKeyServer, OnGateKeyTakenServer);
        _phase.Value = LampDayPhase.FetchKey;
    }

    /// <summary>Pre-spawn: the key opens this gate's padlock and must be used (no throw/place/stow).</summary>
    private void ConfigureGateKeyServer(GameObject key)
    {
        if (key.TryGetComponent(out KeyController keyController))
            keyController.ConfigureServer(_gateLock != null ? _gateLock.LockId : null, mustBeUsed: true);
        else
            Debug.LogWarning($"[LampDayEvent] Gate key item '{_gateKeyItem.name}' has no KeyController — it won't open the padlock.", this);
    }

    private void OnGateKeyTakenServer(NetworkObject key)
    {
        _gateKeyNetId = key != null ? key.NetworkObjectId : 0;
        if (_phase.Value == LampDayPhase.FetchKey)
            _phase.Value = LampDayPhase.UnlockGate;
    }

    /// <summary>Gate unlocked some other way (scripted/debug) while the key is still in the box.</summary>
    private void TickFetchKeyServer()
    {
        if (GateNeedsKey) return;
        _keyPostBox?.ClearScriptedItemServer();
        _phase.Value = LampDayPhase.Gathering;
    }

    private void TickUnlockGateServer()
    {
        if (!GateNeedsKey)
        {
            Debug.Log("[LampDayEvent] Gate unlocked — on to the Lamp Day festival.");
            DespawnGateKeyServer();
            _phase.Value = LampDayPhase.Gathering;
            return;
        }

        // Key gone without unlocking the gate (despawned somehow): put a fresh one back in the box.
        if (!TryGetGateKey(out _))
        {
            Debug.LogWarning("[LampDayEvent] Gate key lost before the gate was unlocked — returning it to the postbox.");
            PlaceGateKeyInPostBoxServer();
        }
    }

    private bool TryGetGateKey(out NetworkObject key)
    {
        key = null;
        var spawn = NetworkManager != null ? NetworkManager.SpawnManager : null;
        return _gateKeyNetId != 0 && spawn != null
            && spawn.SpawnedObjects.TryGetValue(_gateKeyNetId, out key) && key != null && key.IsSpawned;
    }

    /// <summary>Server. Removes a leftover gate key (reset / gate opened by script while it was held).</summary>
    private void DespawnGateKeyServer()
    {
        if (TryGetGateKey(out NetworkObject key))
            NetworkHelper.Despawn(key);
        _gateKeyNetId = 0;
    }

    private static ScriptedDialogue BuildRuntimeDialogue(ref ScriptedDialogue cache, string[] lines, string assetName)
    {
        if (cache != null) return cache;
        if (lines == null || lines.Length == 0) return null;

        var nodes = new List<ScriptedDialogueNode>();
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            nodes.Add(new ScriptedDialogueNode
            {
                type = ScriptedDialogueNodeType.Monologue,
                npcLine = line,
                choices = Array.Empty<ScriptedDialogueChoice>(),
            });
        }
        if (nodes.Count == 0) return null;

        cache = ScriptableObject.CreateInstance<ScriptedDialogue>();
        cache.name = assetName;
        cache.nodes = nodes.ToArray();
        return cache;
    }

    // =========================================================================
    // Talk → start march
    // =========================================================================

    /// <summary>Local (interacting client). Called by <see cref="LampDayVillager.TryHandleTalk"/>.</summary>
    public void RequestStartMarchFromVillager(SuspectCharacter character)
    {
        if (character == null || _phase.Value != LampDayPhase.Gathering) return;
        RequestStartMarchServerRpc(character.NetworkObjectId);
    }

    [ServerRpc(RequireOwnership = false)]
    private void RequestStartMarchServerRpc(ulong villagerNetId, ServerRpcParams rpcParams = default)
    {
        if (_phase.Value != LampDayPhase.Gathering || _startDialogueRunning) return;

        LampDayVillager villager = _villagers.Find(v => v != null && v.Character != null && v.Character.NetworkObjectId == villagerNetId);
        if (villager == null || villager.IsDead) return;

        ScriptedDialogueRunner runner = ScriptedDialogueRunner.Instance;
        ScriptedDialogue dialogue = _startMarchDialogue != null
            ? _startMarchDialogue
            : BuildRuntimeDialogue(ref _runtimeStartMarch, _startMarchLines, "LampDayStartMarch (Runtime)");

        if (runner == null || dialogue == null)
        {
            StartMarchServer();
            return;
        }

        if (!runner.CanStartSpeakerSequenceNow(villager.Character)) return;

        _startDialogueRunning = true;
        FaceTowardsServer(villager.transform, GetPlayerTransform(rpcParams.Receive.SenderClientId));

        runner.PlayDialogue(
            villager.Character,
            dialogue,
            onComplete: () =>
            {
                _startDialogueRunning = false;
                StartMarchServer();
            },
            initialParticipantClientId: rpcParams.Receive.SenderClientId,
            participantRadius: _startDialogueParticipantRadius,
            onAbandoned: () => _startDialogueRunning = false);
    }

    private void StartMarchServer()
    {
        if (_phase.Value != LampDayPhase.Gathering) return;
        _nextWave = 0;
        _marchStartTime = Time.time;
        foreach (LampDayVillager v in _villagers)
        {
            if (v == null) continue;
            // Rear villagers wait a touch longer, plus randomness, so the crowd peels off gradually.
            float rearBias = _leaderDistance > 0.01f ? Mathf.Clamp01(v.AlongOffset / _leaderDistance) * 0.5f : 0f;
            v.StartDelay = UnityEngine.Random.Range(0f, _maxStartDelay) * (0.5f + rearBias);
            v.NextRepathTime = 0f;
        }
        _phase.Value = LampDayPhase.Marching;
        Debug.Log("[LampDayEvent] Procession march started.");
    }

    // =========================================================================
    // Server: march
    // =========================================================================

    private void TickMarchServer(float dt)
    {
        bool halted = AnyEscortMutantNear();
        float now = Time.time;

        // Per-villager flock steering. Also measures how far the crowd lags behind its slots.
        float lagSum = 0f;
        int lagCount = 0;
        foreach (LampDayVillager v in _villagers)
        {
            if (v == null || v.IsDead) continue;

            float wl = (Mathf.PerlinNoise(v.NoiseSeed, now / Mathf.Max(1f, _wanderPeriod)) - 0.5f) * 2f * _wanderLateral;
            float wa = (Mathf.PerlinNoise(v.NoiseSeed + 37.13f, now / Mathf.Max(1f, _wanderPeriod * 1.3f)) - 0.5f) * 2f * _wanderAlong;
            Vector3 goal = GetFlockGoal(v.AlongOffset, v.LateralOffset, wa, wl, out _);

            Vector3 pos = v.transform.position;
            float dist = Vector2.Distance(new Vector2(pos.x, pos.z), new Vector2(goal.x, goal.z));
            lagSum += dist;
            lagCount++;

            bool started = now - _marchStartTime >= v.StartDelay;
            float baseSpeed = _marchSpeed * v.SpeedFactor;
            // Dawdle when close to the slot, hurry when well behind: produces a loose, breathing crowd.
            float speed = started
                ? baseSpeed * Mathf.Lerp(0.35f, _catchUpMultiplier, Mathf.InverseLerp(0.5f, 3f, dist))
                : 0f;

            NavMeshAgent agent = GetActiveAgent(v);
            if (agent != null)
            {
                agent.speed = speed;
                if (!started) { if (agent.hasPath) agent.ResetPath(); continue; }
                if (now >= v.NextRepathTime)
                {
                    v.NextRepathTime = now + _repathInterval * UnityEngine.Random.Range(0.8f, 1.2f);
                    agent.SetDestination(goal);
                }
            }
            else if (started)
            {
                MoveManuallyServer(v, goal, speed, dt);
            }
        }

        // Lead point waits for stragglers, and stops entirely while mutants are close.
        float meanLag = lagCount > 0 ? lagSum / lagCount : 0f;
        float pace = 1f - Mathf.Clamp01((meanLag - _crowdLagTolerance) / Mathf.Max(0.5f, _crowdLagTolerance));
        if (!halted)
            _leaderDistance = Mathf.Min(_leaderDistance + _marchSpeed * pace * dt, _pathLength);

        float progress = _pathLength > 0.01f ? _leaderDistance / _pathLength : 1f;
        while (_mutantWaves != null && _nextWave < _mutantWaves.Length &&
               progress >= _mutantWaves[_nextWave].triggerProgress)
        {
            StartCoroutine(SpawnWaveServer(_mutantWaves[_nextWave].count));
            _nextWave++;
        }

        if (!halted && _leaderDistance >= _pathLength - 0.01f)
            ArriveServer();
    }

    /// <summary>
    /// Server. Walk animation on/off from real movement speed, with hysteresis and a minimum hold
    /// time so the state never flickers (which previously popped villagers between poses).
    /// </summary>
    private void UpdateLocomotionAnimServer()
    {
        float now = Time.time;
        foreach (LampDayVillager v in _villagers)
        {
            if (v == null || v.IsDead || v.Character == null) continue;

            float speed;
            NavMeshAgent agent = GetActiveAgent(v);
            if (agent != null)
            {
                Vector3 vel = agent.velocity;
                vel.y = 0f;
                speed = vel.magnitude;
            }
            else
            {
                speed = v.ManualSpeed;
            }

            bool want = v.IsMovingAnim ? speed > 0.12f : speed > 0.35f;
            if (want == v.IsMovingAnim || now - v.LastAnimToggleTime < 0.4f) continue;

            v.IsMovingAnim = want;
            v.LastAnimToggleTime = now;
            v.Character.SetLocomotionState(want);
        }
    }

    private bool AnyEscortMutantNear()
    {
        if (_escortMutants.Count == 0) return false;

        LampDayVillager lead = FirstAliveVillager();
        Vector3 centre = lead != null ? lead.transform.position : SampleAtDistance(_leaderDistance, out _);
        float r2 = _haltRadius * _haltRadius;

        foreach (MutantEnemy m in _escortMutants)
            if (m != null && !m.IsDead && (m.transform.position - centre).sqrMagnitude <= r2)
                return true;
        return false;
    }

    private void ArriveServer()
    {
        _phase.Value = LampDayPhase.Arrived;

        int alive = 0;
        Vector3 centre = _bonfire != null ? _bonfire.position : SampleAtDistance(_pathLength, out _);
        int aliveTotal = _aliveCount.Value;

        foreach (LampDayVillager v in _villagers)
        {
            if (v == null || v.IsDead) continue;

            v.FinalSpot = GroundToNavMesh(GetStandingPosition(alive, aliveTotal, centre));
            v.ReachedFinalSpot = false;
            alive++;

            NavMeshAgent agent = GetActiveAgent(v);
            if (agent != null)
            {
                agent.speed = _marchSpeed * v.SpeedFactor;
                agent.stoppingDistance = 0.25f;
                agent.SetDestination(v.FinalSpot);
            }
        }

        Debug.Log($"[LampDayEvent] Procession arrived at the bonfire with {alive}/{_totalCount.Value} villagers.");
        OnProcessionArrivedServer?.Invoke();
        if (_completeDailyTaskOnArrival) CompleteDailyTask();
    }

    /// <summary>Server. Walks each survivor to its bonfire mark, then turns it to face the fire.</summary>
    private void TickArrivalServer(float dt)
    {
        Vector3 centre = _bonfire != null ? _bonfire.position : SampleAtDistance(_pathLength, out _);

        foreach (LampDayVillager v in _villagers)
        {
            if (v == null || v.IsDead || v.ReachedFinalSpot) continue;

            NavMeshAgent agent = GetActiveAgent(v);
            bool reached;
            if (agent != null)
            {
                reached = !agent.pathPending &&
                          (agent.remainingDistance <= agent.stoppingDistance + 0.1f || !agent.hasPath);
            }
            else
            {
                MoveManuallyServer(v, v.FinalSpot, _marchSpeed * v.SpeedFactor, dt);
                Vector3 d = v.FinalSpot - v.transform.position;
                d.y = 0f;
                reached = d.sqrMagnitude < 0.09f;
            }

            if (!reached) continue;

            v.ReachedFinalSpot = true;
            if (agent != null)
            {
                agent.ResetPath();
                agent.updateRotation = false;
            }
            else
            {
                v.ManualSpeed = 0f;
            }

            Vector3 look = centre - v.transform.position;
            look.y = 0f;
            if (look.sqrMagnitude > 0.001f)
                v.transform.DORotateQuaternion(Quaternion.LookRotation(look.normalized), 0.8f);
        }
    }

    private Vector3 GetStandingPosition(int index, int count, Vector3 centre)
    {
        if (_standingPositions != null && index < _standingPositions.Length && _standingPositions[index] != null)
            return _standingPositions[index].position;

        int ringCount = Mathf.Max(1, count - (_standingPositions?.Length ?? 0));
        int ringIndex = index - (_standingPositions?.Length ?? 0);
        float angle = ringIndex / (float)ringCount * Mathf.PI * 2f;
        Vector3 p = centre + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * _fallbackRingRadius;
        return p;
    }

    // =========================================================================
    // Server: mutants
    // =========================================================================

    private IEnumerator SpawnWaveServer(int count)
    {
        if (_mutantPrefabs == null || _mutantPrefabs.Length == 0)
        {
            Debug.LogWarning("[LampDayEvent] No mutant prefabs assigned — skipping a procession attack wave.", this);
            yield break;
        }

        float d = Mathf.Min(_leaderDistance + _spawnAheadDistance, _pathLength);
        Vector3 basePos = SampleAtDistance(d, out Vector3 tangent);
        Vector3 right = Vector3.Cross(Vector3.up, tangent).normalized;
        float side = UnityEngine.Random.value < 0.5f ? -1f : 1f;

        for (int i = 0; i < count; i++)
        {
            if (_phase.Value != LampDayPhase.Marching) yield break;

            GameObject prefab = _mutantPrefabs[UnityEngine.Random.Range(0, _mutantPrefabs.Length)];
            if (prefab == null) continue;

            Vector3 candidate = GroundPoint(basePos + right * side * _spawnSideDistance
                              + new Vector3(UnityEngine.Random.Range(-3f, 3f), 0f, UnityEngine.Random.Range(-3f, 3f)));
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 10f, NavMesh.AllAreas))
            {
                Debug.LogWarning($"[LampDayEvent] No NavMesh near {candidate} for a procession mutant — skipped.", this);
                continue;
            }

            Vector3 toCrowd = basePos - hit.position;
            toCrowd.y = 0f;
            Quaternion rot = toCrowd.sqrMagnitude > 0.01f ? Quaternion.LookRotation(toCrowd.normalized) : Quaternion.identity;

            GameObject instance = Instantiate(prefab, hit.position, rot);
            NetworkObject netObj = instance.GetComponent<NetworkObject>();
            MutantEnemy enemy = instance.GetComponent<MutantEnemy>();
            if (netObj == null || enemy == null)
            {
                Debug.LogError($"[LampDayEvent] Mutant prefab '{prefab.name}' needs NetworkObject + MutantEnemy.", this);
                Destroy(instance);
                continue;
            }

            LampDayVillager lead = FirstAliveVillager();
            if (lead != null)
            {
                enemy.SetAggroTarget(lead.transform);
                enemy.SetForceAggro(true);
            }
            enemy.SetBreachChargeMode(true);

            netObj.Spawn(true);

            MutantEnemy captured = enemy;
            Action handler = null;
            handler = () => OnEscortMutantRemoved(captured);
            enemy.OnRemovedFromPlay += handler;
            _mutantHandlers[enemy] = handler;
            _escortMutants.Add(enemy);
            _mutantsRemaining.Value = _escortMutants.Count;

            if (i < count - 1)
                yield return new WaitForSeconds(_spawnStaggerSeconds);
        }
    }

    private void OnEscortMutantRemoved(MutantEnemy enemy)
    {
        if (enemy != null && _mutantHandlers.TryGetValue(enemy, out Action h))
        {
            enemy.OnRemovedFromPlay -= h;
            _mutantHandlers.Remove(enemy);
        }
        _escortMutants.Remove(enemy);
        _escortMutants.RemoveAll(m => m == null || m.IsDead);
        _mutantsRemaining.Value = _escortMutants.Count;
    }

    /// <summary>Server. Called by <see cref="LampDayVillager.TakeMutantHit"/> when a villager's health runs out.</summary>
    public void NotifyVillagerKilledServer(LampDayVillager villager)
    {
        if (!IsServer || villager == null) return;

        villager.IsMovingAnim = false;
        villager.Character.SetLocomotionState(false);
        NavMeshAgent deadAgent = GetActiveAgent(villager);
        if (deadAgent != null)
        {
            deadAgent.ResetPath();
            deadAgent.enabled = false;
        }
        villager.Character.KillAsGuard();

        _deadVillagerIds.Add(villager.Character.NetworkObjectId);
        _aliveCount.Value = Mathf.Max(0, _aliveCount.Value - 1);

        if (_aliveCount.Value == 0 &&
            (_phase.Value == LampDayPhase.Marching || _phase.Value == LampDayPhase.Gathering))
        {
            _phase.Value = LampDayPhase.Failed;
            Debug.Log("[LampDayEvent] Every procession villager was killed — procession failed.");
            OnProcessionFailedServer?.Invoke();
            if (_completeDailyTaskOnArrival) CompleteDailyTask();
        }
    }

    // =========================================================================
    // Path helpers
    // =========================================================================

    private void BuildPathTable()
    {
        _pathLength = 0f;
        Vector3 prev = (Vector3)_path.EvaluatePosition(0f);
        _samplePos[0] = prev;
        _sampleDist[0] = 0f;

        for (int i = 1; i <= PathSamples; i++)
        {
            Vector3 p = (Vector3)_path.EvaluatePosition(i / (float)PathSamples);
            _pathLength += Vector3.Distance(prev, p);
            _samplePos[i] = p;
            _sampleDist[i] = _pathLength;
            prev = p;
        }
    }

    private Vector3 SampleAtDistance(float distance, out Vector3 tangent)
    {
        distance = Mathf.Clamp(distance, 0f, _pathLength);

        int lo = 0, hi = PathSamples;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_sampleDist[mid] < distance) lo = mid; else hi = mid;
        }

        float seg = _sampleDist[hi] - _sampleDist[lo];
        float t = seg > 0.0001f ? (distance - _sampleDist[lo]) / seg : 0f;

        tangent = _samplePos[hi] - _samplePos[lo];
        tangent.y = 0f;
        tangent = tangent.sqrMagnitude > 0.000001f ? tangent.normalized : Vector3.forward;

        return Vector3.Lerp(_samplePos[lo], _samplePos[hi], t);
    }

    /// <summary>
    /// World-space flock goal for a villager: a point <paramref name="along"/> metres behind the lead
    /// point on the path (plus wander), pushed sideways by <paramref name="lateral"/>, then grounded.
    /// </summary>
    private Vector3 GetFlockGoal(float along, float lateral, float wanderAlong, float wanderLateral, out Vector3 tangent)
    {
        float d = Mathf.Clamp(_leaderDistance - along + wanderAlong, 0f, _pathLength);
        Vector3 centre = SampleAtDistance(d, out tangent);
        Vector3 right = Vector3.Cross(Vector3.up, tangent).normalized;
        return GroundToNavMesh(centre + right * (lateral + wanderLateral));
    }

    private static readonly RaycastHit[] GroundHits = new RaycastHit[32];

    /// <summary>
    /// Real ground height under <paramref name="p"/>'s XZ. Casts from well above so terrain far
    /// above or below the (flat) spline still resolves, and ignores characters, mutants, players
    /// and triggers — previously the probe could land on another villager's head.
    /// </summary>
    private Vector3 GroundPoint(Vector3 p)
    {
        Vector3 origin = new Vector3(p.x, p.y + _groundRayHeight, p.z);
        int n = Physics.RaycastNonAlloc(origin, Vector3.down, GroundHits, _groundRayHeight * 2f,
                                        _groundMask, QueryTriggerInteraction.Ignore);
        float bestY = float.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            Collider c = GroundHits[i].collider;
            if (c == null || IsCharacterCollider(c)) continue;
            if (GroundHits[i].point.y > bestY) bestY = GroundHits[i].point.y;
        }
        return float.IsNegativeInfinity(bestY) ? p : new Vector3(p.x, bestY, p.z);
    }

    private static bool IsCharacterCollider(Collider c)
    {
        if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) return true;
        Transform t = c.transform;
        return t.GetComponentInParent<SuspectCharacter>() != null ||
               t.GetComponentInParent<MutantEnemy>() != null ||
               t.GetComponentInParent<PlayerRadiation>() != null ||
               t.GetComponentInParent<LampDayVillager>() != null;
    }

    /// <summary>Grounds <paramref name="p"/>, then snaps it onto the NavMesh if one is close.</summary>
    private Vector3 GroundToNavMesh(Vector3 p)
    {
        Vector3 g = GroundPoint(p);
        return NavMesh.SamplePosition(g, out NavMeshHit hit, _groundSnapDistance, NavMesh.AllAreas) ? hit.position : g;
    }

    /// <summary>
    /// Server. Puts the villager on its NavMeshAgent (disabled by default on suspects). Movement,
    /// grounding and crowd avoidance then come from the agent, replicated via NetworkTransform.
    /// </summary>
    private void EnableAgentServer(LampDayVillager v, Vector3 pos)
    {
        NavMeshAgent agent = v.Character.NavAgent != null ? v.Character.NavAgent : v.GetComponent<NavMeshAgent>();
        if (agent == null)
        {
            Debug.LogWarning($"[LampDayEvent] '{v.name}' has no NavMeshAgent — using the fallback ground-follow mover.", v);
            return;
        }

        agent.enabled = true;
        if (!agent.isOnNavMesh)
        {
            var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = NavMesh.AllAreas };
            if (NavMesh.SamplePosition(pos, out NavMeshHit hit, _groundSnapDistance * 2f, filter))
                agent.Warp(hit.position);
        }

        if (!agent.isOnNavMesh)
        {
            Debug.LogWarning($"[LampDayEvent] '{v.name}' spawned off the NavMesh at {pos} — using the fallback ground-follow mover.", v);
            agent.enabled = false;
            return;
        }

        agent.updatePosition = true;
        agent.updateRotation = true;
        agent.angularSpeed = 220f;
        agent.acceleration = 3.5f;
        agent.autoBraking = true;
        agent.stoppingDistance = 0.4f;
        agent.speed = _marchSpeed * v.SpeedFactor;
        agent.obstacleAvoidanceType = ObstacleAvoidanceType.HighQualityObstacleAvoidance;
        agent.radius = Mathf.Max(0.2f, _personalSpaceRadius);
        agent.avoidancePriority = UnityEngine.Random.Range(35, 65);
        agent.isStopped = false;
        agent.ResetPath();
    }

    private void AttachTorchTo(LampDayVillager villager) =>
        villager.AttachTorch(_torchPrefab, _torchGripOffset, _torchWorldScale, _torchGripHeight, _torchHandFollow);

    private static NavMeshAgent GetActiveAgent(LampDayVillager v)
    {
        NavMeshAgent a = v.Character != null ? v.Character.NavAgent : null;
        return a != null && a.enabled && a.isOnNavMesh ? a : null;
    }

    /// <summary>Server. Fallback for villagers off the NavMesh: steer on XZ, smooth onto the real ground.</summary>
    private void MoveManuallyServer(LampDayVillager v, Vector3 goal, float speed, float dt)
    {
        Transform t = v.transform;
        Vector3 from = t.position;
        Vector3 flatFrom = new Vector3(from.x, 0f, from.z);
        Vector3 flatTo = new Vector3(goal.x, 0f, goal.z);
        Vector3 flatNext = Vector3.MoveTowards(flatFrom, flatTo, Mathf.Max(0f, speed) * dt);
        Vector3 step = flatNext - flatFrom;
        v.ManualSpeed = dt > 0f ? step.magnitude / dt : 0f;

        float groundY = GroundPoint(new Vector3(flatNext.x, from.y, flatNext.z)).y;
        v.SmoothedGroundY = float.IsNaN(v.SmoothedGroundY)
            ? groundY
            : Mathf.Lerp(v.SmoothedGroundY, groundY, 1f - Mathf.Exp(-10f * dt));
        t.position = new Vector3(flatNext.x, v.SmoothedGroundY, flatNext.z);

        if (step.sqrMagnitude > 0.000001f)
            t.rotation = Quaternion.Slerp(t.rotation, Quaternion.LookRotation(step.normalized), 5f * dt);
    }

    private LampDayVillager FirstAliveVillager()
    {
        foreach (LampDayVillager v in _villagers)
            if (v != null && !v.IsDead) return v;
        return null;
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
    // Local (every peer): villager adoption, tasks, markers
    // =========================================================================

    private void OnVillagerListChanged(NetworkListEvent<ulong> _) => _villagerSetupDirty = true;

    /// <summary>
    /// Adds <see cref="LampDayVillager"/> (talk override + torch) to every replicated villager on
    /// this peer and applies dead/talk state. Retries until all NetworkObjects have spawned here.
    /// </summary>
    private void ResolveVillagersLocal()
    {
        if (NetworkManager.Singleton == null || NetworkManager.Singleton.SpawnManager == null) return;

        bool allResolved = true;
        var spawned = NetworkManager.Singleton.SpawnManager.SpawnedObjects;

        for (int i = 0; i < _villagerIds.Count; i++)
        {
            if (!spawned.TryGetValue(_villagerIds[i], out NetworkObject no) || no == null)
            {
                allResolved = false;
                continue;
            }

            if (!no.TryGetComponent(out LampDayVillager villager))
            {
                SuspectCharacter character = no.GetComponent<SuspectCharacter>();
                if (character == null) continue;
                villager = no.gameObject.AddComponent<LampDayVillager>();
                villager.Init(this, character, _villagerHealth, isServer: false);
                villager.SetReferenceWalkSpeed(_marchSpeed);
                AttachTorchTo(villager);
            }

            if (_deadVillagerIds.Contains(_villagerIds[i]) && !villager.IsDead)
                villager.MarkDeadLocal();
            else if (_deadVillagerIds.Contains(_villagerIds[i]))
                villager.SetTorchLit(false);
        }

        ApplyTalkStateLocal();
        RefreshMarkersLocal();
        _villagerSetupDirty = !allResolved;
    }

    private void ApplyTalkStateLocal()
    {
        bool canTalk = _phase.Value == LampDayPhase.Gathering;
        var spawned = NetworkManager.Singleton != null ? NetworkManager.Singleton.SpawnManager?.SpawnedObjects : null;
        if (spawned == null) return;

        for (int i = 0; i < _villagerIds.Count; i++)
            if (spawned.TryGetValue(_villagerIds[i], out NetworkObject no) && no != null &&
                no.TryGetComponent(out SuspectCharacter c))
                c.SetDialogueInteractionDisabled(!canTalk);
    }

    private void OnPhaseChanged(LampDayPhase previous, LampDayPhase current) => ApplyPhaseLocal(current);

    private void OnCountChanged(int previous, int current) => RefreshChaperoneThreatLocal();

    private void ApplyPhaseLocal(LampDayPhase phase)
    {
        // Answer-the-phone task while ringing.
        if (phase == LampDayPhase.Ringing)
        {
            if (_answerPhoneThreat == null)
            {
                _answerPhoneThreat = new AnswerPhoneThreat();
                TaskRegistry.Instance?.AddThreat(_answerPhoneThreat);
            }
        }
        else if (_answerPhoneThreat != null)
        {
            TaskRegistry.Instance?.RemoveThreat(_answerPhoneThreat);
            _answerPhoneThreat = null;
        }

        // Gate key steps.
        SetObjectiveLocal(ref _fetchKeyThreat, phase == LampDayPhase.FetchKey,
            Loc.N("Get the Gate Key"),
            Loc.N("HQ left the key to the back gate in the postbox outside. Take it."));
        SetObjectiveLocal(ref _unlockGateThreat, phase == LampDayPhase.UnlockGate,
            Loc.N("Use Key on Gate"),
            Loc.N("Use the key on the padlocked gate to get out to the Lamp Day festival."));

        // Chaperone task from Gathering onward.
        switch (phase)
        {
            case LampDayPhase.Gathering:
            case LampDayPhase.Marching:
                if (_chaperoneThreat == null)
                {
                    _chaperoneThreat = new ChaperoneProcessionThreat();
                    RefreshChaperoneThreatLocal();
                    TaskRegistry.Instance?.AddThreat(_chaperoneThreat);
                }
                break;

            case LampDayPhase.Arrived:
            case LampDayPhase.Failed:
                if (_chaperoneThreat != null)
                {
                    RefreshChaperoneThreatLocal();
                    TaskRegistry.Instance?.RemoveThreat(_chaperoneThreat);
                    _chaperoneThreat = null;
                    UIController.Instance?.ShowQueuedNotification(phase == LampDayPhase.Arrived
                        ? "The procession reached the bonfire"
                        : "The procession was slaughtered");
                }
                break;

            default:
                if (_chaperoneThreat != null)
                {
                    TaskRegistry.Instance?.RemoveThreat(_chaperoneThreat);
                    _chaperoneThreat = null;
                }
                break;
        }

        RefreshChaperoneThreatLocal();
        ApplyTalkStateLocal();
        RefreshMarkersLocal();
    }

    private void RefreshChaperoneThreatLocal()
    {
        if (_chaperoneThreat == null) return;

        ChaperoneProcessionThreat.Step step = _phase.Value switch
        {
            LampDayPhase.Marching => ChaperoneProcessionThreat.Step.Escort,
            LampDayPhase.Arrived => ChaperoneProcessionThreat.Step.Arrived,
            LampDayPhase.Failed => ChaperoneProcessionThreat.Step.Failed,
            _ => ChaperoneProcessionThreat.Step.MeetProcession,
        };
        _chaperoneThreat.SetState(step, _aliveCount.Value, _totalCount.Value, _mutantsRemaining.Value);
    }

    /// <summary>Adds/removes a simple task row so it exists exactly while <paramref name="active"/>.</summary>
    private static void SetObjectiveLocal(ref ScriptedObjectiveThreat threat, bool active, string name, string description)
    {
        if (active && threat == null)
        {
            threat = new ScriptedObjectiveThreat(name, description);
            TaskRegistry.Instance?.AddThreat(threat);
        }
        else if (!active && threat != null)
        {
            TaskRegistry.Instance?.RemoveThreat(threat);
            threat = null;
        }
    }

    /// <summary>
    /// One arrow per step: phone while ringing, postbox while the key waits, gate while the key is
    /// held, then one villager while the crowd waits to be met. Arrowed interactables are also highlighted.
    /// </summary>
    private void RefreshMarkersLocal()
    {
        Transform want = null;
        float height = _villagerMarkerHeight;

        if (_phase.Value == LampDayPhase.Ringing && Telephone.Instance != null)
        {
            want = Telephone.Instance.transform;
            height = GetMarkerHoverHeight(want, _phoneMarkerClearance);
        }
        else if (_phase.Value == LampDayPhase.FetchKey && _keyPostBox != null)
        {
            want = _keyPostBox.transform;
            height = GetMarkerHoverHeight(want, _postBoxMarkerClearance);
        }
        else if (_phase.Value == LampDayPhase.UnlockGate && GateTransform != null)
        {
            want = GateTransform;
            height = GetMarkerHoverHeight(want, _gateMarkerClearance);
        }
        else if (_phase.Value == LampDayPhase.Gathering)
        {
            want = FirstLocalVillagerTransform();
        }

        if (want == _markedTarget) return;

        if (_markedTarget != null) TutorialMarkerManager.Instance?.Unmark(_markedTarget);
        _markedTarget = want;
        if (_markedTarget != null) TutorialMarkerManager.Instance?.Mark(_markedTarget, height);
    }

    /// <summary>The gate the padlock guards (arrow + highlight target for "Use Key on Gate").</summary>
    private Transform GateTransform =>
        _gateLock != null && _gateLock.LockableTarget != null ? _gateLock.LockableTarget.transform : null;

    private Transform FirstLocalVillagerTransform()
    {
        var spawned = NetworkManager.Singleton != null ? NetworkManager.Singleton.SpawnManager?.SpawnedObjects : null;
        if (spawned == null) return null;

        for (int i = 0; i < _villagerIds.Count; i++)
        {
            if (_deadVillagerIds.Contains(_villagerIds[i])) continue;
            if (spawned.TryGetValue(_villagerIds[i], out NetworkObject no) && no != null)
                return no.transform;
        }
        return null;
    }

    private void ClearLocalUi()
    {
        if (_answerPhoneThreat != null)
        {
            TaskRegistry.Instance?.RemoveThreat(_answerPhoneThreat);
            _answerPhoneThreat = null;
        }
        SetObjectiveLocal(ref _fetchKeyThreat, false, null, null);
        SetObjectiveLocal(ref _unlockGateThreat, false, null, null);
        if (_chaperoneThreat != null)
        {
            TaskRegistry.Instance?.RemoveThreat(_chaperoneThreat);
            _chaperoneThreat = null;
        }
        if (_markedTarget != null)
        {
            TutorialMarkerManager.Instance?.Unmark(_markedTarget);
            _markedTarget = null;
        }
    }

    private static float GetMarkerHoverHeight(Transform target, float clearance)
    {
        bool found = false;
        float top = target.position.y;

        foreach (Renderer r in target.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || r is ParticleSystemRenderer) continue;
            top = found ? Mathf.Max(top, r.bounds.max.y) : r.bounds.max.y;
            found = true;
        }

        return Mathf.Max(top - target.position.y, 0f) + clearance;
    }

    // =========================================================================
    // Debug
    // =========================================================================

    /// <summary>Server. F12 cheat: reset and start the procession immediately (still rings HQ first).</summary>
    public void DebugStartProcession()
    {
        if (!IsServer)
        {
            Debug.LogWarning("[LampDayEvent] DebugStartProcession: server-only — run this on the host.");
            return;
        }

        ResetEventServer();
        ShiftManager.Instance?.RegisterPendingDailyTask(this);
        BeginServer();
    }

    /// <summary>
    /// Server. Debug skip: skip HQ's call and the gate key and leave the crowd waiting at the
    /// start of the path (Gathering — talk to any villager to start the march). Spawns the
    /// procession first if Dusk hasn't already done so.
    /// </summary>
    public void DebugSkipToGathering()
    {
        if (!IsServer) return;
        if (_phase.Value == LampDayPhase.Idle && _villagers.Count == 0) DebugStartProcession();

        StopAllCoroutines();
        if (Telephone.Instance != null)
            Telephone.Instance.CancelScriptedCall();
        _keyPostBox?.ClearScriptedItemServer();
        DespawnGateKeyServer();
        _phase.Value = LampDayPhase.Gathering;
    }

    /// <summary>Server. F12 cheat: skip the phone call and the talk step, start marching now.</summary>
    public void DebugSkipToMarch()
    {
        if (!IsServer) return;
        if (_phase.Value == LampDayPhase.Idle) DebugStartProcession();
        StopAllCoroutines();
        if (Telephone.Instance != null)
        {
            Telephone.Instance.CancelScriptedCall();
        }
        _keyPostBox?.ClearScriptedItemServer();
        DespawnGateKeyServer();
        _phase.Value = LampDayPhase.Gathering;
        StartMarchServer();
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        if (_bonfire != null)
        {
            Gizmos.color = new Color(1f, 0.5f, 0.1f, 0.8f);
            Gizmos.DrawWireSphere(_bonfire.position, _fallbackRingRadius);
        }

        if (_standingPositions == null) return;
        Gizmos.color = Color.yellow;
        foreach (Transform t in _standingPositions)
            if (t != null) Gizmos.DrawWireCube(t.position + Vector3.up, new Vector3(0.5f, 2f, 0.5f));
    }
#endif
}
