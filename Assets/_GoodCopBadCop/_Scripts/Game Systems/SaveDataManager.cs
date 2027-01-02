using System;
using System.IO;
using GoodCopBadCop.Population;
using UnityEngine;

/// <summary>
/// Owns the campaign save file. Saves are checkpoints only: during a day every progression
/// setter mutates the live in-memory slot, and nothing is written to disk until the next
/// checkpoint — the start of a day (see <see cref="CommitDayStartCheckpoint"/>) or, on Day 2+,
/// the moment that day turns to Dusk (see <see cref="CommitDuskCheckpoint"/>). Quitting,
/// returning to the menu, or losing the day discards every change made since the last checkpoint.
/// </summary>
public class SaveDataManager : MonoBehaviour
{
    public static SaveDataManager Instance { get; private set; }

    private const int SlotCount = 3;
    private const string SaveFileName = "savedata.json";

    /// <summary>Live state read and mutated by gameplay during the current day.</summary>
    private SaveData _saveData;

    /// <summary>Mirror of what is on disk — the last day-start checkpoint of each slot.</summary>
    private SaveData _committedData;

    private string _savePath;

    // The slot the player chose on the campaign screen. -1 = none selected.
    public int ActiveSlotIndex { get; private set; } = -1;

    /// <summary>The slot data for the currently active slot, or null if no slot is selected.</summary>
    public SaveSlot ActiveSlot => ActiveSlotIndex >= 0 ? _saveData.Slots[ActiveSlotIndex] : null;

    // ---------------------------------------------------------------------------
    // Legacy compat — kept so existing callers don't break while we migrate.
    // ---------------------------------------------------------------------------

    /// <summary>Returns true if any slot has meaningful progress on disk.</summary>
    public bool HasSaveFile => Array.Exists(_committedData.Slots, s => s.IsOccupied);

    /// <summary>True once the active slot's intro tutorial has been seen.</summary>
    public bool HasSeenIntroTutorial
    {
        get => ActiveSlot?.HasSeenTutorial ?? false;
        set
        {
            if (ActiveSlot == null) return;
            ActiveSlot.HasSeenTutorial = value;
        }
    }

    /// <summary>
    /// True once the player has ever killed a suspect on this save slot, across all sessions.
    /// Guards <see cref="SuspectController.OnFirstKillEver"/> so Ocho's booth encounter (see
    /// <see cref="Day_02.ArmOchoBoothEncounter"/>) can only ever be armed once per save file —
    /// unlike a plain in-memory static flag, this survives quitting and reloading the same slot.
    /// </summary>
    public bool HasEverKilledSuspect
    {
        get => ActiveSlot?.HasEverKilledSuspect ?? false;
        set
        {
            if (ActiveSlot == null) return;
            ActiveSlot.HasEverKilledSuspect = value;
        }
    }

    /// <summary>
    /// True once the Giorgi phantom has visited on this save slot. Lets
    /// <see cref="GiorgiPhantomVisitController"/> guarantee exactly one visit per playthrough
    /// (persisted at the next checkpoint; a lost/retried day reverts it like any other progress).
    /// </summary>
    public bool HasSeenGiorgiPhantom
    {
        get => ActiveSlot?.HasSeenGiorgiPhantom ?? false;
        set
        {
            if (ActiveSlot == null) return;
            ActiveSlot.HasSeenGiorgiPhantom = value;
        }
    }

    /// <summary>
    /// Cash total as of the active slot's last day-start checkpoint. Kept in sync with the
    /// checkpoint's <see cref="WorkdaySaveState.Cash"/> by <see cref="CommitDayStartCheckpoint"/>.
    /// </summary>
    public int CurrentCash
    {
        get => ActiveSlot?.TotalCashEarned ?? 0;
        set
        {
            if (ActiveSlot == null) return;
            ActiveSlot.TotalCashEarned = value;
        }
    }

    // -------------------------------------------------------------------------
    // Daily Task Unlocks
    // -------------------------------------------------------------------------

    /// <summary>Returns the persisted daily task IDs that have been unlocked for the active slot.</summary>
    public string[] GetUnlockedDailyTaskIds()
    {
        return ActiveSlot?.UnlockedDailyTaskIds ?? new string[0];
    }

    /// <summary>Returns true if the daily task with the given ID has been unlocked for the active slot.</summary>
    public bool IsDailyTaskUnlocked(string taskId)
    {
        string[] unlocked = ActiveSlot?.UnlockedDailyTaskIds;
        if (unlocked == null) return false;
        return Array.IndexOf(unlocked, taskId) >= 0;
    }

    /// <summary>
    /// Marks the daily task ID as unlocked in the active slot (persisted at the next day-start checkpoint).
    /// Safe to call multiple times — duplicate entries are ignored.
    /// </summary>
    public void UnlockDailyTask(string taskId)
    {
        if (ActiveSlot == null) return;
        if (IsDailyTaskUnlocked(taskId)) return;

        var list = new System.Collections.Generic.List<string>(
            ActiveSlot.UnlockedDailyTaskIds ?? new string[0]);
        list.Add(taskId);
        ActiveSlot.UnlockedDailyTaskIds = list.ToArray();
        Debug.Log($"[SaveDataManager] Daily task unlocked: '{taskId}'.");
    }

    // -------------------------------------------------------------------------
    // Anomaly Unlocks
    // -------------------------------------------------------------------------

    /// <summary>Returns true if the anomaly with the given C# type name has been unlocked for the active slot.</summary>
    public bool IsAnomalyUnlocked(string typeName)
    {
        string[] unlocked = ActiveSlot?.UnlockedAnomalyTypeNames;
        if (unlocked == null) return false;
        return Array.IndexOf(unlocked, typeName) >= 0;
    }

