using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Playables;

/// <summary>
/// Base class for every campaign day. Attach a concrete subclass (e.g. Day_01) to the
/// matching child GameObject under CampaignManager. Each day owns its own configuration
/// and exposes C# events that the day subclass and external systems can subscribe to.
///
/// CampaignManager activates the correct child GameObject and calls the virtual lifecycle
/// methods below. Override them in your day-specific subclass to add custom behaviour.
/// All day GameObjects are kept inactive by default; exactly one is active at a time.
/// </summary>
public abstract class DayBase : MonoBehaviour
{
    // -------------------------------------------------------------------------
    // Inspector Configuration
    // -------------------------------------------------------------------------

    [Header("Day Identity")]
    [Tooltip("1-based day number. Must match the child position under CampaignManager.")]
    public int DayNumber;

    [Header("Cutscenes")]
    [Tooltip("The intro cutscene to play at the start of this day.")]
    public PlayableDirector IntroCutscene;

    [Header("Suspects")]
    [Tooltip("Optional. When assigned, overrides the global DailySuspectManager suspect pool for this day only. " +
             "Leave null (the default for all days) to draw randomly from the global pool, " +
             "which respects kill and quarantine-cooldown exclusions automatically. " +
             "Only use for fully scripted days (e.g. Day 1) that require a hand-authored lineup.")]
    public SuspectSet SuspectSet;

    [Tooltip("Number of suspects the player must process this shift. Read by DailySuspectManager " +
             "when it randomly draws the day's BASE lineup (ignored when SuspectSet above is assigned, " +
             "since that fully authors its own lineup). Default 5.\n\n" +
             "This is only a DRAW REQUEST, not the shift's final suspect total — DailySuspectManager " +
             "can inject extra mutant/doppelganger/full-mutant slots on top of it. It is never read as " +
             "a fallback total anywhere else; the single source of truth for \"how many suspects this " +
             "shift\" is DailySuspectManager.TotalSuspectsThisShift, used by the objective counter below, " +
             "the Task Page (ProcessResidentsTask), and ShiftManager's end-of-shift check. Day 1 is the " +
             "sole exception (see SubjectsToProcessOverrideForDisplay and its own scripted counter).")]
    [Min(0)]
    public int SuspectsToProcess = 5;

    [Tooltip("Suspects that can never appear in this day's lineup: excluded from the random draw, " +
             "the forced early full-mutant pick, and doppelganger injection.")]
    public SuspectData[] ExcludedSuspects;

    [Tooltip("Suspects that always appear in this day's lineup, at a random position among the " +
             "base suspects. They count toward SuspectsToProcess (fewer random draws are made). " +
             "Skipped with a warning if killed (and not a replacement) or on quarantine cooldown. " +
             "If a scripted intercept (e.g. Ocho) lands on their slot, they're swapped to a later one.")]
    public SuspectData[] GuaranteedSuspects;

    /// <summary>
    /// How many of this day's populated lineup slots (<see cref="DailySuspectManager.shiftSuspects"/>)
    /// actually represent a "subject to process" for HUD/objective display purposes — read by
    /// <see cref="ProcessResidentsTask"/> for its Task Page total. Defaults to -1, a sentinel meaning
    /// "no override" — callers should fall back to the real populated lineup count, which already
    /// accounts for Day 2+'s injected mutant/doppelganger slots.
    ///
    /// Override only for a day with hand-scripted lineup slots that are never actually handed off/
    /// processed by the player (e.g. Day 1's Soldier, whose slot exists purely to trigger the mutant
    /// attack cutscene) — without this, the Task Page total would count slots the player can never
    /// complete.
    /// </summary>
    public virtual int SubjectsToProcessOverrideForDisplay => -1;

    // -------------------------------------------------------------------------
    // Day Schedule — Tasks
    // -------------------------------------------------------------------------
    //
    // Every entry in the three lists below must be a MonoBehaviour that implements
    // IDailyTask (e.g. CleanGraffitiTask, TakeOutTrashTask, SortMailTask). Assigning a
    // task here does not change how the task itself works — it only controls WHEN
    // TriggerDailyTask() is called for this day. This is the single place to read a
    // day's full task schedule at a glance.

