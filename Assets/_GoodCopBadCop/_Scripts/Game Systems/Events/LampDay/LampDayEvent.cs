using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using GoodCopBadCop.EnvironmentSystem;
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
/// must-use key (can't be thrown or placed) in the player's hands.</item>
/// <item><b>UnlockGate</b>: "Use Key on Gate" task, arrow on the padlocked gate. Unlocking it (key or
/// any scripted unlock) moves on. If the key is lost, it goes back in the postbox.</item>
/// <item><b>Gathering</b>: "Go to the Lamp Day Festival" task. Talking to any villager plays a short
/// line, then the march starts.</item>
/// <item><b>Marching</b>: the crowd walks the spline as a loose flock — each villager trails a
/// moving lead point on its own NavMeshAgent with a random lane, pace, start delay and slow wander.
/// Single mutants come out of the woods beside the path, one at a time, roughly evenly spaced
/// over the route, and attack the moving procession and its escorts.
/// Residents hold their ground and defend themselves until the escort clears the attack.</item>
/// <item><b>Arrived</b>: reaching the end of the route completes this daily task (clock-out unlocks)
/// and fires <see cref="OnProcessionArrivedServer"/>. The villagers settle into a loose hangout
/// around the bonfire — small chatting pairs, glancing at the fire, each other and nearby players,
/// shuffling a step now and then — and each one can be talked to for their own bonfire chat
/// (<see cref="SuspectData.lampDayBonfireLines"/>, falling back to <see cref="_bonfireFallbackLines"/>).</item>
/// </list>
/// </summary>
public partial class LampDayEvent : NetworkBehaviour, IDailyTask
{
    public enum LampDayPhase : byte
    {
        Idle,
        Ringing,
        CallActive,
        Gathering,
        Marching,
        Arrived,
        Failed, // unused since villagers can't die; kept so later values keep their numbers
        // Appended (not inserted) so existing values keep their numbers.
        FetchKey,   // after HQ's call: take the gate key from the postbox
        UnlockGate, // key in hand: use it on the padlocked gate
        Judgment,
    }

    public static LampDayEvent Instance { get; private set; }

    /// <summary>Server. Fired once the procession reaches the bonfire (residents walking to their marks).</summary>
    public static event Action OnProcessionArrivedServer;

    // ── Inspector ────────────────────────────────────────────────────────────

    [Header("Path")]
    [Tooltip("Procession route. Knot 0 is where the crowd spawns; the last knot is the bonfire.")]
    [SerializeField] private SplineContainer _path;
    [Tooltip("Bonfire centre. Villagers face it once in position; also the centre of the fallback ring.")]
    [SerializeField] private Transform _bonfire;
    [Tooltip("Local scenery for Day 5. Keep the path, bonfire and standing markers outside this root.")]
    [SerializeField] private GameObject _ceremonyDecor;
    [Tooltip("Final standing positions, one per villager (assigned in spawn order). Extra villagers fall back to a ring around the bonfire.")]
    [SerializeField] private Transform[] _standingPositions;
    [SerializeField] private float _fallbackRingRadius = 6f;

    [Header("Villagers")]
    [Tooltip("Dress participating women when the procession gathers.")]
    [SerializeField] private bool _useCeremonyAttire = true;
    [SerializeField, Min(1)] private int _villagerCount = 8;
    [Tooltip("Used to pad the crowd when there aren't enough living residents (and in solo test runs with an empty run record).")]
    [SerializeField] private SuspectCharacter[] _fallbackVillagerPrefabs;
    [Tooltip("Never picked as villagers (e.g. the Accused and the Elder).")]
    [SerializeField] private SuspectData[] _excludedSuspects;
    [Tooltip("Allow the same fallback prefab to appear more than once if there still aren't enough villagers.")]
    [SerializeField] private bool _allowDuplicateFallback = true;

    [Header("Crowd (Flock) & Movement")]
    [Tooltip("Pace (m/s) of the procession's lead point. Villagers loosely trail it on their own NavMeshAgents.")]
    [SerializeField] private float _marchSpeed = 2.2f;
    [Tooltip("Ground speed (m/s) the villagers' walk clip naturally matches. Animators speed up above this so feet keep up with a faster march.")]
    [SerializeField] private float _walkAnimReferenceSpeed = 1.1f;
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
    [Tooltip("General mutant pool (no rats or cockroaches): Mutant, Mutant_Horse Variant, Mutant_Man Variant. " +
             "Each needs NetworkObject + MutantEnemy.")]
    [SerializeField] private GameObject[] _mutantPrefabs;
    [Tooltip("Also roll for fully turned characters: residents who escaped a full-mutant encounter " +
             "(SuspectRunRecords legacy mutants) and story NPCs who turned (NpcMutantPool, e.g. the postman).")]
    [SerializeField] private bool _includeTurnedMutants = true;
    [Tooltip("Chance (0-1) that each spawn is a fully turned character instead of a general-pool prefab. " +
             "Falls back to the general pool when no turned character is available.")]
    [SerializeField, Range(0f, 1f)] private float _turnedMutantChance = 0.35f;
    [Tooltip("How many single mutants attack over the whole march. Each spawns alone, roughly evenly " +
             "spaced along the route (see the progress range and jitter below).")]
    [SerializeField, Min(0)] private int _mutantSpawnCount = 6;
    [Tooltip("March progress (0 = start of the path, 1 = bonfire) of the first and last spawn. Spawns are " +
             "spread evenly between them.")]
    [SerializeField] private Vector2 _mutantSpawnProgressRange = new Vector2(0.08f, 0.88f);
    [Tooltip("Random shift of each spawn point, as a fraction of the even spacing (0 = perfectly even, " +
             "0.4 = up to 40% of a gap earlier/later).")]
    [SerializeField, Range(0f, 0.45f)] private float _mutantSpawnJitter = 0.3f;
    [Tooltip("Spawn this far (m) ahead of the leader along the path, so the mutant comes at the crowd " +
             "from the front-side rather than from behind.")]
    [SerializeField] private float _spawnAheadDistance = 14f;
    [Tooltip("Min/max sideways distance (m) from the path, into the woods.")]
    [SerializeField] private Vector2 _spawnSideDistanceRange = new Vector2(18f, 28f);
    [Tooltip("A spawn point must be at least this far (m) from every point of the route, so mutants " +
             "never appear on the trail itself where it curves back.")]
    [SerializeField] private float _minSpawnDistanceFromRoute = 12f;
    [Tooltip("Random positions tried per spawn before the mutant is skipped.")]
    [SerializeField, Min(1)] private int _spawnPlacementAttempts = 24;
    [SerializeField] private AudioClip _marchSong;
    private readonly NetworkVariable<double> _songStart = new();
    internal AudioSource Choir { get; private set; }
    private readonly NetworkVariable<ulong> _attackerId = new(ulong.MaxValue);
    private float _nextRemark;
    private int _remark;
    internal Transform Attacker => _mutantsRemaining.Value > 0 && IsSpawned &&
        NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(_attackerId.Value, out var attacker)
        ? attacker.transform : null;
    [Tooltip("Stop the procession once an attacker closes this distance to any resident.")]
    [SerializeField] private float _haltRadius = 22f;
    [Tooltip("Safety net against softlocks: a mutant that has been alive this long (s) and is still " +
             "outside Halt Radius (e.g. stuck on terrain) is despawned so the march can continue.")]
    [SerializeField] private float _mutantGiveUpSeconds = 60f;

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

