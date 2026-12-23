using System;
using System.Collections;
using System.Collections.Generic;
using GoodCopBadCop.Population;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Master campaign orchestrator. Owns:
/// - Which day is active (server-authoritative via NetworkVariable)
/// - Activating / deactivating the correct per-day DayBase child GameObject
/// - Injecting the day's SuspectSet into DailySuspectManager
/// - Firing tutorial step events for MegaphoneDialogueManager to handle
/// - Surfacing the door-lock flag to ShiftManager at shift start
/// - Persisting CurrentDay to SaveDataManager
///
/// Per-day configuration (suspects, door lock, tutorial steps) lives directly on
/// each day's DayBase subclass component — no ScriptableObject required.
/// </summary>
public class CampaignManager : NetworkBehaviour
{
    public static CampaignManager Instance;

    private readonly NetworkVariable<int> _networkCurrentDay = new NetworkVariable<int>(
        1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private int _currentDay = 1;
    private WorkdaySaveState _pendingWorkdayRestore;
    public bool HasPendingWorkdayRestore => _pendingWorkdayRestore != null;

    /// <summary>The current 1-based day number.</summary>
    public int CurrentDay => _currentDay;

    /// <summary>The active day's DayBase component.</summary>
    public DayBase ActiveDay { get; private set; }

    /// <summary>
    /// True when the active day has <see cref="DayBase.LockDoorDuringShift"/> set.
    /// ShiftManager reads this at shift start to decide whether to fire OnDoorLock.
    /// </summary>
    public bool IsDoorLockedForShift => ActiveDay != null && ActiveDay.LockDoorDuringShift;

    /// <summary>
    /// Fired when CampaignManager needs a tutorial step to run.
    /// MegaphoneDialogueManager subscribes here.
    /// </summary>
    public static event Action<TutorialStep> OnTutorialStepRequested;

    /// <summary>Fired after a new day is fully applied on all clients.</summary>
    public static event Action<int> OnDayChanged;

    /// <summary>Fired when the final day has been completed.</summary>
    public static event Action OnCampaignComplete;

    /// <summary>
    /// True once the campaign has been completed (no further days remain).
    /// Set on all clients via <see cref="NotifyCampaignCompleteClientRpc"/>.
    /// ShiftManager reads this in <c>InBetweenShiftSequence</c> to decide whether to
    /// restore player control or hand off to the thanks-for-playing screen.
    /// </summary>
    public bool IsCampaignComplete { get; private set; }

    private readonly Dictionary<int, DayBase> _days = new Dictionary<int, DayBase>();

    [VContainer.Inject] private IPopulationService populationService;

    /// <summary>
    /// When >= 0, overrides the destination day number in the next <see cref="AdvanceDay"/> call.
    /// Consumed and reset to -1 after a single use.
    /// Set by DebugConsole (F10) to queue the test day without interrupting the current shift.
    /// </summary>
    public static int DebugNextDayOverride = -1;

    // -------------------------------------------------------------------------
    // Unity Lifecycle
    // -------------------------------------------------------------------------

    private void Awake()
    {
        Instance = this;
        CollectDays();

        // Listen for the whole run, not just while a particular day is active — the player's
        // first-ever kill can happen on any day from Day 2 onward.
        SuspectController.OnFirstKillEver += OnFirstKillEver_ArmOcho;
    }

    public override void OnDestroy()
    {
        SuspectController.OnFirstKillEver -= OnFirstKillEver_ArmOcho;
        base.OnDestroy();
    }

    /// <summary>
    /// Fires once, the very first time the player ever kills a suspect (see
    /// <see cref="SuspectController.OnFirstKillEver"/>). Arms Ocho's booth encounter as the
    /// next suspect via <see cref="Day_02.ArmOchoBoothEncounter"/> — the day's scene references
    /// and scripted-suspect prefab live on that component regardless of which day is currently
    /// active, since <see cref="CollectDays"/> only deactivates each day's GameObject, not the
    /// component itself.
    /// </summary>
    private void OnFirstKillEver_ArmOcho()
    {
        SuspectController.OnFirstKillEver -= OnFirstKillEver_ArmOcho;

        if (!IsServer) return;

        if (_days.TryGetValue(2, out DayBase day2) && day2 is Day_02 day2Script)
        {
            day2Script.ArmOchoBoothEncounter();
        }
        else
        {
            Debug.LogWarning("[CampaignManager] OnFirstKillEver_ArmOcho: Day_02 instance not found — cannot arm Ocho booth encounter.");
        }
    }

    private void OnEnable()
    {
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnShiftEnd += OnShiftEnded;
    }

    private void OnDisable()
    {
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnShiftEnd -= OnShiftEnded;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _networkCurrentDay.OnValueChanged += OnNetworkDayChanged;
    }

    public override void OnNetworkDespawn()
    {
        _networkCurrentDay.OnValueChanged -= OnNetworkDayChanged;
    }

    // -------------------------------------------------------------------------
    // Initialisation
    // -------------------------------------------------------------------------

    private void CollectDays()
    {
        _days.Clear();

        foreach (Transform child in transform)
        {
            DayBase day = child.GetComponent<DayBase>();
            if (day == null) continue;

            if (_days.ContainsKey(day.DayNumber))
            {
                Debug.LogWarning($"[CampaignManager] Duplicate DayNumber {day.DayNumber} on '{child.name}' — skipping.");
                continue;
            }

            _days[day.DayNumber] = day;
            child.gameObject.SetActive(false);
        }

        Debug.Log($"[CampaignManager] Collected {_days.Count} day(s).");
    }

    // -------------------------------------------------------------------------
    // Public API

    /// <summary>Returns every collected day whose DayNumber is less than or equal to <paramref name="day"/>.</summary>
    public IEnumerable<DayBase> GetDaysUpTo(int day)
    {
        foreach (KeyValuePair<int, DayBase> pair in _days)
        {
            if (pair.Key <= day && pair.Value != null)
                yield return pair.Value;
        }
    }
    // -------------------------------------------------------------------------

    /// <summary>
    /// Returns the day component of type <typeparamref name="T"/> (e.g. <see cref="Day_01"/>),
    /// whether or not that day is currently active. Prefer this over a day's static
    /// <c>Instance</c> from outside that day: those are assigned in the day's <c>Awake</c>, which
    /// never runs when <see cref="CollectDays"/> deactivates the day's GameObject before it wakes
    /// (the normal case for any day other than the one being played — e.g. Day 1/Day 2 when a
    /// save is resumed on Day 3+). Serialized scene references on the returned component are
    /// valid either way.
    /// </summary>
    public T GetDay<T>() where T : DayBase
    {
        foreach (DayBase day in _days.Values)
        {
            if (day is T typed)
                return typed;
        }

        return null;
    }

    /// <summary>
    /// Entry point called by GameManager when the game starts.
    /// The server determines the current day from the active save slot and writes it to
    /// <see cref="_networkCurrentDay"/>. Non-server clients always read that authoritative
    /// value rather than their own potentially out-of-sync local save file.
    /// </summary>
    public void StartCampaign()
    {
        if (IsServer)
        {
            _currentDay = Mathf.Max(1, SaveDataManager.Instance.CurrentDay);
            _networkCurrentDay.Value = _currentDay;

            // Restore the coupon total from the active save slot. GlobalHostVariables.money is
            // a NetworkVariable that always starts at 0 on scene load, so without this the
            // player's persisted cash silently resets to 0 whenever a save file is loaded.
            GlobalHostVariables.Instance?.SetMoney(SaveDataManager.Instance.CurrentCash);

            // SuspectRunRecords reads the save in Start(), which runs when the scene loads — before
            // the menu selects the slot. Re-read now so quarantines/kills/infection from the
            // checkpoint are live before ApplyDay fires OnDayChanged (Quarantine Board refresh).
            SuspectRunRecords.Instance?.ReloadFromSave();
        }
        else
        {
            // Clients must never use local save data to determine the day in multiplayer:
            // each player's save file can be on a different day. Always use the server's
            // authoritative NetworkVariable value which is synchronized before this RPC fires.
            _currentDay = Mathf.Max(1, _networkCurrentDay.Value);
        }

        if (IsServer)
            TryEnsurePopulationInitialized();

        // Saves load from the start of a day, or from its Dusk checkpoint. Grab the snapshot before
        // activation so the freshly rolled task output can be replaced with the saved state.
        // Day 1's day-start always replays from the scene's authored state (which also guarantees
        // Vlad's tutorial runs from the top); only its Dusk checkpoint is restored.
        _pendingWorkdayRestore = IsServer && (_currentDay > 1 || SaveDataManager.Instance.IsResumingAtDusk(_currentDay))
            ? SaveDataManager.Instance?.GetDayStartWorkdayState(_currentDay)
            : null;

        ApplyDay(_currentDay);

        if (IsServer && _pendingWorkdayRestore != null)
            StartCoroutine(RestoreSavedWorkdayAfterDayBootstrap());

        Debug.Log($"[CampaignManager] Campaign started on Day {_currentDay}.");
    }

    private IEnumerator RestoreSavedWorkdayAfterDayBootstrap()
    {
        // Day activation and schedule handlers may perform their setup over one frame. Waiting
        // ensures their scene references are live; the shift manager then replaces any freshly
        // rolled dynamic task output with the persisted authoritative snapshot.
        yield return null;
        WorkdaySaveState state = _pendingWorkdayRestore;
        _pendingWorkdayRestore = null;
        ShiftManager.Instance?.RestoreWorkdaySaveState(state);
    }

    /// <summary>
    /// Jumps directly to the specified day number, bypassing normal progression.
    /// Server-only; propagates to clients via NetworkVariable.
    /// Intended for debug use only — sets the save slot's current day and immediately applies the target day.
    /// </summary>
    public void JumpToDay(int targetDay)
    {
        if (!IsServer)
        {
            Debug.LogWarning("[CampaignManager] JumpToDay must only be called on the server.");
            return;
        }

        if (!_days.ContainsKey(targetDay))
        {
            Debug.LogWarning($"[CampaignManager] JumpToDay: no DayBase found for Day {targetDay}.");
            return;
        }

        SaveDataManager.Instance.CurrentDay = targetDay;
        _networkCurrentDay.Value = targetDay;
        ApplyDay(targetDay);

        Debug.Log($"[CampaignManager] DEBUG — jumped to Day {targetDay}.");
    }

    /// <summary>
    /// Advances to the next campaign day. Server-only; propagates to clients via NetworkVariable.
    /// Call this after all shift tasks are complete or when transitioning between days.
    /// </summary>
    public void AdvanceDay()
    {
        if (!IsServer)
        {
            Debug.LogWarning("[CampaignManager] AdvanceDay must only be called on the server.");
            return;
        }

        Debug.Log($"[CampaignManager] AdvanceDay — _currentDay={_currentDay}, will advance to {_currentDay + 1}.\n{System.Environment.StackTrace}");

        int nextDay = _currentDay + 1;

        if (DebugNextDayOverride >= 0)
        {
            nextDay = DebugNextDayOverride;
            DebugNextDayOverride = -1;
            Debug.Log($"[CampaignManager] DEBUG — AdvanceDay redirected to Day {nextDay} via DebugNextDayOverride.");
        }

        if (!_days.ContainsKey(nextDay))
        {
            Debug.Log("[CampaignManager] Campaign complete — no further days configured.");
            ActiveDay?.DayCompleted();
            IsCampaignComplete = true;
            OnCampaignComplete?.Invoke();
            NotifyCampaignCompleteClientRpc();
            return;
        }

        SaveDataManager.Instance.ClearWorkdayState();
        SaveDataManager.Instance.CurrentDay = nextDay;
        _networkCurrentDay.Value = nextDay;

        // Advance every suspect's infection score before the new shift is populated.
        if (SuspectRunRecords.Instance != null)
        {
            TryEnsurePopulationInitialized();
            SuspectRunRecords.Instance.AdvanceDayInfection(nextDay);
            populationService?.SimulateDay(nextDay, SuspectRunRecords.Instance.Records);
            SuspectRunRecords.Instance.SaveRecords();
            if (populationService != null)
                SaveDataManager.Instance.SavePopulation(populationService.ToSaveData());
        }

        // Server applies immediately; clients apply via OnNetworkDayChanged.
        ApplyDay(nextDay);
    }

    // -------------------------------------------------------------------------
    // Campaign Complete
    // -------------------------------------------------------------------------

    /// <summary>
    /// Broadcasts campaign completion to all clients. Sets <see cref="IsCampaignComplete"/>
    /// true on each client so that <c>ShiftManager.InBetweenShiftSequence</c> can skip
    /// the normal shift-start path and instead show the thanks-for-playing screen.
    /// </summary>
    [ClientRpc]
    private void NotifyCampaignCompleteClientRpc()
    {
        IsCampaignComplete = true;
        Debug.Log("[CampaignManager] Campaign complete notification received on client.");
    }

    /// <summary>
    /// Immediately marks the campaign as complete on this client and broadcasts the flag to
    /// all clients via <see cref="NotifyCampaignCompleteClientRpc"/>. Used by scripted finale
    /// events that end the demo without going through the normal AdvanceDay → no-more-days
    /// path (e.g. the Day 5 Ocho breach mutant fleeing instead of dying), as well as by
    /// <see cref="DebugConsole"/>'s "skip to end of demo" command.
    /// </summary>
    public void ForceCampaignComplete()
    {
        IsCampaignComplete = true;
        if (IsServer)
            NotifyCampaignCompleteClientRpc();
        Debug.Log("[CampaignManager] Campaign forcibly marked complete.");
    }

    /// <summary>Debug-console alias for <see cref="ForceCampaignComplete"/>.</summary>
    public void DebugForceCampaignComplete() => ForceCampaignComplete();

    // -------------------------------------------------------------------------
    // Event Handlers
    // -------------------------------------------------------------------------

    private void OnShiftEnded()
    {
        SaveDataManager.Instance.CurrentDay = _currentDay;
        ActiveDay?.ShiftEnded();
        Debug.Log($"[CampaignManager] Shift ended — Day {_currentDay} saved.");
    }

    private void OnNetworkDayChanged(int oldDay, int newDay)
    {
        _currentDay = newDay;

        // Server already applied the day in AdvanceDay; clients apply here.
        if (!IsServer)
            ApplyDay(newDay);
    }

    // -------------------------------------------------------------------------
    // Internal
    // -------------------------------------------------------------------------

    private void ApplyDay(int day)
    {
        _currentDay = day;

        // Deactivate the previous day.
        if (ActiveDay != null)
        {
            ActiveDay.DayDeactivated();
            ActiveDay.gameObject.SetActive(false);
        }

        if (!_days.TryGetValue(day, out DayBase dayBase))
        {
            ActiveDay = null;
            Debug.LogWarning($"[CampaignManager] No DayBase found for Day {day}.");
            return;
        }

        // Activate the new day.
        dayBase.gameObject.SetActive(true);
        ActiveDay = dayBase;

        // Reset the between-shift task manager and task page so tasks from the
        // previous day don't persist and keep piling up on the paper.
        BetweenShiftTaskManager.Instance?.ResetForNewDay();
        TaskPage.Instance?.ResetTasks();

        // Push day number to ShiftManager.
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.SetCurrentDay(day);

        // Checkpoint Integrity is introduced at the end of Day 1 — any later day starts with it on.
        CheckpointIntegrityService.SyncForDay(day);

        // Inject this day's suspect pool only when a scripted override is configured.
        // Most days leave SuspectSet null and draw from the global DailySuspectManager pool,
        // which automatically respects kill and quarantine-cooldown exclusions.
        if (DailySuspectManager.Instance != null && dayBase.SuspectSet != null)
            DailySuspectManager.Instance.SetSuspectSet(dayBase.SuspectSet);
        

        // Notify the day itself, then any external listeners.
        dayBase.DayActivated();
        OnDayChanged?.Invoke(day);

        // Analytics: track when a day starts, e.g. "Day:Start:3".
        GameAnalyticsSDK.GameAnalytics.NewDesignEvent($"Day:Start:{day}");
        GameAnalyticsSDK.GameAnalytics.NewProgressionEvent(GameAnalyticsSDK.GAProgressionStatus.Start, $"Day{day}");

        // Fully heal and de-irradiate all players at the start of every new day.
        if (IsServer)
            ResetAllPlayersHealthAndRadiation();

        // The Day 1 scripted Soldier only exists for his one Day 1 cutscene moment.
        // Once any other day is active — whether reached via normal progression or a
        // debug day-jump that skips Day 1 entirely — permanently remove him.
        if (IsServer && day != 1)
            DespawnDay1Soldier();

        // Vlad and the Soldier are Day 1-only scripted spawns, never lineup suspects. Drop any
        // still-pending Day 1 intercept (static — survives day changes and scene reloads) so it
        // can't consume a slot on this day.
        if (day != 1)
            SuspectController.ClearDay1OnlyIntercept();

        // Vlad's persistent scene character is only needed for Day 1 (tutorial arrival, spawned
        // separately via prefab) and Day 2 (tool locker / out-back sequences, using this scene
        // instance). From Day 3 onward he must never appear again.
        if (IsServer && day > 2)
            DespawnDay2Vlad();

        Debug.Log($"[CampaignManager] Day {day} applied.");
    }

    /// <summary>
    /// Server-only. Despawns and destroys Day 1's scene-placed Soldier
    /// (<see cref="Day_01.SoldierCharacter"/>) if he is still spawned. No-op if Day 1 was
    /// never instantiated, the soldier reference wasn't assigned, or he's already gone.
    /// Uses <see cref="NetworkObject.Despawn"/> rather than deactivating the GameObject —
    /// Netcode does not deliver RPCs or NetworkVariable updates to an inactive spawned
    /// NetworkObject, so despawning is the only safe way to remove him from the scene.
    /// </summary>
    private void DespawnDay1Soldier()
    {
        // Resolved via GetDay rather than Day_01.Instance — on a resumed Day 2+ save Day 1's
        // Awake never runs, so Instance is null and the soldier would never be removed.
        Day_01 day1 = GetDay<Day_01>();
        SuspectCharacter soldier = day1 != null ? day1.SoldierCharacter : null;
        if (soldier == null) return;

        NetworkObject netObj = soldier.GetComponent<NetworkObject>();
        if (netObj != null && netObj.IsSpawned)
        {
            netObj.Despawn(true);
            Debug.Log("[CampaignManager] Day 1 Soldier despawned — no longer Day 1.");
        }
    }

    /// <summary>
    /// Server-only. Despawns and destroys Day 2's persistent scene-placed Vlad
    /// (<see cref="Day_02.VladCharacter"/>) if he is still spawned. He normally rests at the
    /// "Vlad In Yard" waypoint after his Day 2 sequences instead of despawning, so without this
    /// call he would keep appearing on every subsequent day. No-op if Day 2 was never
    /// instantiated, the reference wasn't assigned, or he's already gone.
    /// </summary>
    private void DespawnDay2Vlad()
    {
        // Resolved via GetDay rather than Day_02.Instance — on a resumed Day 3+ save Day 2's
        // Awake never runs, so Instance is null and Vlad would keep appearing every day.
        Day_02 day2 = GetDay<Day_02>();
        SuspectCharacter vlad = day2 != null ? day2.VladCharacter : null;
        if (vlad == null) return;

        NetworkObject netObj = vlad.GetComponent<NetworkObject>();
        if (netObj != null && netObj.IsSpawned)
        {
            netObj.Despawn(true);
            Debug.Log("[CampaignManager] Day 2 Vlad despawned — Day 3 or later.");
        }
    }

    private bool TryEnsurePopulationInitialized()
    {
        if (populationService == null || SaveDataManager.Instance == null || SuspectRunRecords.Instance == null)
            return false;

        int contactableCount = 0;
        SuspectSet suspectSet = SuspectRunRecords.Instance.allSuspects;

        if (suspectSet != null && suspectSet.suspects != null)
        {
            for (int i = 0; i < suspectSet.suspects.Count; i++)
            {
                if (suspectSet.suspects[i] != null)
                    contactableCount++;
            }
        }

        populationService.Initialize(SaveDataManager.Instance.GetSavedPopulation(), contactableCount);
        ReconcilePopulationWithKilledSuspects();
        return true;
    }

    private void ReconcilePopulationWithKilledSuspects()
    {
        if (populationService == null || SuspectRunRecords.Instance == null)
            return;

        bool changed = false;
        IReadOnlyList<SuspectRecord> records = SuspectRunRecords.Instance.Records;
        for (int i = 0; i < records.Count; i++)
        {
            SuspectRecord record = records[i];
            if (record == null || !record.isKilled || record.populationDeathRecorded)
                continue;

            populationService.RecordContactableResidentKilled(record);
            changed = true;
        }

        if (!changed)
            return;

        SuspectRunRecords.Instance.SaveRecords();
        SaveDataManager.Instance.SavePopulation(populationService.ToSaveData());
    }

    private void FireTutorialSteps(List<TutorialStep> steps)
    {
        if (steps == null || steps.Count == 0) return;

        foreach (TutorialStep step in steps)
        {
            if (step == TutorialStep.None) continue;
            OnTutorialStepRequested?.Invoke(step);
            Debug.Log($"[CampaignManager] Tutorial step requested: {step}");
        }
    }

    /// <summary>
    /// Resets every connected player's health to max and radiation to zero at the start of a
    /// new day. Server-only; <see cref="PlayerHealth.ResetHealth"/> propagates state to clients
    /// via NetworkVariable, and <see cref="PlayerRadiation.ResetRadiation"/> runs directly on
    /// the server since radiation is server-authoritative but non-networked.
    /// </summary>
    private void ResetAllPlayersHealthAndRadiation()
    {
        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            if (client.PlayerObject == null) continue;

            // Clear radiation before healing. PlayerRadiation.Update() runs server-side every
            // frame and immediately re-applies damage once accrued radiation is above its
            // damage threshold — resetting health first left a window where that leftover
            // radiation could tick a TakeDamage call right after the heal, which visibly
            // played the Hit/hurt animation on what should have been a clean full-health
            // wake-up. Zeroing radiation first removes that damage source before health
            // is restored, so day transitions never taketh with one hand and giveth with
            // the other.
            PlayerRadiation playerRadiation = client.PlayerObject.GetComponent<PlayerRadiation>();
            if (playerRadiation != null)
                playerRadiation.ResetRadiation();

            PlayerHealth playerHealth = client.PlayerObject.GetComponent<PlayerHealth>();

            // Never heal a dead player in place: their object is a ragdolled corpse with
            // NetworkTransform disabled, so a same-object reset "revives" them only on their own
            // screen while every other peer (and the server's hitboxes) keeps the corpse.
            // ReviveManager gives them a fresh player object during the day transition.
            if (playerHealth != null && playerHealth.IsDead)
            {
                Debug.Log($"[CampaignManager] Client {client.ClientId} is dead — leaving the new-day revive to ReviveManager.");
                continue;
            }

            if (playerHealth != null)
                playerHealth.ResetHealth();

            Debug.Log($"[CampaignManager] Reset health and radiation for client {client.ClientId}.");
        }
    }
}