    /// <summary>
    /// Marks the anomaly type name as unlocked in the active slot (persisted at the next day-start checkpoint).
    /// Safe to call multiple times — duplicate entries are ignored.
    /// </summary>
    public void UnlockAnomaly(string typeName)
    {
        if (ActiveSlot == null) return;
        if (IsAnomalyUnlocked(typeName)) return;

        var list = new System.Collections.Generic.List<string>(
            ActiveSlot.UnlockedAnomalyTypeNames ?? new string[0]);
        list.Add(typeName);
        ActiveSlot.UnlockedAnomalyTypeNames = list.ToArray();
        Debug.Log($"[SaveDataManager] Anomaly unlocked: '{typeName}'.");
    }

    // -------------------------------------------------------------------------
    // Guidebook seen state
    // -------------------------------------------------------------------------

    /// <summary>True once the player has opened the guidebook section containing this anomaly on the active slot.</summary>
    public bool IsGuidebookAnomalySeen(string typeName)
    {
        string[] seen = ActiveSlot?.SeenGuidebookAnomalyTypeNames;
        return seen != null && Array.IndexOf(seen, typeName) >= 0;
    }

    /// <summary>
    /// Marks anomaly guidebook entries as seen. UI meta-state, not progression: it is written to
    /// the committed checkpoint immediately (like playtime) so a checkpoint revert or a mid-day
    /// quit doesn't bring old "!" notifications back. Returns true if anything changed.
    /// </summary>
    public bool MarkGuidebookAnomaliesSeen(System.Collections.Generic.IEnumerable<string> typeNames)
    {
        if (ActiveSlot == null || typeNames == null) return false;

        var live = new System.Collections.Generic.List<string>(ActiveSlot.SeenGuidebookAnomalyTypeNames ?? new string[0]);
        bool changed = false;
        foreach (string typeName in typeNames)
        {
            if (string.IsNullOrEmpty(typeName) || live.Contains(typeName)) continue;
            live.Add(typeName);
            changed = true;
        }
        if (!changed) return false;

        ActiveSlot.SeenGuidebookAnomalyTypeNames = live.ToArray();

        SaveSlot committed = _committedData?.Slots[ActiveSlotIndex];
        if (committed != null && committed.IsOccupied)
        {
            committed.SeenGuidebookAnomalyTypeNames = live.ToArray();
            if (CanSave()) WriteToDisk();
        }
        return true;
    }

    /// <summary>
    /// True once the player has completed the full Day 1 tutorial sequence (including tool locker refill).
    /// When true, DayActivated() on Day 1 skips all tutorial gating and runs a free-play shift.
    /// </summary>
    public bool Day1TutorialComplete
    {
        get => ActiveSlot?.Day1TutorialComplete ?? false;
        set { if (ActiveSlot == null) return; ActiveSlot.Day1TutorialComplete = value; }
    }

    /// <summary>
    /// True once the Day 1 documentation-exam tutorial has reached its final folder hand-off.
    /// This narrower milestone persists independently of the full Day 1 tutorial so the tutorial
    /// notebook cannot be discarded before the player has used it to process the quarantine suspect.
    /// </summary>
    public bool DocumentationExamTutorialComplete
    {
        get => ActiveSlot?.DocumentationExamTutorialComplete ?? false;
        set { if (ActiveSlot == null) return; ActiveSlot.DocumentationExamTutorialComplete = value; }
    }

    // -------------------------------------------------------------------------
    // Shop Item Unlocks
    // -------------------------------------------------------------------------

    /// <summary>Returns true if the named shop item has been explicitly unlocked for the active slot.</summary>
    public bool IsShopItemUnlocked(string itemName)
    {
        string[] unlocked = ActiveSlot?.UnlockedShopItems;
        if (unlocked == null) return false;
        return Array.IndexOf(unlocked, itemName) >= 0;
    }

    /// <summary>
    /// Marks the named shop item as unlocked in the active slot and persists to disk.
    /// Safe to call multiple times — duplicate entries are ignored.
    /// </summary>
    public void UnlockShopItem(string itemName)
    {
        if (ActiveSlot == null) return;
        if (IsShopItemUnlocked(itemName)) return;

        var list = new System.Collections.Generic.List<string>(
            ActiveSlot.UnlockedShopItems ?? new string[0]);
        list.Add(itemName);
        ActiveSlot.UnlockedShopItems = list.ToArray();
        Debug.Log($"[SaveDataManager] Shop item unlocked: '{itemName}'.");
    }

    // -------------------------------------------------------------------------
    // World Object Unlocks (generic — used by WorldPurchaseActionInteractable
    // for one-off scene purchases such as the booth PC, Radio, TV, etc.)
    // -------------------------------------------------------------------------

    /// <summary>Returns true if the world object with the given ID has been permanently unlocked for the active slot.</summary>
    public bool IsWorldObjectUnlocked(string objectId)
    {
        string[] unlocked = ActiveSlot?.UnlockedWorldObjectIds;
        if (unlocked == null) return false;
        return Array.IndexOf(unlocked, objectId) >= 0;
    }

    /// <summary>
    /// Marks the named world object as permanently unlocked in the active slot and persists to disk.
    /// Safe to call multiple times — duplicate entries are ignored.
    /// </summary>
    public void UnlockWorldObject(string objectId)
    {
        if (ActiveSlot == null) return;
        if (IsWorldObjectUnlocked(objectId)) return;

        var list = new System.Collections.Generic.List<string>(
            ActiveSlot.UnlockedWorldObjectIds ?? new string[0]);
        list.Add(objectId);
        ActiveSlot.UnlockedWorldObjectIds = list.ToArray();
        Debug.Log($"[SaveDataManager] World object unlocked: '{objectId}'.");
    }

