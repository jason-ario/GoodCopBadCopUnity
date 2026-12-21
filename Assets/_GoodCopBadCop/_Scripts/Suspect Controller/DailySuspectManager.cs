using System;
using System.Collections.Generic;
using UnityEngine;

public class DailySuspectManager : MonoBehaviour
{
    [SerializeField] private SuspectSet allSuspects;
    /// <summary>The current random-lineup pool (may be swapped per day via <see cref="SetSuspectSet"/>).</summary>
    public SuspectSet AllSuspects => allSuspects;
    public List<SuspectData> shiftSuspects;
    [SerializeField] private Vector2 suspectsPerShift;

    [Header("Mutant Intruder")]
    [SerializeField] private MutantLineupSet lineupMutants;
    [SerializeField] private MutantIntruderData mutantIntruderData;
    [SerializeField, Range(0f, 1f)] private float mutantSpawnChance = 0.2f;

    [Header("Doppelganger")]
    [Tooltip("Master switch for lineup doppelgangers. Off while the feature isn't in the game yet — no doppelganger is ever injected, regardless of the lineup set's spawnChance.")]
    [SerializeField] private bool doppelgangersEnabled = false;
    [SerializeField] private DoppelgangerLineupSet lineupDoppelgangers;

    public static DailySuspectManager Instance;

    /// <summary>
    /// SINGLE SOURCE OF TRUTH for "how many suspects the player must process this shift" — the
    /// number shown by the "Process N subjects" objective counter (<see cref="DayBase"/>) and the
    /// Task Page total (<see cref="ProcessResidentsTask"/>). Every lineup slot counts, INCLUDING
    /// injected mutant intruder slots (<see cref="_mutantSlotIndices"/>), doppelgangers and full
    /// mutants. Mutant intruders and full mutants (on encounter end), and suspects melee-killed or
    /// fled before a verdict, are counted as processed via ShiftManager.SuspectResolvedWithoutVerdict
    /// so the counter still reaches this total.
    /// Returns 0 before the lineup has been populated for the day.
    ///
    /// MULTIPLAYER: only authoritative ON THE SERVER. Every peer runs PopulateShiftCharacters with its
    /// own local RNG, so this value differs per client. Client-facing UI must read the replicated
    /// <see cref="ProcessResidentsTask.TotalCount"/> instead (which the server fills from this).
    /// </summary>
    public int TotalSuspectsThisShift => shiftSuspects.Count;

    /// <summary>
    /// Total occupied lineup slots this shift, INCLUDING injected mutant intruder slots. This is
    /// the number of times the lineup actually has to advance before the shift can end. Currently
    /// equal to <see cref="TotalSuspectsThisShift"/>; kept separate so the end-of-shift check
    /// (<see cref="ShiftManager.SetNextSuspectReady"/>) stays independent of the display total.
    /// </summary>
    public int TotalLineupSlotsThisShift => shiftSuspects.Count;

    /// <summary>
    /// True once <see cref="PopulateShiftCharacters"/> has finished running for the current shift.
    /// Callers should treat <see cref="TotalSuspectsThisShift"/> as not-yet-authoritative until this
    /// is true, rather than falling back to a different, secondary count.
    /// </summary>
    public bool IsLineupPopulated { get; private set; }

    private readonly HashSet<int> _mutantSlotIndices = new HashSet<int>();
    private readonly Dictionary<int, DoppelgangerData> _doppelgangerSlots = new Dictionary<int, DoppelgangerData>();
    private MutantSuspectBehaviour _lastSpawnedMutantPrefab;

    /// <summary>
    /// Tracks which lineup slot indices belong to full-mutant civilians — either freshly
    /// fully-mutated (<see cref="SuspectRecord.IsFullyMutated"/>) or a returning
    /// <see cref="SuspectRecord.isLegacyMutant"/> who previously escaped a full-mutant encounter
    /// and hasn't been permanently killed by fire yet.
    /// Populated by <see cref="InjectFullMutantSlots"/> after all other slot injections.
    /// The corresponding <see cref="SuspectData"/> for each index always has
    /// <see cref="SuspectData.fullMutantDialogue"/> assigned.
    /// </summary>
    private readonly HashSet<int> _fullMutantSlotIndices = new HashSet<int>();

    /// <summary>
    /// Tracks which lineup slot indices are replacement suspects (killed civilians that have
    /// re-activated after their replacement window elapsed). These suspects spawn normally
    /// but are initialized via InitializeAsReplacement on SuspectCharacter.
    /// </summary>
    private readonly HashSet<int> _replacementSlotIndices = new HashSet<int>();

    /// <summary>
    /// Infection score given to a guaranteed kill-verdict suspect at spawn. round(78 / 10) = 8,
    /// the disposition chart's "Conversion imminent — Eliminate" band, and still below
    /// <see cref="AnomalyController.FULLY_MUTATED_THRESHOLD"/>.
    /// </summary>
    public const int KillVerdictInfectionScore = 78;

    /// <summary>Lowest persistent infection score that already presents as mutation score 8.</summary>
    private const int KillBandMinInfectionScore = 75;

    /// <summary>
    /// Suspects promoted to the kill band today by <see cref="AssignGuaranteedKillVerdictSuspects"/>.
    /// Keyed by SuspectData (not slot index) so intercept swaps and cheat slot overrides can't
    /// detach the flag from the character. Server-authoritative; clients never spawn.
    /// </summary>
    private readonly HashSet<SuspectData> _killVerdictSuspects = new HashSet<SuspectData>();

    /// <summary>
    /// True when <paramref name="suspect"/> was promoted to the kill band for today's shift and
    /// should spawn with <see cref="KillVerdictInfectionScore"/>.
    /// </summary>
    public bool IsGuaranteedKillVerdictSuspect(SuspectData suspect) =>
        suspect != null && _killVerdictSuspects.Contains(suspect);

    /// <summary>
    /// When assigned, replaces the default random population logic entirely.
    /// The delegate is responsible for populating <see cref="shiftSuspects"/> directly.
    /// Set by a day subclass (e.g. Day_01) and cleared when that day deactivates.
    /// </summary>
    public Action PopulateSuspectOverride;

    private void Awake()
    {
        Instance = this;
    }

    /// <summary>
    /// Replaces the active suspect pool for the upcoming shift.
    /// Called by CampaignManager.AdvanceDay before the shift starts.
    /// </summary>
    public void SetSuspectSet(SuspectSet suspectSet)
    {
        if (suspectSet == null)
        {
            Debug.LogWarning("[DailySuspectManager] SetSuspectSet called with null SuspectSet — keeping current pool.");
            return;
        }

        allSuspects = suspectSet;
        Debug.Log($"[DailySuspectManager] Suspect pool updated to '{suspectSet.name}'.");
    }