    [Header("Bonfire Hangout")]
    [Tooltip("Random radial nudge (m) of each standing position, so the crowd isn't a perfect ring.")]
    [SerializeField] private float _hangoutRadialJitter = 0.8f;
    [Tooltip("Random angular nudge (degrees) of each standing position around the fire.")]
    [SerializeField] private float _hangoutAngleJitter = 12f;
    [Tooltip("Nobody stands closer than this (m) to the bonfire centre.")]
    [SerializeField] private float _hangoutMinRadius = 3.5f;
    [Tooltip("Chance (0-1) that two neighbours pair up and chat, half-turned towards each other.")]
    [SerializeField, Range(0f, 1f)] private float _hangoutPairChance = 0.65f;
    [Tooltip("How far (0 = face the fire, 1 = face the partner) a chatting pair turns towards each other.")]
    [SerializeField, Range(0f, 1f)] private float _hangoutPairTurn = 0.6f;
    [Tooltip("Min/max seconds between a villager's look-arounds (fire, neighbour, nearby player).")]
    [SerializeField] private Vector2 _hangoutGlanceInterval = new Vector2(5f, 12f);
    [Tooltip("Players within this radius (m) sometimes get a glance.")]
    [SerializeField] private float _hangoutNoticeRadius = 4.5f;
    [Tooltip("Seconds a look-around turn takes.")]
    [SerializeField] private float _hangoutTurnSeconds = 1.1f;
    [Tooltip("Min/max seconds between chances to shuffle a step or two.")]
    [SerializeField] private Vector2 _hangoutShuffleInterval = new Vector2(18f, 40f);
    [SerializeField, Range(0f, 1f)] private float _hangoutShuffleChance = 0.35f;
    [Tooltip("Max distance (m) a shuffle moves a villager from their home spot.")]
    [SerializeField] private float _hangoutShuffleRadius = 0.7f;

    [Header("Bonfire Chat")]
    [Tooltip("Used for villagers whose SuspectData has no Lamp Day bonfire lines. Each such villager says one of these.")]
    [SerializeField, LocalizeField, TextArea(2, 4)] private string[] _bonfireFallbackLines =
    {
        "We made it. All of us. I didn't think we would.",
        "Warm your hands, Inspector. The night's only getting colder.",
        "My mother used to say the fire remembers every name we speak into it.",
        "Thank you for walking with us. Go home and rest. We'll keep the fire.",
    };
    [SerializeField] private float _bonfireChatParticipantRadius = 5f;

    // ── Replicated state ─────────────────────────────────────────────────────

    private readonly NetworkVariable<LampDayPhase> _phase = new NetworkVariable<LampDayPhase>(LampDayPhase.Idle);
    private readonly NetworkVariable<int> _mutantsRemaining = new NetworkVariable<int>(0);
    private NetworkList<ulong> _villagerIds;
    private bool _holding;

    public LampDayPhase Phase => _phase.Value;

    // ── Server state ─────────────────────────────────────────────────────────

    private readonly List<LampDayVillager> _villagers = new List<LampDayVillager>();
    private readonly List<MutantEnemy> _escortMutants = new List<MutantEnemy>();
    private readonly Dictionary<MutantEnemy, Action> _mutantHandlers = new Dictionary<MutantEnemy, Action>();
    private readonly List<float> _mutantSpawnSchedule = new List<float>();
    private readonly Dictionary<MutantEnemy, float> _mutantSpawnTimes = new Dictionary<MutantEnemy, float>();
    private int _nextMutantSpawn;
    private float _retrySpawnAt;
    private float _leaderDistance;
    private float _marchStartTime;
    private bool _startDialogueRunning;
    private ScriptedDialogue _runtimeHqCall;
    private ScriptedDialogue _runtimeStartMarch;
    private readonly Dictionary<string, ScriptedDialogue> _bonfireChats = new Dictionary<string, ScriptedDialogue>();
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
        _pilgrims = new NetworkList<ulong>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _phase.OnValueChanged += OnPhaseChanged;
        _villagerIds.OnListChanged += OnVillagerListChanged;