    [Header("Schedule — Pre-Shift Tasks (Dawn)")]
    [Tooltip("Daily tasks triggered automatically at Dawn, the moment this day is activated — " +
             "before the player clocks in (e.g. mail sorting, morning prep). " +
             "Each entry must implement IDailyTask.")]
    public MonoBehaviour[] PreShiftTasks;

    [Header("Schedule — Mid-Shift Tasks (Work Shift)")]
    [Tooltip("Daily tasks that MAY be triggered during the work shift. These are not fired " +
             "automatically — call TriggerMidShiftTasks() from wherever in your day script the " +
             "trigger should happen (e.g. after a specific suspect is processed). " +
             "Each entry must implement IDailyTask.")]
    public MonoBehaviour[] MidShiftTasks;

    [Header("Schedule — Post-Shift Tasks (Dusk)")]
    [Tooltip("Daily tasks triggered automatically at Dusk — the instant the last suspect for the " +
             "day is processed (e.g. clean graffiti, take out the trash). Clock-out stays locked " +
             "until every triggered task reports complete. Each entry must implement IDailyTask.")]
    public MonoBehaviour[] PostShiftTasks;

    [Header("Mail Delivery")]
    [Tooltip("When true, SortMailTask sends the mail shipment (truck, crate, packages and the " +
             "'Sort the mail' task) when this day starts. Off by default — enable per day. A day " +
             "can still postpone its delivery to a scripted moment with " +
             "SortMailTask.DeferAutoTriggerForDay (e.g. Day 2, Day 4).")]
    public bool HasMailDelivery;

    [Header("Door")]
    [Tooltip("Lock the exit door for the entire shift on this day. Use for tutorial days.")]
    public bool LockDoorDuringShift;

    [Header("Supply Box Delivery")]
    [Tooltip("When true, a supply box delivery sequence plays at the start of this day.")]
    public bool HasSupplyBoxDelivery;

    [Tooltip("Item prefabs to spawn inside the supply box. Each prefab must have a NetworkObject component and be registered in the NetworkManager prefab list.")]
    public List<GameObject> SupplyBoxItemPrefabs = new List<GameObject>();

    /// <summary>
    /// Optional per-day override for where the supply box spawns, resolved fresh by
    /// <see cref="SupplyBoxDeliveryController"/> every time it spawns a box (rather than a
    /// one-shot mutable property set ahead of time, which could be silently missed if
    /// <see cref="ShiftManager.OnDayStart"/> ends up firing more than once or in an unexpected
    /// order). Return null to use the delivery controller's default spawn point. Override in a
    /// day subclass (e.g. Day_02) that needs a unique delivery position.
    /// </summary>
    public virtual Transform GetSupplyBoxSpawnPointOverride() => null;

    [Header("Events")]
    [Tooltip("When true, the 'Follow the Trail' event can trigger on this day.")]
    public bool CanFollowTrailEvent;

    [Header("Demo — Force Early Full Mutants")]
    [Tooltip("Demo-only override. When true, DailySuspectManager forces 1–2 suspects the player has " +
             "already seen in a previous shift — and never sent to quarantine — to appear in today's " +
             "lineup as full mutants, bypassing the normal day-by-day infection pacing. Selected " +
             "suspects still need a fullMutantDialogue assigned on their SuspectData. Leave false for " +
             "normal campaign days; use only to showcase full mutants earlier for a demo/build.")]
    public bool ForceEarlyFullMutants;

    [Tooltip("Target number of full mutants in today's lineup (1 or 2). Full mutants already drawn " +
             "naturally count toward it — the override only forces the shortfall, and fills any " +
             "unneeded forced slot with a regular suspect so the lineup length never shrinks. " +
             "Ignored when ForceEarlyFullMutants is false.")]
    [Range(1, 2)]
    public int ForcedFullMutantCount = 1;