    /// <summary>
    /// Replaces the active mutant lineup pool for the upcoming shift.
    /// Call from a day subclass to change which mutants can appear in the lineup.
    /// </summary>
    public void SetMutantLineupSet(MutantLineupSet mutantSet)
    {
        if (mutantSet == null)
        {
            Debug.LogWarning("[DailySuspectManager] SetMutantLineupSet called with null MutantLineupSet — keeping current pool.");
            return;
        }

        lineupMutants = mutantSet;
        Debug.Log($"[DailySuspectManager] Mutant lineup pool updated to '{mutantSet.name}'.");
    }

    /// <summary>
    /// Replaces the active doppelganger lineup pool for the upcoming shift.
    /// Call from a day subclass to control which doppelgangers can appear.
    /// Set <see cref="DoppelgangerLineupSet.spawnChance"/> to 0 on the asset for Days 1–5.
    /// </summary>
    public void SetDoppelgangerLineupSet(DoppelgangerLineupSet doppelgangerSet)
    {
        if (doppelgangerSet == null)
        {
            Debug.LogWarning("[DailySuspectManager] SetDoppelgangerLineupSet called with null DoppelgangerLineupSet — keeping current pool.");
            return;
        }

        lineupDoppelgangers = doppelgangerSet;
        Debug.Log($"[DailySuspectManager] Doppelganger lineup pool updated to '{doppelgangerSet.name}'.");
    }

    private void Start()
    {
        ShiftManager.Instance.OnShiftStart += PopulateShiftCharacters;
    }

    /// <summary>
    /// Marks the current lineup as stale. Called by <see cref="ShiftManager"/> the instant a shift
    /// is clocked in — the call switch is armed immediately, but the new lineup is only built
    /// ~3s later on <see cref="ShiftManager.OnShiftStart"/>. Without this, a switch press inside
    /// that window would read the PREVIOUS shift's lineup (or an empty one after a debug/save
    /// start), and a failed spawn there could call MarkSuspectsComplete and fire Dusk at clock-in.
    /// </summary>
    public void InvalidateLineup()
    {
        IsLineupPopulated = false;
    }

    private void PopulateShiftCharacters()
    {
        shiftSuspects.Clear();
        ResetSlotTracking();
        IsLineupPopulated = false;

        if (PopulateSuspectOverride != null)
        {
            PopulateSuspectOverride.Invoke();
            RemoveInvalidSuspects();
            Debug.Log($"[DailySuspectManager] Shift populated via override — {shiftSuspects.Count} suspect(s).");
            InjectMutantSlots();
            InjectDoppelgangerSlots();
            InjectForcedFullMutantSlots();
            ArrangeMutantSlots();
            InjectFullMutantSlots();
            AssignGuaranteedKillVerdictSuspects();
            IsLineupPopulated = true;
            Debug.Log($"[DailySuspectManager] TotalSuspectsThisShift (override) = {TotalSuspectsThisShift}.");
            return;
        }

        int suspectAmount = GetSuspectAmountForToday();
        DayBase today = CampaignManager.Instance != null ? CampaignManager.Instance.ActiveDay : null;

        List<SuspectData> guaranteed = GetGuaranteedSuspectsForToday(today);
        List<SuspectData> randomSuspects = GetRandomSuspects(Mathf.Max(0, suspectAmount - guaranteed.Count), today, guaranteed);
        foreach (SuspectData g in guaranteed)
        {
            int insertAt = UnityEngine.Random.Range(0, randomSuspects.Count + 1);
            randomSuspects.Insert(insertAt, g);
            Debug.Log($"[DailySuspectManager] Day {today?.DayNumber} guaranteed suspect '{g.name}' placed at base slot {insertAt}.");
        }

        foreach (SuspectData suspectData in randomSuspects)
        {
            int slotIndex = shiftSuspects.Count;
            shiftSuspects.Add(suspectData);

            // If this suspect is a replacement, register their slot so SuspectController
            // can call InitializeAsReplacement instead of the normal init path.
            SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
            if (record != null && record.isReplacement)
            {
                _replacementSlotIndices.Add(slotIndex);
                Debug.Log($"[DailySuspectManager] '{suspectData.name}' replacement slot registered at index {slotIndex}.");
            }
        }

        InjectMutantSlots();
        InjectDoppelgangerSlots();
        InjectForcedFullMutantSlots();
        ArrangeMutantSlots();
        InjectFullMutantSlots();
        AssignGuaranteedKillVerdictSuspects();
        IsLineupPopulated = true;
        Debug.Log($"[DailySuspectManager] TotalSuspectsThisShift = {TotalSuspectsThisShift} (base draw request was {suspectAmount}).");
    }

    /// <summary>
    /// Demo guarantee, driven by <see cref="DayBase.GuaranteedKillVerdictSuspects"/>. Counts the
    /// suspects whose persistent score already presents in the Eliminate band, then promotes
    /// random plain civilians until the quota is met. Must run after every slot injection.
    /// Skips mutant intruder, doppelganger, full-mutant and replacement slots, today's guaranteed
    /// suspects, and the first civilian slot when a tutorial has a forced anomaly init pending
    /// (that slot's spawn bypasses the infection-score path, e.g. Day 2's Blue Veins subject).
    /// </summary>
    private void AssignGuaranteedKillVerdictSuspects()
    {
        DayBase today = CampaignManager.Instance != null ? CampaignManager.Instance.ActiveDay : null;
        int quota = today != null ? today.GuaranteedKillVerdictSuspects : 0;
        if (quota <= 0) return;

        SuspectRunRecords runRecords = SuspectRunRecords.Instance;
        if (runRecords == null) return;

        bool forcedInitPending = SuspectController.ForceNextSuspectClean
                                 || (SuspectController.ForceNextSuspectAnomalyTypes != null && SuspectController.ForceNextSuspectAnomalyTypes.Count > 0)
                                 || SuspectController.ForceNextSuspectAnomalyCount >= 0;
        int forcedInitSlot = -1;
        if (forcedInitPending)
        {
            for (int i = 0; i < shiftSuspects.Count; i++)
            {
                if (shiftSuspects[i] == null || _mutantSlotIndices.Contains(i) || _doppelgangerSlots.ContainsKey(i)) continue;
                forcedInitSlot = i;
                break;
            }
        }

        int alreadyInBand = 0;
        var candidates = new List<SuspectData>();

        for (int i = 0; i < shiftSuspects.Count; i++)
        {
            SuspectData suspect = shiftSuspects[i];
            if (suspect == null || i == forcedInitSlot) continue;
            if (_mutantSlotIndices.Contains(i) || _doppelgangerSlots.ContainsKey(i)) continue;
            if (_fullMutantSlotIndices.Contains(i) || _replacementSlotIndices.Contains(i)) continue;

            SuspectRecord record = runRecords.GetRecord(suspect);
            if (record == null || record.IsFullyMutated || record.isLegacyMutant) continue;

            if (record.infectionScore >= KillBandMinInfectionScore)
            {
                alreadyInBand++;
                continue;
            }

            if (IsGuaranteedToday(today, suspect)) continue;
            candidates.Add(suspect);
        }

        int needed = quota - alreadyInBand;
        while (needed > 0 && candidates.Count > 0)
        {
            int pick = UnityEngine.Random.Range(0, candidates.Count);
            _killVerdictSuspects.Add(candidates[pick]);
            Debug.Log($"[DailySuspectManager] Day {today.DayNumber} guaranteed kill verdict — '{candidates[pick].name}' will spawn in the Eliminate band.");
            candidates.RemoveAt(pick);
            needed--;
        }

        if (needed > 0)
            Debug.LogWarning($"[DailySuspectManager] Day {today.DayNumber} wanted {quota} kill-verdict suspect(s) but only {quota - needed} could be arranged.");
        else
            Debug.Log($"[DailySuspectManager] Day {today.DayNumber} kill-verdict quota {quota}: {alreadyInBand} already in band, {_killVerdictSuspects.Count} promoted.");
    }