        // Late join: snap to the current phase and adopt any already-spawned villagers.
        _villagerSetupDirty = true;
        ApplyPhaseLocal(_phase.Value);
    }

    public override void OnNetworkDespawn()
    {
        _phase.OnValueChanged -= OnPhaseChanged;
        _villagerIds.OnListChanged -= OnVillagerListChanged;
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
        // Each peer follows the replicated shift day, including late joins and checkpoint restores.
        if (_ceremonyDecor != null)
        {
            bool show = ShiftManager.Instance != null && ShiftManager.Instance.CurrentDay == 5;
            if (_ceremonyDecor.activeSelf != show)
                _ceremonyDecor.SetActive(show);
        }

        if (!IsSpawned || !NetworkManager.IsListening) return;
        if (_villagerSetupDirty)
            ResolveVillagersLocal();

        UpdateTrialLocal();
        if (!IsServer) return;
        if (_phase.Value == LampDayPhase.Judgment) TickTrialServer();
        if (EscortingWitness) _escort.Tick();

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
        ResetTrialServer();

        foreach (var pair in _mutantHandlers)
            if (pair.Key != null) pair.Key.OnRemovedFromPlay -= pair.Value;
        _mutantHandlers.Clear();

        foreach (MutantEnemy m in _escortMutants)
        {
            if (m == null) continue;
            SuspectCharacter turnedCharacter = m.GetComponent<SuspectCharacter>();
            if (turnedCharacter != null && turnedCharacter.Data != null)
                SuspectRunRecords.Instance?.UnregisterActiveFullMutant(turnedCharacter.Data);
            NetworkObject no = m.GetComponent<NetworkObject>();
            if (no != null && no.IsSpawned) no.Despawn(true);
        }
        _escortMutants.Clear();
        _holding = false;
        _mutantSpawnTimes.Clear();
        _mutantSpawnSchedule.Clear();

        foreach (LampDayVillager v in _villagers)
        {
            if (v == null) continue;
            NetworkObject no = v.GetComponent<NetworkObject>();
            if (no != null && no.IsSpawned) no.Despawn(true);
        }
        _villagers.Clear();

        _keyPostBox?.ClearScriptedItemServer();
        DespawnGateKeyServer();

        _villagerIds.Clear();
        _mutantsRemaining.Value = 0;
        _nextMutantSpawn = 0;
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
            villager.Init(this, character, isServer: true);
            villager.SetReferenceWalkSpeed(_walkAnimReferenceSpeed);
            villager.AlongOffset = alongOffsets[i];
            villager.LateralOffset = lateralOffsets[i];
            villager.SpeedFactor = 1f + UnityEngine.Random.Range(-_speedVariance, _speedVariance);
            villager.NoiseSeed = UnityEngine.Random.Range(0f, 1000f);
            AttachProcessionVisuals(villager, _villagers.Count);
            EnableAgentServer(villager, pos);
            _villagers.Add(villager);
            _villagerIds.Add(netObj.NetworkObjectId);
        }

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

        // Keep the two unlit slots beside one another in the march and around the fire.
        // The replicated villager list preserves this casting for late joiners.
        for (int slot = 0; slot < 2 && slot < picks.Count; slot++)
        {
            int singer = picks.FindIndex(slot, p => p && p.Data && p.Data.Sex == "Male" &&
                p.animator && p.animator.isHuman && (slot == 0 || p != picks[0]));
            if (singer < 0) break;
            (picks[slot], picks[singer]) = (picks[singer], picks[slot]);
        }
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

    /// <summary>Pre-spawn: the key opens this gate's padlock and must be used (no throw or placement).</summary>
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

    /// <summary>
    /// Local (interacting client). Called by <see cref="LampDayVillager.TryHandleTalk"/>: starts the
    /// march while gathering, or plays the villager's own bonfire chat once the procession has arrived.
    /// </summary>
    public void RequestTalkToVillager(SuspectCharacter character)
    {
        if (character == null) return;
        if (_phase.Value == LampDayPhase.Gathering) RequestStartMarchServerRpc(character.NetworkObjectId);
        else if (_phase.Value == LampDayPhase.Arrived) RequestBonfireChatServerRpc(character.NetworkObjectId);
    }

    /// <summary>Local (interacting client). Kept for existing callers; see <see cref="RequestTalkToVillager"/>.</summary>
    public void RequestStartMarchFromVillager(SuspectCharacter character)
    {
        if (character == null || _phase.Value != LampDayPhase.Gathering) return;
        RequestStartMarchServerRpc(character.NetworkObjectId);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestStartMarchServerRpc(ulong villagerNetId, RpcParams rpcParams = default)
    {
        if (_phase.Value != LampDayPhase.Gathering || _startDialogueRunning) return;

        LampDayVillager villager = _villagers.Find(v => v != null && v.Character != null && v.Character.NetworkObjectId == villagerNetId);
        if (villager == null) return;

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
        BuildMutantSpawnSchedule();
        _marchStartTime = Time.time;
        _songStart.Value = NetworkManager.ServerTime.Time;
        // A long crowd already spans the first spawn point at departure.
        _retrySpawnAt = _marchStartTime + 14f;
        _nextRemark = _marchStartTime + 9f;
        _remark = 0;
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
        MaintainAttackersServer();
        MarchRemarksServer();
        if (_holding)
        {
            foreach (var v in _villagers)
            {
                if (!v || !v.IsMutantTargetAlive) continue;
                var a = GetActiveAgent(v);
                if (a && !a.isStopped)
                {
                    a.ResetPath();
                    a.isStopped = true;
                    a.updateRotation = false;
                }
                v.ManualSpeed = 0f;
                v.DefendServer(_escortMutants[0], dt);
            }
            return;
        }
        float now = Time.time;

        // Per-villager flock steering. Also measures how far the crowd lags behind its slots.
        float lagSum = 0f;
        int lagCount = 0;
        foreach (LampDayVillager v in _villagers)
        {
            if (v == null || !v.IsMutantTargetAlive) continue;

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
                if (agent.isStopped)
                {
                    agent.updateRotation = true;
                    agent.isStopped = false;
                    v.NextRepathTime = 0f;
                }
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

        // Lead point waits for stragglers.
        float meanLag = lagCount > 0 ? lagSum / lagCount : 0f;
        float pace = 1f - Mathf.Clamp01((meanLag - _crowdLagTolerance) / Mathf.Max(0.5f, _crowdLagTolerance));
        _leaderDistance = Mathf.Min(_leaderDistance + _marchSpeed * pace * dt, _pathLength);

        float progress = _pathLength > 0.01f ? _leaderDistance / _pathLength : 1f;
        // One mutant at a time: the next scheduled spawn waits until the previous one is dead.
        if (Time.time >= _retrySpawnAt && _nextMutantSpawn < _mutantSpawnSchedule.Count && _escortMutants.Count == 0 &&
            progress >= _mutantSpawnSchedule[_nextMutantSpawn])
        {
            _nextMutantSpawn++;
            SpawnRouteMutantServer();
        }

        if (_escortMutants.Count != 0) return;
        float remaining = _pathLength - _leaderDistance;
        if (remaining <= .01f) BeginTrialServer();
        else if (remaining <= 11f && _returning.Count == 0 && _nextMutantSpawn >= _mutantSpawnSchedule.Count)
            SendVigilServer();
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
            if (v == null || v.Character == null || !v.Character.IsSpawned || v.Character.IsDead) continue;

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

    private static readonly string[] Warnings = {
        Loc.N("There! In the trees!"), Loc.N("Clear the way!"), Loc.N("Watch out! A mutant!"), Loc.N("Get it away from us!")
    };
    private static readonly string[] Remarks = {
        Loc.N("Stay close. The path narrows here."), Loc.N("Can you see the fire yet?"), Loc.N("I used to walk this road with my mother.")
    };

    private void MarchRemarksServer()
    {
        if (Time.time < _nextRemark || _villagers.Count == 0 || (DialogueManager.Instance && DialogueManager.Instance.IsSpeaking)) return;
        bool danger = Attacker != null;
        var lines = danger ? Warnings : Remarks;
        for (int i = 0; i < _villagers.Count; i++)
        {
            var v = _villagers[(_remark + i) % _villagers.Count];
            if (!v || !v.IsMutantTargetAlive || !v.Character.Speaking) continue;
            v.Character.Speaking.Say(lines[_remark++ % lines.Length]);
            break;
        }
        _nextRemark = Time.time + (danger ? 5f : 17f);
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    internal void ReactToHitRpc(ulong residentId, float reach)
    {
        if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(residentId, out var resident) &&
            resident.TryGetComponent<LampDayVillager>(out var villager))
            villager.ReactToHit(reach);
    }

    private void MaintainAttackersServer()
    {
        _escortMutants.RemoveAll(m => m == null || m.IsDead);
        if (_escortMutants.Count == 0)
        {
            _holding = false;
            if (_mutantsRemaining.Value != 0) _mutantsRemaining.Value = 0;
            return;
        }

        // Once combat starts, kiting a mutant away cannot release the crowd.
        if (_holding) return;
        float r2 = _haltRadius * _haltRadius;
        MutantEnemy stuck = null;

        foreach (MutantEnemy m in _escortMutants)
        {
            foreach (var v in _villagers)
            {
                if (!v || (m.transform.position - v.transform.position).sqrMagnitude > r2) continue;
                _holding = true;
                return;
            }

            if (_mutantGiveUpSeconds > 0f && _mutantSpawnTimes.TryGetValue(m, out float spawnedAt) &&
                Time.time - spawnedAt > _mutantGiveUpSeconds)
                stuck = m;
        }

        if (stuck != null)
        {
            Debug.LogWarning($"[LampDayEvent] Procession mutant '{stuck.name}' never reached the crowd in " +
                             $"{_mutantGiveUpSeconds:0}s — despawning it so the march can continue.", stuck);
            NetworkObject no = stuck.GetComponent<NetworkObject>();
            OnEscortMutantRemoved(stuck);
            // A plain despawn skips OnRemovedFromPlay, so a turned resident would stay flagged as live
            // and could never spawn again this session. They stay a legacy mutant (they got away).
            SuspectCharacter turnedCharacter = stuck.GetComponent<SuspectCharacter>();
            if (turnedCharacter != null && turnedCharacter.Data != null)
                SuspectRunRecords.Instance?.UnregisterActiveFullMutant(turnedCharacter.Data);
            if (no != null && no.IsSpawned) no.Despawn(true);
        }

    }

    private void ArriveServer()
    {
        _phase.Value = LampDayPhase.Arrived;

        Vector3 centre = BonfireCentre;
        int total = _villagers.Count;
        float now = Time.time;
        int settled = 0;

        for (int i = 0; i < total; i++)
        {
            LampDayVillager v = _villagers[i];
            if (!v || !v.Character || v.Character.IsDead) continue;

            v.HomeSpot = GroundToNavMesh(JitterAroundFire(GetStandingPosition(i, total, centre), centre));
            v.PartnerIndex = -1;
            v.IsChatting = false;
            v.NextGlanceTime = now + RandomIn(_hangoutGlanceInterval);
            v.NextShuffleTime = now + RandomIn(_hangoutShuffleInterval);
            SendToSpotServer(v, v.HomeSpot, _walkAnimReferenceSpeed * v.SpeedFactor);
            settled++;
        }

        // Standing positions run round the ring in order, so list neighbours are ring neighbours.
        // Pair some of them off into little chatting twos (random start so pairs vary run to run).
        for (int i = UnityEngine.Random.Range(0, 2); i + 1 < total; i += 2)
        {
            if (!_villagers[i] || !_villagers[i + 1] || _villagers[i].Character.IsDead || _villagers[i + 1].Character.IsDead) continue;
            if (_villagers[i].IsSinger || _villagers[i + 1].IsSinger ||
                UnityEngine.Random.value > _hangoutPairChance) continue;
            _villagers[i].PartnerIndex = i + 1;
            _villagers[i + 1].PartnerIndex = i;
        }

        Debug.Log($"[LampDayEvent] Procession arrived at the bonfire with {settled} villagers — Lamp Day task complete.");
        OnProcessionArrivedServer?.Invoke();

        // Reaching the bonfire is the end of the Lamp Day task: unblocks clock-out for the day.
        CompleteDailyTask();
    }

    /// <summary>
    /// Server. Walks each villager to its spot at the bonfire, then keeps the crowd loosely alive:
    /// periodic look-arounds (fire, chat partner, neighbour, nearby player) and the odd shuffle
    /// around their home spot. Villagers being talked to are left alone.
    /// </summary>
    private void TickArrivalServer(float dt)
    {
        Vector3 centre = BonfireCentre;
        float now = Time.time;

        for (int i = 0; i < _villagers.Count; i++)
        {
            LampDayVillager v = _villagers[i];
            if (v == null || !v.Character || v.Character.IsDead || v.IsChatting) continue;

            if (!v.ReachedFinalSpot)
            {
                if (!TickWalkToSpotServer(v, dt))
                {
                    // A neighbour can physically occupy the route to an assigned place.
                    // Once inside the gathering, let the villager keep a free spot instead.
                    var agent = GetActiveAgent(v);
                    bool blocked = agent && !agent.pathPending && agent.velocity.sqrMagnitude < .025f &&
                        FlatDistance(v.transform.position, centre) < _fallbackRingRadius + 3f;
                    v.BlockedSeconds = blocked ? v.BlockedSeconds + dt : 0;
                    if (v.BlockedSeconds < 2.5f) continue;
                    v.HomeSpot = v.FinalSpot = v.transform.position;
                    v.PartnerIndex = -1;
                }
                SettleServer(v);
                TurnTowardsServer(v, DefaultHangoutFacing(i, centre), 0.8f);
                continue;
            }

            if (v.IsSinger) continue;
            if (now >= v.NextShuffleTime)
            {
                v.NextShuffleTime = now + RandomIn(_hangoutShuffleInterval);
                if (UnityEngine.Random.value < _hangoutShuffleChance && GetActiveAgent(v) != null)
                {
                    Vector2 r = UnityEngine.Random.insideUnitCircle * _hangoutShuffleRadius;
                    Vector3 spot = GroundToNavMesh(v.HomeSpot + new Vector3(r.x, 0f, r.y));
                    if (FlatDistance(spot, centre) >= _hangoutMinRadius && FlatDistance(spot, v.transform.position) > 0.25f)
                    {
                        SendToSpotServer(v, spot, _walkAnimReferenceSpeed * 0.6f * v.SpeedFactor);
                        continue;
                    }
                }
            }

            if (now >= v.NextGlanceTime)
            {
                v.NextGlanceTime = now + RandomIn(_hangoutGlanceInterval);
                TurnTowardsServer(v, PickGlanceDirection(i, centre), _hangoutTurnSeconds);
            }
        }
    }

    /// <summary>Server. Steps a villager towards <see cref="LampDayVillager.FinalSpot"/>; true once there.</summary>
    private bool TickWalkToSpotServer(LampDayVillager v, float dt)
    {
        NavMeshAgent agent = GetActiveAgent(v);
        if (agent != null)
            return !agent.pathPending &&
                   (agent.remainingDistance <= agent.stoppingDistance + 0.1f || !agent.hasPath);

        MoveManuallyServer(v, v.FinalSpot, _walkAnimReferenceSpeed * v.SpeedFactor, dt);
        Vector3 d = v.FinalSpot - v.transform.position;
        d.y = 0f;
        return d.sqrMagnitude < 0.09f;
    }

    /// <summary>Server. Sends a villager (back) to a bonfire spot on its agent, facing where it walks.</summary>
    private void SendToSpotServer(LampDayVillager v, Vector3 spot, float speed)
    {
        v.FinalSpot = spot;
        v.BlockedSeconds = 0;
        v.ReachedFinalSpot = false;

        NavMeshAgent agent = GetActiveAgent(v);
        if (agent == null) return;

        v.transform.DOKill();
        agent.updateRotation = true;
        agent.isStopped = false;
        agent.speed = speed;
        agent.stoppingDistance = 0.25f;
        agent.SetDestination(spot);
    }

    /// <summary>Server. Stops a villager where it stands and hands rotation over to scripted turns.</summary>
    private static void SettleServer(LampDayVillager v)
    {
        v.ReachedFinalSpot = true;
        NavMeshAgent agent = GetActiveAgent(v);
        if (agent != null)
        {
            agent.ResetPath();
            agent.updateRotation = false;
        }
        else
        {
            v.ManualSpeed = 0f;
        }
    }

    /// <summary>Resting direction: the fire, or half-turned towards a chat partner.</summary>
    private Vector3 DefaultHangoutFacing(int index, Vector3 centre)
    {
        LampDayVillager v = _villagers[index];
        Vector3 toFire = Flat(centre - v.transform.position);
        LampDayVillager partner = VillagerAt(v.PartnerIndex);
        if (partner == null) return toFire;

        Vector3 toPartner = Flat(partner.HomeSpot - v.transform.position);
        if (toFire.sqrMagnitude < 0.001f || toPartner.sqrMagnitude < 0.001f) return toFire;
        return Vector3.Slerp(toFire.normalized, toPartner.normalized, _hangoutPairTurn);
    }

    private Vector3 PickGlanceDirection(int index, Vector3 centre)
    {
        LampDayVillager v = _villagers[index];
        Vector3 pos = v.transform.position;

        Transform player = NearestLivingPlayer(pos);
        if (Shaken && player && FlatDistance(player.position, pos) < 5f) return Flat(pos - player.position);
        if (player != null && FlatDistance(player.position, pos) <= _hangoutNoticeRadius && UnityEngine.Random.value < 0.5f)
            return Flat(player.position - pos);

        float roll = UnityEngine.Random.value;
        if (roll < 0.5f) return DefaultHangoutFacing(index, centre);

        if (roll < 0.75f && _villagers.Count > 1)
        {
            int n = _villagers.Count;
            LampDayVillager neighbour = VillagerAt((index + (UnityEngine.Random.value < 0.5f ? -1 : 1) + n) % n);
            if (neighbour != null && neighbour != v) return Flat(neighbour.transform.position - pos);
        }

        return Flat(centre - pos);
    }

    private static void TurnTowardsServer(LampDayVillager v, Vector3 dir, float seconds)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.001f) return;
        v.transform.DOKill();
        v.transform.DORotateQuaternion(Quaternion.LookRotation(dir.normalized), Mathf.Max(0.05f, seconds))
            .SetEase(Ease.InOutSine);
    }

    /// <summary>Nudges an authored stand around the fire so the crowd isn't a perfect ring.</summary>
    private Vector3 JitterAroundFire(Vector3 p, Vector3 centre)
    {
        Vector3 off = Flat(p - centre);
        float r = off.magnitude;
        if (r < 0.01f) return p;

        float angle = Mathf.Atan2(off.z, off.x) +
                      UnityEngine.Random.Range(-_hangoutAngleJitter, _hangoutAngleJitter) * Mathf.Deg2Rad;
        r = Mathf.Max(_hangoutMinRadius, r + UnityEngine.Random.Range(-_hangoutRadialJitter, _hangoutRadialJitter));
        return new Vector3(centre.x + Mathf.Cos(angle) * r, p.y, centre.z + Mathf.Sin(angle) * r);
    }

    private LampDayVillager VillagerAt(int index) =>
        index >= 0 && index < _villagers.Count ? _villagers[index] : null;

    private Vector3 BonfireCentre => _bonfire != null ? _bonfire.position : SampleAtDistance(_pathLength, out _);

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    private static float FlatDistance(Vector3 a, Vector3 b) => Flat(a - b).magnitude;
    private static float RandomIn(Vector2 range) => UnityEngine.Random.Range(Mathf.Min(range.x, range.y), Mathf.Max(range.x, range.y));

    // =========================================================================
    // Server: bonfire chat
    // =========================================================================

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestBonfireChatServerRpc(ulong villagerNetId, RpcParams rpcParams = default)
    {
        if (_phase.Value != LampDayPhase.Arrived) return;

        LampDayVillager villager = _villagers.Find(v => v != null && v.Character != null && v.Character.NetworkObjectId == villagerNetId);
        if (!villager || villager.Character.IsDead || villager.IsChatting) return;

        ScriptedDialogueRunner runner = ScriptedDialogueRunner.Instance;
        ScriptedDialogue dialogue = GetBonfireChat(villager);
        if (runner == null || dialogue == null) return;
        if (!runner.CanStartSpeakerSequenceNow(villager.Character)) return;

        ulong sender = rpcParams.Receive.SenderClientId;
        villager.IsChatting = true;
        SettleServer(villager);
        FaceTowardsServer(villager.transform, GetPlayerTransform(sender));

        void Finish()
        {
            if (villager == null || !villager.IsChatting) return;
            villager.IsChatting = false;
            villager.NextGlanceTime = Time.time + UnityEngine.Random.Range(1.5f, 3f);
            if (FlatDistance(villager.transform.position, villager.FinalSpot) > 0.4f)
                SendToSpotServer(villager, villager.FinalSpot, _walkAnimReferenceSpeed * 0.6f * villager.SpeedFactor);
        }

        runner.PlayDialogue(
            villager.Character,
            dialogue,
            onComplete: Finish,
            initialParticipantClientId: sender,
            allowParticipantExit: true,
            participantRadius: _bonfireChatParticipantRadius,
            onAbandoned: Finish);
    }

    /// <summary>
    /// The villager's own bonfire chat from <see cref="SuspectData.lampDayBonfireLines"/>, or one of
    /// <see cref="_bonfireFallbackLines"/> (picked by crowd position so neighbours differ). Cached.
    /// </summary>
    private ScriptedDialogue GetBonfireChat(LampDayVillager v)
    {
        if (_verdict.Value != Verdict.None) return WitnessChat(v);
        return OrdinaryChat(v);
    }

    private ScriptedDialogue OrdinaryChat(LampDayVillager v)
    {
        SuspectData data = v.Character != null ? v.Character.Data : null;
        string[] lines = null;
        string key = null;

        if (data != null && data.lampDayBonfireLines != null)
            foreach (string line in data.lampDayBonfireLines)
                if (!string.IsNullOrWhiteSpace(line)) { lines = data.lampDayBonfireLines; key = "suspect:" + data.name; break; }

        if (lines == null)
        {
            if (_bonfireFallbackLines == null || _bonfireFallbackLines.Length == 0) return null;
            int idx = Mathf.Max(0, _villagers.IndexOf(v)) % _bonfireFallbackLines.Length;
            lines = new[] { _bonfireFallbackLines[idx] };
            key = "fallback:" + idx;
        }

        if (_bonfireChats.TryGetValue(key, out ScriptedDialogue cached) && cached != null) return cached;

        ScriptedDialogue built = null;
        BuildRuntimeDialogue(ref built, lines, $"LampDayBonfireChat {key} (Runtime)");
        _bonfireChats[key] = built;
        return built;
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

    /// <summary>
    /// Server. Rolls this march's spawn points: <see cref="_mutantSpawnCount"/> progress values spread
    /// evenly across <see cref="_mutantSpawnProgressRange"/>, each nudged by up to
    /// <see cref="_mutantSpawnJitter"/> of the gap so no two runs feel the same.
    /// </summary>
    private void BuildMutantSpawnSchedule()
    {
        _mutantSpawnSchedule.Clear();
        _nextMutantSpawn = 0;
        int n = Mathf.Max(0, _mutantSpawnCount);
        if (n == 0) return;

        float a = Mathf.Clamp01(Mathf.Min(_mutantSpawnProgressRange.x, _mutantSpawnProgressRange.y));
        float b = Mathf.Clamp01(Mathf.Max(_mutantSpawnProgressRange.x, _mutantSpawnProgressRange.y));
        float gap = n > 1 ? (b - a) / (n - 1) : 0f;

        for (int i = 0; i < n; i++)
        {
            float p = n > 1 ? a + gap * i : (a + b) * 0.5f;
            p += UnityEngine.Random.Range(-1f, 1f) * _mutantSpawnJitter * gap;
            _mutantSpawnSchedule.Add(Mathf.Clamp01(p));
        }
        _mutantSpawnSchedule.Sort();
    }

    /// <summary>
    /// Server. Spawns ONE mutant in the woods beside the route, a little ahead of the crowd. The
    /// spot is <see cref="_spawnSideDistanceRange"/> metres to a random side of the path, at least
    /// <see cref="_minSpawnDistanceFromRoute"/> from every point of the route, on the NavMesh, and
    /// with a complete NavMesh path to the crowd (no unreachable hill islands). The mutant hunts the
    /// nearest living target, including the residents.
    /// </summary>
    private void SpawnRouteMutantServer()
    {
        if (!TryPickRouteMutant(out GameObject prefab, out SuspectRecord turnedRecord, out string npcMutantId))
        {
            Debug.LogWarning("[LampDayEvent] No mutant prefabs assigned and no turned mutants available — skipping a procession mutant.", this);
            return;
        }

        if (!TryFindRouteMutantSpawn(prefab, out Vector3 spawnPos, out Vector3 crowdPos))
        {
            // Retry as the crowd rounds the bend instead of losing this encounter.
            _nextMutantSpawn--;
            _retrySpawnAt = Time.time + 2f;
            return;
        }

        Vector3 toCrowd = crowdPos - spawnPos;
        toCrowd.y = 0f;
        Quaternion rot = toCrowd.sqrMagnitude > 0.01f ? Quaternion.LookRotation(toCrowd.normalized) : Quaternion.identity;

        GameObject instance = Instantiate(prefab, spawnPos, rot);
        NetworkObject netObj = instance.GetComponent<NetworkObject>();
        MutantEnemy enemy = instance.GetComponent<MutantEnemy>();
        bool turned = turnedRecord != null || npcMutantId != null;
        SuspectCharacter turnedCharacter = turned ? instance.GetComponent<SuspectCharacter>() : null;
        if (netObj == null || enemy == null || (turned && turnedCharacter == null))
        {
            Debug.LogError($"[LampDayEvent] Mutant prefab '{prefab.name}' needs NetworkObject + MutantEnemy" +
                           (turned ? " + SuspectCharacter." : "."), this);
            Destroy(instance);
            return;
        }

        Transform target = FirstVillager()?.transform ?? NearestLivingPlayer(spawnPos);
        enemy.SetBreachChargeMode(false);

        if (turned)
        {
            // Same activation as MutantSpawner's legacy path: full-mutant form, MutantEnemy initialised
            // after the spawn, unique-instance registration, and escaped/killed bookkeeping.
            netObj.Spawn(true);
            turnedCharacter.ActivateAsLegacyMutant(target);
            if (npcMutantId != null) NpcMutantPool.TrackInstance(npcMutantId, turnedCharacter);
            Debug.Log($"[LampDayEvent] Procession mutant is turned character " +
                      $"'{(npcMutantId ?? turnedRecord.SuspectData.name)}'.", this);
        }
        else
        {
            if (target != null)
            {
                enemy.SetAggroTarget(target);
                enemy.SetForceAggro(true);
            }
            netObj.Spawn(true);
        }

        _attackerId.Value = netObj.NetworkObjectId;
        _nextRemark = Mathf.Min(_nextRemark, Time.time + .45f);
        MutantEnemy captured = enemy;
        Action handler = null;
        handler = () => OnEscortMutantRemoved(captured);
        enemy.OnRemovedFromPlay += handler;
        _mutantHandlers[enemy] = handler;
        _escortMutants.Add(enemy);
        _mutantSpawnTimes[enemy] = Time.time;
        _mutantsRemaining.Value = _escortMutants.Count;

        Debug.Log($"[LampDayEvent] Procession mutant {_nextMutantSpawn}/{_mutantSpawnSchedule.Count} spawned at {spawnPos} " +
                  $"({Mathf.Sqrt(DistanceToRouteSqr(spawnPos)):0.0} m from the route).");
    }

    /// <summary>
    /// Server. Picks the next procession mutant: with <see cref="_turnedMutantChance"/> a fully turned
    /// character (escaped resident or turned story NPC, equal share each, same as MutantSpawner),
    /// otherwise a random general-pool prefab. Rats and cockroaches are never picked.
    /// </summary>
    private bool TryPickRouteMutant(out GameObject prefab, out SuspectRecord turnedRecord, out string npcMutantId)
    {
        prefab = null;
        turnedRecord = null;
        npcMutantId = null;

        var general = new List<GameObject>();
        if (_mutantPrefabs != null)
            foreach (GameObject p in _mutantPrefabs)
                if (p != null && !IsVerminMutant(p)) general.Add(p);

        if (_includeTurnedMutants && (general.Count == 0 || UnityEngine.Random.value < _turnedMutantChance))
        {
            SuspectRunRecords records = SuspectRunRecords.Instance;
            int residents = records != null ? records.LegacyMutantCandidateCount : 0;
            int npcs = NpcMutantPool.EligibleCount;

            if (npcs > 0 && UnityEngine.Random.Range(0, residents + npcs) < npcs &&
                NpcMutantPool.TryGetRandomEligible(out npcMutantId, out prefab))
                return true;

            npcMutantId = null;
            prefab = null;
            if (residents > 0)
            {
                turnedRecord = records.GetRandomLegacyMutantRecord();
                if (turnedRecord != null)
                {
                    prefab = turnedRecord.SuspectData.CharacterPrefab.gameObject;
                    return true;
                }
            }
        }

        if (general.Count == 0) return false;
        prefab = general[UnityEngine.Random.Range(0, general.Count)];
        return true;
    }

    private static bool IsVerminMutant(GameObject prefab)
    {
        string n = prefab.name;
        return n.IndexOf("Roach", StringComparison.OrdinalIgnoreCase) >= 0 ||
               System.Text.RegularExpressions.Regex.IsMatch(n, @"(^|[^A-Za-z])Rats?([^A-Za-z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private bool TryFindRouteMutantSpawn(GameObject prefab, out Vector3 spawnPos, out Vector3 crowdPos)
    {
        NavMeshAgent prefabAgent = prefab.GetComponent<NavMeshAgent>();
        var filter = new NavMeshQueryFilter
        {
            agentTypeID = prefabAgent != null ? prefabAgent.agentTypeID : 0,
            areaMask = prefabAgent != null ? prefabAgent.areaMask : NavMesh.AllAreas,
        };

        LampDayVillager lead = FirstVillager();
        Vector3 crowdSource = lead != null ? lead.transform.position : SampleAtDistance(_leaderDistance, out _);
        crowdPos = crowdSource;
        bool hasCrowd = NavMesh.SamplePosition(crowdSource, out NavMeshHit crowdHit, _groundSnapDistance * 2f, filter);
        if (hasCrowd) crowdPos = crowdHit.position;

        float minSide = Mathf.Max(1f, Mathf.Min(_spawnSideDistanceRange.x, _spawnSideDistanceRange.y));
        float maxSide = Mathf.Max(minSide, Mathf.Max(_spawnSideDistanceRange.x, _spawnSideDistanceRange.y));
        float minRouteSqr = _minSpawnDistanceFromRoute * _minSpawnDistanceFromRoute;
        float firstSide = UnityEngine.Random.value < 0.5f ? -1f : 1f;
        var path = new NavMeshPath();

        spawnPos = default;
        if (!hasCrowd) return false;

        for (int attempt = 0; attempt < _spawnPlacementAttempts; attempt++)
        {
            // Alternate sides so a cliff or lake on one side doesn't eat every attempt.
            float side = (attempt & 1) == 0 ? firstSide : -firstSide;
            float along = _leaderDistance + _spawnAheadDistance + UnityEngine.Random.Range(-6f, 6f);
            Vector3 onRoute = SampleAtDistance(along, out Vector3 tangent);
            Vector3 right = Vector3.Cross(Vector3.up, tangent).normalized;
            Vector3 candidate = GroundPoint(onRoute + right * side * UnityEngine.Random.Range(minSide, maxSide));

            if (DistanceToRouteSqr(candidate) < minRouteSqr) continue;
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 3f, filter)) continue;
            if (DistanceToRouteSqr(hit.position) < minRouteSqr) continue;

            Vector3 ground = GroundPoint(hit.position);
            if (Mathf.Abs(ground.y - hit.position.y) > .45f ||
                Physics.CheckCapsule(hit.position + Vector3.up * .55f, hit.position + Vector3.up * 1.55f,
                    .32f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;

            if (!NavMesh.CalculatePath(hit.position, crowdPos, filter, path) || path.status != NavMeshPathStatus.PathComplete)
                continue;

            spawnPos = hit.position;
            return true;
        }

        return false;
    }

    /// <summary>Squared horizontal distance from <paramref name="p"/> to the nearest point of the route polyline.</summary>
    private float DistanceToRouteSqr(Vector3 p)
    {
        Vector2 q = new Vector2(p.x, p.z);
        float best = float.MaxValue;
        for (int i = 0; i < PathSamples; i++)
        {
            Vector2 a = new Vector2(_samplePos[i].x, _samplePos[i].z);
            Vector2 b = new Vector2(_samplePos[i + 1].x, _samplePos[i + 1].z);
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(q - a, ab) / ab.sqrMagnitude) : 0f;
            float d = (a + ab * t - q).sqrMagnitude;
            if (d < best) best = d;
        }
        return best;
    }

    private void OnEscortMutantRemoved(MutantEnemy enemy)
    {
        if (enemy != null && _mutantHandlers.TryGetValue(enemy, out Action h))
        {
            enemy.OnRemovedFromPlay -= h;
            _mutantHandlers.Remove(enemy);
        }
        _escortMutants.Remove(enemy);
        if (enemy != null) _mutantSpawnTimes.Remove(enemy);
        _escortMutants.RemoveAll(m => m == null || m.IsDead);
        _mutantsRemaining.Value = _escortMutants.Count;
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
        agent.acceleration = Mathf.Max(3.5f, _marchSpeed * 3f);
        agent.autoBraking = true;
        agent.stoppingDistance = 0.4f;
        agent.speed = _marchSpeed * v.SpeedFactor;
        agent.obstacleAvoidanceType = ObstacleAvoidanceType.HighQualityObstacleAvoidance;
        agent.radius = Mathf.Max(0.2f, _personalSpaceRadius);
        agent.avoidancePriority = UnityEngine.Random.Range(35, 65);
        agent.isStopped = false;
        agent.ResetPath();
    }

    private void AttachProcessionVisuals(LampDayVillager villager, int index)
    {
        if (_useCeremonyAttire) CeremonyWardrobe.Dress(villager.Character);
        if (index == 2 || (index > 2 && index % 3 == 0)) AttachProcessionTorch(villager);
        if (index < 2 && villager.Character.Data && villager.Character.Data.Sex == "Male")
            villager.JoinChoir(index == 0);
        if (index == 0 && _marchSong)
            Choir = villager.SetSong(_marchSong);
    }

    internal float SongOffset => _marchSong && _marchSong.length > 0
        ? (float)(Math.Max(0, NetworkManager.ServerTime.Time - _songStart.Value) % _marchSong.length)
        : 0f;

    internal void AttachProcessionTorch(TorchBearer bearer)
    {
        bearer.AttachTorch(_torchPrefab, _torchGripOffset, _torchWorldScale, _torchGripHeight, _torchHandFollow);
    }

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

    private LampDayVillager FirstVillager()
    {
        foreach (LampDayVillager v in _villagers)
            if (v != null && v.Character && !v.Character.IsDead) return v;
        return null;
    }

    /// <summary>Server. Nearest living, harmable player to <paramref name="from"/> (same rules as MutantEnemy's targeting).</summary>
    private static Transform NearestLivingPlayer(Vector3 from)
    {
        if (NetworkManager.Singleton == null) return null;

        Transform best = null;
        float bestSqr = float.MaxValue;
        foreach (NetworkClient client in NetworkManager.Singleton.ConnectedClientsList)
        {
            NetworkObject player = client.PlayerObject;
            if (player == null) continue;

            PlayerHealth health = player.GetComponent<PlayerHealth>();
            if (health == null || health.IsDead) continue;

            PlayerInstance pi = player.GetComponent<PlayerInstance>();
            if (pi != null && pi.IsProtectedFromHarm) continue;

            float sqr = (player.transform.position - from).sqrMagnitude;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = player.transform;
            }
        }
        return best;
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
                villager.Init(this, character, isServer: false);
                villager.SetReferenceWalkSpeed(_walkAnimReferenceSpeed);
                AttachProcessionVisuals(villager, i);
            }
        }

        ApplyTalkStateLocal();
        RefreshMarkersLocal();
        _villagerSetupDirty = !allResolved;
    }

    private void ApplyTalkStateLocal()
    {
        bool canTalk = _phase.Value == LampDayPhase.Gathering || _phase.Value == LampDayPhase.Arrived;
        var spawned = NetworkManager.Singleton != null ? NetworkManager.Singleton.SpawnManager?.SpawnedObjects : null;
        if (spawned == null) return;

        for (int i = 0; i < _villagerIds.Count; i++)
            if (spawned.TryGetValue(_villagerIds[i], out NetworkObject no) && no != null &&
                no.TryGetComponent(out SuspectCharacter c))
                c.SetDialogueInteractionDisabled(!canTalk || c.HasDeathPose);
    }

    private void OnPhaseChanged(LampDayPhase previous, LampDayPhase current) => ApplyPhaseLocal(current);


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
                if (_chaperoneThreat != null)
                {
                    RefreshChaperoneThreatLocal();
                    TaskRegistry.Instance?.RemoveThreat(_chaperoneThreat);
                    _chaperoneThreat = null;
                    UIController.Instance?.ShowQueuedNotification("The procession reached the bonfire. You can clock out for the day.");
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
            _ => ChaperoneProcessionThreat.Step.MeetProcession,
        };
        _chaperoneThreat.SetState(step);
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

        if (_phase.Value == LampDayPhase.Judgment) want = TrialMarker();
        else if (_phase.Value == LampDayPhase.Ringing && Telephone.Instance != null)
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
        ClearTrialUi();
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
