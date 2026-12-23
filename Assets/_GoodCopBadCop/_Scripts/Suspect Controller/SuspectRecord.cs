using System;
using UnityEngine;

[Serializable]
public class SuspectRecord
{
    public SuspectData SuspectData;
    public int daysShown = 0;
    public int lastDayShown = 0;
    public int infectionScore = 0;

    /// <summary>
    /// True when the suspect's infection score has reached or exceeded the fully-mutated
    /// threshold. Used by AdvanceDayInfection to decide whether quarantine has any effect.
    /// For the observable in-game signal (all categories active) use
    /// <see cref="AnomalyController.IsFullyMutated"/> on the spawned character instead.
    /// </summary>
    public bool IsFullyMutated => infectionScore >= AnomalyController.FULLY_MUTATED_THRESHOLD;

    /// <summary>
    /// Population deaths use the design-facing mutant threshold, not the full
    /// transformation threshold. A suspect becomes eligible if they are passed
    /// while their persisted mutation score is above 80 or they visibly present
    /// more than 10 active anomalies.
    /// </summary>
    public bool IsPopulationMutantByScore => infectionScore > 80;

    /// <summary>
    /// When true, the next AdvanceDayInfection resets infectionScore to the suspect's base level
    /// (applied after a Quarantine verdict). Has no effect if IsFullyMutated is true.
    /// </summary>
    public bool pendingVaccineReset;

    /// <summary>When true the suspect is dead and awaiting replacement.</summary>
    public bool isKilled;

    /// <summary>
    /// True when this suspect has escaped a full-mutant booth encounter alive — beaten (health
    /// depleted by non-fire damage while <see cref="MutantEnemy"/>'s fleeInsteadOfDie is active)
    /// and fled into the woods instead of dying. While true this suspect is a candidate for
    /// <see cref="MutantSpawner"/>'s legacy-mutant pool, allowing them to re-appear as a roaming
    /// full mutant. Cleared (and <see cref="isKilled"/> set) if they are ever permanently killed
    /// with fire. Set via <see cref="SuspectRunRecords.MarkAsLegacyMutant"/> /
    /// <see cref="SuspectRunRecords.ClearLegacyMutant"/>.
    /// </summary>
    public bool isLegacyMutant;

    /// <summary>
    /// True once this suspect has turned into a full mutant at the booth and played their
    /// full-mutant conversation. Any later booth appearance skips the conversation, paperwork
    /// and entry bark entirely and goes straight to the window attack, like a regular mutant
    /// intruder. Set via <see cref="SuspectRunRecords.MarkFullMutantEncounterPlayed"/>.
    /// </summary>
    public bool hasPlayedFullMutantEncounter;

    /// <summary>
    /// True when this suspect's full-mutant reveal has already happened. Also true for legacy
    /// mutants, since that flag is only ever set after a full-mutant encounter (covers older saves
    /// written before <see cref="hasPlayedFullMutantEncounter"/> existed).
    /// </summary>
    public bool HasCompletedFullMutantEncounter => hasPlayedFullMutantEncounter || isLegacyMutant;

    /// <summary>
    /// True once this suspect has been passed through the gate into the city.
    /// This is persisted as historical state; population deaths are driven by
    /// <see cref="populationKillPending"/> so a passed mutant only gets one night.
    /// </summary>
    public bool hasEnteredCity;

    /// <summary>
    /// True when this suspect was passed into the city while qualifying as a
    /// population-killing mutant. The population simulation consumes this once
    /// on the next night and then clears it.
    /// </summary>
    public bool populationKillPending;

    /// <summary>
    /// True once this suspect's death has already been counted by the population system.
    /// Prevents repeated contactable-population death counts if save/load or duplicate
    /// verdict paths touch the same record again.
    /// </summary>
    public bool populationDeathRecorded;

    /// <summary>
    /// The 1-based campaign day on which this suspect was killed. -1 means never killed.
    /// Used to calculate when the replacement version of this suspect should activate.
    /// </summary>
    public int killedOnDay = -1;

    // Identity history survives the death of each successive body.
    public bool isReplacement;
    public int replacementGeneration;