    /// <summary>
    /// Returns how many BASE suspects to draw for today's lineup, before any mutant/doppelganger/
    /// full-mutant injection. Uses the active day's <see cref="DayBase.SuspectsToProcess"/> when
    /// configured (>0, the normal case — default 5). Falls back to the legacy random
    /// <see cref="suspectsPerShift"/> range only when the active day explicitly sets its suspect
    /// quota to 0.
    ///
    /// This is a DRAW REQUEST only — NOT the shift's total suspect count. The final total (after
    /// injection) is <see cref="TotalSuspectsThisShift"/>, the single source of truth every other
    /// system (task display, objective counter, end-of-shift check) must read instead.
    /// </summary>
    private int GetSuspectAmountForToday()
    {
        DayBase activeDay = CampaignManager.Instance != null ? CampaignManager.Instance.ActiveDay : null;
        if (activeDay != null && activeDay.SuspectsToProcess > 0)
            return activeDay.SuspectsToProcess;

        return (int)UnityEngine.Random.Range(suspectsPerShift.x, suspectsPerShift.y);
    }

    /// <summary>
    /// Inserts null sentinel entries into shiftSuspects at random positions.
    /// The count is derived from mutantSpawnChance as a percentage of the normal suspect count.
    /// Only runs from Day 2 onwards.
    /// </summary>
    private void InjectMutantSlots()
    {
        if (CampaignManager.Instance != null && CampaignManager.Instance.CurrentDay < 2)
        {
            Debug.Log("[DailySuspectManager] Day 1 — mutant lineup injection skipped.");
            return;
        }

        if (lineupMutants == null || mutantIntruderData == null)
        {
            if (lineupMutants != null && mutantIntruderData == null)
                Debug.LogWarning("[DailySuspectManager] lineupMutants is assigned but mutantIntruderData is null — no mutants will spawn.");
            return;
        }

        if (lineupMutants.mutants == null || lineupMutants.mutants.Count == 0)
        {
            Debug.LogWarning($"[DailySuspectManager] MutantLineupSet '{lineupMutants.name}' has no mutant prefabs — no mutants will spawn.");
            return;
        }

        int normalCount = shiftSuspects.Count;
        if (normalCount == 0) return;

        int mutantCount = Mathf.RoundToInt(normalCount * mutantSpawnChance);
        if (mutantCount <= 0) return;

        for (int i = 0; i < mutantCount; i++)
        {
            int insertIndex = UnityEngine.Random.Range(0, shiftSuspects.Count + 1);
            shiftSuspects.Insert(insertIndex, null);

            // Shift previously recorded indices at or above the insertion point BEFORE
            // registering the new slot, so the new entry itself is never shifted.
            ShiftHashSetIndicesAfterInsert(insertIndex, _mutantSlotIndices);
            ShiftDoppelgangerSlotsAfterInsert(insertIndex);
            ShiftReplacementSlotsAfterInsert(insertIndex);
            _mutantSlotIndices.Add(insertIndex);
        }

        Debug.Log($"[DailySuspectManager] Lineup: {normalCount} suspect(s) + {mutantCount} mutant intruder(s) = {shiftSuspects.Count} total slot(s).");
    }

    /// <summary>
    /// Inserts doppelganger entries into shiftSuspects at random positions after mutant injection.
    /// Uses the target suspect's SuspectData so the existing prefab spawning path works unchanged.
    /// The injected slot is tracked in _doppelgangerSlots so IsDoppelgangerSlot can flag it.
    /// Only runs from Day 2 onwards and only when the spawn chance roll succeeds.
    /// </summary>
    private void InjectDoppelgangerSlots()
    {
        if (CampaignManager.Instance != null && CampaignManager.Instance.CurrentDay < 2)
        {
            Debug.Log("[DailySuspectManager] Day 1 — doppelganger injection skipped.");
            return;
        }

        if (!doppelgangersEnabled)
        {
            Debug.Log("[DailySuspectManager] Doppelgangers are disabled — injection skipped.");
            return;
        }

        if (lineupDoppelgangers == null)
            return;

        if (lineupDoppelgangers.doppelgangers == null || lineupDoppelgangers.doppelgangers.Count == 0)
        {
            Debug.LogWarning($"[DailySuspectManager] DoppelgangerLineupSet '{lineupDoppelgangers.name}' has no entries — skipping injection.");
            return;
        }

        if (UnityEngine.Random.value > lineupDoppelgangers.spawnChance)
        {
            Debug.Log("[DailySuspectManager] Doppelganger spawn chance not met — skipping injection.");
            return;
        }

        DoppelgangerData doppelgangerData = PickEligibleDoppelganger();
        if (doppelgangerData == null)
        {
            Debug.Log("[DailySuspectManager] No eligible doppelganger target today — skipping injection.");
            return;
        }

        int insertIndex = UnityEngine.Random.Range(0, shiftSuspects.Count + 1);

        // Insert the target's SuspectData so the existing prefab spawn path resolves the prefab normally.
        shiftSuspects.Insert(insertIndex, doppelgangerData.targetSuspect);

        // Shift all existing mutant and doppelganger slot indices that sit at or above the insertion point.
        ShiftHashSetIndicesAfterInsert(insertIndex, _mutantSlotIndices);
        ShiftDoppelgangerSlotsAfterInsert(insertIndex);
        ShiftReplacementSlotsAfterInsert(insertIndex);

        _doppelgangerSlots[insertIndex] = doppelgangerData;

        Debug.Log($"[DailySuspectManager] Doppelganger of '{doppelgangerData.targetSuspect.name}' injected at lineup index {insertIndex}. Total slots: {shiftSuspects.Count}.");
    }