    // -------------------------------------------------------------------------
    // Guard Purchase Points
    // -------------------------------------------------------------------------

    /// <summary>
    /// Returns the persisted purchase/arrival state for the guard purchase point with the given ID,
    /// or null if no entry exists yet (never purchased on this save, or no ID configured).
    /// </summary>
    public GuardPurchasePointSaveEntry GetGuardPurchasePointState(string pointId)
    {
        if (string.IsNullOrEmpty(pointId)) return null;
        GuardPurchasePointSaveEntry[] entries = ActiveSlot?.GuardPurchasePoints;
        if (entries == null) return null;
        return Array.Find(entries, e => e.PointId == pointId);
    }

    /// <summary>
    /// Records the purchase/arrival state for the guard purchase point with the given ID. It is
    /// persisted at the next checkpoint. Safe to call repeatedly; updates the entry in place.
    /// </summary>
    public void SaveGuardPurchasePointState(string pointId, bool purchased, bool arrived, bool unlocked, int equipment = 0, int assignment = 0)
    {
        if (ActiveSlot == null || string.IsNullOrEmpty(pointId)) return;

        var list = new System.Collections.Generic.List<GuardPurchasePointSaveEntry>(
            ActiveSlot.GuardPurchasePoints ?? Array.Empty<GuardPurchasePointSaveEntry>());
        GuardPurchasePointSaveEntry entry = list.Find(e => e.PointId == pointId);
        if (entry == null)
        {
            entry = new GuardPurchasePointSaveEntry { PointId = pointId };
            list.Add(entry);
        }
        entry.Purchased = purchased;
        entry.Arrived = arrived;
        entry.Unlocked = unlocked;
        entry.Equipment = purchased && arrived ? equipment : 0;
        entry.Assignment = purchased && arrived ? assignment : 0;

        ActiveSlot.GuardPurchasePoints = list.ToArray();
        Debug.Log($"[SaveDataManager] Guard purchase point updated: '{pointId}' (purchased={purchased}, arrived={arrived}, unlocked={unlocked}).");
    }

    // -------------------------------------------------------------------------
    // Suspect First-Encounter Tracking
    // -------------------------------------------------------------------------

    /// <summary>Returns true if the named suspect's intro dialogue has already played for the active slot.</summary>
    public bool HasEncounteredSuspect(string suspectName)
    {
        if (string.IsNullOrEmpty(suspectName)) return false;
        string[] encountered = ActiveSlot?.EncounteredSuspectNames;
        if (encountered == null) return false;
        return Array.IndexOf(encountered, suspectName) >= 0;
    }

    /// <summary>
    /// Marks the named suspect as encountered (their intro dialogue has played) in the active
    /// slot. Safe to call multiple times — duplicate entries are ignored.
    /// </summary>
    public void MarkSuspectEncountered(string suspectName)
    {
        if (ActiveSlot == null || string.IsNullOrEmpty(suspectName)) return;
        if (HasEncounteredSuspect(suspectName)) return;

        var list = new System.Collections.Generic.List<string>(
            ActiveSlot.EncounteredSuspectNames ?? new string[0]);
        list.Add(suspectName);
        ActiveSlot.EncounteredSuspectNames = list.ToArray();
        Debug.Log($"[SaveDataManager] Suspect encountered: '{suspectName}'.");
    }

    /// <summary>Clears the encounter record for one specific suspect name in the active slot. Debug use only.</summary>
    public void ResetEncounteredSuspect(string suspectName)
    {
        if (ActiveSlot == null || string.IsNullOrEmpty(suspectName)) return;

        var list = new System.Collections.Generic.List<string>(ActiveSlot.EncounteredSuspectNames ?? new string[0]);
        if (list.Remove(suspectName))
            ActiveSlot.EncounteredSuspectNames = list.ToArray();
    }

    /// <summary>Clears every suspect encounter record in the active slot. Debug use only.</summary>
    public void ResetAllEncounteredSuspects()
    {
        if (ActiveSlot == null) return;
        ActiveSlot.EncounteredSuspectNames = new string[0];
    }

    // -------------------------------------------------------------------------
    // Lock State
    // -------------------------------------------------------------------------

    /// <summary>Returns true if the lock with the given ID has been unlocked in the active slot.</summary>
    public bool IsLockUnlocked(string lockId)
    {
        string[] unlocked = ActiveSlot?.UnlockedLockIds;
        if (unlocked == null) return false;
        return Array.IndexOf(unlocked, lockId) >= 0;
    }

    /// <summary>
    /// Records a lock as permanently unlocked in the active slot (persisted at the next day-start checkpoint).
    /// Safe to call multiple times — duplicate entries are ignored.
    /// </summary>
    public void SaveUnlockedLock(string lockId)
    {
        if (ActiveSlot == null) return;
        if (IsLockUnlocked(lockId)) return;

        var list = new System.Collections.Generic.List<string>(
            ActiveSlot.UnlockedLockIds ?? new string[0]);
        list.Add(lockId);
        ActiveSlot.UnlockedLockIds = list.ToArray();
        Debug.Log($"[SaveDataManager] Lock unlocked: '{lockId}'.");
    }

    /// <summary>The current day number for the active slot. Persisted at the next day-start checkpoint.</summary>
    public int CurrentDay
    {
        get => ActiveSlot?.CurrentDay ?? 1;
        set
        {
            if (ActiveSlot == null) return;
            ActiveSlot.CurrentDay = value;
        }
    }

    // -------------------------------------------------------------------------
    // Suspect Records
    // -------------------------------------------------------------------------

