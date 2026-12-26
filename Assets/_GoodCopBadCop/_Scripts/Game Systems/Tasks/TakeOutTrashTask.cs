using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// One-shot trash-collection task. Call <see cref="TriggerTask()"/> on the server to
/// immediately spawn a random number of trash items across the configured spawn zones.
/// Call <see cref="TriggerTask(bool)"/> with <c>useGorePrefabs: true</c> to spawn from the
/// <see cref="_goreJunkPrefabs"/> pool instead (e.g. gore/body parts strewn across the yard).
///
/// Pre-existing <see cref="JunkItem"/> instances in the scene (e.g. the dead soldier body)
/// are automatically counted toward the total so the HUD denominator is always accurate.
///
/// Progress is reflected via <see cref="ThreatDescription"/>: "deposited/total".
/// <see cref="ThreatLevel"/> retains the fraction of spawned items still uncollected for
/// backwards compatibility with ISystemicThreat, but does NOT drive HUD refreshes.
///
/// Scene setup:
///   - NetworkObject on this GameObject.
///   - Assign _trashPrefabs (all registered in NetworkManager's prefab list).
///   - Assign _goreJunkPrefabs (gore/body-part variants, also registered as Network Prefabs)
///     for days that dress the yard with gore instead of standard junk. Because these spawn
///     with a live Rigidbody and physically settle, each one MUST have a single root Rigidbody
///     plus NetworkTransform and NetworkRigidbody (UseRigidBodyForMotion +
///     AutoUpdateKinematicState) so the server's simulation is the only authority and every
///     client sees the same resting pose. Without them each peer simulates its own copy and
///     players end up looking at gore that isn't where — or isn't visible at all — for others.
///     Do not give these prefabs nested Rigidbodies/joints (ragdolls): only the root transform
///     is replicated, so child bodies would drift away from it independently on every client.
///   - Assign _bloodDecalPrefabs (flat ground-decal prefabs, also registered as Network
///     Prefabs) to have a blood splatter spawned under each gore item when useGorePrefabs
///     is true. Optional — leave empty to disable. Purely cosmetic: not tracked by any
///     cleanup task and never blocks clock-out, mop-able only for the visual.
///   - Assign _spawnZones with centre Transforms and half-extents.
///   - Set _groundLayer to match your environment layer.
///   - Register this component in TaskRegistry via AlexeiController.
/// </summary>
[RequireComponent(typeof(NetworkObject))]
public class TakeOutTrashTask : NetworkBehaviour, ISystemicThreat, IDailyTask
{
    public static TakeOutTrashTask Instance { get; private set; }

    [Header("Threat Properties")]
    [SerializeField, LocalizeField] private string _threatName = "Take out trash";
    [Tooltip("Number of coupons the ATM dispenses when all trash has been deposited.")]
    [SerializeField] private int _couponReward = 10;

    [Header("Daily Task")]
    [Tooltip("Stable identifier used by DailyTaskScheduler and SaveDataManager. Must match the TaskId entry in DailyTaskScheduler's pool.")]
    [SerializeField] private string _dailyTaskId = "TakeOutTrash";

    [Header("Item Success Feedback")]
    [Tooltip("2D success cue played on every client each time a deposited bag advances this task " +
             "(same cue as a task row's sub-task progress ding). Deduplicated via TaskSuccessCue.")]
    [SerializeField] private AudioClip _itemSuccessSfxClip;
    [Tooltip("Volume for _itemSuccessSfxClip.")]
    [SerializeField] private float _itemSuccessSfxVolume = 0.6f;

    [Header("Spawning")]
    [Tooltip("Minimum number of trash items to spawn when TriggerTask is called (inclusive).")]
    [SerializeField] private int _minSpawnCount = 8;

    [Tooltip("Maximum number of trash items to spawn when TriggerTask is called (inclusive).")]
    [SerializeField] private int _maxSpawnCount = 12;

    [Tooltip("Minimum number of gore/body-part items to spawn when TriggerTask is called with " +
             "useGorePrefabs: true (inclusive). Independent of _minSpawnCount so gore-heavy days " +
             "(e.g. Day 3) can spawn a different amount than standard trash days.")]
    [SerializeField] private int _minGoreSpawnCount = 8;

    [Tooltip("Maximum number of gore/body-part items to spawn when TriggerTask is called with " +
             "useGorePrefabs: true (inclusive). Independent of _maxSpawnCount so gore-heavy days " +
             "(e.g. Day 3) can spawn a different amount than standard trash days.")]
    [SerializeField] private int _maxGoreSpawnCount = 12;

    [Tooltip("Pool of trash prefabs to pick from. All must be registered as Network Prefabs in the NetworkManager.")]
    [SerializeField] private GameObject[] _trashPrefabs;

    [Tooltip("Pool of gore/body-part prefabs to pick from when TriggerTask is called with useGorePrefabs: true. " +
             "All must be registered as Network Prefabs in the NetworkManager.")]
    [SerializeField] private GameObject[] _goreJunkPrefabs;

    [Tooltip("Pool of blood decal prefabs spawned on the ground under each gore/body-part item " +
             "(only used when useGorePrefabs is true). Flat quad/plane prefabs expected — oriented " +
             "with their forward axis facing down into the ground. All must be registered as " +
             "Network Prefabs in the NetworkManager. Leave empty to disable blood decals.")]
    [SerializeField] private GameObject[] _bloodDecalPrefabs;

    [Tooltip("Small cosmetic blood-spray particle spawned alongside every blood decal, aligned with " +
             "the same ground normal and in world space. Purely cosmetic/local — not a NetworkObject, " +
             "broadcast to every client via RPC. Leave unassigned to disable.")]
    [SerializeField] private GameObject _bloodParticlePrefab;

    [Tooltip("Seconds before a spawned blood particle effect is automatically destroyed.")]
    [Min(0f)]
    [SerializeField] private float _bloodParticleLifetime = 3f;

    [Tooltip("One or more zones in which items are randomly placed.")]
    [SerializeField] private SpawnZone[] _spawnZones;

    [Header("Cleanup Region")]
    [Tooltip("Compound-collider region defining the checkpoint for SCORING purposes — what counts " +
             "toward this task's total. Authored independently of (and normally much wider than) " +
             "the spawn zones above, which only describe where items are randomly placed. Leave " +
             "unassigned to auto-resolve CheckpointCleanupArea.Instance; if no area exists at all, " +
             "the spawn zones are used as a legacy fallback.")]
    [SerializeField] private CheckpointCleanupArea _cleanupArea;

    [Tooltip("Layer(s) the downward raycast hits to land items on the ground.")]
    [SerializeField] private LayerMask _groundLayer;

    [Tooltip("Extra height added above the raycast hit point so items sit on the surface rather than clipping into it.")]
    [SerializeField] private float _spawnHeightOffset = 0.05f;

    [Tooltip("Maximum seconds the server waits for a spawned gore/body-part item's Rigidbody to " +
             "fall asleep before treating it as settled and running its final in-yard bounds " +
             "check (see MonitorGoreJunkItem). Only applies to items spawned with " +
             "useGorePrefabs: true.")]
    [Min(0f)]
    [SerializeField] private float _goreSettleTimeout = 5f;

    [Tooltip("How far below its spawn height a gore/body-part item may fall before the server " +
             "treats it as having clipped through the world and despawns it (after removing it " +
             "from the task total, so it can never leave the objective at e.g. 12/13 with an " +
             "unreachable item still required). Mirrors MutantEnemy's goreMaxFallDistance.")]
    [Min(0f)]
    [SerializeField] private float _goreMaxFallDistance = 15f;
    [Tooltip("Sideways velocity change (m/s) given to the highest limb of a ragdolled gore piece " +
             "on spawn so it tips over and lies naturally instead of standing in its spawn pose. " +
             "0 = ragdoll only, no push.")]
    [Min(0f)]
    [SerializeField] private float _goreSpawnToppleSpeed = 1.5f;



    // ── Networked state ──────────────────────────────────────────────────────