    [Tooltip("Preferred minimum infection score (0–100) for a previously-seen suspect to be picked by " +
             "ForceEarlyFullMutants. Suspects at or above it are picked first; if none qualify, the override " +
             "falls back to the highest-scoring seen suspects, then ones whose quarantine has ended, then " +
             "never-seen suspects — so the forced full mutants still appear.")]
    [Range(0, 100)]
    public int ForcedFullMutantMinScore = 45;

    [Header("Demo — Guaranteed Kill Verdicts")]
    [Tooltip("Minimum number of suspects in today's lineup whose anomaly total lands in the " +
             "disposition chart's Eliminate band (mutation score 8), so the red stamp is the " +
             "correct call. Suspects who already score in that band count toward it; extra plain " +
             "civilians are promoted only to reach the quota. Never applied to mutant intruder, " +
             "doppelganger, full-mutant, replacement or guaranteed slots, or to a subject whose " +
             "anomalies are forced by a tutorial (e.g. Day 2's Blue Veins subject). 0 = off.")]
    [Range(0, 2)]
    public int GuaranteedKillVerdictSuspects = 0;

    [Header("Breach Event")]
    [Tooltip("Whether this day has a mutant breach event or not. When true, MutantBreachManager " +
             "triggers one random breach at the end of the day, once every suspect has been " +
             "processed AND every post-shift task above has been completed (never before Day 2, " +
             "regardless of this flag). Leave false on days that should never have a breach.")]
    public bool HasMutantBreach;

    [Tooltip("Which breach data this day uses. Pool of breach presets this day can roll from when " +
             "the breach triggers — one is chosen at random. Required (non-empty) when " +
             "HasMutantBreach is true.")]
    public MutantBreachData[] PossibleBreaches;

    [Header("Default Guards")]
    [Tooltip("Plain standing guard/soldier NPCs present in the scene by default (not tied to a " +
             "GuardPurchasePoint). Deactivated when this day starts. Assign on every day this " +
             "should hold true for (e.g. all days) so debug day-skipping still enforces it " +
             "regardless of entry point.")]
    public GameObject[] DefaultGuardsToDeactivate;

    [Tooltip("GuardPurchasePoint instances to unlock when this day starts. Leave empty on " +
             "days before purchase points should be available. The purchase points remain " +
             "active NetworkObjects at all times (required by Netcode) but stay locked and " +
             "hidden until unlocked.")]
    public GuardPurchasePoint[] GuardPurchasePointsToActivate;

    // -------------------------------------------------------------------------
    // Subject Counter Task ("Process N subjects")
    // -------------------------------------------------------------------------
    //
    // Shows a "Process N subjects X/Y" objective in TutorialObjectiveList as soon as the
    // shift starts (ShiftManager.OnShiftStart), and keeps it updated as subjects are handed
    // off until the day's quota (SubjectsToProcess) is met, at which point it is removed
    // automatically. This runs for EVERY day by default — override
    // UseAutomaticSubjectCounterTask to suppress it for a day (e.g. Day 1) that manages its
    // own scripted version of this same counter at a custom moment in its tutorial sequence.

    /// <summary>
    /// When true (the default), this day automatically shows the "Process N subjects" counter
    /// task the moment the shift starts. Override to false for a day that shows its own
    /// hand-scripted version of this counter at a different moment (e.g. Day 1, which only
    /// reveals it after its opening tutorial sequence completes).
    /// </summary>
    protected virtual bool UseAutomaticSubjectCounterTask => true;

    private TutorialObjectiveItem _autoSubjectCounterTask;
    private bool _autoSubjectCounterMirroring;

    // MULTIPLAYER: this counter is a purely local HUD row (TutorialObjectiveList is not networked),
    // so it must NEVER compute its own total or processed count. Every peer runs
    // DailySuspectManager.PopulateShiftCharacters with its own local RNG (mutant/doppelganger/
    // full-mutant injection), so DailySuspectManager.TotalSuspectsThisShift differs per player on
    // clients — only the server's roll drives spawning. Likewise ShiftManager.OnSuspectProcessed is
    // not raised on clients for kills. Instead this row mirrors ProcessResidentsTask's
    // server-authoritative NetworkVariables, which are identical on every peer (including late
    // joiners and workday save restores).