    /// <summary>
    /// Picks a random doppelganger whose target can legitimately be "at the checkpoint" today.
    /// The target must not already be in today's lineup (otherwise the real suspect and their
    /// double both walk up, and quarantining or killing the real one still lets the double
    /// arrive), must be alive (or an activated replacement, mirroring the random draw), must not
    /// be serving a quarantine (including one that started today), must not be excluded today,
    /// and must not have a live full-mutant instance elsewhere.
    /// </summary>
    private DoppelgangerData PickEligibleDoppelganger()
    {
        DayBase today = CampaignManager.Instance != null ? CampaignManager.Instance.ActiveDay : null;
        int currentDay = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 1;
        SuspectRunRecords runRecords = SuspectRunRecords.Instance;

        var eligible = new List<DoppelgangerData>();
        foreach (DoppelgangerData data in lineupDoppelgangers.doppelgangers)
        {
            if (data == null) continue;

            SuspectData target = data.targetSuspect;
            if (target == null)
            {
                Debug.LogWarning($"[DailySuspectManager] DoppelgangerData '{data.name}' has no targetSuspect assigned — not eligible.");
                continue;
            }

            if (target.CharacterPrefab == null)
            {
                Debug.LogWarning($"[DailySuspectManager] DoppelgangerData target '{target.name}' has no CharacterPrefab — not eligible.");
                continue;
            }

            if (IsExcludedToday(today, target)) continue;
            if (shiftSuspects.Contains(target)) continue;

            SuspectRecord record = runRecords?.GetRecord(target);
            if (record != null)
            {
                if (record.isKilled && !record.isReplacement) continue;
                if (record.IsOnQuarantineCooldown(currentDay)) continue;
                if (runRecords.GetRemainingQuarantineDays(record, currentDay) > 0) continue;
                if (runRecords.IsFullMutantInstanceActive(target)) continue;
            }

            eligible.Add(data);
        }

        return eligible.Count > 0 ? eligible[UnityEngine.Random.Range(0, eligible.Count)] : null;
    }

    /// <summary>
    /// Shifts all entries in the given HashSet that are >= insertIndex up by one.
    /// Must be called BEFORE the newly inserted slot is registered in any tracking set —
    /// an existing entry sitting exactly at insertIndex was pushed to insertIndex + 1 by the
    /// list insert and must move with it.
    /// </summary>
    private static void ShiftHashSetIndicesAfterInsert(int insertIndex, HashSet<int> indices)
    {
        List<int> toShift = new List<int>();
        foreach (int idx in indices)
        {
            if (idx >= insertIndex)
                toShift.Add(idx);
        }

        // Remove all first, then re-add, so consecutive indices never collide mid-shift.
        foreach (int idx in toShift)
            indices.Remove(idx);
        foreach (int idx in toShift)
            indices.Add(idx + 1);
    }

    /// <summary>
    /// Re-places every mutant intruder slot so that (a) no two mutant intruders are ever back to
    /// back and (b) the lineup never ENDS with a mutant intruder. Each mutant is placed in a
    /// distinct random "gap" immediately before a non-mutant slot, so every mutant is always
    /// followed by a real suspect. The relative order of non-mutant slots is preserved and their
    /// doppelganger/replacement/full-mutant tracking is carried over to the new indices.
    /// If there are more mutants than non-mutant slots, the excess mutants are dropped (logged).
    /// Must run after every slot insertion and before <see cref="InjectFullMutantSlots"/>.
    /// </summary>
    private void ArrangeMutantSlots()
    {
        int mutantCount = _mutantSlotIndices.Count;
        bool teaching = CampaignManager.Instance?.ActiveDay is Day_07;
        if (mutantCount == 0 && !teaching) return;

        var realSuspects = new List<SuspectData>();
        var realDoppelgangers = new List<DoppelgangerData>();
        var realIsReplacement = new List<bool>();
        var realIsFullMutant = new List<bool>();
        int instructorSlot = -1;

        for (int i = 0; i < shiftSuspects.Count; i++)
        {
            if (_mutantSlotIndices.Contains(i)) continue;
            if (teaching && instructorSlot < 0 && shiftSuspects[i] != null && shiftSuspects[i].GivesPaperwork &&
                !_doppelgangerSlots.ContainsKey(i) && !_fullMutantSlotIndices.Contains(i) &&
                !IsFullMutantSlotCandidate(i, SuspectRunRecords.Instance, false, out _))
                instructorSlot = realSuspects.Count;
            realSuspects.Add(shiftSuspects[i]);
            realDoppelgangers.Add(_doppelgangerSlots.TryGetValue(i, out DoppelgangerData d) ? d : null);
            realIsReplacement.Add(_replacementSlotIndices.Contains(i));
            realIsFullMutant.Add(_fullMutantSlotIndices.Contains(i));
        }

        int realCount = realSuspects.Count;
        if (realCount == 0)
        {
            Debug.LogWarning("[DailySuspectManager] Lineup contains only mutant slots — cannot space them out.");
            return;
        }

        // Gap g = directly before real slot g. There is no gap after the last real slot, which
        // keeps a mutant off the tail and guarantees no two mutants are adjacent.
        // The first Day 7 handover teaches baggage checks. Keep all corresponding slot flags aligned.
        if (instructorSlot > 0)
        {
            MoveToFront(realSuspects, instructorSlot);
            MoveToFront(realDoppelgangers, instructorSlot);
            MoveToFront(realIsReplacement, instructorSlot);
            MoveToFront(realIsFullMutant, instructorSlot);
        }
        int firstGap = teaching ? 1 : 0;
        int placeable = Mathf.Min(mutantCount, realCount - firstGap);
        if (placeable < mutantCount)
            Debug.LogWarning($"[DailySuspectManager] {mutantCount} mutant intruder(s) but only {realCount} other slot(s) — dropping {mutantCount - placeable} so no two mutants are back to back.");

        var gaps = new List<int>(realCount);
        for (int g = firstGap; g < realCount; g++) gaps.Add(g);
        for (int k = 0; k < placeable; k++)
        {
            int swap = UnityEngine.Random.Range(k, gaps.Count);
            (gaps[k], gaps[swap]) = (gaps[swap], gaps[k]);
        }
        var chosenGaps = new HashSet<int>(gaps.GetRange(0, placeable));

        shiftSuspects.Clear();
        _mutantSlotIndices.Clear();
        _doppelgangerSlots.Clear();
        _replacementSlotIndices.Clear();
        _fullMutantSlotIndices.Clear();

        for (int g = 0; g < realCount; g++)
        {
            if (chosenGaps.Contains(g))
            {
                _mutantSlotIndices.Add(shiftSuspects.Count);
                shiftSuspects.Add(null);
            }

            int index = shiftSuspects.Count;
            shiftSuspects.Add(realSuspects[g]);
            if (realDoppelgangers[g] != null) _doppelgangerSlots[index] = realDoppelgangers[g];
            if (realIsReplacement[g]) _replacementSlotIndices.Add(index);
            if (realIsFullMutant[g]) _fullMutantSlotIndices.Add(index);
        }

        Debug.Log($"[DailySuspectManager] Mutant intruder slots spaced out at [{string.Join(", ", _mutantSlotIndices)}] of {shiftSuspects.Count} — none back to back, none last.");
    }