    private readonly NetworkVariable<float> _networkThreatLevel = new(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Total junk items for this task run: spawned items + pre-existing scene JunkItems.
    /// Set once on the server when TriggerTask runs; clients read it for HUD display.
    /// </summary>
    private readonly NetworkVariable<int> _totalCount = new(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Running count of junk items deposited in the dumpster this task run.</summary>
    private readonly NetworkVariable<int> _depositedCount = new(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Whether this task is currently active and should appear in the HUD task list.
    /// Drives TaskRegistry registration on all clients — including late joiners —
    /// without requiring one-shot ClientRpc calls.
    /// </summary>
    private readonly NetworkVariable<bool> _isActive = new(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Whether this task is currently active on every client (mirrors <see cref="_isActive"/>).
    /// Used by <see cref="CompassController"/> to gate the compass junk pips — a junk item glows
    /// collectible independently of this task, but should only show on the compass while an
    /// active cleanup task is asking the player to deal with it.
    /// </summary>
    public bool IsActive => _isActive.Value;

    // ── Local state (server-only) ─────────────────────────────────────────────

    internal IReadOnlyList<NetworkObject> SpawnedJunk => _spawnedItems;
    internal IReadOnlyList<NetworkObject> ExistingJunk => _countedExistingItems;
    private readonly List<NetworkObject> _spawnedItems = new();
    private readonly List<NetworkObject> _spawnedDecals = new();
    private readonly Dictionary<NetworkObject, WorldObjectPlacementSaveData> _itemPlacements = new();
    private readonly Dictionary<NetworkObject, WorldObjectPlacementSaveData> _decalPlacements = new();
    private bool _taskActive;
    private bool _isGoreTask;

    /// <summary>
    /// Pre-existing scene <see cref="JunkItem"/>s counted into <see cref="_totalCount"/> by
    /// <see cref="ActivateForExistingItems"/>/<see cref="TriggerTask"/> (e.g. the Day 1 soldier
    /// body). Tracked separately from <see cref="_spawnedItems"/> because those are despawned
    /// wholesale by <see cref="DespawnExistingItems"/> on the next trigger and these must not be —
    /// they belong to the scene/other systems, not to this task.
    ///
    /// Needed so <see cref="OnJunkItemCollected"/> can tell a COUNTED item from an UNCOUNTED
    /// bonus one; without it, collecting the soldier body would be mistaken for a bonus pickup and
    /// wrongly inflate the total (see <see cref="OnTrashBagDeposited"/>).
    /// </summary>
    private readonly List<NetworkObject> _countedExistingItems = new();

    /// <summary>
    /// Tracks junk collected into bags this run that was not part of this task's in-zone total.
    /// This includes out-of-region mutant gore/corpses and junk owned by other systems. The count
    /// is consumed when a bag is deposited so those items are disposed of without advancing this
    /// cleanup objective.
    /// </summary>
    private int _pendingBonusCollected;

    /// <summary>
    /// Set by a day script (e.g. Day_01, in <c>DayActivated</c>/<c>DayDeactivated</c>) for the
    /// entire duration it will show its OWN hand-scripted TutorialObjectiveList row for this
    /// task — e.g. Day 1's tutorial-choreographed trash objective added in
    /// <c>Day_01.OnTrashTaskReadySync</c>. Set it well before <see cref="TriggerTask"/> can
    /// possibly run (activation time, not trigger time) so <see cref="HUDTaskList"/> never has
    /// a chance to add its own generic row first — that race would leave a stale duplicate row
    /// behind even after this flag is later set. While true, HUDTaskList skips this threat
    /// entirely (same pattern as <c>ProcessResidentsTask</c>'s exclusion for the automatic
    /// subject counter). Days that don't hand-manage this task (e.g. Day 2+) leave this false
    /// and get the task's row purely from the generic HUDTaskList/TaskRegistry bridge.
    /// </summary>
    public bool HasCustomTutorialRow { get; set; }

    // ── ISystemicThreat ──────────────────────────────────────────────────────

    public string ThreatName  => _threatName;
    public float  ScoreWeight => 1f;
    public float  ThreatLevel => _networkThreatLevel.Value;

    /// <summary>
    /// Items deposited in the dumpster so far out of the total task count.
    /// Shown as "X/Total" in the HUD. Returns an empty string until the task starts.
    /// </summary>
    public string ThreatDescription =>
        _totalCount.Value > 0
            ? $"{Mathf.Min(_depositedCount.Value, _totalCount.Value)}/{_totalCount.Value}"
            : string.Empty;

    // ── IDailyTask ───────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public string DailyTaskId => _dailyTaskId;

    /// <summary>
    /// Triggers this task as the randomly-selected daily task. Delegates to <see cref="TriggerTask"/>.
    /// Server-only; <see cref="TriggerTask"/> enforces the IsServer guard internally.
    /// </summary>
    public void TriggerDailyTask() => TriggerTask();

    /// <inheritdoc/>
    public event Action OnDailyTaskCompleted;

    /// <summary>Captures live trash/gore and blood-decals so the host can reconstruct the workday.</summary>
    public TrashTaskSaveState CaptureSaveState()
    {
        return new TrashTaskSaveState
        {
            IsActive = _isActive.Value,
            IsGoreTask = _isGoreTask,
            DepositedCount = _depositedCount.Value,
            TotalCount = _totalCount.Value,
            PendingBonusCollected = _pendingBonusCollected,
            Items = CapturePlacements(_spawnedItems, _itemPlacements),
            BloodDecals = CapturePlacements(_spawnedDecals, _decalPlacements)
        };
    }

    /// <summary>Recreates saved dynamic trash, gore, and decals on the authoritative host.</summary>
    public void RestoreSaveState(TrashTaskSaveState state)
    {
        if (!IsServer || state == null) return;

        DespawnExistingItems();
        _isGoreTask = state.IsGoreTask;
        _taskActive = state.IsActive;
        _depositedCount.Value = Mathf.Max(0, state.DepositedCount);
        _totalCount.Value = Mathf.Max(_depositedCount.Value, state.TotalCount);
        _pendingBonusCollected = Mathf.Max(0, state.PendingBonusCollected);

        foreach (WorldObjectPlacementSaveData placement in state.Items ?? Array.Empty<WorldObjectPlacementSaveData>())
            SpawnSavedItem(placement, _isGoreTask);
        foreach (WorldObjectPlacementSaveData placement in state.BloodDecals ?? Array.Empty<WorldObjectPlacementSaveData>())
            SpawnSavedBloodDecal(placement);

        // The saved total also counted externally registered junk (mutant gore, Day 3's dropped
        // Vlad pieces) that has no placement and is not rebuilt, so it could never be credited and
        // the objective would stall short of its total. Count only what was actually restored;
        // day-specific scene junk is re-added by AdoptPreExistingJunkAfterRestore.
        if (_taskActive)
            _totalCount.Value = _depositedCount.Value + _spawnedItems.Count;

        UpdateThreatLevel();
        _isActive.Value = state.IsActive;
        if (_taskActive)
        {
            JunkItem.OnAnyJunkItemCollected += OnJunkItemCollected;
            DumpsterInteractable.OnTrashBagDeposited += OnTrashBagDeposited;
            // See CleanupTaskGating — only a mandatory (Day 1) restore re-blocks clock-out.
            if (CleanupTaskGating.IsMandatoryDay)
                ShiftManager.Instance?.RegisterPendingDailyTask(this);
        }
    }

    /// <summary>
    /// Server-only. <see cref="RestoreSaveState"/> only recreates this task's own spawned items, so
    /// pre-existing scene junk counted by the original trigger (e.g. the Day 1 Soldier's body) is
    /// no longer tracked and could never be credited. Call once that junk has been rebuilt: it is
    /// re-swept into the counted set and the total is made consistent with what actually remains.
    /// </summary>
    /// <param name="includeSuspectBodies">
    /// Pass false when the day tracks scripted suspect bodies through its own objective (Day 1's
    /// "Pick up gore" row for the Soldier), mirroring the original trigger's sweep.
    /// </param>
    public void AdoptPreExistingJunkAfterRestore(bool includeSuspectBodies = true)
    {
        if (!IsServer || !_taskActive) return;

        CollectCountablePreExistingItems(includeSuspects: includeSuspectBodies && !_isGoreTask);
        _countedExistingItems.RemoveAll(netObj => _spawnedItems.Contains(netObj));
        SetTaskRequired(_countedExistingItems, true);

        int savedTotal = _totalCount.Value;
        _totalCount.Value = _depositedCount.Value + _spawnedItems.Count + _countedExistingItems.Count;
        UpdateThreatLevel();

        Debug.Log($"[TakeOutTrashTask] Adopted {_countedExistingItems.Count} pre-existing junk item(s) after restore — " +
                  $"total {_totalCount.Value} (saved {savedTotal}), deposited {_depositedCount.Value}.");
    }

    /// <summary>
    /// Server-only. Call once every restore step (including <see cref="AdoptPreExistingJunkAfterRestore"/>)
    /// has run. If the restored run has nothing left to collect — e.g. its only outstanding items
    /// were unpersisted external junk — completes it instead of leaving an "N/N" row active.
    /// </summary>
    public void CompleteIfNothingLeftAfterRestore()
    {
        if (!IsServer || !_taskActive) return;
        if (_spawnedItems.Count > 0 || _countedExistingItems.Count > 0) return;
        if (_depositedCount.Value < _totalCount.Value) return;

        CompleteTask();
    }

    private static WorldObjectPlacementSaveData[] CapturePlacements(
        List<NetworkObject> objects,
        Dictionary<NetworkObject, WorldObjectPlacementSaveData> placements)
    {
        var result = new List<WorldObjectPlacementSaveData>();
        foreach (NetworkObject netObj in objects)
        {
            if (netObj == null || !netObj.IsSpawned || !placements.TryGetValue(netObj, out WorldObjectPlacementSaveData placement))
                continue;

            WorldObjectPlacementSaveData copy = new WorldObjectPlacementSaveData
            {
                PrefabIndex = placement.PrefabIndex,
                Position = netObj.transform.position,
                RotationEuler = netObj.transform.eulerAngles,
                LocalScale = netObj.transform.localScale,
                ScrubProgress = netObj.TryGetComponent(out GraffitiInteractable scrub) ? scrub.ScrubProgress : 0f
            };
            result.Add(copy);
        }
        return result.ToArray();
    }

    // ── Lifecycle ────────────────────────────────────────────────────────────

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("[TakeOutTrashTask] Duplicate instance detected — destroying self.");
            Destroy(this);
            return;
        }
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        // Only _depositedCount drives HUD refreshes — collecting items into a bag
        // must not update the task display, only depositing in the dumpster should.
        _depositedCount.OnValueChanged += OnNetworkValueChanged;
        _totalCount.OnValueChanged     += OnNetworkValueChanged;
        _isActive.OnValueChanged       += OnIsActiveChanged;

        // Handle the initial value for late-joining clients: if the task was already
        // active before this client connected, register it in TaskRegistry immediately.
        if (_isActive.Value)
            TaskRegistry.Instance?.AddThreat(this);
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        _depositedCount.OnValueChanged -= OnNetworkValueChanged;
        _totalCount.OnValueChanged     -= OnNetworkValueChanged;
        _isActive.OnValueChanged       -= OnIsActiveChanged;
        DumpsterInteractable.OnTrashBagDeposited -= OnTrashBagDeposited;
    }

    private void OnNetworkValueChanged<T>(T previous, T current)
    {
        TaskRegistry.Instance?.NotifyTaskStateChanged();
        OnProgressChanged?.Invoke();
    }

    /// <summary>
    /// Fires on all clients when <see cref="_isActive"/> changes.
    /// Adds or removes this task from <see cref="TaskRegistry"/> so every client's HUD
    /// stays in sync without relying on one-shot ClientRpc calls.
    /// </summary>
    private void OnIsActiveChanged(bool previous, bool current)
    {
        if (current)
            TaskRegistry.Instance?.AddThreat(this);
        else
            TaskRegistry.Instance?.RemoveThreat(this);
    }

    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        JunkItem.OnAnyJunkItemCollected          -= OnJunkItemCollected;
        DumpsterInteractable.OnTrashBagDeposited -= OnTrashBagDeposited;
        OnAllItemsDeposited                       = null;
        OnProgressChanged                         = null;
        base.OnDestroy();
    }

    // ── ISystemicThreat stubs ────────────────────────────────────────────────

    /// <summary>No-op — this threat is triggered explicitly, not by the night phase.</summary>
    public void BeginNightPhase() { }

    /// <summary>No-op.</summary>
    public void EndNightPhase() { }

    // ── Events ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Fired on the server when every junk item has been deposited in the dumpster.
    /// Subscribe server-side (e.g. AlexeiController) to trigger clock-out.
    /// </summary>
    public static event Action OnAllItemsDeposited;

    /// <summary>
    /// Fired on every client whenever <see cref="DepositedCount"/> or <see cref="TotalCount"/>
    /// changes. Subscribe to drive live count updates in tutorial UI.
    /// </summary>
    public static event Action OnProgressChanged;

    /// <summary>Items deposited in the dumpster so far this task run.</summary>
    public int DepositedCount => _depositedCount.Value;

    /// <summary>Total junk items for this task run (spawned + pre-existing).</summary>
    public int TotalCount => _totalCount.Value;

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    /// Activates the trash task for any <see cref="JunkItem"/>s already present in the
    /// scene WITHOUT spawning new items. If no active JunkItems exist the call is a no-op.
    ///
    /// Use this at the start of the night phase (or at any scripted moment) when items may
    /// already be in the world — e.g. a soldier body left at the end of Day 1's shift.
    /// Server-only.
    /// </summary>
    /// <param name="includeSuspects">
    /// When false, skips every JunkItem attached to a SuspectCharacter — used when this is
    /// triggered by mutant gore/corpse registration (see <see cref="RegisterExternalJunkItem"/>)
    /// so NPC bodies tracked by their own separate systems aren't swept into a gore-only task.
    /// </param>
    public void ActivateForExistingItems(bool includeSuspects = true) =>
        ActivateForExistingItems(includeSuspects, alwaysInclude: null);

    /// <param name="alwaysInclude">
    /// Optional item that must be part of the activated total even if the sweep filter would skip
    /// it — the externally registered item that triggered activation (see
    /// <see cref="RegisterExternalJunkItem"/>), which has already passed the cleanup-region test.
    /// </param>
    private void ActivateForExistingItems(bool includeSuspects, NetworkObject alwaysInclude)
    {
        if (!IsServer) return;
        if (_taskActive) return;

        CollectCountablePreExistingItems(includeSuspects);

        if (alwaysInclude != null
            && !_countedExistingItems.Contains(alwaysInclude)
            && alwaysInclude.TryGetComponent(out JunkItem includedJunk)
            && includedJunk.CanBeCollected)
        {
            _countedExistingItems.Add(alwaysInclude);
        }

        int count = _countedExistingItems.Count;

        if (count == 0)
        {
            Debug.Log("[TakeOutTrashTask] ActivateForExistingItems — no active JunkItems found, task not activated.");
            return;
        }

        _taskActive = true;
        _depositedCount.Value = 0;
        _totalCount.Value = count;
        _pendingBonusCollected = 0;
        SetTaskRequired(_countedExistingItems, true);

        UpdateThreatLevel();

        JunkItem.OnAnyJunkItemCollected          += OnJunkItemCollected;
        DumpsterInteractable.OnTrashBagDeposited += OnTrashBagDeposited;

        _isActive.Value = true;

        // Explicitly re-register on every client rather than relying solely on
        // _isActive's OnValueChanged — if the task was already active (e.g. left
        // active across a day rollover), the NetworkVariable write above is a no-op
        // and OnIsActiveChanged never fires, silently dropping the task from the HUD.
        RegisterInTaskRegistryClientRpc();

        // See CleanupTaskGating — only mandatory (Day 1) trash blocks clock-out.
        if (CleanupTaskGating.IsMandatoryDay)
            ShiftManager.Instance?.RegisterPendingDailyTask(this);

        Debug.Log($"[TakeOutTrashTask] ActivateForExistingItems — activated for {count} existing JunkItem(s) (no new items spawned).");
    }

    /// <summary>
    /// Spawns a random number of trash items (between <see cref="_minSpawnCount"/> and
    /// <see cref="_maxSpawnCount"/>), counts any pre-existing <see cref="JunkItem"/>s
    /// already active in the scene (e.g. the dead soldier body), and registers this task
    /// in <see cref="TaskRegistry"/> on all clients. Server-only.
    /// </summary>
    public void TriggerTask() => TriggerTask(useGorePrefabs: false);

    /// <summary>
    /// Spawns a random number of items (between <see cref="_minSpawnCount"/> and
    /// <see cref="_maxSpawnCount"/>) across the configured <see cref="_spawnZones"/>, counts
    /// any pre-existing <see cref="JunkItem"/>s already active in the scene (e.g. the dead
    /// soldier body), and registers this task in <see cref="TaskRegistry"/> on all clients.
    /// Server-only.
    /// </summary>
    /// <param name="useGorePrefabs">
    /// When true, items are spawned from <see cref="_goreJunkPrefabs"/> (gore/body parts)
    /// instead of the standard <see cref="_trashPrefabs"/> pool.
    /// </param>
    /// <summary>
    /// Rolls a spawn count between <paramref name="min"/> and <paramref name="max"/>, halved
    /// (minimum 1) when only a single player is connected — the full range is tuned for
    /// 2 players and is excessive solo.
    /// </summary>
    private static int RollScaledSpawnCount(int min, int max, float amountScale = 1f)
    {
        if (!Mathf.Approximately(amountScale, 1f))
        {
            float scale = Mathf.Max(0f, amountScale);
            min = Mathf.Max(1, Mathf.RoundToInt(min * scale));
            max = Mathf.Max(min, Mathf.RoundToInt(max * scale));
        }

        bool isSinglePlayer = NetworkManager.Singleton == null
            || DevSpectatorRegistry.PlayerClientCount(NetworkManager.Singleton) <= 1;

        if (isSinglePlayer)
        {
            min = Mathf.Max(1, min / 2);
            max = Mathf.Max(min, max / 2);
        }

        return Random.Range(min, max + 1);
    }

    /// <param name="amountScale">
    /// Multiplier applied to the rolled spawn range before the solo-player halving (e.g. Day 3
    /// passes ~0.33 to spawn a third of the gore). 1 = unchanged.
    /// </param>
    /// <param name="includeSuspectBodies">
    /// When false, scripted suspect bodies (e.g. the Day 1 Soldier) are left out of the
    /// pre-existing sweep even for a trash run — used by Day 1, which tracks the Soldier's body
    /// as its own separate "Pick up gore" objective. Gore runs always exclude them.
    /// </param>
    public void TriggerTask(bool useGorePrefabs, float amountScale = 1f, bool includeSuspectBodies = true)
    {
        if (!IsServer) return;

        DespawnExistingItems();
        // A new task run rescans the current world. Clear the previous run's ownership first so
        // anything no longer counted cannot regain an objective highlight later.
        SetTaskRequired(_countedExistingItems, false);
        _isGoreTask = useGorePrefabs;
        _taskActive = true;
        _depositedCount.Value = 0;
        _pendingBonusCollected = 0;

        // Count pre-existing JunkItems in the scene BEFORE spawning (e.g. soldier body).
        // Suspect NPC bodies (e.g. the Day 1 soldier, Vlad) are tracked by their own separate
        // systems and shouldn't be swept into the mutant-breach gore task's total just because
        // they happen to be lying uncollected inside the checkpoint.
        int preExistingCount = CollectCountablePreExistingItems(includeSuspects: includeSuspectBodies && !useGorePrefabs);

        GameObject[] prefabPool = useGorePrefabs ? _goreJunkPrefabs : _trashPrefabs;

        int spawnCount = useGorePrefabs
            ? RollScaledSpawnCount(_minGoreSpawnCount, _maxGoreSpawnCount, amountScale)
            : RollScaledSpawnCount(_minSpawnCount, _maxSpawnCount, amountScale);
        for (int i = 0; i < spawnCount; i++)
            SpawnSingleItem(prefabPool, spawnBloodDecal: useGorePrefabs);

        // Total = actually spawned (may be less than spawnCount on error) + pre-existing.
        _totalCount.Value = _spawnedItems.Count + preExistingCount;
        SetTaskRequired(_countedExistingItems, true);

        UpdateThreatLevel();

        JunkItem.OnAnyJunkItemCollected          += OnJunkItemCollected;
        DumpsterInteractable.OnTrashBagDeposited += OnTrashBagDeposited;

        // Flip the active flag — OnIsActiveChanged fires on all clients (and late joiners
        // read the initial value in OnNetworkSpawn) to register this task in TaskRegistry.
        _isActive.Value = true;

        // Explicitly re-register on every client rather than relying solely on
        // _isActive's OnValueChanged — if the task was already active from a prior
        // trigger this cycle (e.g. left active across a day rollover), the NetworkVariable
        // write above is a no-op and OnIsActiveChanged never fires, silently dropping the
        // task from the HUD even though new items (e.g. Day 3's gore) were just spawned.
        RegisterInTaskRegistryClientRpc();

        // See CleanupTaskGating — only mandatory (Day 1) trash/gore blocks clock-out. Day 2+
        // runs still spawn, still show on the compass, and still feed Checkpoint Integrity, but
        // no longer gate the timecard machine.
        if (CleanupTaskGating.IsMandatoryDay)
            ShiftManager.Instance?.RegisterPendingDailyTask(this);

        Debug.Log($"[TakeOutTrashTask] Task triggered ({(useGorePrefabs ? "gore" : "trash")} pool) — " +
                  $"spawned {_spawnedItems.Count}, pre-existing {preExistingCount}, total {_totalCount.Value}.");
    }

    /// <summary>
    /// Tutorial-only helper: turns on the persistent outline highlight for every currently
    /// active, actually-collectible <see cref="JunkItem"/> (freshly spawned or pre-existing,
    /// e.g. the soldier body) on every client. Intended to be called once, right after
    /// <see cref="TriggerTask"/>, so the player can immediately spot every piece of trash/gore.
    /// Does not affect later/other triggers of this same shared task instance — callers must
    /// invoke this explicitly. Server-only.
    /// </summary>
    /// <param name="includeSuspects">
    /// When false, skips every JunkItem attached to a <see cref="SuspectCharacter"/> (e.g. the
    /// Day 1 soldier body, or Vlad) entirely — used for the mutant-breach gore highlight, since
    /// those NPCs' bodies belong to their own separate tasks/systems and shouldn't be swept
    /// into a highlight pass meant only for mutant gore/corpses.
    /// </param>
    public void HighlightAllItemsForTutorial(bool includeSuspects = true)
    {
        if (!IsServer) return;

        var junkItems = FindObjectsByType<JunkItem>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (JunkItem junk in junkItems)
        {
            if (!IsCountablePreExistingJunkItem(junk, includeSuspects))
                continue;

            NetworkObject netObj = junk.NetworkObject;
            if (netObj != null && netObj.IsSpawned)
                junk.SetTutorialHighlight(true);
        }
    }

    /// <summary>
    /// Resolves the checkpoint cleanup region, falling back to
    /// <see cref="CheckpointCleanupArea.Instance"/> when the Inspector reference is unassigned.
    /// Resolved lazily rather than in Awake because component Awake order isn't guaranteed.
    /// </summary>
    private CheckpointCleanupArea CleanupArea
    {
        get
        {
            if (_cleanupArea == null)
                _cleanupArea = CheckpointCleanupArea.Instance;

            return _cleanupArea;
        }
    }

    /// <summary>
    /// THE authoritative "does this position count toward checkpoint cleanup?" test — used by
    /// every external system that spawns something scorable (gore chunks and corpses from a killed
    /// <see cref="MutantEnemy"/>, blood splatters, stray junk) to decide whether it should be
    /// added to this task's total and factored into the Checkpoint Integrity Score, or left as
    /// purely cosmetic, uncounted debris.
    ///
    /// Delegates to the <see cref="CheckpointCleanupArea"/> — a compound collider region tracing
    /// the inside of the fence — and only falls back to the <see cref="_spawnZones"/> when no such
    /// area exists in the scene. The zones are a poor stand-in for this: they describe where the
    /// task RANDOMLY PLACES items, so they are deliberately tight and flat and cover far less
    /// ground than the fenced checkpoint the player perceives. Using them as the countability test
    /// is what made bodies that died well inside the fence — but a few metres off a spawn zone —
    /// silently stop counting.
    ///
    /// Note this answers "does it COUNT", not "can it be picked up". Interactability is no longer
    /// gated on it: see <see cref="_pendingBonusCollected"/> and
    /// <c>MutantEnemy.EnableCorpseJunkPickupAfterSettle</c>.
    /// </summary>
    public bool CountsTowardCleanup(Vector3 worldPosition)
    {
        CheckpointCleanupArea area = CleanupArea;

        if (area != null && area.HasRegions)
            return area.Contains(worldPosition);

        return IsPositionInSpawnZones(worldPosition);
    }

    /// <summary>
    /// Returns true when <paramref name="worldPosition"/> falls within any of this task's
    /// configured item-placement <see cref="SpawnZone"/>s. This is the literal spawn footprint —
    /// for "does this count toward cleanup", use <see cref="CountsTowardCleanup"/> instead, which
    /// only falls back to this when no <see cref="CheckpointCleanupArea"/> is present.
    /// </summary>
    public bool IsPositionInSpawnZones(Vector3 worldPosition)
    {
        if (_spawnZones == null)
            return false;

        foreach (SpawnZone zone in _spawnZones)
        {
            if (zone != null && zone.Contains(worldPosition))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns true when <paramref name="junk"/> should count toward this task's pre-existing
    /// scene sweep (<see cref="ActivateForExistingItems"/>/<see cref="TriggerTask"/>). Filters
    /// out three false-positive cases that previously inflated the task's denominator:
    ///
    /// 1. Mutant bodies/gore that landed (or later rolled/settled) outside the
    ///    <see cref="CheckpointCleanupArea"/> — dynamically-spawned gore already excludes these via
    ///    <see cref="UnregisterExternalJunkItem"/>, but that unregister only removes tracking;
    ///    the JunkItem component stays enabled on an active GameObject, so a later blanket
    ///    scan would otherwise sweep it back in. Checked via <see cref="CountsTowardCleanup"/>.
    ///    This is now the ONLY thing keeping an out-of-region corpse out of the denominator —
    ///    such corpses are deliberately left enabled and collectible (see
    ///    <c>MutantEnemy.EnableCorpseJunkPickupAfterSettle</c>), they simply don't count.
    /// 2. Living <see cref="SuspectCharacter"/>s. JunkItem components pre-attached to a suspect
    ///    start non-collectible and are Unity-'enabled' the whole time the suspect is alive
    ///    (see <see cref="JunkItem"/>'s class doc) — only <see cref="JunkItem.IsCollectible"/>
    ///    flips true once <see cref="SuspectCharacter.EnableJunkPickup"/> runs on death. Skip
    ///    any JunkItem still attached to a live suspect so alive characters are never counted.
    /// 3. Any JunkItem that isn't currently collectible — e.g. a gore chunk that was never activated
    ///    as collectible junk. Delegated to <see cref="JunkItem.CanBeCollected"/>, the same predicate
    ///    that drives interactability and the findability glow, so the sweep can never count something
    ///    the player can't touch.
    /// </summary>
    /// <param name="includeSuspects">
    /// When false, any JunkItem attached to a <see cref="SuspectCharacter"/> is excluded
    /// entirely, regardless of collectibility — used by the mutant-breach gore task/highlight
    /// so NPC bodies (e.g. the Day 1 soldier, Vlad) — tracked by their own separate systems —
    /// are never swept into a count/highlight meant only for mutant gore/corpses.
    /// </param>
    private bool IsCountablePreExistingJunkItem(JunkItem junk, bool includeSuspects = true)
    {
        if (junk == null)
            return false;

        if (!includeSuspects && junk.GetComponent<SuspectCharacter>() != null && !IsCombatGuardCorpse(junk))
            return false;

        // Covers activeInHierarchy, the suspect-only IsCollectible rule (a suspect's own Unity
        // 'enabled' flag is deliberately never toggled — see JunkItem's class doc), and the plain
        // 'enabled' rule for everything else. Zone membership is tested separately below.
        if (!junk.CanBeCollected)
            return false;

        return CountsTowardCleanup(junk.transform.position);
    }

    /// <summary>
    /// True for a guard soldier killed by mutants (<see cref="SoldierMutantResponder.IsCombatCorpse"/>).
    /// Unlike scripted NPC bodies (Day 1 Soldier, Vlad), these corpses are ordinary checkpoint gore
    /// and are counted by gore-only sweeps too.
    /// </summary>
    private static bool IsCombatGuardCorpse(JunkItem junk)
    {
        foreach (SoldierMutantResponder responder in junk.GetComponents<SoldierMutantResponder>())
        {
            if (responder.IsCombatCorpse)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Rebuilds <see cref="_countedExistingItems"/> from every <see cref="JunkItem"/> already in
    /// the scene that passes <see cref="IsCountablePreExistingJunkItem"/>, and returns how many
    /// there were. Uses FindObjectsInactive.Include so disabled-component JunkItems on active
    /// GameObjects are found, then filters to those that are actually enabled, active in the
    /// hierarchy, inside the checkpoint cleanup region, and not still attached to a living suspect.
    ///
    /// Recording the identities (not just the count) is what lets
    /// <see cref="OnJunkItemCollected"/> distinguish a counted pickup from an uncounted bonus one.
    /// Server-only.
    /// </summary>
    private int CollectCountablePreExistingItems(bool includeSuspects)
    {
        _countedExistingItems.Clear();

        var existingJunk = FindObjectsByType<JunkItem>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (JunkItem j in existingJunk)
        {
            if (!IsCountablePreExistingJunkItem(j, includeSuspects))
                continue;

            NetworkObject netObj = j.NetworkObject;
            if (netObj != null && !_countedExistingItems.Contains(netObj))
                _countedExistingItems.Add(netObj);
        }

        return _countedExistingItems.Count;
    }

    /// <summary>
    /// True when <paramref name="netObj"/> is part of this run's counted total — either an item
    /// this task spawned/registered (<see cref="_spawnedItems"/>) or a pre-existing scene item
    /// swept in by <see cref="CollectCountablePreExistingItems"/>. Anything else that gets
    /// collected is an out-of-region bonus pickup (see <see cref="_pendingBonusCollected"/>).
    /// </summary>
    private bool IsCountedItem(NetworkObject netObj)
    {
        return netObj != null
            && (_spawnedItems.Contains(netObj) || _countedExistingItems.Contains(netObj));
    }

    /// <summary>
    /// Replicates task ownership onto the supplied junk so presentation follows the same server
    /// authority as task scoring. This never changes whether an item can be bagged.
    /// </summary>
    private static void SetTaskRequired(IEnumerable<NetworkObject> items, bool required)
    {
        foreach (NetworkObject netObj in items)
        {
            if (netObj != null && netObj.TryGetComponent(out JunkItem junk))
                junk.SetTaskRequired(required);
        }
    }

    /// <summary>
    /// Registers an externally-spawned <see cref="JunkItem"/>'s NetworkObject with this task
    /// Only items currently inside the <see cref="CheckpointCleanupArea"/> are registered. Items
    /// outside it remain fully baggable but cannot affect this task's required total or progress.
    ///
    /// If the task is already active, the item is added to the tracked list and the total
    /// count is incremented immediately. If no trash task is currently running, this call
    /// dynamically starts one via <see cref="ActivateForExistingItems"/> — since the caller
    /// already enabled/spawned <paramref name="netObj"/> before calling this, it (plus any
    /// other junk already active in the scene) is swept up into the freshly-activated task
    /// rather than being silently dropped. Server-only.
    /// </summary>
    public void RegisterExternalJunkItem(NetworkObject netObj)
    {
        if (!IsServer || netObj == null)
            return;

        if (IsCountedItem(netObj))
            return;

        if (!CountsTowardCleanup(netObj.transform.position))
        {
            Debug.Log($"[TakeOutTrashTask] External junk item '{netObj.name}' is outside the " +
                      "checkpoint cleanup area — left collectible but excluded from task scoring.");
            return;
        }

        if (!_taskActive)
        {
            // No active trash task — dynamically trigger one for whatever junk is already
            // active in the scene, which by now includes netObj itself. Scripted suspect NPC
            // bodies (e.g. the Day 1 soldier, Vlad) are excluded from the sweep, but netObj is
            // always included — it already passed the region test above (e.g. a guard corpse).
            ActivateForExistingItems(includeSuspects: false, alwaysInclude: netObj);
            return;
        }

        _spawnedItems.Add(netObj);
        if (netObj.TryGetComponent(out JunkItem junk))
            junk.SetTaskRequired(true);
        _totalCount.Value++;
        UpdateThreatLevel();
    }

    /// <summary>
    /// Removes an item from this task's total when it leaves the
    /// <see cref="CheckpointCleanupArea"/>. The item remains fully collectible; it is simply no
    /// longer required by or credited toward this cleanup task. No-op if the item was never tracked
    /// (e.g. it spawned outside the region or was already collected). Server-only.
    /// </summary>
    public void UnregisterExternalJunkItem(NetworkObject netObj)
    {
        if (!IsServer || netObj == null) return;

        // Non-short-circuiting '|' so the item is removed from BOTH tracking lists.
        bool wasTracked = _spawnedItems.Remove(netObj) | _countedExistingItems.Remove(netObj);
        if (!wasTracked) return;

        if (netObj.TryGetComponent(out JunkItem junk))
        {
            junk.SetTaskRequired(false);
            junk.SetTutorialHighlight(false);
        }

        _totalCount.Value = Mathf.Max(_depositedCount.Value, _totalCount.Value - 1);
        UpdateThreatLevel();

        Debug.Log($"[TakeOutTrashTask] External junk item is outside the checkpoint — " +
                  $"unregistered from task scoring. New total {_totalCount.Value}.");

        if (_taskActive && _depositedCount.Value >= _totalCount.Value)
            CompleteTask();
    }

    // ── Private ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Credits a tracked item that was destroyed by fire instead of being bagged (see
    /// <see cref="JunkItem.BurnAwayServer"/>). A burned item never reaches a dumpster, so it is
    /// counted as disposed immediately: removed from tracking and +1 deposited, with the same
    /// success cue / completion path as a bag deposit. Items not required by this run (outside
    /// the checkpoint, or no active task) are simply ignored — burning them is allowed but never
    /// moves the objective. Must be called BEFORE the item is despawned. Server-only.
    /// </summary>
    public void CreditBurnedJunkItem(NetworkObject netObj)
    {
        if (!IsServer || netObj == null || !_taskActive)
            return;

        // Non-short-circuiting '|' so the item is removed from BOTH tracking lists.
        bool wasTracked = _spawnedItems.Remove(netObj) | _countedExistingItems.Remove(netObj);
        _itemPlacements.Remove(netObj);
        if (!wasTracked)
            return;

        if (netObj.TryGetComponent(out JunkItem junk))
        {
            junk.SetTaskRequired(false);
            junk.SetTutorialHighlight(false);
        }

        int previousDeposited = _depositedCount.Value;
        _depositedCount.Value = Mathf.Min(_depositedCount.Value + 1, _totalCount.Value);
        UpdateThreatLevel();

        Debug.Log($"[TakeOutTrashTask] Task item '{netObj.name}' burned away — " +
                  $"{_depositedCount.Value}/{_totalCount.Value}");

        if (_depositedCount.Value > previousDeposited)
            PlayItemSuccessSfxClientRpc(_depositedCount.Value >= _totalCount.Value);

        if (_depositedCount.Value >= _totalCount.Value)
            CompleteTask();
    }

    /// <summary>
    /// Called on the server when a TrashBag is deposited in a dumpster.
    /// Increments the deposited count by the number of junk items the bag contained.
    /// When all items are deposited, fires <see cref="OnAllItemsDeposited"/> and removes
    /// the task from the HUD on all clients.
    ///
    /// Out-of-region pickups are removed from the bag normally, but are excluded from objective
    /// progress. <see cref="_pendingBonusCollected"/> identifies them so a mixed bag credits only
    /// the items that were part of this task's in-zone total.
    /// </summary>
    private void OnTrashBagDeposited(int junkCount)
    {
        // Drop anything that has ended up outside the checkpoint before evaluating completion, so a
        // stranded piece can never hold the objective at e.g. 12/13 (see ReconcileOutOfYardItems).
        ReconcileOutOfYardItems();

        int uncounted = Mathf.Clamp(_pendingBonusCollected, 0, junkCount);
        _pendingBonusCollected -= uncounted;
        int counted = junkCount - uncounted;

        int previousDeposited = _depositedCount.Value;
        _depositedCount.Value = Mathf.Min(_depositedCount.Value + counted, _totalCount.Value);
        Debug.Log($"[TakeOutTrashTask] {junkCount} item(s) deposited ({counted} task item(s), " +
                  $"{uncounted} outside the checkpoint). Total deposited: " +
                  $"{_depositedCount.Value}/{_totalCount.Value}");

        // One cue per deposit that actually advanced the task (a bag is the unit of work here).
        if (_depositedCount.Value > previousDeposited)
            PlayItemSuccessSfxClientRpc(_depositedCount.Value >= _totalCount.Value);

        if (_depositedCount.Value < _totalCount.Value) return;

        CompleteTask();
    }

    /// <summary>
    /// Marks the task complete: stops listening for further collection/deposit events, awards
    /// coupons, and removes the task from the HUD on all clients. Shared by
    /// <see cref="OnTrashBagDeposited"/> (every item deposited) and
    /// <see cref="UnregisterExternalJunkItem"/> (the last outstanding item turned out to be
    /// untrackable, e.g. gore that rolled outside the yard). No-op if the task isn't active.
    /// </summary>
    private void CompleteTask()
    {
        if (!_taskActive) return;

        _taskActive = false;
        _pendingBonusCollected = 0;
        SetTaskRequired(_spawnedItems, false);
        SetTaskRequired(_countedExistingItems, false);
        _countedExistingItems.Clear();
        JunkItem.OnAnyJunkItemCollected          -= OnJunkItemCollected;
        DumpsterInteractable.OnTrashBagDeposited -= OnTrashBagDeposited;

        Debug.Log("[TakeOutTrashTask] All items deposited — task complete.");
        // Tasks no longer pay coupons — players are only paid for processing suspects (see SuspectController.PayOutResults).
        // ATM.Instance?.SpawnCoupons(_couponReward);

        // Flip the active flag — OnIsActiveChanged fires on all clients to remove the task.
        _isActive.Value = false;

        // Broadcast completion to every client, not just wherever this ServerRpc-triggered
        // code happens to run (the server/host process). Day_01 subscribes to these events
        // per-client to gate the shared TutorialObjectiveList; previously OnAllItemsDeposited/
        // OnDailyTaskCompleted only ever fired locally on the server, so remote (non-host)
        // clients never received them.
        NotifyTaskCompletedClientRpc();
    }

    [ClientRpc]
    private void NotifyTaskCompletedClientRpc()
    {
        OnAllItemsDeposited?.Invoke();
        OnDailyTaskCompleted?.Invoke();
    }

    /// <summary>Per-item success cue on every client; see <see cref="TaskSuccessCue.PlayCleanupItemCue"/>.</summary>
    [ClientRpc]
    private void PlayItemSuccessSfxClientRpc(bool completesTask) =>
        TaskSuccessCue.PlayCleanupItemCue(this, _itemSuccessSfxClip, _itemSuccessSfxVolume, completesTask);

    /// <summary>
    /// Explicitly (re-)adds this task to <see cref="TaskRegistry"/> on every client. Called
    /// right after every trigger, independent of <see cref="_isActive"/>'s OnValueChanged —
    /// that callback only fires on an actual value transition, so re-triggering the task
    /// while it was already active (e.g. gore spawned on Day 3 on top of an unfinished prior
    /// day's trash) would otherwise leave the task silently missing from the HUD even though
    /// new items were spawned into the world.
    /// </summary>
    [ClientRpc]
    private void RegisterInTaskRegistryClientRpc()
    {
        TaskRegistry.Instance?.AddThreat(this);
    }

    /// <summary>
    /// Fires on the server each time any <see cref="JunkItem"/> is collected into a bag.
    /// Classifies the pickup: an item that belongs to this run's counted total is simply pruned
    /// from tracking, while anything else is an out-of-region bonus pickup (a mutant corpse or
    /// gore chunk from beyond the fence) and is banked in <see cref="_pendingBonusCollected"/> so
    /// <see cref="OnTrashBagDeposited"/> can credit it without moving the goalpost.
    /// </summary>
    private void OnJunkItemCollected(JunkItem junk)
    {
        if (!IsServer) return;

        NetworkObject netObj = junk != null ? junk.NetworkObject : null;
        bool wasCounted = IsCountedItem(netObj);

        if (!wasCounted)
            _pendingBonusCollected++;
        else
        {
            // Drop it from tracking explicitly: a counted item whose JunkItem has
            // _destroyOnCollect = false (e.g. a reusable guard corpse, or a dead player's corpse
            // that is hidden rather than despawned while its owner is still spectating from it)
            // stays spawned after collection, so PruneCollectedItems' IsSpawned sweep would never
            // remove it and a later re-collection of the same object would be double-counted.
            _countedExistingItems.Remove(netObj);
            _spawnedItems.Remove(netObj);
        }

        PruneCollectedItems();
        UpdateThreatLevel();

        Debug.Log($"[TakeOutTrashTask] Item collected into bag " +
                  $"({(wasCounted ? "counted" : "bonus — outside the checkpoint")}) — " +
                  $"remaining tracked items: {_spawnedItems.Count}");
    }

    private void SpawnSingleItem(GameObject[] prefabPool, bool spawnBloodDecal)
    {
        if (prefabPool == null || prefabPool.Length == 0)
        {
            Debug.LogError("[TakeOutTrashTask] Prefab pool is empty or not assigned.");
            return;
        }

        int prefabIndex = Random.Range(0, prefabPool.Length);
        GameObject prefab = prefabPool[prefabIndex];
        if (prefab == null) return;

        Vector3    spawnPos = GetRandomSpawnPosition(out Vector3 groundNormal);
        Quaternion spawnRot = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

        GameObject    itemGo = Instantiate(prefab, spawnPos, spawnRot);
        NetworkObject netObj = itemGo.GetComponent<NetworkObject>();

        if (netObj == null)
        {
            Debug.LogError("[TakeOutTrashTask] Trash prefab is missing a NetworkObject component.");
            Destroy(itemGo);
            return;
        }

        netObj.Spawn(destroyWithScene: true);
        _spawnedItems.Add(netObj);
        if (itemGo.TryGetComponent(out JunkItem junk))
            junk.SetTaskRequired(true);
        _itemPlacements[netObj] = new WorldObjectPlacementSaveData
        {
            PrefabIndex = prefabIndex,
            Position = spawnPos,
            RotationEuler = spawnRot.eulerAngles,
            LocalScale = itemGo.transform.localScale
        };

        if (spawnBloodDecal)
        {
            SpawnBloodDecal(spawnPos, groundNormal);
            BeginGoreSettleWatchdog(itemGo, spawnPos);
        }
    }

    /// <summary>
    /// Starts the server-side settle watchdog for a freshly-spawned gore/body-part item (see
    /// <see cref="SpawnSingleItem"/>'s <c>spawnBloodDecal</c>/useGorePrefabs path).
    ///
    /// Deliberately does NOT add a <see cref="GoreKinematicSettler"/>: that helper is documented
    /// as cosmetic/local-only and explicitly not for networked gore, because a networked gore
    /// piece's kinematic state is owned by Netcode's <c>NetworkRigidbody</c>
    /// (AutoUpdateKinematicState keeps every non-authority copy kinematic and transform-driven).
    /// Adding it here previously froze the piece on the server alone while every client kept
    /// simulating its own Rigidbody forever — with no NetworkTransform on the prefabs at the
    /// time, each peer's copy settled somewhere different, so a piece visible to one player was
    /// under the floor or behind a prop for another. The prefabs now carry NetworkTransform +
    /// NetworkRigidbody, so the server's simulation is the only one that counts and every client
    /// receives the same resting pose.
    /// </summary>
    private void BeginGoreSettleWatchdog(GameObject piece, Vector3 spawnPos)
    {
        NetworkObject netObj = piece.GetComponent<NetworkObject>();
        if (netObj == null) return;

        Rigidbody rb = piece.GetComponent<Rigidbody>();
        if (rb == null)
        {
            Debug.LogWarning($"[TakeOutTrashTask] Gore prefab '{piece.name}' has no Rigidbody — it " +
                             "cannot settle or be watchdogged. Add a Rigidbody (plus NetworkTransform " +
                             "and NetworkRigidbody) to the prefab root.");
            return;
        }

        // The server is the authority, so it is the peer that actually simulates the drop.
        rb.isKinematic = false;

        // Gore spawns only _spawnHeightOffset above the ground, too slow to auto-wake the
        // ragdoll, so ragdoll it explicitly and let it slump instead of standing stiff.
        if (piece.TryGetComponent(out KickablePhysicsBody kickable))
            kickable.DropFreshSpawnServer(_goreSpawnToppleSpeed);

        StartCoroutine(MonitorGoreJunkItem(netObj, rb, spawnPos.y - _goreMaxFallDistance));
    }

    /// <summary>
    /// Server-only watchdog for a networked gore <see cref="JunkItem"/> spawned by this task.
    /// Mirrors <c>MutantEnemy.MonitorGoreJunkItem</c>, which this task previously lacked entirely —
    /// the missing guard is why a gore run could strand the objective at e.g. 12/13 forever: a
    /// piece that tunnelled through the yard floor or rolled outside every
    /// <see cref="SpawnZone"/> stayed permanently required, and <see cref="CompleteTask"/> only
    /// fires once <c>_depositedCount >= _totalCount</c>.
    ///
    /// Every frame: if the piece has fallen below <paramref name="minY"/> it is unregistered from
    /// the task and despawned outright, so it can never be both required and unreachable. Once
    /// its Rigidbody settles (or <see cref="_goreSettleTimeout"/> elapses), a piece resting
    /// outside the <see cref="CheckpointCleanupArea"/> is unregistered from the task total but
    /// remains collectible but loses its objective highlight and compass marker. It is switched to kinematic because it is no longer
    /// task-scored; a piece that settles inside the region stays dynamic and tracked. No-op once the
    /// item is collected (despawned) before either check fires.
    /// </summary>
    private IEnumerator MonitorGoreJunkItem(NetworkObject netObj, Rigidbody rb, float minY)
    {
        float elapsed = 0f;
        bool settled = false;

        while (true)
        {
            if (netObj == null || !netObj.IsSpawned)
                yield break;

            if (netObj.transform.position.y < minY)
            {
                Debug.LogWarning($"[TakeOutTrashTask] Gore item '{netObj.name}' fell out of the world — " +
                                 "unregistering and despawning it so it can't block task completion.");
                UnregisterExternalJunkItem(netObj);
                netObj.Despawn(destroy: true);
                yield break;
            }

            if (rb == null || rb.IsSleeping() || elapsed >= _goreSettleTimeout)
            {
                settled = true;
            }
            else
            {
                elapsed += Time.deltaTime;
            }

            if (settled)
                break;

            yield return null;
        }

        if (netObj == null || !netObj.IsSpawned)
            yield break;

        if (CountsTowardCleanup(netObj.transform.position))
            yield break;

        UnregisterExternalJunkItem(netObj);

        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }
    }

    /// <summary>
    /// Safety net for gore/junk that left the checkpoint AFTER its
    /// <see cref="MonitorGoreJunkItem"/> settle check already passed — e.g. a piece a player kicked
    /// over the fence, a body dragged out of the gate, or one that was stranded by an older build
    /// that shipped without the watchdog. Any tracked item that is still spawned but now resting
    /// outside the <see cref="CheckpointCleanupArea"/> is unregistered so it stops being required.
    ///
    /// Deliberately ignores items that are null/despawned: a collected item is despawned and its
    /// contribution is already accounted for by the bag's deposit count, so decrementing
    /// <see cref="_totalCount"/> for it would double-count and complete the task early.
    /// Server-only.
    /// </summary>
    private void ReconcileOutOfYardItems()
    {
        if (!IsServer) return;

        // Snapshot both lists: UnregisterExternalJunkItem mutates them.
        var tracked = new List<NetworkObject>(_spawnedItems);
        tracked.AddRange(_countedExistingItems);

        foreach (NetworkObject netObj in tracked)
        {
            if (netObj == null || !netObj.IsSpawned)
                continue;

            if (CountsTowardCleanup(netObj.transform.position))
                continue;

            Debug.LogWarning($"[TakeOutTrashTask] Tracked item '{netObj.name}' is resting outside " +
                             "the checkpoint — unregistering it so it can't block task completion.");
            UnregisterExternalJunkItem(netObj);
        }
    }

    /// <summary>
    /// Spawns a random blood decal from <see cref="_bloodDecalPrefabs"/> at <paramref name="position"/>,
    /// oriented so its forward axis faces down into the ground surface described by
    /// <paramref name="groundNormal"/>. No-op when no decal prefabs are assigned. Server-only.
    ///
    /// Hands the spawned decal to <see cref="CleanBloodTask"/>, which treats it as cosmetic
    /// (mop-able, never counted toward any task or Checkpoint Integrity).
    /// </summary>
    private void SpawnBloodDecal(Vector3 position, Vector3 groundNormal)
    {
        if (_bloodDecalPrefabs == null || _bloodDecalPrefabs.Length == 0)
            return;

        int prefabIndex = Random.Range(0, _bloodDecalPrefabs.Length);
        GameObject prefab = _bloodDecalPrefabs[prefabIndex];
        if (prefab == null) return;

        // TODO: BloodDecalUtility.GetGroundDecalRotation(groundNormal) was producing incorrect
        // orientations on landing; forcing identity rotation for now until that's fixed.
        Quaternion rotation = Quaternion.identity;
        GameObject   decalGo = Instantiate(prefab, position, rotation);
        NetworkObject netObj = decalGo.GetComponent<NetworkObject>();

        if (netObj == null)
        {
            Debug.LogError("[TakeOutTrashTask] Blood decal prefab is missing a NetworkObject component.");
            Destroy(decalGo);
            return;
        }

        netObj.Spawn(destroyWithScene: true);
        _spawnedDecals.Add(netObj);
        _decalPlacements[netObj] = new WorldObjectPlacementSaveData
        {
            PrefabIndex = prefabIndex,
            Position = position,
            RotationEuler = rotation.eulerAngles,
            LocalScale = decalGo.transform.localScale
        };

        // CleanBloodTask claims the scrub callback (blood is cosmetic and never counted).
        CleanBloodTask.Instance?.RegisterBloodSplatter(netObj);

        SpawnBloodParticleClientRpc(position, rotation);
    }

    /// <summary>
    /// Spawns <see cref="_bloodParticlePrefab"/> on every client at the same position/rotation as
    /// a just-spawned blood-splatter decal (see <see cref="SpawnBloodDecal"/>), so the cosmetic
    /// spray effect appears everywhere the networked decal does. No-op when
    /// <see cref="_bloodParticlePrefab"/> is unassigned.
    /// </summary>
    [ClientRpc]
    private void SpawnBloodParticleClientRpc(Vector3 position, Quaternion rotation)
    {
        BloodDecalUtility.SpawnAlignedParticle(_bloodParticlePrefab, position, rotation, _bloodParticleLifetime);
    }

    private void SpawnSavedItem(WorldObjectPlacementSaveData placement, bool useGorePrefabs)
    {
        GameObject[] pool = useGorePrefabs ? _goreJunkPrefabs : _trashPrefabs;
        if (placement == null || pool == null || placement.PrefabIndex < 0 || placement.PrefabIndex >= pool.Length)
            return;

        GameObject prefab = pool[placement.PrefabIndex];
        if (prefab == null) return;

        GameObject go = Instantiate(prefab, placement.Position, Quaternion.Euler(placement.RotationEuler));
        go.transform.localScale = placement.LocalScale;
        NetworkObject netObj = go.GetComponent<NetworkObject>();
        if (netObj == null)
        {
            Destroy(go);
            return;
        }

        netObj.Spawn(destroyWithScene: true);
        _spawnedItems.Add(netObj);
        if (_taskActive && go.TryGetComponent(out JunkItem junk))
            junk.SetTaskRequired(true);
        _itemPlacements[netObj] = placement;
        if (useGorePrefabs)
            BeginGoreSettleWatchdog(go, placement.Position);
    }

    private void SpawnSavedBloodDecal(WorldObjectPlacementSaveData placement)
    {
        if (placement == null || _bloodDecalPrefabs == null || placement.PrefabIndex < 0 ||
            placement.PrefabIndex >= _bloodDecalPrefabs.Length)
            return;

        GameObject prefab = _bloodDecalPrefabs[placement.PrefabIndex];
        if (prefab == null) return;

        GameObject go = Instantiate(prefab, placement.Position, Quaternion.Euler(placement.RotationEuler));
        go.transform.localScale = placement.LocalScale;
        NetworkObject netObj = go.GetComponent<NetworkObject>();
        if (netObj == null)
        {
            Destroy(go);
            return;
        }

        netObj.Spawn(destroyWithScene: true);
        GraffitiInteractable scrub = go.GetComponent<GraffitiInteractable>();
        if (scrub != null)
            scrub.RestoreScrubProgress(placement.ScrubProgress);
        _spawnedDecals.Add(netObj);
        _decalPlacements[netObj] = placement;
        CleanBloodTask.Instance?.RegisterBloodSplatter(netObj);
    }

    private void PruneCollectedItems()
    {
        _spawnedItems.RemoveAll(n => n == null || !n.IsSpawned);
        _countedExistingItems.RemoveAll(n => n == null || !n.IsSpawned);
    }

    private void UpdateThreatLevel()
    {
        int total = _totalCount.Value > 0 ? _totalCount.Value : (_minSpawnCount + _maxSpawnCount) / 2;
        _networkThreatLevel.Value = total > 0
            ? (float)_spawnedItems.Count / total
            : 0f;
    }

    private void DespawnExistingItems()
    {
        foreach (NetworkObject netObj in _spawnedItems)
        {
            if (netObj != null && netObj.IsSpawned)
                netObj.Despawn(destroy: true);
        }
        _spawnedItems.Clear();
        _itemPlacements.Clear();

        foreach (NetworkObject netObj in _spawnedDecals)
        {
            // Tell the mop task first so it doesn't keep requiring blood that no longer exists.
            CleanBloodTask.Instance?.UnregisterBloodSplatter(netObj);

            if (netObj != null && netObj.IsSpawned)
                netObj.Despawn(destroy: true);
        }
        _spawnedDecals.Clear();
        _decalPlacements.Clear();

        _networkThreatLevel.Value = 0f;
    }

    private Vector3 GetRandomSpawnPosition() => GetRandomSpawnPosition(out _);

    private Vector3 GetRandomSpawnPosition(out Vector3 groundNormal)
    {
        groundNormal = Vector3.up;

        if (_spawnZones == null || _spawnZones.Length == 0)
        {
            Debug.LogWarning("[TakeOutTrashTask] No spawn zones assigned — spawning at origin.");
            return Vector3.zero;
        }

        SpawnZone zone = _spawnZones[Random.Range(0, _spawnZones.Length)];

        if (zone == null)
        {
            Debug.LogWarning("[TakeOutTrashTask] A spawn zone is null — spawning at origin.");
            return Vector3.zero;
        }

        Vector3 castOrigin = zone.GetRandomPosition() + Vector3.up * 5f;

        if (Physics.Raycast(castOrigin, Vector3.down, out RaycastHit hit, 20f, _groundLayer, QueryTriggerInteraction.Ignore))
        {
            groundNormal = hit.normal;
            return hit.point + Vector3.up * _spawnHeightOffset;
        }

        return new Vector3(castOrigin.x, zone.transform.position.y + _spawnHeightOffset, castOrigin.z);
    }
}