    /// <summary>
    /// Writes the current runtime suspect state (kill flags, quarantine cooldowns, infection scores)
    /// to the active save slot (persisted at the next day-start checkpoint).
    /// Call this whenever any suspect record changes: on kill, quarantine, and after each day advance.
    /// Server-only — only the host mutates suspect records.
    /// </summary>
    public void SaveSuspectRecords(System.Collections.Generic.List<SuspectRecord> records)
    {
        if (ActiveSlot == null) return;

        var entries = new SuspectSaveEntry[records.Count];
        for (int i = 0; i < records.Count; i++)
        {
            SuspectRecord r = records[i];
            entries[i] = new SuspectSaveEntry
            {
                SuspectName      = r.SuspectData != null ? r.SuspectData.name : string.Empty,
                IsKilled         = r.isKilled,
                HasEnteredCity   = r.hasEnteredCity,
                PopulationKillPending = r.populationKillPending,
                PopulationDeathRecorded = r.populationDeathRecorded,
                KilledOnDay      = r.killedOnDay,
                IsReplacement    = r.isReplacement,
                ReplacementGeneration = r.replacementGeneration,
                QuarantinedOnDay = r.quarantinedOnDay,
                QuarantinedAfterBribe = r.quarantinedAfterBribe,
                InfectionScore   = r.infectionScore,
                IsLegacyMutant   = r.isLegacyMutant,
                HasPlayedFullMutantEncounter = r.hasPlayedFullMutantEncounter,
                DaysShown        = r.daysShown,
                LastDayShown     = r.lastDayShown,
            };
        }

        ActiveSlot.SuspectRecords = entries;
        Debug.Log($"[SaveDataManager] Suspect records staged ({entries.Length} entries).");
    }

    /// <summary>
    /// Returns the persisted suspect entries for the active slot.
    /// Returns an empty array when no slot is active or no records have been saved yet.
    /// </summary>
    public SuspectSaveEntry[] GetSavedSuspectRecords()
    {
        return ActiveSlot?.SuspectRecords ?? new SuspectSaveEntry[0];
    }

    // -------------------------------------------------------------------------
    // Population
    // -------------------------------------------------------------------------

    public void SavePopulation(PopulationSaveData population)
    {
        if (ActiveSlot == null) return;

        ActiveSlot.Population = population ?? new PopulationSaveData();
        Debug.Log("[SaveDataManager] Population staged.");
    }

    public PopulationSaveData GetSavedPopulation()
    {
        return ActiveSlot?.Population ?? new PopulationSaveData();
    }

    // -------------------------------------------------------------------------
    // Glass State
    // -------------------------------------------------------------------------

    /// <summary>True when the booth glass is saved as fully smashed in the active slot.</summary>
    public bool IsGlassSmashed => ActiveSlot?.IsGlassSmashed ?? false;

    /// <summary>
    /// Saved cumulative hit count on the booth glass ("how broken it is") for the active slot.
    /// Falls back to the legacy <see cref="IsGlassSmashed"/> flag for saves written before the
    /// hit count was persisted, so an old save that recorded a smash still restores as smashed.
    /// </summary>
    public int GlassHits
    {
        get
        {
            if (ActiveSlot == null) return 0;
            if (ActiveSlot.GlassHits > 0) return ActiveSlot.GlassHits;
            return ActiveSlot.IsGlassSmashed ? int.MaxValue : 0;
        }
    }

    /// <summary>
    /// Records the booth glass damage state in the active slot (persisted at the next day-start checkpoint).
    /// Server/host authoritative — clients must never call this, since the host's value is the
    /// one replicated to everyone via <see cref="GlobalHostVariables.glassHits"/>.
    /// </summary>
    public void SetGlassState(int hits, bool smashed)
    {
        if (ActiveSlot == null) return;
        ActiveSlot.GlassHits = Mathf.Max(0, hits);
        ActiveSlot.IsGlassSmashed = smashed;
        Debug.Log($"[SaveDataManager] Glass state staged: hits={ActiveSlot.GlassHits}, smashed={smashed}.");
    }

    /// <summary>
    /// Records the booth glass smashed/restored state in the active slot (persisted at the next
    /// day-start checkpoint; only the host writes to disk).
    /// </summary>
    public void SetGlassSmashed(bool smashed)
    {
        if (ActiveSlot == null) return;
        ActiveSlot.IsGlassSmashed = smashed;
        Debug.Log($"[SaveDataManager] Glass smashed state staged: {smashed}.");
    }

    // -------------------------------------------------------------------------
    // Day-Start Checkpoint
    // -------------------------------------------------------------------------

    /// <summary>
    /// Returns the checkpoint snapshot for the requested day, or null. This is the day-start
    /// baseline, or the Dusk snapshot once that day has reached Dusk (see
    /// <see cref="CommitDuskCheckpoint"/>) — every load and retry resumes from whichever is newer.
    /// </summary>
    public WorkdaySaveState GetDayStartWorkdayState(int day)
    {
        WorkdaySaveState state = ActiveSlot?.DayStartWorkdayState;
        return state != null && state.IsValid && state.Day == day ? state : null;
    }

    /// <summary>
    /// True when the checkpoint on disk for the active slot already belongs to <paramref name="day"/>
    /// (day-start or Dusk). Prevents a load/retry from overwriting the snapshot it restored from.
    /// </summary>
    public bool HasCommittedDayStart(int day)
    {
        if (ActiveSlotIndex < 0) return false;
        WorkdaySaveState state = _committedData.Slots[ActiveSlotIndex]?.DayStartWorkdayState;
        return state != null && state.IsValid && state.Day == day;
    }

    /// <summary>True when the checkpoint on disk for the active slot is <paramref name="day"/>'s Dusk snapshot.</summary>
    public bool HasCommittedDuskCheckpoint(int day)
    {
        if (ActiveSlotIndex < 0) return false;
        return _committedData.Slots[ActiveSlotIndex]?.IsDuskCheckpointFor(day) ?? false;
    }