    /// <summary>
    /// Shifts all doppelganger slot keys that are >= insertIndex up by one.
    /// Called before the new entry is written to _doppelgangerSlots.
    /// </summary>
    private void ShiftDoppelgangerSlotsAfterInsert(int insertIndex)
    {
        List<int> toShift = new List<int>();
        foreach (int idx in _doppelgangerSlots.Keys)
        {
            if (idx >= insertIndex)
                toShift.Add(idx);
        }

        foreach (int idx in toShift)
        {
            DoppelgangerData data = _doppelgangerSlots[idx];
            _doppelgangerSlots.Remove(idx);
            _doppelgangerSlots[idx + 1] = data;
        }
    }

    /// <summary>
    /// Shifts all replacement slot indices that are >= insertIndex up by one.
    /// Called after a mutant or doppelganger is inserted ahead of existing replacement slots.
    /// </summary>
    private void ShiftReplacementSlotsAfterInsert(int insertIndex)
    {
        ShiftHashSetIndicesAfterInsert(insertIndex, _replacementSlotIndices);
    }

    /// <summary>Clears all slot index tracking for the new shift.</summary>
    private void ResetSlotTracking()
    {
        _mutantSlotIndices.Clear();
        _doppelgangerSlots.Clear();
        _fullMutantSlotIndices.Clear();
        _replacementSlotIndices.Clear();
        _killVerdictSuspects.Clear();
        _lastSpawnedMutantPrefab = null;
    }

    /// <summary>
    /// Records the mutant that successfully entered the lineup so the next mutant selection can
    /// avoid repeating the same prefab when another pool entry is available.
    /// </summary>
    public void RecordMutantSpawn(MutantSuspectBehaviour mutantPrefab)
    {
        if (mutantPrefab != null)
            _lastSpawnedMutantPrefab = mutantPrefab;
    }

    /// <summary>
    /// Returns a random mutant prefab and config from the current pool, avoiding the most recently
    /// spawned mutant whenever the pool contains an alternative. Used by debug tools to force a
    /// mutant spawn outside of the normal lineup injection flow.
    /// Returns false (with null outs) if no pool or config is assigned.
    /// </summary>
    public bool TryGetRandomMutant(out MutantSuspectBehaviour selectedPrefab, out MutantIntruderData data)
    {
        data = mutantIntruderData;
        selectedPrefab = null;

        if (lineupMutants == null || mutantIntruderData == null)
        {
            Debug.LogWarning("[DailySuspectManager] TryGetRandomMutant: lineupMutants or mutantIntruderData is not assigned.");
            return false;
        }

        selectedPrefab = lineupMutants.GetRandomExcluding(_lastSpawnedMutantPrefab);
        return selectedPrefab != null;
    }

    /// <summary>
    /// Returns a random DoppelgangerData from the current pool, ignoring slot indices.
    /// Used by debug tools to force a doppelganger spawn outside of the normal injection flow.
    /// Returns false with a null out if no pool is assigned or the pool is empty.
    /// </summary>
    public bool TryGetRandomDoppelganger(out DoppelgangerData data)
    {
        data = null;

        if (lineupDoppelgangers == null)
        {
            Debug.LogWarning("[DailySuspectManager] TryGetRandomDoppelganger: lineupDoppelgangers is not assigned.");
            return false;
        }

        data = lineupDoppelgangers.GetRandom();
        return data != null;
    }

    /// <summary>
    /// Returns true if the given lineup index is a mutant intrusion slot.
    /// Outputs a random prefab which avoids the most recently spawned mutant whenever another
    /// valid mutant exists in the current pool, plus the shared config data.
    /// </summary>
    public bool IsMutantSlot(int lineupIndex, out MutantSuspectBehaviour selectedPrefab, out MutantIntruderData data)
    {
        data = mutantIntruderData;
        selectedPrefab = null;

        if (!_mutantSlotIndices.Contains(lineupIndex) || lineupMutants == null)
            return false;

        selectedPrefab = lineupMutants.GetRandomExcluding(_lastSpawnedMutantPrefab);
        return selectedPrefab != null;
    }

    /// <summary>
    /// Returns true if the given lineup index is a doppelganger slot.
    /// Outputs the DoppelgangerData that controls anomaly loadout and visual modifiers.
    /// </summary>
    public bool IsDoppelgangerSlot(int lineupIndex, out DoppelgangerData data)
    {
        return _doppelgangerSlots.TryGetValue(lineupIndex, out data);
    }

    /// <summary>
    /// Returns true if the given lineup index is a replacement slot — a killed suspect
    /// whose replacement version has activated after the replacement window elapsed.
    /// These are spawned normally but initialized via SuspectCharacter.InitializeAsReplacement.
    /// </summary>
    public bool IsReplacementSlot(int lineupIndex)
    {
        return _replacementSlotIndices.Contains(lineupIndex);
    }