    private void OnShiftStartShowSubjectCounter()
    {
        if (!UseAutomaticSubjectCounterTask) return;
        ShowAutomaticSubjectCounterTask();
    }

    /// <summary>
    /// Starts mirroring <see cref="ProcessResidentsTask"/>'s replicated progress into the
    /// "Process N subjects X/Y" objective row. The row appears once the server has published a
    /// non-zero total for the shift, updates live, and is removed when the server marks the task
    /// complete. Safe to call multiple times.
    /// </summary>
    protected void ShowAutomaticSubjectCounterTask()
    {
        if (!_autoSubjectCounterMirroring)
        {
            ProcessResidentsTask.ProgressChanged += RefreshAutomaticSubjectCounterTask;
            _autoSubjectCounterMirroring = true;
        }

        RefreshAutomaticSubjectCounterTask();
    }

    private void RefreshAutomaticSubjectCounterTask()
    {
        // ProgressChanged is a STATIC event, but the only unsubscribe is in DayDeactivated — which
        // never runs when the scene is torn down (Return to Main Menu / death / disconnect all
        // reload Main.unity). The destroyed day from the previous session then kept mirroring the
        // new session's counter; its handle pointed at a destroyed row, so it added a SECOND
        // "Process N subjects" row alongside the live day's own. Drop the subscription whenever
        // this handler fires on a destroyed or no-longer-active day.
        if (this == null)
        {
            ProcessResidentsTask.ProgressChanged -= RefreshAutomaticSubjectCounterTask;
            return;
        }

        if (CampaignManager.Instance != null && CampaignManager.Instance.ActiveDay != this)
        {
            HideAutomaticSubjectCounterTask();
            return;
        }

        ProcessResidentsTask task = ProcessResidentsTask.Instance;
        int total = task != null ? task.TotalCount : 0;
        int processed = task != null ? task.ProcessedCount : 0;
        bool active = task != null && task.IsActive && total > 0 && processed < total;

        if (active)
        {
            string text = GetAutomaticSubjectCounterText(processed, total);
            if (_autoSubjectCounterTask == null)
                _autoSubjectCounterTask = TutorialObjectiveList.Instance?.AddObjective(text);
            else
                _autoSubjectCounterTask.SetText(text);
        }
        else if (_autoSubjectCounterTask != null)
        {
            if (total > 0)
                _autoSubjectCounterTask.SetText(GetAutomaticSubjectCounterText(processed, total));
            RemoveAutomaticSubjectCounterRow();
        }
    }

    /// <summary>
    /// Stops mirroring and removes the counter task's row from TutorialObjectiveList, if it is
    /// currently showing. Safe to call at any time.
    /// </summary>
    protected void HideAutomaticSubjectCounterTask()
    {
        if (_autoSubjectCounterMirroring)
        {
            ProcessResidentsTask.ProgressChanged -= RefreshAutomaticSubjectCounterTask;
            _autoSubjectCounterMirroring = false;
        }

        RemoveAutomaticSubjectCounterRow();
    }

    private void RemoveAutomaticSubjectCounterRow()
    {
        if (_autoSubjectCounterTask == null) return;
        TutorialObjectiveList.Instance?.CompleteAndRemoveObjective(_autoSubjectCounterTask, preHideDelay: 1.5f);
        _autoSubjectCounterTask = null;
    }