    /// <summary>
    /// True when the live slot will resume <paramref name="day"/> at Dusk. Right after a revert/load
    /// the live slot mirrors disk, so this is what <see cref="ShiftManager.ResumeSavedDay"/> reads.
    /// </summary>
    public bool IsResumingAtDusk(int day) => ActiveSlot?.IsDuskCheckpointFor(day) ?? false;

    /// <summary>
    /// True when starting the active slot should skip the lobby/Day 1 onboarding and drop players
    /// straight into the saved day via <see cref="ShiftManager.ResumeSavedDay"/> — any day past
    /// Day 1, or Day 1 itself once it has a Dusk checkpoint.
    /// </summary>
    public bool ShouldResumeDirectlyIntoSavedDay => CurrentDay > 1 || IsResumingAtDusk(CurrentDay);

    /// <summary>
    /// Writes the day-start world baseline (pickables, carried inventory, scheduled tasks, cash) and
    /// commits the whole slot — including every progression change made during the previous day —
    /// as the new checkpoint. Host-only; called by <see cref="ShiftManager"/> right after
    /// <see cref="ShiftManager.OnDayStart"/>.
    /// </summary>
    public void CommitDayStartCheckpoint(WorkdaySaveState baseline) => CommitCheckpoint(baseline, "start");

    /// <summary>
    /// Writes the Dusk snapshot (the moment the day's last suspect was processed and post-shift
    /// tasks began) over the day's start baseline and commits the whole slot, including every
    /// progression change made during the shift. A death after the shift then reloads from Dusk
    /// instead of replaying suspect processing. Host-only; called by <see cref="ShiftManager"/>.
    /// </summary>
    public void CommitDuskCheckpoint(WorkdaySaveState snapshot)
    {
        if (snapshot == null || snapshot.Phase != (int)ShiftManager.DayPhase.PostShift)
        {
            Debug.LogWarning("[SaveDataManager] CommitDuskCheckpoint ignored — snapshot is not in the PostShift phase.");
            return;
        }
        CommitCheckpoint(snapshot, "Dusk");
    }

    private void CommitCheckpoint(WorkdaySaveState snapshot, string label)
    {
        if (ActiveSlot == null || snapshot == null || !CanSave()) return;

        snapshot.IsValid = true;
        SaveSlot slot = ActiveSlot;
        slot.DayStartWorkdayState = Clone(snapshot);
        slot.TotalCashEarned = snapshot.Cash;
        slot.PickableObjects = snapshot.Pickables ?? Array.Empty<PickableObjectSaveData>();
        slot.LastSaved = DateTime.UtcNow;

        _committedData.Slots[ActiveSlotIndex] = Clone(slot);
        WriteToDisk();
        Debug.Log($"[SaveDataManager] Day {snapshot.Day} {label} checkpoint saved — cash: {snapshot.Cash}, pickables: {slot.PickableObjects.Length}, carried items: {snapshot.PlayerInventoryItemIds?.Length ?? 0}, ammo reserves: {snapshot.AmmoReserves?.Length ?? 0}, pending tasks: {snapshot.PendingDailyTaskIds?.Length ?? 0}.");
    }

    /// <summary>
    /// Discards every in-memory change made since the last checkpoint. Used when the day is lost
    /// (retry), when leaving to the main menu, and before a slot is (re)started.
    /// </summary>
    public void RevertToLastCheckpoint()
    {
        // Playtime is real time spent and must survive checkpoint reverts.
        FlushPlaytime();
        _saveData = Clone(_committedData);
        Debug.Log("[SaveDataManager] Reverted live save data to the last checkpoint (day start or Dusk).");
    }

    /// <summary>Invalidates the live day-start baseline once the campaign advances to a new day.</summary>
    public void ClearWorkdayState()
    {
        if (ActiveSlot == null) return;
        ActiveSlot.DayStartWorkdayState = new WorkdaySaveState();
    }

    private static T Clone<T>(T value) => JsonUtility.FromJson<T>(JsonUtility.ToJson(value));

    // ---------------------------------------------------------------------------
    // Playtime
    // ---------------------------------------------------------------------------

    private bool _isTrackingPlaytime;

    /// <summary>Stops accumulating playtime (e.g. when returning to the main menu) and persists it.</summary>
    public void StopPlaytimeTracking()
    {
        FlushPlaytime();
        _isTrackingPlaytime = false;
    }

    private void Update()
    {
        if (_isTrackingPlaytime && ActiveSlot != null)
            ActiveSlot.PlaytimeSeconds += Time.unscaledDeltaTime;
    }

    /// <summary>
    /// Copies the live slot's playtime into the committed checkpoint and writes it to disk.
    /// Only playtime is touched — all other progression stays at the day-start checkpoint.
    /// </summary>
    private void FlushPlaytime()
    {
        if (ActiveSlotIndex < 0 || _saveData == null || _committedData == null) return;
        SaveSlot live = _saveData.Slots[ActiveSlotIndex];
        SaveSlot committed = _committedData.Slots[ActiveSlotIndex];
        if (live == null || committed == null || !committed.IsOccupied) return;
        if (Math.Abs(committed.PlaytimeSeconds - live.PlaytimeSeconds) < 0.01) return;

        committed.PlaytimeSeconds = live.PlaytimeSeconds;
        WriteToDisk();
    }

    private void OnApplicationQuit() => FlushPlaytime();

    private void OnApplicationPause(bool paused)
    {
        if (paused) FlushPlaytime();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        _savePath = Path.Combine(Application.persistentDataPath, SaveFileName);
        Load();
    }