    /// <summary>
    /// Scans the final populated lineup and registers any slot whose suspect has crossed the
    /// fully-mutated threshold, OR is a returning <see cref="SuspectRecord.isLegacyMutant"/>
    /// (previously escaped a full-mutant encounter and hasn't been permanently killed by fire) —
    /// AND has a <see cref="SuspectData.fullMutantDialogue"/> assigned. Skips any suspect that
    /// already has a live full-mutant instance elsewhere in the scene (e.g. currently roaming as
    /// a <see cref="MutantSpawner"/> world spawn) — see <see cref="SuspectRunRecords.IsFullMutantInstanceActive"/>
    /// — since only one instance of a given character may exist at a time.
    /// Must run after all other injections so indices are stable.
    /// Doppelganger, mutant-intruder, and replacement slots are never double-flagged.
    /// </summary>
    /// <summary>
    /// Demo-only override, driven by <see cref="DayBase.ForceEarlyFullMutants"/> /
    /// <see cref="DayBase.ForcedFullMutantCount"/> on the active day. Guarantees 1–2 full mutants in
    /// today's lineup whenever any eligible suspect exists, preferring suspects the player has already
    /// seen and never quarantined (see <see cref="SelectForcedFullMutantCandidates"/> for the fallback
    /// tiers), forces their infection score to the fully-mutated threshold via
    /// <see cref="SuspectRunRecords.ForceFullMutation"/>, and inserts each into today's lineup at a
    /// random slot — mirroring <see cref="InjectDoppelgangerSlots"/>. Must run after mutant-intruder
    /// and doppelganger injection (so slot indices are stable) and before
    /// <see cref="InjectFullMutantSlots"/>, whose normal scan then flags these slots automatically
    /// now that each candidate reads as fully mutated.
    /// </summary>
    private void InjectForcedFullMutantSlots()
    {
        DayBase activeDay = CampaignManager.Instance != null ? CampaignManager.Instance.ActiveDay : null;
        if (activeDay == null || !activeDay.ForceEarlyFullMutants) return;

        SuspectRunRecords runRecords = SuspectRunRecords.Instance;
        if (runRecords == null)
        {
            Debug.LogWarning("[DailySuspectManager] ForceEarlyFullMutants is enabled but SuspectRunRecords is not available — skipping.");
            return;
        }

        int currentDay = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 1;
        int targetCount = Mathf.Clamp(activeDay.ForcedFullMutantCount, 1, 2);

        // Top up only: full mutants already occurring naturally in today's draw count toward the target.
        int naturalCount = CountNaturalFullMutantSlots();
        int desiredCount = targetCount - naturalCount;
        if (desiredCount <= 0)
        {
            Debug.Log($"[DailySuspectManager] ForceEarlyFullMutants target {targetCount} already met by {naturalCount} natural full mutant(s) — none forced.");
            return;
        }
        if (naturalCount > 0)
            Debug.Log($"[DailySuspectManager] ForceEarlyFullMutants target {targetCount}: {naturalCount} natural full mutant(s) in lineup — forcing {desiredCount} more.");

        List<SuspectRecord> chosenRecords = SelectForcedFullMutantCandidates(runRecords, activeDay, currentDay, desiredCount);

        if (chosenRecords.Count == 0)
        {
            Debug.LogWarning("[DailySuspectManager] ForceEarlyFullMutants enabled but no living, non-quarantined suspect with a fullMutantDialogue was available — none injected.");
            return;
        }

        if (chosenRecords.Count < desiredCount)
            Debug.LogWarning($"[DailySuspectManager] ForceEarlyFullMutants wanted {desiredCount} but only {chosenRecords.Count} suspect(s) could be forced.");

        foreach (SuspectRecord chosen in chosenRecords)
        {
            runRecords.ForceFullMutation(chosen.SuspectData);

            int insertIndex = UnityEngine.Random.Range(0, shiftSuspects.Count + 1);
            shiftSuspects.Insert(insertIndex, chosen.SuspectData);

            ShiftHashSetIndicesAfterInsert(insertIndex, _mutantSlotIndices);
            ShiftDoppelgangerSlotsAfterInsert(insertIndex);
            ShiftReplacementSlotsAfterInsert(insertIndex);
            ShiftHashSetIndicesAfterInsert(insertIndex, _fullMutantSlotIndices);

            Debug.Log($"[DailySuspectManager] Demo override — forced '{chosen.SuspectData.name}' into today's lineup as an early full mutant (slot {insertIndex}).");
        }
    }

    /// <summary>
    /// Picks up to <paramref name="desiredCount"/> suspects for <see cref="InjectForcedFullMutantSlots"/>,
    /// relaxing the criteria tier by tier so the scripted beat still happens when the preferred
    /// pool is empty (common on Day 3: the most-infected seen suspects are exactly the ones the
    /// player quarantined or killed).
    ///
    /// Hard requirements for every tier: alive, not a replacement, has a fullMutantDialogue and a
    /// CharacterPrefab, no live full-mutant instance elsewhere, not already in today's draw, and
    /// not currently serving a quarantine.
    ///
    ///   Tier 0 — seen before, never quarantined, score ≥ ForcedFullMutantMinScore (random pick).
    ///   Tier 1 — seen before, never quarantined, any score (highest score first).
    ///   Tier 2 — seen before, quarantine finished (highest score first).
    ///   Tier 3 — never seen (highest score first), last resort so the beat is never skipped.
    /// </summary>
    private List<SuspectRecord> SelectForcedFullMutantCandidates(SuspectRunRecords runRecords, DayBase activeDay, int currentDay, int desiredCount)
    {
        var tiers = new List<SuspectRecord>[4];
        for (int t = 0; t < tiers.Length; t++) tiers[t] = new List<SuspectRecord>();

        foreach (SuspectRecord record in runRecords.Records)
        {
            if (record == null || record.SuspectData == null) continue;
            if (record.isKilled || record.isReplacement) continue;
            if (record.SuspectData.fullMutantDialogue == null) continue;
            if (record.SuspectData.CharacterPrefab == null) continue;
            if (runRecords.IsFullMutantInstanceActive(record.SuspectData)) continue;
            if (shiftSuspects.Contains(record.SuspectData)) continue;
            if (record.IsOnQuarantineCooldown(currentDay)) continue;
            if (IsExcludedToday(activeDay, record.SuspectData)) continue;
            if (runRecords.GetRemainingQuarantineDays(record, currentDay) > 0) continue;

            bool seen = record.daysShown > 0;
            bool neverQuarantined = record.quarantinedOnDay < 0;

            if (!seen)
                tiers[3].Add(record);
            else if (!neverQuarantined)
                tiers[2].Add(record);
            else if (record.infectionScore >= activeDay.ForcedFullMutantMinScore)
                tiers[0].Add(record);
            else
                tiers[1].Add(record);
        }

        for (int t = 1; t < tiers.Length; t++)
            tiers[t].Sort((a, b) => b.infectionScore.CompareTo(a.infectionScore));

        var chosen = new List<SuspectRecord>(desiredCount);

        for (int t = 0; t < tiers.Length && chosen.Count < desiredCount; t++)
        {
            List<SuspectRecord> pool = tiers[t];
            while (chosen.Count < desiredCount && pool.Count > 0)
            {
                int pick = t == 0 ? UnityEngine.Random.Range(0, pool.Count) : 0;
                SuspectRecord record = pool[pick];
                pool.RemoveAt(pick);
                chosen.Add(record);

                if (t > 0)
                    Debug.Log($"[DailySuspectManager] ForceEarlyFullMutants fallback tier {t} — picked '{record.SuspectData.name}' (score {record.infectionScore}, daysShown {record.daysShown}, quarantinedOnDay {record.quarantinedOnDay}).");
            }
        }

        return chosen;
    }