    // English on purpose: the objective row translates it (and re-translates on language change) via
    // Loc.TranslateFormatted, and the English text is what ObjectiveListSync mirrors to clients.
    private static string GetAutomaticSubjectCounterText(int processed, int total) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture,
            Loc.N("Process {0} subjects {1}/{2}"), total, Mathf.Min(processed, total), total);

    // -------------------------------------------------------------------------
    // C# Events — subscribe from external systems or day subclasses
    // -------------------------------------------------------------------------

    /// <summary>Fired by CampaignManager immediately after this day's GameObject is activated.</summary>
    public event Action OnDayStart;

    /// <summary>Fired when the player's shift ends (clock-out) on this day.</summary>
    public event Action OnShiftEnd;

    /// <summary>
    /// Fired after the end-of-shift report is dismissed and the between-shift sequence begins.
    /// Equivalent to the start of the night phase for this day.
    /// </summary>
    public event Action OnNightPhaseStart;

    /// <summary>
    /// Fired when all night tasks are complete and the day is fully resolved.
    /// CampaignManager will advance to the next day after this.
    /// </summary>
    public event Action OnDayComplete;

    // -------------------------------------------------------------------------
    // Lifecycle — called by CampaignManager; override in subclasses
    // -------------------------------------------------------------------------

    /// <summary>
    /// Called by CampaignManager when this day begins.
    /// The GameObject will already be active when this is invoked.
    /// </summary>
    public virtual void DayActivated()
    {
        Debug.Log($"[Day {DayNumber}] Day activated.");

        ApplyCumulativeGuardSetup();

        // Best-effort immediate attempt — works on the normal (non-debug-skip) day-advance path.
        RestorePowerIfNoOutageIntended();
        EnsureDay1TutorialGatesUnlocked();

        // DayActivated runs before NGO (re)spawns scene NetworkObjects on the debug-skip path
        // (see Day_01.OnDayStarted for the same issue with ink-stamp locks), so the immediate
        // PowerOn() call above can be silently dropped. Re-apply on every ShiftManager.OnDayStart
        // firing while this day is active — deliberately NOT a one-shot subscription, since
        // OnDayStart is invoked from several different transition paths (normal shift-end,
        // debug booth-skips, intro-cutscene-skip, etc.) and some of those fire it before this
        // method has had a chance to subscribe, which would otherwise permanently miss the one
        // firing it needed. Re-running the check on every firing is safe — it's a no-op once
        // power is already in the correct state — so there's no need to track "did we already
        // catch it" and unsubscribe early.
        if (ShiftManager.Instance != null)
        {
            ShiftManager.Instance.OnDayStart += RestorePowerIfNoOutageIntendedOnDayStart;
            ShiftManager.Instance.OnShiftStart += OnShiftStartShowSubjectCounter;
        }

        // Final safety net independent of ShiftManager.OnDayStart entirely: some transition
        // paths can end up never firing OnDayStart while this day's subscription window is
        // open (e.g. a debug cheat that jumps straight into a shift already in progress).
        // Re-check a couple of times shortly after activation once every relevant
        // NetworkBehaviour (ElectricityController, FuseBoxPuzzleController, etc.) is
        // guaranteed to have finished spawning.
        if (_powerRestoreRetryCoroutine != null)
            StopCoroutine(_powerRestoreRetryCoroutine);
        _powerRestoreRetryCoroutine = StartCoroutine(RetryRestorePowerShortlyAfterActivation());

        // Dawn — trigger this day's pre-shift tasks before the player clocks in.
        TriggerPreShiftTasks();

        OnDayStart?.Invoke();
    }
    /// <summary>
    /// Applies <see cref="DefaultGuardsToDeactivate"/> and <see cref="GuardPurchasePointsToActivate"/>
    /// from this day AND every earlier day. These are permanent world changes, so a save resumed
    /// on (or debug-skipped to) a later day must still hide the default guards and unlock the
    /// purchase points that an earlier day (e.g. Day 3) set up — otherwise the default guard
    /// reappears at the guard post and the post stays locked/non-interactable.
    /// </summary>
    private void ApplyCumulativeGuardSetup()
    {
        IEnumerable<DayBase> days = CampaignManager.Instance != null
            ? CampaignManager.Instance.GetDaysUpTo(DayNumber)
            : new[] { this };

        foreach (DayBase day in days)
        {
            if (day.DefaultGuardsToDeactivate != null)
            {
                foreach (GameObject guard in day.DefaultGuardsToDeactivate)
                {
                    if (guard != null)
                        guard.SetActive(false);
                }
            }

            if (day.GuardPurchasePointsToActivate != null)
            {
                foreach (GuardPurchasePoint purchasePoint in day.GuardPurchasePointsToActivate)
                {
                    if (purchasePoint != null)
                        purchasePoint.SetUnlocked(true);
                }
            }
        }
    }



    // -------------------------------------------------------------------------
    // Day Schedule — Task Triggers
    // -------------------------------------------------------------------------

    /// <summary>
    /// Triggers every task in <see cref="PreShiftTasks"/>. Called automatically by
    /// <see cref="DayActivated"/> at Dawn, before the player clocks in.
    /// </summary>
    public void TriggerPreShiftTasks() => TriggerTaskList(PreShiftTasks, "pre-shift");

    /// <summary>
    /// Triggers every task in <see cref="MidShiftTasks"/>. Not called automatically — call this
    /// from a day subclass (or an event it subscribes to) at whatever moment during the work
    /// shift the trigger should happen, e.g. after a specific suspect is processed.
    /// </summary>
    public void TriggerMidShiftTasks() => TriggerTaskList(MidShiftTasks, "mid-shift");

    /// <summary>
    /// Triggers every task in <see cref="PostShiftTasks"/>. Called automatically by
    /// <see cref="ShiftManager"/> at Dusk, the instant the last suspect for the day is processed.
    /// </summary>
    public void TriggerPostShiftTasks() => TriggerTaskList(PostShiftTasks, "post-shift");

    private void TriggerTaskList(MonoBehaviour[] tasks, string scheduleLabel)
    {
        // A resumable workday already owns the authoritative task set captured by the host.
        // Replaying scheduled triggers here would reroll or duplicate their dynamic objectives
        // before ShiftManager can restore the saved state one frame later.
        if (CampaignManager.Instance != null && CampaignManager.Instance.HasPendingWorkdayRestore)
            return;

        if (tasks == null) return;

        foreach (MonoBehaviour behaviour in tasks)
        {
            if (behaviour == null) continue;

            if (behaviour is IDailyTask task)
            {
                task.TriggerDailyTask();
            }
            else
            {
                Debug.LogWarning($"[Day {DayNumber}] {scheduleLabel} task '{behaviour.name}' does not implement IDailyTask — skipping.");
            }
        }
    }

    private Coroutine _powerRestoreRetryCoroutine;

    private void RestorePowerIfNoOutageIntendedOnDayStart()
    {
        RestorePowerIfNoOutageIntended();
        EnsureDay1TutorialGatesUnlocked();
    }

    /// <summary>
    /// Server-only safety net for every day after Day 1. Day 1's tutorial locks the ink-stamp
    /// slots and the stack of folders (Day_01.DayActivated / OnDayStarted) and unlocks them
    /// step-by-step as the tutorial progresses. No later day re-locks them, so from Day 2 onward
    /// they must always be usable — regardless of entry path (normal advance, resumed save,
    /// Restart Day, debug skip) and regardless of whether Day_01 ever ran its own unlock steps.
    /// Both setters no-op until their NetworkObject has spawned, which is why this is re-applied
    /// from the OnDayStart handler and the short post-activation retry as well.
    /// </summary>
    private void EnsureDay1TutorialGatesUnlocked()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        // Padlocks with _autoUnlockOnDay (e.g. the exterior back-gate padlock, Day 3+) only check
        // the day on spawn, so a day change after spawn (debug skip / JumpToDay) would leave them
        // locked. Re-check against this day on every pass; no-op once unlocked or below threshold.
        foreach (LockController padlock in FindObjectsByType<LockController>(FindObjectsSortMode.None))
            padlock.TryAutoUnlockForDay(DayNumber);

        if (DayNumber <= 1) return;

        foreach (InkStamp stamp in FindObjectsByType<InkStamp>(FindObjectsSortMode.None))
            stamp.SetSlotInteractable(true);

        foreach (StackOfFolders stack in FindObjectsByType<StackOfFolders>(FindObjectsSortMode.None))
            stack.SetInteractable(true);
    }

    /// <summary>
    /// Re-checks power state a couple of times shortly after <see cref="DayActivated"/>,
    /// independently of <see cref="ShiftManager.OnDayStart"/>. Covers transition paths that
    /// never fire OnDayStart at all while this day is the active one.
    /// </summary>
    private IEnumerator RetryRestorePowerShortlyAfterActivation()
    {
        yield return null;
        RestorePowerIfNoOutageIntended();
        EnsureDay1TutorialGatesUnlocked();

        yield return new WaitForSeconds(0.5f);
        RestorePowerIfNoOutageIntended();
        EnsureDay1TutorialGatesUnlocked();

        _powerRestoreRetryCoroutine = null;
    }

    /// <summary>
    /// Override to true on the day(s) that actually host a fuse-box puzzle (e.g. Day 4).
    /// <see cref="RestorePowerIfNoOutageIntended"/> uses this to tell an intentional
    /// fuse-required outage (left alone so the puzzle can resolve it) apart from a stray
    /// one left over from a debug cheat or another day that has no fuse box to clear it.
    /// </summary>
    protected virtual bool SupportsFuseBoxRestore => false;

    /// <summary>
    /// Safety net so a scripted or debug-triggered blackout from a previous day never leaks
    /// into a later day's start. <see cref="ElectricityController"/>'s <c>_isPowerOn</c>
    /// NetworkVariable persists on its scene object across day transitions and debug day-skips,
    /// so without this, power left off by e.g. Day 3's scripted outage or a debug cheat would
    /// stay off going into Day 2/4/etc. Only restores power when the automatic random-outage
    /// feature is disabled. A fuse-box-required outage is left alone only on a day that
    /// declares <see cref="SupportsFuseBoxRestore"/> — on any other day it is treated as stray
    /// leftover state (e.g. from the SkipToDay4FusePowerOutage debug cheat) and force-cleared,
    /// since that day has no fuse box to resolve it and the standard CircuitBox refuses to
    /// restore power while the flag is set.
    /// </summary>
    private void RestorePowerIfNoOutageIntended()
    {
        ElectricityController ec = ElectricityController.Instance;
        if (ec == null) return;
        if (ec.EnablePowerOutage) return;

        if (ec.RequiresFuseBoxRestore && !SupportsFuseBoxRestore)
        {
            Debug.Log($"[Day {DayNumber}] Clearing a stray fuse-required power outage left over from another day — this day has no fuse box to resolve it.");
            ec.PowerOn();
            return;
        }

        if (ec.RequiresFuseBoxRestore) return;
        if (ec.IsPowerOn) return;

        Debug.Log($"[Day {DayNumber}] Power was left off from a previous day — restoring since automatic outages are disabled.");
        ec.PowerOn();
    }

    /// <summary>
    /// Called when the player clocks out and the shift ends.
    /// </summary>
    public virtual void ShiftEnded()
    {
        Debug.Log($"[Day {DayNumber}] Shift ended.");
        OnShiftEnd?.Invoke();
    }

    /// <summary>
    /// Called when the end-of-shift report is dismissed and the night phase begins.
    /// </summary>
    public virtual void NightPhaseStarted()
    {
        Debug.Log($"[Day {DayNumber}] Night phase started.");
        OnNightPhaseStart?.Invoke();
    }

    /// <summary>
    /// Called when all night-phase tasks are done and the day is fully complete.
    /// CampaignManager will call AdvanceDay after this returns.
    /// </summary>
    public virtual void DayCompleted()
    {
        Debug.Log($"[Day {DayNumber}] Day completed.");
        OnDayComplete?.Invoke();
    }

    /// <summary>
    /// Called by CampaignManager when this day is deactivated (next day is starting).
    /// The GameObject is deactivated immediately after this returns.
    /// </summary>
    public virtual void DayDeactivated()
    {
        Debug.Log($"[Day {DayNumber}] Day deactivated.");

        if (ShiftManager.Instance != null)
        {
            ShiftManager.Instance.OnDayStart -= RestorePowerIfNoOutageIntendedOnDayStart;
            ShiftManager.Instance.OnShiftStart -= OnShiftStartShowSubjectCounter;
        }

        // Safety net: never let a still-active counter task or hand-off subscription leak
        // into the next day (e.g. a debug day-skip mid-shift).
        HideAutomaticSubjectCounterTask();

        if (_powerRestoreRetryCoroutine != null)
        {
            StopCoroutine(_powerRestoreRetryCoroutine);
            _powerRestoreRetryCoroutine = null;
        }
    }
}