    // ---------------------------------------------------------------------------
    // Slot Access
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Returns the index (0-based) of the most recently saved occupied slot,
    /// or -1 when no occupied slots exist. Used by the Continue button to resume
    /// the player's last session without requiring manual slot selection.
    /// </summary>
    public int GetMostRecentOccupiedSlotIndex()
    {
        int bestIndex = -1;
        DateTime bestTime = DateTime.MinValue;
        for (int i = 0; i < _committedData.Slots.Length; i++)
        {
            SaveSlot slot = _committedData.Slots[i];
            if (slot.IsOccupied && slot.LastSaved > bestTime)
            {
                bestTime = slot.LastSaved;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    /// <summary>Returns the saved (on-disk checkpoint) data for the slot at the given index (0-based).</summary>
    public SaveSlot GetSlot(int index)
    {
        if (index < 0 || index >= SlotCount)
        {
            Debug.LogWarning($"[SaveDataManager] GetSlot: index {index} out of range.");
            return null;
        }

        return _committedData.Slots[index];
    }

    /// <summary>
    /// Selects a slot as the active campaign slot. If it is empty, initialises a new save in it.
    /// Call this when the player clicks a slot on the campaign screen.
    /// </summary>
    /// <summary>
    /// Sets the active slot index in memory only. Does not write to disk.
    /// Call <see cref="InitialiseActiveSlot"/> once the game actually starts to commit new slots.
    /// </summary>
    public void SelectSlot(int index)
    {
        if (index < 0 || index >= SlotCount)
        {
            Debug.LogWarning($"[SaveDataManager] SelectSlot: index {index} out of range.");
            return;
        }

        ActiveSlotIndex = index;
        Debug.Log($"[SaveDataManager] Slot {index} selected (not yet committed to disk).");
    }

    /// <summary>
    /// Marks the active slot as occupied and saves to disk.
    /// Only call this once the player has confirmed they want to start/resume — not on slot selection.
    /// </summary>
    /// <returns>True only when this call creates a campaign in an empty slot.</returns>
    public bool InitialiseActiveSlot()
    {
        if (ActiveSlot == null)
        {
            Debug.LogWarning("[SaveDataManager] InitialiseActiveSlot called with no active slot.");
            return false;
        }

        // Every session starts from the day-start checkpoint on disk, discarding anything left
        // in memory from an earlier session that was quit mid-day.
        RevertToLastCheckpoint();

        bool created = !ActiveSlot.IsOccupied;
        if (created)
        {
            ActiveSlot.IsOccupied = true;
            ActiveSlot.SlotName = $"Save {ActiveSlotIndex + 1}";
            ActiveSlot.LastSaved = DateTime.UtcNow;
            _committedData.Slots[ActiveSlotIndex] = Clone(ActiveSlot);
            WriteToDisk();
            Debug.Log($"[SaveDataManager] New save created in slot {ActiveSlotIndex}.");
        }
        else
        {
            Debug.Log($"[SaveDataManager] Resuming slot {ActiveSlotIndex} ('{ActiveSlot.SlotName}') from its Day {ActiveSlot.CurrentDay} start checkpoint.");
        }

        _isTrackingPlaytime = true;
        return created;
    }

    /// <summary>Deletes the slot at the given index and persists the change.</summary>
    public void DeleteSlot(int index)
    {
        if (index < 0 || index >= SlotCount)
        {
            Debug.LogWarning($"[SaveDataManager] DeleteSlot: index {index} out of range.");
            return;
        }

        _saveData.Slots[index] = new SaveSlot();
        _committedData.Slots[index] = new SaveSlot();
        WriteToDisk();
        SaveScreenshotManager.DeleteScreenshot(index);
        Debug.Log($"[SaveDataManager] Slot {index} deleted.");

        if (ActiveSlotIndex == index)
        {
            ActiveSlotIndex = -1;
            _isTrackingPlaytime = false;
        }
    }

    // ---------------------------------------------------------------------------
    // Legacy full-save delete (kept for ContextMenu / dev tooling)
    // ---------------------------------------------------------------------------

    [ContextMenu("Delete All Saves")]
    public void DeleteSave()
    {
        if (File.Exists(_savePath))
        {
            File.Delete(_savePath);
            Debug.Log("[SaveDataManager] Save file deleted.");
        }

        _saveData = new SaveData();
        _committedData = new SaveData();
        ActiveSlotIndex = -1;
    }

    // ---------------------------------------------------------------------------
    // IO
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Returns true when this peer is allowed to write save data to disk.
    /// In a networked session only the host persists save state; clients skip all disk writes.
    /// Outside of an active session (solo / pre-game) saving is always permitted.
    /// </summary>
    private bool CanSave()
    {
        var nm = Unity.Netcode.NetworkManager.Singleton;
        if (nm == null || !nm.IsListening) return true;
        return nm.IsHost || nm.IsServer;
    }

    /// <summary>Writes the committed checkpoint data (never the live mid-day state) to disk.</summary>
    private void WriteToDisk()
    {
        if (!CanSave())
        {
            Debug.Log("[SaveDataManager] Save skipped — client peer does not write to disk.");
            return;
        }

        string json = JsonUtility.ToJson(_committedData, prettyPrint: true);
        File.WriteAllText(_savePath, json);
        Debug.Log($"[SaveDataManager] Saved to: {_savePath}");
    }

    private void Load()
    {
        if (File.Exists(_savePath))
        {
            string json = File.ReadAllText(_savePath);
            _committedData = JsonUtility.FromJson<SaveData>(json);

            // Guard against old single-slot save files that have no Slots array.
            if (_committedData.Slots == null || _committedData.Slots.Length != SlotCount)
                _committedData.Slots = new SaveSlot[SlotCount];

            for (int i = 0; i < SlotCount; i++)
                _committedData.Slots[i] ??= new SaveSlot();

            Debug.Log("[SaveDataManager] Save file loaded.");
        }
        else
        {
            _committedData = new SaveData();
            Debug.Log("[SaveDataManager] No save file found — created new SaveData.");
        }

        _saveData = Clone(_committedData);
    }
}

// ---------------------------------------------------------------------------
// Data types
// ---------------------------------------------------------------------------

[Serializable]
public class SaveData
{
    private const int SlotCount = 3;

    public SaveSlot[] Slots = new SaveSlot[SlotCount]
    {
        new SaveSlot(),
        new SaveSlot(),
        new SaveSlot()
    };
}

/// <summary>
/// Persistent state for a single suspect, serialized into the save slot.
/// Keyed by <see cref="SuspectData.name"/> (the ScriptableObject asset name),
/// which is the stable cross-session identifier for each character.
/// </summary>
[Serializable]
public class SuspectSaveEntry
{
    /// <summary>Matches <see cref="SuspectData.name"/> — the ScriptableObject asset name.</summary>
    public string SuspectName;

    /// <summary>True when this suspect is awaiting a replacement.</summary>
    public bool IsKilled;

    /// <summary>True once this suspect was passed through the gate into the city.</summary>
    public bool HasEnteredCity;

    /// <summary>True when this suspect gets one pending night of background kills.</summary>
    public bool PopulationKillPending;

    /// <summary>True once this suspect has already reduced contactable population alive count.</summary>
    public bool PopulationDeathRecorded;

    /// <summary>
    /// Campaign day on which this suspect was killed (-1 = never killed).
    /// Used to determine when the replacement version activates (killedOnDay + replacementWindowDays).
    /// </summary>
    public int KilledOnDay = -1;

    /// <summary>
    /// True when the replacement version of this killed suspect has been activated.
    /// </summary>
    public bool IsReplacement;
    public int ReplacementGeneration;

    /// <summary>
    /// Campaign day on which this suspect was most recently quarantined (-1 = never).
    /// Compared against the current day to enforce the one-shift cooldown.
    /// </summary>
    public int QuarantinedOnDay = -1;
    public SuspectRecord.BribeMemory QuarantinedAfterBribe;

    /// <summary>Accumulated infection score, advanced each day by <see cref="SuspectRunRecords.AdvanceDayInfection"/>.</summary>
    public int InfectionScore;

    /// <summary>
    /// True when this suspect escaped a full-mutant booth encounter alive (beaten and fled rather
    /// than killed) and is currently a candidate for <see cref="MutantSpawner"/>'s legacy-mutant pool.
    /// </summary>
    public bool IsLegacyMutant;

    /// <summary>True once this suspect has played their full-mutant booth conversation.</summary>
    public bool HasPlayedFullMutantEncounter;

    /// <summary>
    /// Number of shifts this suspect has appeared in across the run. Drives "has this suspect been
    /// seen before" history checks (e.g. <see cref="PC.HasMetSuspect"/>) and DailySuspectManager's
    /// repeat-appearance logic.
    /// </summary>
    public int DaysShown;

    /// <summary>
    /// Campaign day this suspect was most recently shown on (-1/0 = never shown this run).
    /// Used to render the suspect's last newspaper/profile entry date.
    /// </summary>
    public int LastDayShown;
}

/// <summary>
/// Persistent purchase/arrival state for a single <see cref="GuardPurchasePoint"/>, keyed by its
/// stable, designer-assigned ID. Lets a save reload resume a guard that was purchased but had not
/// yet arrived, instead of forgetting the purchase — and remembers an already-arrived guard so it
/// doesn't reappear as purchasable while its slot is occupied.
/// </summary>
[Serializable]
public class GuardPurchasePointSaveEntry
{
    /// <summary>Matches the owning <see cref="GuardPurchasePoint"/>'s serialized persistent ID.</summary>
    public string PointId;

    /// <summary>True once a guard has been purchased at this point and is still alive.</summary>
    public bool Purchased;

    /// <summary>True once the purchased guard has arrived (spawned) in the world.</summary>
    public bool Arrived;

    // GuardPurchasePoint.Gear flags. Legacy saves start with standard equipment.
    public int Equipment;
    public int Assignment; // Legacy saves default to Security.

    /// <summary>
    /// True once a day script (or a cleared corpse) has unlocked this point. Persisted so a save
    /// resumed on a later day than the one that unlocked it still shows the post.
    /// </summary>
    public bool Unlocked;
}

[Serializable]
public class SaveSlot
{
    public bool IsOccupied;
    public string SlotName;
    public bool HasSeenTutorial;
    public int CurrentDay;
    public int TotalCashEarned;

    /// <summary>
    /// C# type names of anomalies the player has explicitly unlocked through progression.
    /// Anomalies absent from this list and not in the default-unlocked set on
    /// <see cref="AnomalyUnlockManager"/> are shown as locked on exam page checklists.
    /// </summary>
    public string[] UnlockedAnomalyTypeNames = new string[0];

    /// <summary>
    /// Set to true once the player completes the Day 1 tutorial sequence (tool locker refill).
    /// Causes Day 1 to skip all tutorial gating on subsequent runs.
    /// </summary>
    public bool Day1TutorialComplete;

    /// <summary>
    /// Set after the player completes the documentation-exam tutorial's final quarantine hand-off.
    /// </summary>
    public bool DocumentationExamTutorialComplete;

    /// <summary>
    /// True once the player has ever killed a suspect on this save slot, across all sessions.
    /// See <see cref="SaveDataManager.HasEverKilledSuspect"/> for the guarded wrapper.
    /// </summary>
    public bool HasEverKilledSuspect;

    /// <summary>
    /// True once the Giorgi phantom jumpscare has played on this save slot.
    /// See <see cref="SaveDataManager.HasSeenGiorgiPhantom"/> for the guarded wrapper.
    /// </summary>
    public bool HasSeenGiorgiPhantom;

    public GoodCopBadCop.Bakery.BakeryCase Bakery;
    public GoodCopBadCop.Ambient.FarmerDecision FarmerDecision;
    public string LampDayWardPatient;
    public GoodCopBadCop.Ambient.FarmSurvey FarmSurvey;

    // Dead Air. Negative flag keeps transmitters enabled in older slots.
    public bool RadioStationInvestigated;
    public bool RadioOperatorAttacked;
    public bool RadioOperatorDead;
    public int RadioBrokenProps;
    public bool RadioTransmitterDisabled;

    /// <summary>
    /// Names of shop items unlocked through gameplay progression.
    /// Items absent from this list (and with _unlockedByDefault = false) appear as '???' in the shop.
    /// </summary>
    public string[] UnlockedShopItems = new string[0];

    /// <summary>
    /// IDs of padlocks that have been permanently unlocked.
    /// On load, any <see cref="LockController"/> whose lockId appears here is silently despawned
    /// and its target <see cref="ILockable"/> is immediately unlocked.
    /// </summary>
    public string[] UnlockedLockIds = new string[0];

    /// <summary>
    /// IDs of world objects (e.g. the booth PC, Radio, TV) that have been permanently purchased/unlocked
    /// via <see cref="WorldPurchaseActionInteractable"/>. On load, any interactable whose persistent
    /// unlock ID appears here immediately replays its purchase effect (without charging) and hides itself.
    /// </summary>
    public string[] UnlockedWorldObjectIds = new string[0];

    /// <summary>
    /// Stable task IDs (matching <see cref="IDailyTask.DailyTaskId"/>) that have been unlocked
    /// through gameplay progression and are eligible for selection by <see cref="DailyTaskScheduler"/>.
    /// </summary>
    public string[] UnlockedDailyTaskIds = new string[0];

    /// <summary>
    /// Unity asset names of suspects whose first-encounter intro dialogue
    /// (<see cref="SuspectData.introDialogue"/>) has already played for this save slot.
    /// Populated and consumed by <see cref="SuspectEncounterManager"/>.
    /// </summary>
    public string[] EncounteredSuspectNames = new string[0];

    /// <summary>
    /// Per-suspect persistent state (kill flags, quarantine cooldowns, infection scores).
    /// Populated and consumed by <see cref="SuspectRunRecords"/>.
    /// </summary>
    public SuspectSaveEntry[] SuspectRecords = new SuspectSaveEntry[0];

    /// <summary>Aggregate town population state for the active campaign run.</summary>
    public PopulationSaveData Population = new PopulationSaveData();

    /// <summary>
    /// Per-<see cref="GuardPurchasePoint"/> purchase/arrival state, keyed by each point's stable
    /// persistent ID. Guards still on the way restart their walk on load.
    /// </summary>
    public GuardPurchasePointSaveEntry[] GuardPurchasePoints = Array.Empty<GuardPurchasePointSaveEntry>();

    /// <summary>
    /// True when the booth window glass has been fully smashed and not yet repaired.
    /// Persisted so the broken state survives across play sessions.
    /// </summary>
    public bool IsGlassSmashed;

    /// <summary>
    /// Cumulative hits taken by the booth window glass, i.e. how broken it currently is.
    /// Persisted alongside <see cref="IsGlassSmashed"/> so partial crack damage survives a
    /// session instead of silently resetting to pristine.
    /// </summary>
    public int GlassHits;

    /// <summary>
    /// Total real-time seconds spent in gameplay on this slot. Unlike other progression, this is
    /// persisted independently of day-start checkpoints so reverts never lose time played.
    /// </summary>
    public double PlaytimeSeconds;

    /// <summary>
    /// Anomaly C# type names whose guidebook section the player has opened. Drives the "!"
    /// notifications on the HUD guidebook icon and section tabs. Like <see cref="PlaytimeSeconds"/>,
    /// persisted independently of day-start checkpoints (see <see cref="SaveDataManager.MarkGuidebookAnomaliesSeen"/>).
    /// </summary>
    public string[] SeenGuidebookAnomalyTypeNames = new string[0];

    /// <summary>ISO-8601 string; use LastSavedTime for a parsed DateTime.</summary>
    public string LastSavedRaw;

    /// <summary>
    /// Pickable transforms as of the last day-start checkpoint. Mirrors
    /// <see cref="DayStartWorkdayState"/>.Pickables; kept for older consumers.
    /// </summary>
    public PickableObjectSaveData[] PickableObjects = new PickableObjectSaveData[0];

    /// <summary>
    /// World snapshot for the current day (pickables, carried inventory, scheduled tasks, daily
    /// pickups, cash). Captured right after the day starts, then overwritten when the day reaches
    /// Dusk (<see cref="WorkdaySaveState.Phase"/> = PostShift). Every load and every day-loss retry
    /// restores this snapshot. Field name kept for save-file compatibility.
    /// </summary>
    public WorkdaySaveState DayStartWorkdayState = new WorkdaySaveState();

    /// <summary>True when this slot's checkpoint is <paramref name="day"/>'s Dusk snapshot.</summary>
    public bool IsDuskCheckpointFor(int day)
    {
        WorkdaySaveState state = DayStartWorkdayState;
        return state != null && state.IsValid && state.Day == day &&
               state.Phase == (int)ShiftManager.DayPhase.PostShift;
    }

    [NonSerialized]
    private DateTime _lastSaved;

    public DateTime LastSaved
    {
        get
        {
            if (_lastSaved == default && !string.IsNullOrEmpty(LastSavedRaw))
                DateTime.TryParse(LastSavedRaw, out _lastSaved);
            return _lastSaved;
        }
        set
        {
            _lastSaved = value;
            LastSavedRaw = value.ToString("o");
        }
    }
}