    private void InjectFullMutantSlots()
    {
        SuspectRunRecords runRecords = SuspectRunRecords.Instance;

        for (int i = 0; i < shiftSuspects.Count; i++)
        {
            if (!IsFullMutantSlotCandidate(i, runRecords, logSkips: true, out SuspectRecord record)) continue;

            _fullMutantSlotIndices.Add(i);
            Debug.Log($"[DailySuspectManager] '{shiftSuspects[i].name}' is {(record.IsFullyMutated ? "fully mutated" : "a legacy mutant")} — slot {i} flagged as full mutant.");
        }
    }

    /// <summary>
    /// Number of slots already in today's lineup that <see cref="InjectFullMutantSlots"/> will flag
    /// as full mutants on its own (naturally fully mutated or returning legacy mutants). Used by
    /// <see cref="InjectForcedFullMutantSlots"/> so forced full mutants only top up to the target.
    /// </summary>
    private int CountNaturalFullMutantSlots()
    {
        SuspectRunRecords runRecords = SuspectRunRecords.Instance;
        int count = 0;
        for (int i = 0; i < shiftSuspects.Count; i++)
        {
            if (IsFullMutantSlotCandidate(i, runRecords, logSkips: false, out _)) count++;
        }
        return count;
    }

    /// <summary>
    /// Single eligibility rule for "this lineup slot is a full mutant". Shared by
    /// <see cref="InjectFullMutantSlots"/> and <see cref="CountNaturalFullMutantSlots"/> so the
    /// count and the flagging always agree — put any new full-mutant rule here.
    /// </summary>
    private bool IsFullMutantSlotCandidate(int i, SuspectRunRecords runRecords, bool logSkips, out SuspectRecord record)
    {
        record = null;
        SuspectData suspect = shiftSuspects[i];
        if (suspect == null) return false;
        if (_mutantSlotIndices.Contains(i)) return false;
        if (_doppelgangerSlots.ContainsKey(i)) return false;
        if (_replacementSlotIndices.Contains(i)) return false;

        record = runRecords?.GetRecord(suspect);
        if (record == null || !(record.IsFullyMutated || record.isLegacyMutant)) return false;

        // First-time full mutants need their reveal conversation; returning ones skip it and
        // attack the window immediately, so they don't need a dialogue asset.
        if (suspect.fullMutantDialogue == null && !record.HasCompletedFullMutantEncounter) return false;

        if (runRecords.IsFullMutantInstanceActive(suspect))
        {
            if (logSkips)
                Debug.Log($"[DailySuspectManager] '{suspect.name}' already has a live full-mutant instance elsewhere — slot {i} not flagged as full mutant.");
            return false;
        }

        return true;
    }

    private static bool IsExcludedToday(DayBase today, SuspectData suspect) =>
        today != null && today.ExcludedSuspects != null && Array.IndexOf(today.ExcludedSuspects, suspect) >= 0;

    private static bool IsGuaranteedToday(DayBase today, SuspectData suspect) =>
        suspect != null && today != null && today.GuaranteedSuspects != null && Array.IndexOf(today.GuaranteedSuspects, suspect) >= 0;

    /// <summary>
    /// Valid, de-duplicated <see cref="DayBase.GuaranteedSuspects"/> for today. Applies the same
    /// kill / quarantine-cooldown rules as the random draw — a guaranteed suspect who is dead
    /// (and not a replacement) or quarantined is skipped with a warning rather than resurrected.
    /// </summary>
    private List<SuspectData> GetGuaranteedSuspectsForToday(DayBase today)
    {
        var result = new List<SuspectData>();
        if (today == null || today.GuaranteedSuspects == null) return result;

        int currentDay = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 1;

        foreach (SuspectData suspect in today.GuaranteedSuspects)
        {
            if (suspect == null || result.Contains(suspect)) continue;

            if (suspect.CharacterPrefab == null)
            {
                Debug.LogWarning($"[DailySuspectManager] Guaranteed suspect '{suspect.name}' has no CharacterPrefab — skipped.");
                continue;
            }

            if (IsExcludedToday(today, suspect))
            {
                Debug.LogWarning($"[DailySuspectManager] '{suspect.name}' is both guaranteed and excluded on day {today.DayNumber} — exclusion wins.");
                continue;
            }

            SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspect);
            if (record != null && record.isKilled && !record.isReplacement)
            {
                Debug.LogWarning($"[DailySuspectManager] Guaranteed suspect '{suspect.name}' is dead — skipped on day {today.DayNumber}.");
                continue;
            }

            if (record != null && record.IsOnQuarantineCooldown(currentDay))
            {
                Debug.LogWarning($"[DailySuspectManager] Guaranteed suspect '{suspect.name}' is on quarantine cooldown — skipped on day {today.DayNumber}.");
                continue;
            }

            result.Add(suspect);
        }