    public void Restore(SuspectSaveEntry entry)
    {
        // Older saves marked active replacements dead and froze their original infection.
        bool legacyReplacement = entry.IsReplacement && entry.ReplacementGeneration == 0;
        replacementGeneration = legacyReplacement ? 1 : entry.ReplacementGeneration;
        isKilled = entry.IsKilled && !entry.IsReplacement;
        hasEnteredCity = entry.HasEnteredCity;
        populationKillPending = entry.PopulationKillPending;
        populationDeathRecorded = entry.PopulationDeathRecorded;
        killedOnDay = entry.KilledOnDay;
        isReplacement = entry.IsReplacement;
        quarantinedOnDay = entry.QuarantinedOnDay;
        quarantinedAfterBribe = entry.QuarantinedAfterBribe;
        infectionScore = entry.InfectionScore;
        isLegacyMutant = entry.IsLegacyMutant;
        hasPlayedFullMutantEncounter = entry.HasPlayedFullMutantEncounter;
        daysShown = entry.DaysShown;
        lastDayShown = entry.LastDayShown;
        if (legacyReplacement)
        {
            infectionScore = 0;
            isLegacyMutant = hasPlayedFullMutantEncounter = false;
            quarantinedOnDay = -1;
        }
    }

    public void RecordDeath(int day)
    {
        isKilled = true;
        killedOnDay = day;
        isReplacement = false;
        isLegacyMutant = false;
        hasEnteredCity = false;
        populationKillPending = false;
    }

    public bool TryReplace(int arrivingDay, int delay)
    {
        if (!isKilled || arrivingDay < Mathf.Max(1, killedOnDay) + Mathf.Max(1, delay))
            return false;

        isKilled = false;
        isReplacement = true;
        replacementGeneration++;
        infectionScore = 0;
        pendingVaccineReset = false;
        quarantinedOnDay = -1;
        isLegacyMutant = false;
        hasPlayedFullMutantEncounter = false;
        hasEnteredCity = false;
        populationKillPending = false;
        return true;
    }

    /// <summary>
    /// The 1-based campaign day on which this suspect was most recently quarantined.
    /// -1 means never quarantined this session.
    /// DailySuspectManager uses this (via <see cref="IsOnQuarantineCooldown"/>) to skip the
    /// suspect on shifts while their quarantine is still active — a suspect quarantined on
    /// day N is excluded through day N + <see cref="SuspectRunRecords.QuarantineDurationDays"/> - 1,
    /// then re-enters the rotation normally.
    /// </summary>
    public int quarantinedOnDay = -1;

    // Independent of the quarantine cooldown. Old saves default to None.
    public enum BribeMemory { None, PendingGreeting, Recalled }
    public BribeMemory quarantinedAfterBribe;
    public bool RemembersBrokenBribe => quarantinedAfterBribe != BribeMemory.None;

    public void RecordQuarantine(int day, bool bribeCollected)
    {
        pendingVaccineReset = true;
        hasEnteredCity = false;
        populationKillPending = false;
        quarantinedOnDay = day;
        if (bribeCollected)
            quarantinedAfterBribe = BribeMemory.PendingGreeting;
    }

    public bool TryRecallBrokenBribe()
    {
        if (quarantinedAfterBribe != BribeMemory.PendingGreeting) return false;
        quarantinedAfterBribe = BribeMemory.Recalled;
        return true;
    }

    /// <summary>
    /// Returns true if this suspect is currently serving their quarantine cooldown and should be
    /// excluded from the given day's shift pool. Derived from the same
    /// <see cref="SuspectRunRecords.QuarantineDurationDays"/> / elapsed-days math the Quarantine
    /// Board uses (via <see cref="SuspectRunRecords.GetRemainingQuarantineDays(SuspectRecord, int)"/>)
    /// rather than a separately hardcoded day offset, so the shift pool and the board can never
    /// disagree about whether a suspect is still quarantined.
    /// </summary>
    /// <param name="currentDay">The campaign day being populated (1-based).</param>
    public bool IsOnQuarantineCooldown(int currentDay)
    {
        if (quarantinedOnDay < 0 || currentDay <= quarantinedOnDay)
            return false;

        int elapsedDays = currentDay - quarantinedOnDay;
        return elapsedDays < SuspectRunRecords.QuarantineDurationDays;
    }

    public SuspectRecord(SuspectData suspectData)
    {
        SuspectData = suspectData;
        if (SuspectRunRecords.Instance != null)
        {
            // Inclusive integer roll across the full configured range so every first meeting
            // can land anywhere from nearly clean to heavily infected.
            Vector2 range = SuspectRunRecords.Instance.startingInfectionScore;
            int min = Mathf.RoundToInt(Mathf.Min(range.x, range.y));
            int max = Mathf.RoundToInt(Mathf.Max(range.x, range.y));
            infectionScore = Mathf.Clamp(UnityEngine.Random.Range(min, max + 1), 0, 100);
        }
        else
        {
            infectionScore = suspectData != null ? suspectData.startingInfectionScore : 0;
        }
    }
}