        return result;
    }

    /// <summary>
    /// Server-side. Called right before a scripted intercept (e.g. Ocho) consumes lineup slot
    /// <paramref name="consumedIndex"/>. If that slot holds one of today's guaranteed suspects,
    /// she is swapped with the next later plain-civilian slot, so the intercept eats that
    /// suspect's turn instead and the guaranteed appearance still happens.
    /// </summary>
    public void PreserveGuaranteedSuspectFromIntercept(int consumedIndex)
    {
        if (shiftSuspects == null || consumedIndex < 0 || consumedIndex >= shiftSuspects.Count) return;

        DayBase today = CampaignManager.Instance != null ? CampaignManager.Instance.ActiveDay : null;
        SuspectData guaranteed = shiftSuspects[consumedIndex];
        if (!IsGuaranteedToday(today, guaranteed) || _doppelgangerSlots.ContainsKey(consumedIndex)) return;

        for (int j = consumedIndex + 1; j < shiftSuspects.Count; j++)
        {
            SuspectData other = shiftSuspects[j];
            if (other == null || _mutantSlotIndices.Contains(j) || _doppelgangerSlots.ContainsKey(j) || IsGuaranteedToday(today, other))
                continue;

            shiftSuspects[consumedIndex] = other;
            shiftSuspects[j] = guaranteed;
            SwapMembership(_replacementSlotIndices, consumedIndex, j);
            SwapMembership(_fullMutantSlotIndices, consumedIndex, j);
            Debug.Log($"[DailySuspectManager] Intercept at slot {consumedIndex} — moved guaranteed '{guaranteed.name}' to slot {j}; '{other.name}' loses the turn instead.");
            return;
        }

        Debug.LogWarning($"[DailySuspectManager] Intercept at slot {consumedIndex} consumes guaranteed '{guaranteed.name}' — no later civilian slot to swap with.");
    }

    private static void MoveToFront<T>(List<T> items, int index)
    {
        var item = items[index];
        items.RemoveAt(index);
        items.Insert(0, item);
    }

    private static void SwapMembership(HashSet<int> set, int a, int b)
    {
        bool hasA = set.Remove(a);
        bool hasB = set.Remove(b);
        if (hasA) set.Add(b);
        if (hasB) set.Add(a);
    }

    /// <summary>
    /// Debug/cheat, server-side. Overwrites lineup slot <paramref name="lineupIndex"/> with
    /// <paramref name="suspect"/> as a plain civilian: its mutant-intruder, doppelganger,
    /// replacement and full-mutant flags are cleared. If <paramref name="suspect"/> already holds
    /// a later slot, the two slots swap so the forced character never appears twice; the
    /// displaced character takes that later slot instead. Slot count is unchanged, so
    /// <see cref="TotalSuspectsThisShift"/> is unchanged.
    /// Returns false if the index is out of range.
    /// </summary>
    public bool ForceSuspectIntoSlot(int lineupIndex, SuspectData suspect)
    {
        if (suspect == null || shiftSuspects == null || lineupIndex < 0 || lineupIndex >= shiftSuspects.Count)
            return false;

        SuspectData displaced = shiftSuspects[lineupIndex];
        int laterIndex = shiftSuspects.IndexOf(suspect, lineupIndex + 1);
        if (laterIndex >= 0)
        {
            shiftSuspects[laterIndex] = displaced;
            ClearSlotFlags(laterIndex);
        }

        shiftSuspects[lineupIndex] = suspect;
        ClearSlotFlags(lineupIndex);

        Debug.Log($"[DailySuspectManager] Forced '{suspect.name}' into slot {lineupIndex}" +
                  (displaced != null ? $", replacing '{displaced.name}'" : ", replacing a mutant-intruder slot") +
                  (laterIndex >= 0 ? $" (swapped with her later slot {laterIndex})." : "."));
        return true;
    }

    private void ClearSlotFlags(int lineupIndex)
    {
        _mutantSlotIndices.Remove(lineupIndex);
        _doppelgangerSlots.Remove(lineupIndex);
        _replacementSlotIndices.Remove(lineupIndex);
        _fullMutantSlotIndices.Remove(lineupIndex);
    }

    /// <summary>
    /// Returns true if the given lineup index is a fully-mutated civilian slot.
    /// Outputs the suspect's <see cref="SuspectData"/> so the caller can read it directly.
    /// </summary>
    public bool IsFullMutantSlot(int lineupIndex, out SuspectData suspectData)
    {
        suspectData = null;
        if (!_fullMutantSlotIndices.Contains(lineupIndex)) return false;
        suspectData = lineupIndex < shiftSuspects.Count ? shiftSuspects[lineupIndex] : null;
        return suspectData != null;
    }

    /// <summary>
    /// True when the given lineup slot is a full mutant who already had their full-mutant
    /// conversation on an earlier visit — they skip dialogue/paperwork and attack the window.
    /// </summary>
    public bool IsReturningFullMutantSlot(int lineupIndex)
    {
        if (!IsFullMutantSlot(lineupIndex, out SuspectData data)) return false;
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(data);
        return record != null && record.HasCompletedFullMutantEncounter;
    }

    public IEnumerable<Texture> GetIdPhotoPool()
    {
        IEnumerable<SuspectData> source = allSuspects != null && allSuspects.suspects != null
            ? allSuspects.suspects
            : shiftSuspects;

        if (source == null)
            yield break;

        foreach (SuspectData suspect in source)
        {
            if (suspect != null && suspect.IDPhoto != null)
                yield return suspect.IDPhoto;
        }
    }

    private List<SuspectData> GetRandomSuspects(int amount, DayBase today, List<SuspectData> alreadyPicked)
    {
        List<SuspectData> randomSuspects = new List<SuspectData>();
        List<SuspectData> availableSuspects = new List<SuspectData>();

        int currentDay = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 1;

        foreach (SuspectData suspect in allSuspects.suspects)
        {
            if (suspect == null)
            {
                Debug.LogWarning($"[DailySuspectManager] SuspectSet '{allSuspects.name}' contains a null SuspectData entry — skipping.");
                continue;
            }

            if (IsExcludedToday(today, suspect) || alreadyPicked.Contains(suspect))
                continue;

            if (suspect.CharacterPrefab == null)
            {
                Debug.LogWarning($"[DailySuspectManager] SuspectData '{suspect.name}' has no CharacterPrefab assigned — skipping.");
                continue;
            }

            SuspectRecord runRecord = SuspectRunRecords.Instance?.GetRecord(suspect);

            // Permanently exclude suspects that were killed this session — UNLESS their
            // replacement has activated, in which case they re-enter the pool.
            if (runRecord != null && runRecord.isKilled)
            {
                if (runRecord.isReplacement)
                {
                    Debug.Log($"[DailySuspectManager] '{suspect.name}' re-entering pool as replacement.");
                    // Fall through — included as an available suspect.
                }
                else
                {
                    Debug.Log($"[DailySuspectManager] '{suspect.name}' excluded — killed.");
                    continue;
                }
            }

            // Exclude suspects still serving their quarantine cooldown.
            if (runRecord != null && runRecord.IsOnQuarantineCooldown(currentDay))
            {
                Debug.Log($"[DailySuspectManager] '{suspect.name}' excluded — on quarantine cooldown (quarantined on day {runRecord.quarantinedOnDay}).");
                continue;
            }

            availableSuspects.Add(suspect);
        }

        for (int i = 0; i < amount && availableSuspects.Count > 0; i++)
        {
            int randomIndex = UnityEngine.Random.Range(0, availableSuspects.Count);
            randomSuspects.Add(availableSuspects[randomIndex]);
            availableSuspects.RemoveAt(randomIndex);
        }

        return randomSuspects;
    }

    /// <summary>
    /// Removes any entries from <see cref="shiftSuspects"/> that are null or have no
    /// <see cref="SuspectData.CharacterPrefab"/> assigned. Intended for use after an
    /// override delegate populates the list, where data validity cannot be guaranteed.
    /// </summary>
    private void RemoveInvalidSuspects()
    {
        for (int i = shiftSuspects.Count - 1; i >= 0; i--)
        {
            SuspectData suspect = shiftSuspects[i];

            if (suspect == null)
            {
                Debug.LogWarning($"[DailySuspectManager] Override added a null SuspectData at index {i} — removing.");
                shiftSuspects.RemoveAt(i);
                continue;
            }

            if (suspect.CharacterPrefab == null)
            {
                Debug.LogWarning($"[DailySuspectManager] Override added SuspectData '{suspect.name}' with no CharacterPrefab at index {i} — removing.");
                shiftSuspects.RemoveAt(i);
            }
        }
    }
}
