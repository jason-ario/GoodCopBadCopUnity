using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using GoodCopBadCop.Population;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Playables;

public partial class ShiftManager : NetworkBehaviour
{
    public static ShiftManager Instance;

    /// <summary>
    /// Coarse phase of the current day. Used by <see cref="GameManager.RestartDay"/> to decide
    /// whether dying and retrying should fully restart the day (PreShift/Shift) or resume
    /// directly at Dusk (PostShift) instead of repeating suspect processing.
    /// </summary>
    public enum DayPhase
    {
        /// <summary>Dawn — day has started but the player has not clocked in yet.</summary>
        PreShift,
        /// <summary>Work Shift — clocked in and processing suspects.</summary>
        Shift,
        /// <summary>Dusk — every suspect has been processed; post-shift tasks are underway.</summary>
        PostShift
    }

    /// <summary>The current day's coarse phase. See <see cref="DayPhase"/>.</summary>
    public DayPhase CurrentPhase { get; private set; } = DayPhase.PreShift;

    private bool _roofWatcherRolled;

    internal bool TryRollRoofWatcher(float chance)
    {
        if (!IsServer || CurrentPhase != DayPhase.Shift || IsRestoringWorkdayState || _roofWatcherRolled)
            return false;

        return GoodCopBadCop.Enemies.RoofVisit.RollForDay(ref _roofWatcherRolled, chance, UnityEngine.Random.value);
    }

    /// <summary>Fired on the server whenever a suspect is killed.</summary>
    public static event System.Action OnSuspectKilled;

    /// <summary>
    /// Fired on the server whenever a suspect is processed (passed, killed, or quarantined),
    /// after <see cref="suspectsProcessed"/> has been incremented. Subscribe to drive HUD
    /// progress displays such as <see cref="ProcessResidentsTask"/>.
    /// </summary>
    public static event System.Action OnSuspectProcessed;

    [VContainer.Inject] private IPopulationModel populationModel;

    [Header("Network Variables")]
    public NetworkVariable<bool> shiftStarted = new NetworkVariable<bool>(false);
    private NetworkVariable<int> _networkCurrentDay = new NetworkVariable<int>(1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    [Header("Set Up")]
    private int _currentDay = 1;
    public int CurrentDay => _currentDay;

    // PostShift begins with the last suspect. EndShift clears shiftStarted later.
    public bool IsBeforeFirstShiftEnd => CurrentDay == 1 &&
        (CurrentPhase != DayPhase.PostShift || shiftStarted.Value);
    private static readonly DateTime _startDate = new DateTime(1989, 10, 20);
    public static DateTime DateForDay(int day) => _startDate.AddDays(System.Math.Max(1, day) - 1);
    public DateTime CurrentGameDate => DateForDay(_currentDay);
    
    [SerializeField] private StartShiftScreen _startShiftScreen;
    [SerializeField] private AudioSource bellSound;
    [SerializeField] private AudioClip endOfLevelSound;
    [SerializeField] private AudioClip knockOnDoorSound;
    [SerializeField] private GameObject cardboardBox;
    [SerializeField] private MachineShake doorShake;
    [SerializeField] private PlayableDirector introCutscene;
    [SerializeField] private AudioSource ambientAudio;
    [SerializeField] private AudioSource buzzerSound;

    private PlayableDirector ActiveIntroCutscene => 
        (CampaignManager.Instance != null && CampaignManager.Instance.ActiveDay != null && CampaignManager.Instance.ActiveDay.IntroCutscene != null) 
        ? CampaignManager.Instance.ActiveDay.IntroCutscene 
        : introCutscene;

    private PlayableDirector _playingDirector;

    public int suspectsProcessed = 0;
    public int suspectsPassedCorrect = 0;
    public int suspectsPassedWrong = 0;
    public int suspectsQuarantined = 0;
    public int suspectsKilledCorrect = 0;
    public int suspectsKilledWrong = 0;
    /// <summary>
    /// Non-mutant suspects beaten past their wounded-flee health and released without a stamp.
    /// No payout either way — tracked separately so end-of-shift reporting doesn't conflate this
    /// with a deliberate kill or pass verdict. See <see cref="SuspectCharacter.FleeFromWounds"/>.
    /// </summary>
    public int suspectsFled = 0;

    /// <summary>
    /// Server-side, per-subject outcomes for the current shift (name, anomalies caught, verdict,
    /// coupons issued), in processing order. Feeds the itemized end-of-shift report. Recorded by
    /// <see cref="SuspectController"/> at payout time; persisted in the workday save.
    /// </summary>
    private readonly List<ShiftSubjectResult> _subjectResults = new List<ShiftSubjectResult>();

    /// <summary>Read-only view of this shift's recorded subject outcomes (server authoritative).</summary>
    public IReadOnlyList<ShiftSubjectResult> SubjectResults => _subjectResults;

    private int _taskCompletedCount = 0;
    private bool _campaignAdvancedForCurrentReport;

    /// <summary>
    /// True on the server once the end-of-shift report has been broadcast for the current cycle.
    /// Both players can confirm end-of-day at their own bunk bed, so without this a simultaneous
    /// pair of confirmations broadcasts two reports and advances the campaign twice. Cleared in
    /// <see cref="ResetSuspectsProcessed"/> when the next shift is set up.
    /// </summary>
    private bool _endOfShiftReportBroadcast;

    /// <summary>
    /// True on the server from the moment the in-between-shift transition starts until the next
    /// report is broadcast. Prevents overlapping transitions now that either player can press
    /// Continue on the end-of-shift report. Cleared in
    /// <see cref="TriggerEndOfShiftReportServerRpc"/> and <see cref="DebugShowEndOfShiftReport"/>,
    /// i.e. when a fresh report cycle begins — deliberately *not* in
    /// <see cref="ResetSuspectsProcessed"/>, which runs midway through the transition itself.
    /// </summary>
    private bool _inBetweenShiftStarted;

    /// <summary>
    /// Per-peer guard so a repeated <c>StartInBetweenShiftSequenceClientRpc</c> cannot run a second
    /// copy of the transition on top of the first.
    /// </summary>
    private bool _transitionRunningLocally;

    /// <summary>True on this peer while the in-between-shift (day-to-day) transition is running.</summary>
    public bool IsDayTransitionRunningLocally => _transitionRunningLocally;

    /// <summary>
    /// SERVER. True from the moment the end-of-shift report is broadcast until the in-between-shift
    /// transition has teleported everyone into the bunker and revealed the new day. The campaign
    /// advances (and the next day's <see cref="DayBase.DayActivated"/> runs) when the report opens,
    /// while players are still wherever they were at bedtime — so proximity-triggered day-start
    /// events must ignore player positions during this window.
    /// </summary>
    public bool IsEndOfDayTransitionPending => _endOfShiftReportBroadcast || _transitionRunningLocally;

    /// <summary>
    /// Fired on EVERY peer during the in-between-shift transition, once the screen is fully black
    /// and before the campaign day advances / <see cref="OnDayStart"/>. Use it to switch world
    /// devices (radio, PC terminal, ...) back to their idle/off state for the new day.
    /// Handlers must do their own server-side writes behind an <c>IsServer</c> check.
    /// </summary>
    public static event Action OnDayTransitionBlackout;

    [Header("Environment Set Up")]
    [SerializeField] private SwitchButton _switchButton;
    [Tooltip("Tabletop anchor where items recovered from a saved player inventory are released on load.")]
    [SerializeField] private Transform inventoryRecoveryDropPoint;
    [SerializeField] private WindowLampController windowLampController;
    [SerializeField] private DoorController _doorController;
    [SerializeField] private BunkerDoorController _bunkerDoorController;
    [SerializeField] private Lever lever;
    [SerializeField] private TimecardMachine _timecardMachine;

    [Header("Suspect Scheduling")]
    [Tooltip("Min and max seconds before the very first suspect arrives after a shift starts.")]
    [SerializeField] private Vector2 firstSuspectArrivalInterval = new Vector2(5f, 10f);
    [Tooltip("Min and max seconds to wait between subsequent suspects during a shift.")]
    [SerializeField] private Vector2 suspectArrivalInterval = new Vector2(30f, 90f);

    /// <summary>
    /// When set, overrides <see cref="firstSuspectArrivalInterval"/> for the current shift only.
    /// Consumed and reset to null automatically after the first suspect is scheduled.
    /// Set by day-specific classes (e.g. Day_01) before the shift starts.
    /// </summary>
    public static Vector2? OverrideFirstArrivalInterval = null;

    /// <summary>
    /// When set, overrides <see cref="suspectArrivalInterval"/> for every subsequent suspect
    /// arrival for the duration of the current shift.
    /// Reset to null automatically when the shift ends.
    /// Set by day-specific classes (e.g. Day_01) to compress suspect pacing during tutorials.
    /// </summary>
    public static Vector2? OverrideSuspectArrivalInterval = null;

    /// <summary>
    /// When true, <see cref="SetNextSuspectReady"/> queues the next suspect instead of scheduling
    /// it immediately. Call <see cref="ResumeScheduledSuspect"/> on the server to release the
    /// held suspect. Set by day-specific classes (e.g. Day_01) for tutorial gates.
    /// </summary>
    public static bool PauseSuspectScheduling = false;

    /// <summary>True when a suspect arrival is queued and waiting for <see cref="PauseSuspectScheduling"/> to clear.</summary>
    private bool _pendingNextSuspect = false;

    /// <summary>
    /// Fired on the server when the next suspect is ready to be summoned by ringing the table bell.
    /// Replaces the automatic arrival timer — the player must ring the bell to call the next suspect.
    /// </summary>
    public static event Action OnNextSuspectReadyForBell;

    /// <summary>
    /// True on the server when a suspect is queued and waiting for the table bell to be rung.
    /// Cleared by <see cref="SuspectController.NextSuspect"/> when the suspect is actually spawned,
    /// and by <see cref="EndShift"/> when the shift ends.
    /// </summary>
    public static bool NextSuspectReadyForBell = false;

    private Coroutine _suspectSchedulerCoroutine;

    // ── Clock-out gating ─────────────────────────────────────────────────────

    /// <summary>True on the server once every suspect for the current shift has been processed.</summary>
    private bool _suspectsComplete;

    /// <summary>
    /// True on the server once clock-out has already been armed for the current shift cycle.
    ///
    /// <see cref="TryEnableClockOut"/> is legitimately re-entered many times per day — once per
    /// pending daily task completion (<see cref="CompletePendingDailyTask"/>), once from
    /// <see cref="HandleAllSuspectsProcessed"/>, and again from <see cref="RecheckClockOutGate"/>
    /// after a mutant breach resolves. Any of those re-entries that happen AFTER the gate has
    /// already opened (e.g. a task registered late, or a breach recheck firing once the machine
    /// is already primed) used to re-arm the timecard machine and re-bark the megaphone line,
    /// which is what stacked multiple "Clock out for the day" rows onto the task list.
    /// Reset per shift by <see cref="ResetSuspectsProcessed"/>.
    /// </summary>
    private bool _clockOutEnabledThisCycle;

    /// <summary>
    /// True on the server once <see cref="OnPostShiftTasksComplete"/> has fired for the current
    /// shift cycle. Guarded separately from <see cref="_clockOutEnabledThisCycle"/> because the
    /// event fires BEFORE the mutant-breach withhold check, so it would otherwise re-fire on
    /// every re-entry made while a breach is still blocking clock-out — re-rolling
    /// <c>MutantBreachManager</c>'s breach event each time. Reset per shift by
    /// <see cref="ResetSuspectsProcessed"/>.
    /// </summary>
    private bool _postShiftTasksCompleteFired;

    /// <summary>
    /// Daily tasks (trash, graffiti, mail, etc.) that have been triggered for the current day
    /// and have not yet fired <see cref="IDailyTask.OnDailyTaskCompleted"/>. Clock-out is only
    /// enabled once this set is empty AND <see cref="_suspectsComplete"/> is true.
    /// </summary>
    private readonly HashSet<IDailyTask> _pendingDailyTasks = new();

    /// <summary>Per-task completion handler, kept so it can be unsubscribed reliably.</summary>
    private readonly Dictionary<IDailyTask, Action> _pendingDailyTaskHandlers = new();

    /// <summary>
    /// Registers <paramref name="task"/> as a blocker for clock-out. Call this from a task's own
    /// TriggerTask/TriggerDailyTask method (server-only) whenever it becomes active for the day.
    /// The task is automatically unregistered — and clock-out re-evaluated — once it fires
    /// <see cref="IDailyTask.OnDailyTaskCompleted"/>. Safe to call multiple times per task per day.
    /// </summary>
    public void RegisterPendingDailyTask(IDailyTask task)
    {
        if (!IsServer || task == null || _pendingDailyTasks.Contains(task)) return;

        _pendingDailyTasks.Add(task);

        void OnCompleted() => CompletePendingDailyTask(task);
        _pendingDailyTaskHandlers[task] = OnCompleted;
        task.OnDailyTaskCompleted += OnCompleted;

        Debug.Log($"[ShiftManager] RegisterPendingDailyTask: '{task.DailyTaskId}' now blocking clock-out. " +
                  $"Pending: {_pendingDailyTasks.Count}.");
    }

    private void CompletePendingDailyTask(IDailyTask task)
    {
        if (_pendingDailyTaskHandlers.TryGetValue(task, out Action handler))
        {
            task.OnDailyTaskCompleted -= handler;
            _pendingDailyTaskHandlers.Remove(task);
        }
        _pendingDailyTasks.Remove(task);

        Debug.Log($"[ShiftManager] CompletePendingDailyTask: '{task.DailyTaskId}' complete. " +
                  $"Remaining pending: {_pendingDailyTasks.Count}.");

        TryEnableClockOut();
    }

    private string[] CapturePendingDailyTaskIds()
    {
        if (_pendingDailyTasks.Count == 0)
            return Array.Empty<string>();

        var ids = new List<string>(_pendingDailyTasks.Count);
        foreach (IDailyTask task in _pendingDailyTasks)
        {
            if (task != null && !string.IsNullOrEmpty(task.DailyTaskId))
                ids.Add(task.DailyTaskId);
        }

        return ids.ToArray();
    }

    /// <summary>
    /// Re-arms task sources that do not have an object-level snapshot of their own. Persistent
    /// cleanup tasks restore their exact dynamic objects separately; all other incomplete
    /// clock-out blockers are restarted from their normal server-authoritative trigger so no
    /// save can strand the day with an empty task source and a locked timecard.
    /// </summary>
    private void RestorePendingDailyTaskFallbacks(WorkdaySaveState state)
    {
        if (!IsServer || state?.PendingDailyTaskIds == null || state.PendingDailyTaskIds.Length == 0)
            return;

        var pendingIds = new HashSet<string>(state.PendingDailyTaskIds);
        pendingIds.Remove("CleanGraffiti");
        pendingIds.Remove("TakeOutTrash");
        pendingIds.Remove("CleanBlood");
        pendingIds.Remove("SortMail");

        // Day 1's breach gate is a non-MonoBehaviour adapter, so it cannot be found alongside
        // regular IDailyTask sources. Re-register the same gate through its owning day.
        if (pendingIds.Remove("Day1_MutantBreachGate"))
            Day_01.Instance?.EnsureMutantBreachGateForRestore();

        if (pendingIds.Count == 0)
            return;

        MonoBehaviour[] behaviours = FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None);
        foreach (MonoBehaviour behaviour in behaviours)
        {
            if (behaviour is not IDailyTask task || !pendingIds.Remove(task.DailyTaskId))
                continue;

            // Some scripted day tasks expect their owner to register the blocker before starting
            // their sequence; ordinary tasks already do this internally, and the registration is
            // idempotent in either case.
            RegisterPendingDailyTask(task);
            task.TriggerDailyTask();
        }

        foreach (string missingId in pendingIds)
            Debug.LogWarning($"[ShiftManager] Saved pending task '{missingId}' has no active restore trigger.");
    }

    private void RestoreOutstandingFollowTrailFallback(WorkdaySaveState state)
    {
        FollowTrailThreat trail = FollowTrailThreat.Instance;
        if (trail == null || !trail.HasOutstandingObjective(state?.FollowTrail))
            return;

        var pendingIds = new HashSet<string>(state.PendingDailyTaskIds ?? Array.Empty<string>());
        // These source tasks have already been restarted from the blocker journal.
        if (pendingIds.Contains("FollowTrail") || pendingIds.Contains("Day2VladFollowTrail"))
            return;

        // A discovered trail's kill-objective is no longer a daily-task blocker, so it does not
        // appear in the journal. Recreate a finishable, authoritative trail event rather than
        // leaving a stale client-only kill row pointing at actors that died with the scene.
        trail.TriggerDailyTask();
    }

    /// <summary>
    /// Clears all pending daily task tracking without waiting for completion. Call at the start
    /// of each shift/day so leftover subscriptions from a previous day never linger.
    /// </summary>
    private void ClearPendingDailyTasks()
    {
        foreach (KeyValuePair<IDailyTask, Action> kvp in _pendingDailyTaskHandlers)
            kvp.Key.OnDailyTaskCompleted -= kvp.Value;

        _pendingDailyTaskHandlers.Clear();
        _pendingDailyTasks.Clear();
    }

    /// <summary>
    /// Enables clock-out only once every suspect for the day has been processed AND every
    /// registered daily task (trash, graffiti, mail, follow-trail, etc.) has been completed.
    /// Server-only.
    ///
    /// Idempotent: safe to call as many times as the day's task completions demand. Everything
    /// with a side effect is behind a once-per-cycle latch, because the un-latched version armed
    /// the timecard machine (and barked the megaphone line) repeatedly — the cause of duplicate
    /// "Clock out for the day" rows appearing on the task list.
    /// </summary>
    private void TryEnableClockOut()
    {
        if (!IsServer) return;

        // A blocker whose MonoBehaviour was destroyed (scene reload, despawn) can never fire
        // OnDailyTaskCompleted, so it would hold the timecard machine closed forever.
        PruneDestroyedPendingDailyTasks();

        if (!_suspectsComplete || _pendingDailyTasks.Count > 0) return;
        if (_clockOutEnabledThisCycle) return;

        // End of the day's schedule — suspects processed AND every post-shift task complete.
        // MutantBreachManager listens here to roll this day's breach event, if it has one. Fire
        // this BEFORE the breach-pending check below so the roll (and its scheduling coroutine)
        // actually happens — otherwise a pending breach would block this method from ever
        // reaching the point that triggers it. Latched so the roll happens exactly once even
        // though the breach check below keeps sending us back through here.
        if (!_postShiftTasksCompleteFired)
        {
            _postShiftTasksCompleteFired = true;
            OnPostShiftTasksComplete?.Invoke();
        }

        // Withhold clock-out while today's mutant breach (if any) is scheduled/active — the
        // player should only be able to clock out once there is no breach left to deal with.
        // Re-evaluated via RecheckClockOutGate once MutantBreachManager resolves the breach.
        if (MutantBreachManager.Instance != null && MutantBreachManager.Instance.IsBreachPendingOrActiveForToday)
        {
            Debug.Log("[ShiftManager] TryEnableClockOut: mutant breach pending/active — clock-out withheld.");
            return;
        }

        _clockOutEnabledThisCycle = true;

        if (_timecardMachine != null)
            _timecardMachine.EnableClockOut();

        NotifyClockOutReadyClientRpc();

        Debug.Log("[ShiftManager] TryEnableClockOut: all tasks complete — timecard machine primed for clock-out.");
    }

    /// <summary>
    /// Re-evaluates clock-out readiness. Called by <see cref="MutantBreachManager"/> once a
    /// breach it withheld clock-out for has fully resolved (see <see cref="TryEnableClockOut"/>'s
    /// mutant-breach check), so the timecard machine can finally be primed if every other
    /// condition is already satisfied.
    /// </summary>
    public void RecheckClockOutGate() => TryEnableClockOut();

    /// <summary>
    /// Drops pending daily-task blockers whose backing Unity object has been destroyed. Server only.
    /// </summary>
    private void PruneDestroyedPendingDailyTasks()
    {
        if (_pendingDailyTasks.Count == 0) return;

        List<IDailyTask> dead = null;
        foreach (IDailyTask task in _pendingDailyTasks)
        {
            if (task == null || (task is UnityEngine.Object o && o == null))
                (dead ??= new List<IDailyTask>()).Add(task);
        }
        if (dead == null) return;

        foreach (IDailyTask task in dead)
        {
            _pendingDailyTasks.Remove(task);
            _pendingDailyTaskHandlers.Remove(task);
        }

        Debug.LogWarning($"[ShiftManager] Pruned {dead.Count} destroyed pending daily task(s). " +
                         $"Remaining pending: {_pendingDailyTasks.Count}.");
    }

    /// <summary>
    /// Server-side snapshot of everything that gates clock-out (and therefore the bed), for logs.
    /// </summary>
    public string DescribeClockOutGate()
    {
        if (!IsServer) return "(clock-out gate is server-only state)";

        PruneDestroyedPendingDailyTasks();

        var ids = new List<string>(_pendingDailyTasks.Count);
        foreach (IDailyTask task in _pendingDailyTasks)
            ids.Add(task?.DailyTaskId ?? "<null>");

        bool breach = MutantBreachManager.Instance != null &&
                      MutantBreachManager.Instance.IsBreachPendingOrActiveForToday;

        return $"day={_currentDay}, phase={CurrentPhase}, suspectsComplete={_suspectsComplete}, " +
               $"pendingTasks=[{string.Join(", ", ids)}], breachPendingOrActive={breach}, " +
               $"clockOutEnabledThisCycle={_clockOutEnabledThisCycle}, " +
               $"timecardArmed={TimecardMachine.IsClockOutArmedNow}, " +
               $"clockedOut={TimecardMachine.HasClockedOutThisCycle}";
    }

    /// <summary>
    /// Fired on the server once every suspect has been processed AND every post-shift daily
    /// task registered via <see cref="RegisterPendingDailyTask"/> has completed — i.e. the day's
    /// full task schedule is done and the timecard machine has just been primed for clock-out.
    /// Subscribe here for end-of-day events (e.g. <c>MutantBreachManager</c>'s breach roll).
    /// </summary>
    public static event Action OnPostShiftTasksComplete;

    #region Events & Date Helpers
    public Action OnShiftStart { get; set; }
    public Action OnShiftEnd { get; set; }
    public Action OnShiftReady { get; set; }

    /// <summary>
    /// Fired on the server immediately after the last suspect for the current shift is
    /// processed and before clock-out is enabled.
    /// Subscribe in day-specific classes (e.g. Day_03) to trigger end-of-shift events
    /// that should occur right after the final visitor walks away.
    /// </summary>
    public static event Action OnLastSuspectProcessed;

    /// <summary>
    /// Fired on ALL clients — via <see cref="NotifyDuskBeginClientRpc"/> — the instant the last
    /// suspect for the day is processed. This is "Dusk": the work shift's suspect processing is
    /// done and the day's post-shift tasks (<see cref="DayBase.PostShiftTasks"/>) are triggered.
    /// Subscribe here for the Dusk banner/notification UI.
    /// </summary>
    public static event Action OnDuskBegin;
    /// <summary>
    /// Fired once per workday when the player enters the booth and the day officially starts
    /// (after the intro cutscene or between-shift transition). Use this for day-start effects
    /// such as the fax machine newspaper spawn. Not fired again when the shift button is pressed.
    /// </summary>
    public Action OnDayStart { get; set; }

    /// <summary>
    /// Invokes each listener of a day-transition delegate in isolation. A plain multicast
    /// <c>Invoke()</c> stops at the first throwing listener and the exception also aborts the
    /// calling coroutine — e.g. a missing newspaper entry in an <see cref="OnShiftReady"/>
    /// listener used to skip every later listener, <see cref="OnDayStart"/> and the fanfare.
    /// </summary>
    private static void RaiseIsolated(Action action, string label)
    {
        if (action == null) return;
        foreach (Delegate listener in action.GetInvocationList())
        {
            try { ((Action)listener)(); }
            catch (Exception e)
            {
                Debug.LogError($"[ShiftManager] {label} listener {listener.Method.DeclaringType?.Name}.{listener.Method.Name} threw — continuing with the remaining listeners.");
                Debug.LogException(e);
            }
        }
    }

    /// <summary>Fired when the booth door should force-close and lock. Subscribe in DoorController.</summary>
    public Action OnDoorLock { get; set; }
    /// <summary>Fired after the end-of-shift dialogue finishes, signalling the door should unlock.</summary>
    public Action OnDoorUnlock { get; set; }
    /// <summary>
    /// Fired on all clients when the shift ends and the night phase begins — door unlocked,
    /// player is free to roam, and tasks (fax, etc.) become available.
    /// </summary>
    public Action OnNightPhaseBegin { get; set; }

    private DateTime CurrentGameDateTime => _startDate.AddDays(_currentDay - 1);
    /// <summary>Wall-calendar month heading in the local language (nominative, e.g. "October", "Октябрь").</summary>
    public string currentMonth => LocalizedDate.StandaloneMonthName(CurrentGameDateTime.Month);
    public string currentDay => CurrentGameDateTime.ToString("dd", System.Globalization.CultureInfo.InvariantCulture);
    public string currentYear => CurrentGameDateTime.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture);
    public bool IsEarlyDays => CurrentDay < 11;
    public bool IsMidDays => CurrentDay is >= 11 and < 21;
    public bool IsEndDays => CurrentDay >= 21;

    /// <summary>
    /// Sets the current day directly. Called by CampaignManager on startup and day advance
    /// so ShiftManager always reflects the save-data day number.
    /// </summary>
    public void SetCurrentDay(int day)
    {
        _roofWatcherRolled = false;
        _currentDay = day;
        if (IsServer)
            _networkCurrentDay.Value = day;
        Debug.Log($"[ShiftManager] Day set to {_currentDay} ({_startDate.AddDays(_currentDay - 1):dd MMMM yyyy})");

        CurrentPhase = DayPhase.PreShift;
        if (IsServer) SuspectController.Instance?.SetBusStopLocked(day == 1);

        // Lock the booth door immediately if the new day requires it, instead of waiting for
        // OpenWindowSequence (which only runs once the player presses the "open window" button
        // inside the booth). Without this, the door stays unlocked from the moment the player
        // spawns until they press that button — too late to actually keep them inside.
        //
        // Conversely, explicitly unlock it when the new day does NOT require locking. The door's
        // locked state (DoorController._isLocked) is not day-scoped — it just stays however the
        // previous day left it — so without this, loading/skipping straight into a day that
        // follows a locked tutorial day (e.g. Day 2 after Day 1) left the door locked with
        // nothing left to ever unlock it.
        if (CampaignManager.Instance != null && CampaignManager.Instance.IsDoorLockedForShift)
            OnDoorLock?.Invoke();
        else
            OnDoorUnlock?.Invoke();
    }
    #endregion

    /// <summary>True while the host is rebuilding an in-progress day from disk.</summary>
    public bool IsRestoringWorkdayState { get; private set; }

    /// <summary>Captures all state required to continue the active day without rerunning its tasks.</summary>
    public WorkdaySaveState CaptureWorkdaySaveState()
    {
        return new WorkdaySaveState
        {
            IsValid = true,
            Day = _currentDay,
            Phase = (int)CurrentPhase,
            ShiftStarted = shiftStarted.Value,
            SuspectsComplete = _suspectsComplete,
            // Rearm the clock so a mid-briefing save can replay the announcement on load.
            ClockInArmed = (_timecardMachine != null && _timecardMachine.IsClockInArmed) ||
                           CampaignManager.Instance?.ActiveDay is MegaphoneBriefingDay { BriefingInProgress: true },
            ClockOutEnabled = _clockOutEnabledThisCycle,
            ClockedOut = TimecardMachine.HasClockedOutThisCycle,
            SuspectsProcessed = suspectsProcessed,
            SuspectsPassedCorrect = suspectsPassedCorrect,
            SuspectsPassedWrong = suspectsPassedWrong,
            SuspectsQuarantined = suspectsQuarantined,
            SuspectsKilledCorrect = suspectsKilledCorrect,
            SuspectsKilledWrong = suspectsKilledWrong,
            SuspectsFled = suspectsFled,
            SubjectResults = _subjectResults.ToArray(),
            RoofWatcherRolled = _roofWatcherRolled,
            SuspectIndex = SuspectController.Instance != null ? SuspectController.Instance.SuspectIndex : -1,
            Cash = GlobalHostVariables.Instance != null ? GlobalHostVariables.Instance.money.Value : 0,
            Pickables = PickableObjectRegistry.Instance.CaptureAll(),
            LampDayCultists = _currentDay == 5 ? CultGateEvent.Instance?.CaptureRoster() : null,
            CultStanding = CultGateEvent.Instance?.Standing ?? 0,
            FallenGroveGuards = CultGateEvent.Instance?.Fallen ?? 0,
            GroveGuardDay = _currentDay,
            OpenedCaches = SecretCache.CaptureOpened(),
            PlayerInventoryItemIds = CapturePlayerInventoryItemIds(),
            AmmoReserves = AmmoReserveSaveStore.CaptureAll(),
            DailyPickupsInitialized = DailyPickupSpawnManager.Instance != null && DailyPickupSpawnManager.Instance.HasInitializedForDay,
            DailyPickups = DailyPickupSpawnManager.Instance != null
                ? DailyPickupSpawnManager.Instance.CaptureSaveData()
                : Array.Empty<DailyPickupSaveData>(),
            ProcessResidents = ProcessResidentsTask.Instance != null ? ProcessResidentsTask.Instance.CaptureSaveState() : new ProcessResidentsTaskSaveState(),
            Graffiti = CleanGraffitiTask.Instance != null ? CleanGraffitiTask.Instance.CaptureSaveState() : new GraffitiTaskSaveState(),
            Trash = TakeOutTrashTask.Instance != null ? TakeOutTrashTask.Instance.CaptureSaveState() : new TrashTaskSaveState(),
            Blood = CleanBloodTask.Instance != null ? CleanBloodTask.Instance.CaptureSaveState() : new BloodTaskSaveState(),
            Inspection = InspectionBench.Instance?.Capture(),
            Hunts = GoodCopBadCop.Hunting.HuntingBoard.Instance?.Capture(),
            Mail = SortMailTask.Instance != null ? SortMailTask.Instance.CaptureSaveState() : new MailTaskSaveState(),
            FenceRepair = FenceRepairTask.Instance != null ? FenceRepairTask.Instance.CaptureSaveState() : new FenceTaskSaveState(),
            FollowTrail = FollowTrailThreat.Instance != null ? FollowTrailThreat.Instance.CaptureSaveState() : new FollowTrailTaskSaveState(),
            BoothMess = CleanBoothMessTask.Instance != null ? CleanBoothMessTask.Instance.CaptureSaveState() : new BoothMessTaskSaveState(),
            PendingDailyTaskIds = CapturePendingDailyTaskIds()
        };
    }

    /// <summary>
    /// Captures the stable IDs of every item in a connected player's hotbar or hand. Inventory UI
    /// remains client-owned; its owner-write object references merely let the host include those
    /// items in the resumable workday snapshot.
    /// </summary>
    private static string[] CapturePlayerInventoryItemIds()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsServer)
            return Array.Empty<string>();

        var itemIds = new HashSet<string>();
        foreach (var client in networkManager.ConnectedClientsList)
        {
            if (client.PlayerObject == null) continue;
            client.PlayerObject.GetComponent<PlayerInventory>()?.AppendSaveItemIds(itemIds);
        }

        // An equipped backpack is no longer held or slotted, but it is still a player-owned
        // pickable that must be released at recovery along with its stored-item membership.
        foreach (BackpackPickable backpack in FindObjectsByType<BackpackPickable>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (backpack.IsEquipped && !string.IsNullOrEmpty(backpack.SaveId))
                itemIds.Add(backpack.SaveId);
        }

        if (itemIds.Count == 0)
            return Array.Empty<string>();

        itemIds.RemoveWhere(id => PickableObjectRegistry.Instance.TryGetPickable(id, out PickableObject p) && !p.IsPersistedInSave);
        if (itemIds.Count == 0)
            return Array.Empty<string>();

        var sortedItemIds = new List<string>(itemIds);
        sortedItemIds.Sort(StringComparer.Ordinal);
        return sortedItemIds.ToArray();
    }

    private Transform ResolveInventoryRecoveryDropPoint()
    {
        if (inventoryRecoveryDropPoint != null)
            return inventoryRecoveryDropPoint;

        GameObject recoveryAnchor = GameObject.Find("Inventory Recovery Drop Point");
        return recoveryAnchor != null ? recoveryAnchor.transform : null;
    }

    /// <summary>
    /// Releases saved player-held and stowed items into the booth after their normal world state
    /// has been restored. This deliberately does not rebuild a client-owned hotbar: the recovered
    /// items are loose, host-authoritative world objects for every player to pick up.
    /// </summary>
    private void RestorePlayerInventoryAtRecoveryDropPoint(string[] savedItemIds)
    {
        if (!IsServer || savedItemIds == null || savedItemIds.Length == 0) return;

        Transform recoveryDropPoint = ResolveInventoryRecoveryDropPoint();
        if (recoveryDropPoint == null)
        {
            Debug.LogError("[ShiftManager] Inventory recovery drop point is not assigned; saved inventory items were not evacuated.");
            return;
        }

        var recoveredIds = new HashSet<string>();
        int recoveredCount = 0;
        foreach (string itemId in savedItemIds)
        {
            if (string.IsNullOrEmpty(itemId) || !recoveredIds.Add(itemId)) continue;
            if (!PickableObjectRegistry.Instance.TryGetPickable(itemId, out PickableObject pickable) ||
                pickable == null || !pickable.IsSpawned || !pickable.IsPersistedInSave)
                continue;

            int column = recoveredCount % 3;
            int row = recoveredCount / 3;
            Vector3 position = recoveryDropPoint.position +
                               recoveryDropPoint.right * ((column - 1) * 0.22f) +
                               recoveryDropPoint.forward * (row * 0.22f) +
                               recoveryDropPoint.up * 0.08f;
            Quaternion rotation = Quaternion.Euler(0f, recoveryDropPoint.eulerAngles.y, 0f);
            pickable.ForceReleaseToWorldServer(position, rotation);
            recoveredCount++;
        }

        if (recoveredCount > 0)
            Debug.Log($"[ShiftManager] Recovered {recoveredCount} saved inventory item(s) at the booth drop point.");
    }

    /// <summary>
    /// Rehydrates the active workday on the authoritative host. Dynamic objects are re-spawned by
    /// the task owners and ordinary NGO replication brings the restored state to every client.
    /// </summary>
    public void RestoreWorkdaySaveState(WorkdaySaveState state)
    {
        if (!IsServer || state == null || !state.IsValid || state.Day != _currentDay) return;
        StartCoroutine(RestoreWorkdaySaveStateRoutine(state));
    }

    private IEnumerator RestoreWorkdaySaveStateRoutine(WorkdaySaveState state)
    {
        IsRestoringWorkdayState = true;
        ClearPendingDailyTasks();

        // Let the day own its normal registration/subscription setup first. We replace its
        // randomized task output below, before the player can interact with the world.
        if (state.Phase == (int)DayPhase.Shift)
            OnShiftStart?.Invoke();
        yield return null;

        _roofWatcherRolled = state.RoofWatcherRolled;
        suspectsProcessed = state.SuspectsProcessed;
        suspectsPassedCorrect = state.SuspectsPassedCorrect;
        suspectsPassedWrong = state.SuspectsPassedWrong;
        suspectsQuarantined = state.SuspectsQuarantined;
        suspectsKilledCorrect = state.SuspectsKilledCorrect;
        suspectsKilledWrong = state.SuspectsKilledWrong;
        suspectsFled = state.SuspectsFled;
        _subjectResults.Clear();
        if (state.SubjectResults != null)
            _subjectResults.AddRange(state.SubjectResults);
        _suspectsComplete = state.SuspectsComplete;
        _clockOutEnabledThisCycle = state.ClockOutEnabled;
        CurrentPhase = (DayPhase)Mathf.Clamp(state.Phase, (int)DayPhase.PreShift, (int)DayPhase.PostShift);
        SuspectController.Instance?.SetBusStopLocked(_currentDay == 1 && CurrentPhase == DayPhase.PreShift);

        // Day 1's Dusk is the end of a scripted sequence (Alexei cutscene → Vlad's closing line →
        // end-of-shift setup) whose world effects no snapshot owns. Rebuild them around the task
        // restores: the Soldier's body must exist before the trash task can re-adopt it.
        Day_01 duskDay1 = _currentDay == 1 && CurrentPhase == DayPhase.PostShift && CampaignManager.Instance != null
            ? CampaignManager.Instance.GetDay<Day_01>()
            : null;
        duskDay1?.RestoreDuskStateBeforeTasks();

        GlobalHostVariables.Instance?.SetMoney(state.Cash);
        CultGateEvent.Instance?.RestoreRoster(state.LampDayCultists);
        CultGateEvent.Instance?.RestoreGrove(state.CultStanding, state.FallenGroveGuards, state.GroveGuardDay);
        SecretCache.RestoreOpened(state.OpenedCaches);
        PickableObjectRegistry.Instance?.RestoreAll(state.Pickables);
        PickableObjectRegistry.Instance?.RestoreBackpackContents(state.Pickables);
        PickableObjectRegistry.Instance?.RestoreSupplyBoxContents(state.Pickables);
        RestorePlayerInventoryAtRecoveryDropPoint(state.PlayerInventoryItemIds);
        AmmoReserveSaveStore.RestoreAll(state.AmmoReserves);

        ProcessResidentsTask.Instance?.RestoreSaveState(state.ProcessResidents);
        CleanGraffitiTask.Instance?.RestoreSaveState(state.Graffiti);
        TakeOutTrashTask.Instance?.RestoreSaveState(state.Trash);
        CleanBloodTask.Instance?.RestoreSaveState(state.Blood);
        SortMailTask.Instance?.RestoreSaveState(state.Mail);
        InspectionBench.Instance?.Restore(state.Inspection);
        GoodCopBadCop.Hunting.HuntingBoard.Instance?.Restore(state.Hunts);
        FenceRepairTask.Instance?.RestoreSaveState(state.FenceRepair);
        CleanBoothMessTask.Instance?.RestoreSaveState(state.BoothMess);
        duskDay1?.RestoreDuskStateAfterTasks();
        TakeOutTrashTask.Instance?.CompleteIfNothingLeftAfterRestore();
        // Older Day 7 saves reached dusk before the bakery was part of the schedule.
        if (CurrentPhase == DayPhase.PostShift && !state.ClockedOut &&
            CampaignManager.Instance?.ActiveDay is Day_07 daySeven &&
            SaveDataManager.Instance?.ActiveSlot?.Bakery.Resolved != true &&
            Array.IndexOf(state.PendingDailyTaskIds ?? Array.Empty<string>(), BakeryCounter.TaskId) < 0)
        {
            _clockOutEnabledThisCycle = false;
            foreach (var task in daySeven.PostShiftTasks)
                if (task is BakeryCounter bakery) bakery.TriggerDailyTask();
        }
        // Dusk saves from before the evacuation order have no pending task ID.
        if (CurrentPhase == DayPhase.PostShift && !state.ClockedOut &&
            CampaignManager.Instance?.ActiveDay is Day_08 dayEight &&
            SaveDataManager.Instance?.ActiveSlot?.FarmerDecision == GoodCopBadCop.Ambient.FarmerDecision.Undecided &&
            Array.IndexOf(state.PendingDailyTaskIds ?? Array.Empty<string>(), GoodCopBadCop.Ambient.FarmerEvacuation.TaskId) < 0)
        {
            foreach (var task in dayEight.PostShiftTasks)
                if (task is GoodCopBadCop.Ambient.FarmerEvacuation farmer)
                {
                    _clockOutEnabledThisCycle = false;
                    farmer.TriggerDailyTask();
                }
        }
        RestorePendingDailyTaskFallbacks(state);
        RestoreOutstandingFollowTrailFallback(state);

        _timecardMachine?.RestoreWorkdayState(
            state.ClockInArmed && CurrentPhase == DayPhase.PreShift,
            _clockOutEnabledThisCycle && !state.ClockedOut,
            state.ClockedOut);

        if (CurrentPhase == DayPhase.Shift)
        {
            shiftStarted.Value = true;
            if (SuspectController.Instance != null)
            {
                // The currently inspecting character is not persisted; resume at the next
                // unprocessed lineup slot while retaining the exact authoritative remaining count.
                SuspectController.Instance.suspectIndex.Value = Mathf.Max(-1, state.SuspectsProcessed - 1);
                NextSuspectReadyForBell = true;
                OnNextSuspectReadyForBell?.Invoke();
            }
            StartCoroutine(PositionPlayerForShiftResume());
        }
        else
        {
            // PostShift (Dusk checkpoint) players are placed in the booth on every peer by
            // ResumeSavedDaySequence, so nothing is repositioned from this host-only path.
            shiftStarted.Value = false;
            if (state.ClockedOut)
                SignalShiftEndClientRpc();
        }

        IsRestoringWorkdayState = false;

        // A save can occur after the final suspect is processed but before the normal clock-out
        // gate gets its next callback (notably while a breach roll is pending). Re-evaluate the
        // host gate once task sources have been rebuilt so resume cannot leave the day in an
        // otherwise-empty PostShift state with no path to clock out.
        if (CurrentPhase == DayPhase.PostShift && !state.ClockedOut && !_clockOutEnabledThisCycle && _pendingDailyTasks.Count == 0)
            TryEnableClockOut();

        Debug.Log($"[ShiftManager] Restored Day {_currentDay} ({CurrentPhase}) from its {(CurrentPhase == DayPhase.PostShift ? "Dusk" : "day-start")} checkpoint.");
    }

    /// <summary>
    /// Server-only. Saves are written exclusively at the start of a day: one frame after
    /// <see cref="OnDayStart"/> (so day-start subscribers such as the daily pickup roll have
    /// spawned their objects), the full day baseline — world pickables, carried inventory,
    /// freshly scheduled tasks, cash — is captured and committed to disk together with all
    /// progression accumulated during the previous day. Skipped when the checkpoint for this
    /// day is already on disk (a load or retry of the same day), so a reload never overwrites
    /// the baseline it was restored from.
    /// </summary>
    private void HandleDayStartCheckpoint()
    {
        if (!IsServer) return;
        StartCoroutine(CommitDayStartCheckpointRoutine());
    }

    private IEnumerator CommitDayStartCheckpointRoutine()
    {
        yield return null;
        yield return new WaitWhile(() => IsRestoringWorkdayState);

        SaveDataManager save = SaveDataManager.Instance;
        if (save == null || save.ActiveSlot == null) yield break;
        if (CampaignManager.Instance != null && CampaignManager.Instance.IsCampaignComplete) yield break;
        if (save.HasCommittedDayStart(_currentDay)) yield break;

        save.CommitDayStartCheckpoint(CaptureWorkdaySaveState());
    }

    /// <summary>
    /// Server-only. Second save point of the day: once the day reaches Dusk, the PostShift world
    /// (shift results, cash, pickables, carried inventory, post-shift task state and pending
    /// clock-out blockers) is committed over the day-start baseline, so dying after the shift
    /// reloads from Dusk instead of replaying suspect processing. Waits one frame so blockers
    /// registered by Dusk handlers/post-shift tasks (e.g. Day 2's Vlad sequence) are captured.
    /// On Day 1 this lands right after Vlad's post-Alexei "good work today" line, once
    /// AlexeiController's end-of-shift setup has opened the booth and assigned the chores.
    /// </summary>
    private IEnumerator CommitDuskCheckpointRoutine()
    {
        yield return null;
        yield return new WaitWhile(() => IsRestoringWorkdayState);

        if (CurrentPhase != DayPhase.PostShift) yield break;

        SaveDataManager save = SaveDataManager.Instance;
        if (save == null || save.ActiveSlot == null) yield break;
        if (save.CurrentDay != _currentDay) yield break;
        if (CampaignManager.Instance != null && CampaignManager.Instance.IsCampaignComplete) yield break;
        if (save.HasCommittedDuskCheckpoint(_currentDay)) yield break;

        save.CommitDuskCheckpoint(CaptureWorkdaySaveState());
    }

    private void Awake()
    {
        Instance = this;
        InitializeDateSystem();
        OnDayStart += HandleDayStartCheckpoint;
        OnShiftReady += ClearIntroCutsceneInProgress;
        OnShiftReady += ClearLocalIntroCutsceneActive;
    }

    private void OnEnable()
    {
    }

    private void OnDisable()
    {
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        StartRadioSync();
        _networkCurrentDay.OnValueChanged += OnCurrentDayChanged;
        ClearIntroCutsceneInProgress();

        if (IsServer && DebugConsole.Instance != null && DebugConsole.Instance.skipToBoothReady)
            SkipToBoothReady();

        if (IsServer && DebugConsole.Instance != null && DebugConsole.Instance.skipToDay1Booth)
            SkipToBoothReadyOnDay(1);

        if (IsServer && DebugConsole.Instance != null && DebugConsole.Instance.skipToAfterShift)
            StartCoroutine(DebugSkipToAfterShift());
    }

    public override void OnNetworkDespawn()
    {
        StopRadioSync();
        _networkCurrentDay.OnValueChanged -= OnCurrentDayChanged;
        ClearIntroCutsceneInProgress();
        ClearLocalIntroCutsceneActive();
    }

    private void OnCurrentDayChanged(int oldValue, int newValue)
    {
        _currentDay = newValue;
    }

    private void InitializeDateSystem()
    {
        _currentDay = 1;
        Debug.Log($"[ShiftManager] Date system initialised. CampaignManager will push the correct day on StartCampaign.");
    }

    /// <summary>
    /// Called by SuspectController after a suspect is resolved. Schedules the next suspect
    /// to arrive after a random interval, or signals the player to clock out if all suspects
    /// have been processed.
    /// Must only be called on the server.
    /// </summary>
    public void SetNextSuspectReady()
    {
        if (!IsServer) return;

        // Only signal clock-out when the lineup is exhausted AND no scripted intercept is
        // waiting. An armed intercept (e.g. the Day 1 Soldier) must fire even if the
        // random-suspect list has fewer slots than the intercept's index.
        bool interceptPending = SuspectController.InterceptNextSuspectSpawn != null;

        // Guard against ending the shift on a stale/unpopulated count. TotalLineupSlotsThisShift
        // (DailySuspectManager) is the single source of truth for "how many lineup slots exist
        // this shift" INCLUDING mutant intruder slots (which also count toward the player-facing
        // suspect total, DailySuspectManager.TotalSuspectsThisShift). If the lineup hasn't finished
        // populating yet, treat that as "not done" rather than risking an early end-of-shift on a
        // mismatched or zeroed-out count.
        DailySuspectManager suspectManager = DailySuspectManager.Instance;
        bool lineupReady = suspectManager != null && suspectManager.IsLineupPopulated && suspectManager.TotalLineupSlotsThisShift > 0;

        if (!interceptPending && lineupReady &&
            SuspectController.Instance.SuspectIndex >= suspectManager.TotalLineupSlotsThisShift - 1)
        {
            HandleAllSuspectsProcessed();
            return;
        }

        if (!interceptPending && !lineupReady)
        {
            Debug.LogWarning("[ShiftManager] SetNextSuspectReady: lineup not yet populated (or reports 0 suspects) — " +
                              "deferring end-of-shift check instead of ending early.");
        }

        if (PauseSuspectScheduling)
        {
            _pendingNextSuspect = true;
            Debug.Log("[ShiftManager] SetNextSuspectReady: scheduling paused — next suspect queued.");
            return;
        }

        NextSuspectReadyForBell = true;
        OnNextSuspectReadyForBell?.Invoke();
    }

    /// <summary>
    /// Marks every suspect for the day as processed and attempts to enable clock-out.
    /// Used by scripted day sequences (e.g. Day 1's Alexei encounter) whose final "suspect"
    /// bypasses the normal <see cref="SetNextSuspectReady"/> flow entirely. Clock-out — and the
    /// timecard machine's fanfare — still stays blocked until every daily task registered via
    /// <see cref="RegisterPendingDailyTask"/> has completed, including tasks triggered by that
    /// same scripted sequence after this call (as long as they were registered first).
    /// Server-only.
    /// </summary>
    public void MarkSuspectsComplete()
    {
        if (!IsServer) return;

        HandleAllSuspectsProcessed();
    }

    /// <summary>
    /// Server-only. Common "all suspects for the day are processed" handler shared by
    /// <see cref="SetNextSuspectReady"/> (normal lineup exhaustion) and
    /// <see cref="MarkSuspectsComplete"/> (scripted bypass). This is "Dusk": fires
    /// <see cref="OnLastSuspectProcessed"/> and <see cref="OnDuskBegin"/> (on all clients),
    /// triggers the active day's <see cref="DayBase.PostShiftTasks"/>, and re-evaluates
    /// clock-out readiness (which stays blocked until every post-shift task completes).
    /// </summary>
    private void HandleAllSuspectsProcessed()
    {
        OnLastSuspectProcessed?.Invoke();

        _suspectsComplete = true;
        CurrentPhase = DayPhase.PostShift;

        NotifyDuskBeginClientRpc();
        CampaignManager.Instance?.ActiveDay?.TriggerPostShiftTasks();

        TryEnableClockOut();

        if (IsServer)
            StartCoroutine(CommitDuskCheckpointRoutine());
    }

    [ClientRpc]
    private void NotifyDuskBeginClientRpc()
    {
        OnDuskBegin?.Invoke();
    }

    private IEnumerator PositionPlayerForShiftResume()
    {
        yield return new WaitUntil(() => PlayerInstance.Instance != null && PlayerSpawner.Instance != null);
        Transform spawn = PlayerSpawner.Instance.GetBoothSpawnPoint(PlayerInstance.Instance.OwnerClientId);
        PlayerInstance.Instance.SetPosition(spawn);
        PlayerInstance.Instance.SetIsOutside(false);
        OnDoorLock?.Invoke();
    }

    /// <summary>
    /// Releases a suspect arrival that was held by <see cref="PauseSuspectScheduling"/>.
    /// Clears the pause flag and immediately starts the arrival scheduler if a suspect was queued.
    /// Must only be called on the server.
    /// </summary>
    public void ResumeScheduledSuspect()
    {
        if (!IsServer) return;
        PauseSuspectScheduling = false;
        if (!_pendingNextSuspect) return;

        _pendingNextSuspect = false;
        Debug.Log("[ShiftManager] ResumeScheduledSuspect: releasing held suspect arrival.");
        if (_suspectSchedulerCoroutine != null)
            StopCoroutine(_suspectSchedulerCoroutine);
        _suspectSchedulerCoroutine = StartCoroutine(ScheduledSuspectArrival());
    }

    [ClientRpc]
    private void NotifyClockOutReadyClientRpc()
    {
        // Vlad (the megaphone's default voice) dies at the end of Day 2 — see
        // Day_03.OchoEatingVladCutscene — and no one takes over the megaphone until Day 4
        // (MegaphoneDialogueManager's alternate-voice clips). So from Day 3 on, the megaphone
        // has no one to bark the "clock out" line through; suppress it entirely.
        if (CurrentDay >= 3) return;

        MegaphoneDialogueManager.Instance.SayClockOutReady();
    }

    /// <summary>
    /// Waits a random interval then triggers the next suspect to approach the booth.
    /// Runs on the server only. Uses <paramref name="interval"/> if provided, then
    /// <see cref="OverrideSuspectArrivalInterval"/> if set, otherwise falls back to <see cref="suspectArrivalInterval"/>.
    /// </summary>
    private IEnumerator ScheduledSuspectArrival(Vector2? interval = null)
    {
        Vector2 range = interval ?? OverrideSuspectArrivalInterval ?? suspectArrivalInterval;
        float delay = UnityEngine.Random.Range(range.x, range.y);
        yield return new WaitForSeconds(delay);
        SuspectController.Instance.NextSuspect();
    }

    public void GiveBonusBox()
    {
        StartCoroutine(BonusBoxSequence());
    }

    private IEnumerator BonusBoxSequence()
    {
        yield return new WaitForSeconds(1f);
        SFXController.Instance.Play(knockOnDoorSound);
        doorShake.enabled = true;
        yield return new WaitForSeconds(1.5f);
        doorShake.enabled = false;
        cardboardBox.SetActive(true);
    }

    public void TryStartShift()
    {
        if (IsServer)
            StartShiftServer(NetworkManager.Singleton.LocalClientId);
        else
            RequestStartShiftServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestStartShiftServerRpc(RpcParams rpcParams = default)
    {
        StartShiftServer(rpcParams.Receive.SenderClientId);
    }

    private void StartShiftServer(ulong requestingClientId)
    {
        if (!IsServer) return;
        if (shiftStarted.Value) return;
        if (CampaignManager.Instance?.ActiveDay is MegaphoneBriefingDay { BriefingInProgress: true }) return;

        shiftStarted.Value = true;
        SuspectController.Instance?.SetBusStopLocked(false);
        StartShiftClientRpc();
    }

    [ClientRpc]
    private void StartShiftClientRpc()
    {
        StartCoroutine(OpenWindowSequence());
    }

    public void OpenWindow()
    {
        StartCoroutine(OpenWindowSequence());
    }

    public void PlayBuzzerSound()
    {
        buzzerSound.Play();
    }

    /// <summary>
    /// Plays the buzzer sound on every client. Must be called on the server.
    /// </summary>
    public void PlayBuzzerSoundNetworked()
    {
        if (!IsServer) return;
        PlayBuzzerSoundClientRpc();
    }

    [ClientRpc]
    private void PlayBuzzerSoundClientRpc()
    {
        buzzerSound.Play();
    }

    private IEnumerator OpenWindowSequence()
    {
        ResetSuspectsProcessed();
        SuspectController.Instance.ResetSuspects();

        // The lineup is rebuilt on OnShiftStart below (3s from now), but the switch is armed
        // right away — flag the old lineup as stale so an early press waits for the new one.
        DailySuspectManager.Instance?.InvalidateLineup();

        windowLampController.TurnGreen();

        // Notify the table bell/switch that the first suspect is ready to be called right away,
        // instead of waiting for the window-opening visual beats below. The switch's readiness
        // is a separate concern from the shift-start pacing (lamp, camera, door lock), so it
        // should not be gated behind those cosmetic delays.
        if (IsServer)
        {
            if (_suspectSchedulerCoroutine != null)
                StopCoroutine(_suspectSchedulerCoroutine);

            OverrideFirstArrivalInterval = null;
            NextSuspectReadyForBell = true;
            OnNextSuspectReadyForBell?.Invoke();
        }

        yield return new WaitForSeconds(3f);

        OnShiftStart?.Invoke();
        CurrentPhase = DayPhase.Shift;

        // Lock the booth door for the duration of the shift if the active day requires it.
        if (CampaignManager.Instance != null && CampaignManager.Instance.IsDoorLockedForShift)
            OnDoorLock?.Invoke();

        yield return new WaitForSeconds(0.5f);

        yield return new WaitForSeconds(3f);
    }

    public void EndShift()
    {
        if (!IsServer) return;

        // Stop any pending suspect arrival.
        if (_suspectSchedulerCoroutine != null)
        {
            StopCoroutine(_suspectSchedulerCoroutine);
            _suspectSchedulerCoroutine = null;
        }

        // Clear per-shift arrival overrides so they don't bleed into the next shift.
        OverrideFirstArrivalInterval    = null;
        OverrideSuspectArrivalInterval  = null;
        PauseSuspectScheduling          = false;
        _pendingNextSuspect             = false;
        NextSuspectReadyForBell         = false;

        // Reset the shift flag so the bed interaction becomes available.
        shiftStarted.Value = false;

        // The booth door is only unlocked at shift end (via OnDoorUnlock below) — it is NOT
        // force-opened; the player opens it themselves.

        // Notify all clients: shift is over, booth door is unlocked.
        SignalShiftEndClientRpc();
    }

    /// <summary>
    /// Runs on all clients when the shift ends. Fires <see cref="OnShiftEnd"/> and
    /// <see cref="OnDoorUnlock"/> so the bed becomes usable and the booth door unlocks (it is
    /// not opened automatically).
    /// Night phase has been removed — the player walks to bed to end the day.
    /// </summary>
    [ClientRpc]
    private void SignalShiftEndClientRpc()
    {
        OnShiftEnd?.Invoke();
        OnDoorUnlock?.Invoke();
    }

    /// <summary>Records a passed suspect and updates the correct/wrong tally.</summary>
    public void PassedSuspect(SuspectCharacter suspectCharacter)
    {
        suspectsProcessed += 1;

        if (suspectCharacter.IsInfected)
            suspectsPassedWrong += 1;
        else
            suspectsPassedCorrect += 1;

        OnSuspectProcessed?.Invoke();
    }

    /// <summary>Records a killed suspect and updates the correct/wrong tally.</summary>
    public void KillSuspect(SuspectCharacter suspectCharacter)
    {
        suspectsProcessed += 1;

        if (suspectCharacter.IsInfected)
            suspectsKilledCorrect += 1;
        else
            suspectsKilledWrong += 1;

        OnSuspectKilled?.Invoke();
        OnSuspectProcessed?.Invoke();
    }

    /// <summary>Records a quarantined suspect and updates the correct/wrong tally.</summary>
    public void QuarantinedSuspect(SuspectCharacter suspectCharacter)
    {
        suspectsProcessed += 1;
        suspectsQuarantined += 1;

        OnSuspectProcessed?.Invoke();
    }

    /// <summary>
    /// Records a lineup suspect that was resolved WITHOUT a folder verdict — melee-killed by a
    /// player, fled from wounds, or a full-mutant whose booth encounter ended (broke through,
    /// retreated, fled or was killed). These are still real suspects counted in
    /// <see cref="DailySuspectManager.TotalSuspectsThisShift"/>, so without this the
    /// "Process N subjects" counter could never reach its total. Does not touch the
    /// correct/wrong verdict tallies. Server-only; called from <see cref="SuspectController"/>.
    /// </summary>
    public void SuspectResolvedWithoutVerdict()
    {
        suspectsProcessed += 1;
        OnSuspectProcessed?.Invoke();
    }

    public void StartNewShift()
    {
        ResetEverything();
        if (IsServer)
        {
            StartNewShiftClientRpc();
        }
        StartCoroutine(NewShiftSequence());
    }

    /// <summary>
    /// Records one processed subject's outcome for the itemized end-of-shift report. Server only —
    /// the list is broadcast to every client when the report is shown.
    /// </summary>
    public void RecordSubjectResult(ShiftSubjectResult result)
    {
        if (!IsServer) return;
        _subjectResults.Add(result);
    }

    /// <summary>
    /// Called when the player presses Continue on the end-of-shift report.
    /// Fades the screen, resets all shift state, advances to the next campaign day,
    /// and places the player back at their outside spawn so they walk into the booth
    /// to start the next shift.
    /// </summary>
    public void StartInBetweenShiftSequence()
    {
        Debug.Log($"[ShiftManager] StartInBetweenShiftSequence called.\n{System.Environment.StackTrace}");

        if (IsServer)
            StartInBetweenShiftSequenceOnServer();
        else
            StartInBetweenShiftSequenceServerRpc();
    }

    /// <summary>
    /// Starts the transition locally on the host, then notifies all other clients so the
    /// end-of-shift report closes and the next day starts for everyone at the same time.
    ///
    /// Latched by <see cref="_inBetweenShiftStarted"/>: the Continue button is now available to both
    /// players, so two presses (or a press racing a debug skip) would otherwise run two overlapping
    /// <see cref="InBetweenShiftSequence"/> coroutines — double-fading, double-advancing the day, and
    /// racing each other's control restore, which can strand a player on a black or frozen screen.
    /// The latch is cleared when the next report is broadcast, not here, so it stays closed for the
    /// entire transition.
    /// </summary>
    private void StartInBetweenShiftSequenceOnServer()
    {
        if (_inBetweenShiftStarted)
        {
            Debug.Log("[ShiftManager] StartInBetweenShiftSequence: transition already running for this " +
                      "report — duplicate request ignored.");
            return;
        }
        _inBetweenShiftStarted = true;

        StartCoroutine(InBetweenShiftSequence());
        StartInBetweenShiftSequenceClientRpc();
    }

    /// <summary>
    /// Routes the request through the server so the resulting ClientRpc reaches every
    /// connected client, even though only the host is expected to call this (the
    /// Next Shift button is hidden on non-host clients).
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void StartInBetweenShiftSequenceServerRpc()
    {
        StartInBetweenShiftSequenceOnServer();
    }

    /// <summary>
    /// Runs the in-between-shift transition on non-host clients. The host already started
    /// its own copy in <see cref="StartInBetweenShiftSequenceOnServer"/>.
    /// </summary>
    [ClientRpc]
    private void StartInBetweenShiftSequenceClientRpc()
    {
        if (IsServer) return; // Host already ran the sequence locally above.
        if (_transitionRunningLocally)
        {
            Debug.Log("[ShiftManager] In-between-shift transition already running locally — ignored.");
            return;
        }
        StartCoroutine(InBetweenShiftSequence());
    }

    /// <summary>
    /// Registers tasks in TaskRegistry and notifies all clients.
    /// Called mid-shift to activate tasks in the HUD task list.
    /// </summary>
    public void TriggerAddShiftTasks()
    {
        if (IsServer)
            AddShiftTasksOnServer();
        else
            AddShiftTasksServerRpc();
    }

    private void AddShiftTasksOnServer()
    {
        _taskCompletedCount = 0;

        if (BetweenShiftTaskManager.Instance != null)
            BetweenShiftTaskManager.Instance.ActivateTasks();

        AddShiftTasksClientRpc();
    }

    [ClientRpc]
    private void AddShiftTasksClientRpc()
    {
        if (IsServer) return; // Host already ran ActivateTasks above.
        if (BetweenShiftTaskManager.Instance != null)
            BetweenShiftTaskManager.Instance.ActivateTasks();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void AddShiftTasksServerRpc()
    {
        AddShiftTasksOnServer();
    }

    /// <summary>Routes a task-complete notification to the server. Obsolete — no-op in the new system.</summary>
    [System.Obsolete("NotifyTaskCompleteServerRpc is obsolete. The night phase is now gated by a minimum duration timer.")]
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void NotifyTaskCompleteServerRpc()
    {
        Debug.LogWarning("[ShiftManager] NotifyTaskCompleteServerRpc is obsolete and should not be called.");
    }

    [ClientRpc]
    private void AllTasksCompleteClientRpc()
    {
        BetweenShiftTaskManager.Instance?.HandleNightPhaseReady();
    }

    /// <summary>Forces all tasks to complete, bypassing individual task state. Debug only.</summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ForceCompleteAllTasksServerRpc()
    {
        AllTasksCompleteClientRpc();
    }

    /// <summary>
    /// Debug helper — shows the end-of-shift report immediately on all clients without routing
    /// through the ServerRpc or advancing the campaign day. Safe to call directly from the
    /// cheat console at any point during a shift.
    /// </summary>
    public void DebugShowEndOfShiftReport()
    {
        // A fresh report means a fresh transition is allowed again.
        _inBetweenShiftStarted = false;

        BroadcastEndOfShiftReport(_currentDay);
    }

    /// <summary>
    /// Called by any client when a player confirms going to bed.
    /// Broadcasts the end-of-shift report to all clients so both players see it simultaneously.
    /// The server-recorded subject results and population values are sent as-is; the report is
    /// informational only and applies no payout of its own.
    ///
    /// Idempotent per report: <see cref="_endOfShiftReportBroadcast"/> drops a second request, so
    /// two players confirming end-of-day at the same moment cannot stack two reports (or advance
    /// the campaign twice). <see cref="BunkBedInteractable"/> also latches its own confirmation,
    /// making this the second line of defence for the other callers.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void TriggerEndOfShiftReportServerRpc()
    {
        if (_endOfShiftReportBroadcast)
        {
            Debug.Log("[ShiftManager] TriggerEndOfShiftReport: report already broadcast this cycle — ignored.");
            return;
        }
        _endOfShiftReportBroadcast = true;

        // A new report opens a new transition window — re-arm the Continue latch. Both players can
        // press Continue, and the first press through wins.
        _inBetweenShiftStarted = false;

        // Capture the day being summarised before the campaign advances past it.
        int completedDay = _currentDay;

        // The day is over the moment the player goes to bed — no mutant carries over into the
        // next day. Done before AdvanceDay so turned suspects are resolved (legacy-mutant records
        // saved) before the day's run records are advanced and saved.
        MutantEnemy.DespawnAllForDayTransitionServer();

        if (!_campaignAdvancedForCurrentReport && CampaignManager.Instance != null)
        {
            CampaignManager.Instance.AdvanceDay();
            _campaignAdvancedForCurrentReport = true;
        }

        BroadcastEndOfShiftReport(completedDay);
    }

    private void BroadcastEndOfShiftReport(int day)
    {
        // The day is over — no conversation may carry over under the report. End any scripted
        // sequence for every client first; its exit RPC is sent before the report RPC below,
        // so participants are released before the report takes over control and cursor.
        ForceExitSoldierDialogueBeforeCutscene();

        ShowEndOfShiftReportClientRpc(
            day,
            _subjectResults.ToArray(),
            populationModel.PopulationAlive.CurrentValue,
            populationModel.DeadOvernight.CurrentValue,
            populationModel.MutatedOvernight.CurrentValue);
    }

    /// <summary>Runs on all clients to display the itemized end-of-shift report.</summary>
    [ClientRpc]
    private void ShowEndOfShiftReportClientRpc(
        int day, ShiftSubjectResult[] subjects,
        int populationAlive, int deadOvernight, int mutatedOvernight)
    {
        var reportData = new ShiftReportData(day, subjects, populationAlive, deadOvernight, mutatedOvernight);

        // Kick the local player out of any conversation BEFORE the report opens, so the report's
        // control/cursor lock is applied last and wins over the dialogue teardown's restore.
        KickLocalPlayerOutOfDialogueForDayEnd();

        UIController.Instance.ShowEndShiftReport(reportData);
    }

    /// <summary>
    /// Local, per-client. Ends every kind of dialogue the local player may be in when the day
    /// ends: world/booth question conversations (<see cref="SuspectWorldDialogue"/>, which also
    /// drops this player from the NPC's server-side participant set), old-style booth dialogue
    /// mode (<see cref="DialogueChoiceSystem"/>), and any lingering subtitle. Scripted sequences
    /// are ended server-side in <see cref="BroadcastEndOfShiftReport"/>.
    /// </summary>
    private static void KickLocalPlayerOutOfDialogueForDayEnd()
    {
        SuspectWorldDialogue.EndAllLocalConversations();
        DialogueChoiceSystem.Instance?.ForceExitDialogue("the day ended (end-of-shift report)");
        DialogueManager.Instance?.ClearHistory();
    }

    private IEnumerator InBetweenShiftSequence()
    {
        _transitionRunningLocally = true;

        // Make every connected player invincible for the whole transition, starting right now —
        // before the fade-in even begins. CampaignManager.ResetAllPlayersHealthAndRadiation()
        // (called later, once the screen is fully black) only guards against damage applied
        // *after* the reset; it can't undo a radiation/hazard tick that lands during the fade-in
        // itself (e.g. a player who ended the shift already above the radiation damage
        // threshold keeps ticking damage every frame until the reset runs). That tick still
        // fires PlayerHealth.OnHealthChanged, which plays the Hit/hurt animation on that
        // player's body — visible to every client — even though health is fully restored a
        // moment later. Blanket invincibility from the very start of the transition removes the
        // damage source entirely instead of racing to reset it after the fact.
        SetAllPlayersInvincible(true);

        // End the previous night phase and score it before resetting the world.
        BetweenShiftTaskManager.Instance?.EndNightPhase();

        // Close the bunker door immediately so it is never seen open during the transition.
        _bunkerDoorController?.Reset();

        // Fade the tentacle blackout all the way to fully opaque before touching the report.
        // The end-of-shift report BG stays visible as an overlay during this window
        // so the world never flashes through before the fade completes. Waiting on the
        // actual fade (rather than a hardcoded duration that could drift out of sync with
        // the configured fade-in duration) guarantees the screen is truly fully black —
        // otherwise the report can be torn down while the blackout is still translucent,
        // briefly exposing the player's camera before the blackout finishes fading in.
        // When the report's opaque backdrop (same colour as the blackout) is already covering the
        // screen, snap the blackout dark underneath it instead — the sweep would be invisible.
        UIController.Instance.TrySnapToBlackBehindReport();
        yield return UIController.Instance.FadeInAndWait();

        // Screen is now fully black — safe to tear down the report overlay.
        UIController.Instance.HideEndOfShiftReport();

        // Reset all shift state for the new day.
        ResetShiftData();
        ResetEnvironment();
        ResetSuspectsProcessed();
        SuspectController.Instance.ResetSuspects();

        // No blood carries into the next day. Runs on every peer while the screen is black and
        // before OnDayStart, so it can't remove blood that day-start systems spawn for the new day.
        BloodSplatterCleanup.ClearAllForDayTransition();

        // Switch world devices (radio, PC terminal) off for the new day while nobody can see it.
        OnDayTransitionBlackout?.Invoke();

        // Advance the campaign day — server-only; propagates to all clients via NetworkVariable.
        // Usually this already happened before the report was shown so "Dead Overnight" can
        // include the just-simulated population losses. Keep the fallback for older/debug paths
        // that enter this transition without first broadcasting the report.
        if (IsServer)
        {
            if (_campaignAdvancedForCurrentReport)
                _campaignAdvancedForCurrentReport = false;
            else
                CampaignManager.Instance.AdvanceDay();

            // Players who died yesterday get a fresh player object at the inside-bunker spawn
            // while nobody can see it (CampaignManager no longer heals dead players in place).
            ReviveManager.Instance?.ReviveDeadPlayersForNewDayServer();
        }

        // Health and radiation have now been fully reset for the new day (or the campaign has
        // ended) — safe to drop the blanket invincibility applied at the top of this coroutine.
        SetAllPlayersInvincible(false);

        // Teleport the local player to their inside-bunker spawn while the screen is dark,
        // and force the bunker door closed so the new day always starts locked inside.
        // Skip a still-dead local player: that object is the corpse being replaced by the
        // server's revive, and its replacement already spawns at the inside-bunker point.
        if (PlayerInstance.Instance != null &&
            (PlayerInstance.Instance.PlayerHealth == null || !PlayerInstance.Instance.PlayerHealth.IsDead))
        {
            Transform bunkerSpawn = PlayerSpawner.Instance.GetInsideBunkerSpawnPoint(PlayerInstance.Instance.OwnerClientId);
            PlayerInstance.Instance.SetPosition(bunkerSpawn);
            // Request variant: _isOutside is server-write, so a non-host client calling
            // SetIsOutside directly fails the write (permission error) during this transition.
            PlayerInstance.Instance.RequestSetIsOutside(false);
        }
        _bunkerDoorController?.Reset();

        yield return new WaitForSeconds(0.5f);
        UIController.Instance.FadeOut();
        yield return new WaitForSeconds(1f);

        // When the final demo day ends, hand off to the thanks-for-playing screen
        // instead of starting the next shift.
        if (CampaignManager.Instance != null && CampaignManager.Instance.IsCampaignComplete)
        {
            _transitionRunningLocally = false;
            UIController.Instance.ShowThanksForPlayingScreen();
            yield break;
        }

        EnablePlayerControl();
        OnDoorUnlock?.Invoke();
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
        RaiseIsolated(OnDayStart, nameof(OnDayStart));
        PlayShiftStartFanfare();

        _transitionRunningLocally = false;
    }

    [ClientRpc]
    private void StartNewShiftClientRpc()
    {
        if (IsServer) return;
        ResetEverything();
        StartCoroutine(NewShiftSequence());
    }

    public void CompletedShift()
    {
        _currentDay += 1;
        if (IsServer)
        {
            _networkCurrentDay.Value = _currentDay;
        }
    }

    /// <summary>
    /// Toggles <see cref="PlayerHealth.IsInvincible"/> and <see cref="PlayerRadiation.IsInvincible"/>
    /// for every connected player. Server-only. Used to shield players from stray damage/radiation
    /// ticks during scripted transitions such as the between-shift day change.
    /// </summary>
    private void SetAllPlayersInvincible(bool invincible)
    {
        if (!IsServer) return;

        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            if (client.PlayerObject == null) continue;

            PlayerHealth playerHealth = client.PlayerObject.GetComponent<PlayerHealth>();
            if (playerHealth != null)
                playerHealth.IsInvincible = invincible;

            PlayerRadiation playerRadiation = client.PlayerObject.GetComponent<PlayerRadiation>();
            if (playerRadiation != null)
                playerRadiation.IsInvincible = invincible;
        }
    }

    public void ResetEnvironment(bool silent = false)
    {
        windowLampController.TurnRed();
        lever.Reset();
        _doorController?.Reset(silent);
        _bunkerDoorController?.Reset();

        if (_timecardMachine != null)
            _timecardMachine.Reset();
    }

    /// <summary>
    /// Opens the booth window shutter programmatically (server only).
    /// Safe to call when the shutter is already open — the lever will not toggle closed.
    /// Used by tutorial scripts that need to open the window automatically.
    /// </summary>
    public void OpenBoothShutter()
    {
        if (!IsServer) return;
        if (lever.IsUp) return;
        lever.OpenServerSide();
    }

    private void ResetShiftData()
    {
        shiftStarted.Value = false;
    }

    private void ResetEverything(bool silent = false)
    {
        ResetShiftData();
        ResetEnvironment(silent);
        ResetSuspectsProcessed();
        if (PlayerInstance.Instance != null)
        {
            PlayerInstance.Instance.SetPosition(PlayerSpawner.Instance.GetBoothSpawnPoint(PlayerInstance.Instance.OwnerClientId));
            PlayerInstance.Instance.RequestSetIsOutside(false);
        }
    }

    private IEnumerator NewShiftSequence()
    {
        PlayerPrefs.SetInt("dayNumber", _currentDay);

        if (DebugConsole.Instance.skipInitialShiftTransition || DebugConsole.Instance.autoStart)
        {
            if (_playingDirector != null)
            {
                _playingDirector.gameObject.SetActive(false);
                _playingDirector = null;
            }
            else if (introCutscene != null)
            {
                introCutscene.gameObject.SetActive(false);
            }
            UIController.Instance.HideEndOfShiftReport();
            SuspectController.Instance.ResetSuspects();
            if (PlayerInstance.Instance != null)
                PlayerInstance.Instance.SetIsOutside(false);
            yield return new WaitForEndOfFrame();
            EnablePlayerControl();
            RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
            RaiseIsolated(OnDayStart, nameof(OnDayStart));
            PlayShiftStartFanfare();
            yield break;
        }

        UIController.Instance.FadeIn();
        yield return new WaitForSeconds(2f);
        
        if (_playingDirector != null)
        {
            _playingDirector.gameObject.SetActive(false);
            _playingDirector = null;
        }
        else if (introCutscene != null)
        {
            introCutscene.gameObject.SetActive(false);
        }

        UIController.Instance.HideEndOfShiftReport();
        SuspectController.Instance.ResetSuspects();

        yield return new WaitForSeconds(1f);
        UIController.Instance.FadeOut();
        yield return new WaitForSeconds(1f);

        EnablePlayerControl();

        // On Day 1 there is no prior night phase, so the shift button is immediately ready.
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
        RaiseIsolated(OnDayStart, nameof(OnDayStart));
    }

    private void ResetSuspectsProcessed()
    {
        suspectsProcessed = 0;
        suspectsPassedCorrect = 0;
        suspectsPassedWrong = 0;
        suspectsQuarantined = 0;
        suspectsKilledCorrect = 0;
        suspectsKilledWrong = 0;
        suspectsFled = 0;
        _subjectResults.Clear();

        _suspectsComplete = false;
        _clockOutEnabledThisCycle = false;
        _postShiftTasksCompleteFired = false;
        _endOfShiftReportBroadcast = false;
        ClearPendingDailyTasks();
    }

    /// <summary>Plays the bell and shows the day number banner at the start of a shift.</summary>
    /// <summary>
    /// Set to true before a debug skip to prevent the day-number overlay from appearing.
    /// Automatically cleared after the first call to <see cref="PlayShiftStartFanfare"/>.
    /// </summary>
    public static bool SuppressFanfare;

    private void PlayShiftStartFanfare()
    {
        if (_currentDay == 3)
            StartCoroutine(PlayCreepyBell());
        else
            bellSound.Play();

        if (!SuppressFanfare)
            _startShiftScreen.ShowDayNumber(_currentDay);
        SuppressFanfare = false;
    }

    /// <summary>Plays the bell with a creepy, unstable pitch shift for Day 3.</summary>
    private IEnumerator PlayCreepyBell()
    {
        const float driftDelay   = 2f;
        const float sinkSpeed    = 0.20f;  // semitone descent rate (pitch units per second)
        const float sinkFloor    = 0.42f;  // lowest pitch before it bottoms out
        const float wobbleSpeed  = 1.1f;   // slow, low-frequency irregularity
        const float wobbleAmount = 0.05f;  // subtle so it doesn't fight the downward pull
        const float reverseSpeed = -3f;    // negative pitch = backwards; magnitude sets playback speed

        bellSound.pitch = 1f;
        bellSound.Play();

        // Phase 1: normal ring for the first 2 seconds
        float elapsed = 0f;
        while (bellSound.isPlaying && elapsed < driftDelay)
        {
            elapsed += Time.deltaTime;
            yield return null;
        }

        // Phase 2: pitch steadily sinks with a slow, uneasy low-frequency wobble
        float sinkElapsed = 0f;
        while (bellSound.isPlaying)
        {
            sinkElapsed += Time.deltaTime;
            float sink   = Mathf.Max(sinkFloor, 1f - sinkElapsed * sinkSpeed);
            float wobble = Mathf.Sin(sinkElapsed * wobbleSpeed)        * wobbleAmount
                         + Mathf.Sin(sinkElapsed * wobbleSpeed * 1.6f) * (wobbleAmount * 0.5f);
            bellSound.pitch = sink + wobble;
            yield return null;
        }

        // Phase 3: rapidly play the clip backwards (negative pitch, seeded from end of clip)
        bellSound.timeSamples = bellSound.clip.samples - 1;
        bellSound.pitch = reverseSpeed;
        bellSound.Play();
        while (bellSound.isPlaying)
            yield return null;

        bellSound.pitch = 1f;
    }

    /// <summary>Restores full player control.</summary>
    private void EnablePlayerControl()
    {
        if (PlayerInstance.Instance == null)
        {
            Debug.LogWarning("[ShiftManager] EnablePlayerControl: PlayerInstance not ready yet.");
            return;
        }

        PlayerInstance.Instance.CanControl = true;
        PlayerInstance.Instance.SetCanInteract(true);
        PlayerInstance.Instance.SetCanMove(true);

        // RunInitiateIntroCutscene() disables the reticle GameObject entirely (DisableReticle())
        // before the cutscene plays. Every other DisableReticle() call site pairs it with a
        // matching EnableReticle() (see PlayerInstance.OnNetworkSpawn / Respawn), but the intro
        // cutscene flow never restored it — leaving the reticle inactive, and every world
        // interactable (gates included) permanently un-highlightable, for the rest of the day.
        PlayerInstance.Instance.EnableReticle();
    }

    /// <summary>
    /// Immediately stops the intro cutscene and hides its GameObject.
    /// Call this on clients that join while the cutscene is already playing on the host.
    /// </summary>
    public void StopIntroCutscene()
    {
        if (_playingDirector != null)
        {
            _playingDirector.Stop();
            _playingDirector.gameObject.SetActive(false);
            _playingDirector = null;
        }
        else if (introCutscene != null)
        {
            introCutscene.Stop();
            introCutscene.gameObject.SetActive(false);
        }
    }

    /// <summary>
    /// Call this from anywhere — server or client. Routes through the server so
    /// the cutscene is triggered on all connected clients simultaneously.
    /// </summary>
    public void InitiateIntroCutscene()
    {
        if (IsServer)
            InitiateIntroCutsceneServer();
        else
            RequestInitiateIntroCutsceneServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestInitiateIntroCutsceneServerRpc()
    {
        InitiateIntroCutsceneServer();
    }

    /// <summary>
    /// Server-only. Each player gets their own start-shift screen, so both players can press
    /// Start Shift before either one's screen closes (the close only lands once
    /// <see cref="InitiateIntroCutsceneClientRpc"/> arrives). Only the first request may start
    /// the intro. Any later request is dropped until the intro finishes
    /// (<see cref="OnShiftReady"/>), so the cutscene can never run twice.
    /// </summary>
    private void InitiateIntroCutsceneServer()
    {
        if (!IsServer) return;
        if (_introCutsceneInProgress)
        {
            Debug.Log("[ShiftManager] Ignoring duplicate intro cutscene request — intro already in progress.");
            return;
        }

        _introCutsceneInProgress = true;
        ForceExitSoldierDialogueBeforeCutscene();
        GameManager.Instance.SetIntroCutsceneStarted();
        InitiateIntroCutsceneClientRpc();
    }

    // Server-only latch for InitiateIntroCutsceneServer. Cleared when the intro completes
    // (OnShiftReady) and whenever this object spawns/despawns for a new session.
    private bool _introCutsceneInProgress;

    private void ClearIntroCutsceneInProgress() => _introCutsceneInProgress = false;

    /// <summary>
    /// Server-only. If a player is still mid-conversation with the outside Soldier (or any
    /// other scripted dialogue) when the host starts the intro cutscene, force the whole
    /// sequence to end for every client before the cutscene begins. Without this, the engaged
    /// player's dialogue lock (movement/look/cursor) never gets released, and the on-screen
    /// subtitle box is never told to clear for any client — including a bystander player who
    /// was merely seeing the soldier's lines from a distance and never entered dialogue mode.
    /// Also used when the end-of-shift report is broadcast (<see cref="BroadcastEndOfShiftReport"/>).
    /// </summary>
    private void ForceExitSoldierDialogueBeforeCutscene()
    {
        if (!IsServer) return;
        if (ScriptedDialogueRunner.Instance != null && ScriptedDialogueRunner.Instance.IsServerSequenceActive)
            ScriptedDialogueRunner.Instance.ForceExitAllScriptedModes();
    }

    [ClientRpc]
    private void InitiateIntroCutsceneClientRpc()
    {
        RunInitiateIntroCutscene();
    }

    private void RunInitiateIntroCutscene()
    {
        // Close the start-shift screen the instant this RPC lands, before the PlayerInstance
        // wait below, so a second player can't keep pressing Start Shift during that wait. The
        // screen can only be open with a live local player, so ClosedUIPanel() is safe here.
        if (UIController.Instance != null && UIController.Instance.IsStartShiftScreenOpen)
            UIController.Instance.CloseStartShiftScreenForShiftStart();

        IsLocalIntroCutsceneActive = true;
        StartCoroutine(RunInitiateIntroCutsceneSequence());
    }

    /// <summary>
    /// True on the server from the first accepted Start Shift until the intro completes.
    /// </summary>
    public bool IsIntroCutsceneInProgress => _introCutsceneInProgress;

    /// <summary>
    /// LOCAL: true on this client from the moment the Day 1 intro cutscene RPC lands until
    /// <see cref="OnShiftReady"/> fires. While set, the intro cutscene owns the local player's
    /// position, camera and controls — e.g. <see cref="IntroCinematicController"/> must not hand
    /// control back when a player finishes the intro story text mid-cutscene.
    /// </summary>
    public bool IsLocalIntroCutsceneActive { get; private set; }

    private void ClearLocalIntroCutsceneActive() => IsLocalIntroCutsceneActive = false;

    /// <summary>
    /// LOCAL: called when this player finishes the intro story text. If a teammate already pressed
    /// Start Shift and the intro cutscene has finished on this client, this player must join them
    /// inside the booth rather than revealing at the lobby (bus stop) spawn. Day 1 only (the intro
    /// is complete, so the gate no longer offers a start-shift screen and the player would otherwise
    /// be stranded outside). While the cutscene is still running locally, its own
    /// <see cref="EndIntroCutsceneSequence"/> handles the booth placement instead.
    /// </summary>
    public void PlaceLocalPlayerInBoothIfShiftAlreadyStarted()
    {
        if (IsLocalIntroCutsceneActive) return;
        if (GameManager.Instance == null || !GameManager.Instance.HasIntroCutsceneStarted) return;
        if (CampaignManager.Instance != null && CampaignManager.Instance.CurrentDay != 1) return;

        PlayerInstance local = PlayerInstance.Instance;
        if (local == null || PlayerSpawner.Instance == null) return;

        local.SetPosition(PlayerSpawner.Instance.GetBoothSpawnPoint(local.OwnerClientId));
        local.RequestSetIsOutside(false);
        local.ResetCameraOrientation();
        local.SetOwnCameraActive(true);
        local.EnableReticle();
    }

    /// <summary>
    /// Waits for <see cref="PlayerInstance.Instance"/> to be available before touching it.
    /// This runs via <see cref="InitiateIntroCutsceneClientRpc"/> on every client, including
    /// clients whose local player may not have finished spawning/assigning
    /// <see cref="PlayerInstance.Instance"/> yet. Without this guard, a null reference here
    /// throws and silently aborts before <see cref="PlayIntroCutscene"/> ever starts — which
    /// means that client's own CinemachineCamera never gets disabled via
    /// <see cref="PlayerInstance.SetOwnCameraActive"/>, producing an erratic camera once the
    /// cutscene vcam takes over. Mirrors the existing wait pattern in
    /// <see cref="SkipToBoothReadySequence"/>.
    /// </summary>
    private IEnumerator RunInitiateIntroCutsceneSequence()
    {
        yield return new WaitUntil(() => PlayerInstance.Instance != null);

        // The other player may be mid-conversation with a world-dialogue NPC (e.g. the Guard)
        // when Start Shift is pressed. ForceExitSoldierDialogueBeforeCutscene only covers
        // ScriptedDialogueRunner sequences, so end any local SuspectWorldDialogue conversation
        // here — before the camera/control lock below — so its Back button, choice panel, line
        // camera and dialogue lock are released and the server drops this player as a participant.
        SuspectWorldDialogue.EndAllLocalConversations();

        // Either player can press Start Shift while the start-shift screen is open on their own
        // screen only (see GateStartShiftController — each player gets their own targeted
        // open). This RPC fires on every client, so close it here for whichever player(s) still
        // have it open — including a second player who never pressed the button themselves.
        // The close's ClosedUIPanel() call is immediately superseded a few lines
        // below by the explicit SetCanInteract(false)/SetCanMove(false)/CanControl = false, so
        // this never leaves that player able to move — they end up disabled exactly as if they
        // had pressed Start Shift too. The ForShiftStart variant also keeps the HUD hidden.
        UIController.Instance.CloseStartShiftScreenForShiftStart();

        // Put the guidebook away before the camera (and the arms holding the book) is disabled
        // and before the control lock below — the intro never sets PlayerInstance.IsInCutscene,
        // so GuidebookController wouldn't close it on its own.
        GuidebookController.CloseLocalGuidebook();

        // Disable the local player's own CinemachineCamera immediately, in the same frame the
        // cutscene sequence begins — before the screen fade even starts. ForceExitSoldierDialogueBeforeCutscene
        // (called moments earlier on the server, same RPC batch as this sequence's trigger) may have just
        // deactivated a suspect-cam that this client was locked onto, which leaves CinemachineBrain about to
        // blend back onto this still-enabled vcam. That blend is only invisible if it never gets a frame to
        // render — waiting until after FadeInAndWait (as PlayIntroCutscene used to) leaves a window where the
        // fade hasn't reached full opacity yet, and the blend-back plays visibly, reading as an erratic camera
        // jolt right as the intro cutscene starts. Cutting the camera here, before any of that can render,
        // removes the window entirely.
        PlayerInstance.Instance.SetOwnCameraActive(false);

        // Defensive resync: on higher-latency relay transports (e.g. Steam Relay/SDR), a
        // just-joined client's one-time PlayerMovementController.OnNetworkSpawn disable of the
        // OTHER player's MainCamera-tagged camera can still be pending exactly when the cutscene
        // starts, leaving two MainCamera cameras (and two AudioListeners) enabled simultaneously
        // on that client — producing an erratic/flickering view that never shows up on
        // low-latency LAN, where that one-time disable has always already resolved by now.
        PlayerInstance.EnsureRemotePlayerCamerasDisabled();

        // Safety net: clear any on-screen subtitle still lingering from the outside Soldier's
        // dialogue. ForceExitSoldierDialogueBeforeCutscene tears down dialogue MODE (movement,
        // camera, cursor) for the engaged player, but the subtitle textbox itself is a purely
        // local/per-client visual that is only ever cleared by the next line spawning or its own
        // display timer — never by dialogue mode exiting. Without this, a bystander player who
        // was simply watching the soldier's lines (and never entered dialogue mode) would be left
        // with a stuck subtitle once the cutscene takes over the screen.
        DialogueManager.Instance?.ClearHistory();

        UIController.Instance.ClosePlayerUI();
        PlayerInstance.Instance.SetCanInteract(false);
        PlayerInstance.Instance.SetCanMove(false);
        // Freeze all camera look input for the duration of the cutscene.
        // SetCanMove(false) only stops movement — Rotate() still runs unless CanControl
        // is also disabled. Without this, Player 2 can look around freely during the
        // cutscene, leaving the camera at a stale angle when the cutscene VCam releases.
        PlayerInstance.Instance.CanControl = false;
        PlayerInstance.Instance.DisableReticle();
        StartCoroutine(PlayIntroCutscene());
    }

    private IEnumerator PlayIntroCutscene()
    {
        // Start the audio fade immediately so it runs concurrently with the screen fade.
        ambientAudio.DOFade(0, 2);

        // Wait until the screen is fully dark before teleporting the player.
        yield return StartCoroutine(UIController.Instance.FadeInAndWait());

        // Own camera was already disabled at the very start of RunInitiateIntroCutsceneSequence
        // (before this fade began) — this call is now just a defensive no-op guaranteeing it's
        // off before ResetEverything teleports the player, in case anything re-enabled it
        // (e.g. Respawn) during the fade.
        PlayerInstance.Instance?.SetOwnCameraActive(false);
        PlayerInstance.EnsureRemotePlayerCamerasDisabled();

        ResetEverything(true);

        // The host has now been repositioned inside for the cutscene (ResetEverything's
        // RequestSetIsOutside(false) resolves synchronously on the server/host). Clear the
        // race-window flag so a client connecting from here on reads the host's real,
        // now-correct IsOutside state instead of the stale pre-cutscene value.
        // See GameManager.IsIntroCutsceneEntering for details.
        if (IsServer)
            GameManager.Instance.ClearIntroCutsceneEntering();

        yield return new WaitForSeconds(1);
        ResetEverything(true); // Called twice — player position was not resetting reliably in a single call

        _playingDirector = ActiveIntroCutscene;

        if (_playingDirector != null)
        {
            _playingDirector.gameObject.SetActive(true);
        }

        // Wait until this client's CinemachineBrain has actually finished blending onto
        // the cutscene's vcam instead of a fixed 0.5s delay. A fixed delay assumes the
        // brain settles within that window on every machine — but a client that's still
        // catching up on network/asset load right as the cutscene starts (most often the
        // non-host Player Two) can still be mid-blend when the fixed delay expires. FadeOut
        // then reveals a camera that hasn't settled yet, which is what produces the
        // "erratic camera for a few seconds" symptom on that client. Polling the brain's
        // actual state guarantees FadeOut only reveals the finished cutscene shot, on every
        // client, regardless of how long that client took to get there.
        yield return StartCoroutine(WaitForCutsceneCameraToSettle());
        UIController.Instance.FadeOut();
    }

    /// <summary>
    /// Waits until the local player's CinemachineBrain reports the intro cutscene's
    /// CinemachineCamera as its active, fully-blended-in camera. Falls back to a short
    /// fixed delay if either reference can't be resolved, and always gives up after
    /// <c>timeout</c> seconds so a missing/misconfigured vcam can never stall the sequence.
    /// </summary>
    private IEnumerator WaitForCutsceneCameraToSettle()
    {
        const float timeout = 3f;

        CinemachineBrain brain = PlayerInstance.Instance?.GetCamera()?.GetComponent<CinemachineBrain>();
        CinemachineCamera cutsceneVcam = _playingDirector != null
            ? _playingDirector.GetComponentInChildren<CinemachineCamera>(true)
            : null;

        if (brain == null || cutsceneVcam == null)
        {
            yield return new WaitForSeconds(.5f);
            yield break;
        }

        float elapsed = 0f;
        while (elapsed < timeout)
        {
            if (ReferenceEquals(brain.ActiveVirtualCamera, cutsceneVcam) && !brain.IsBlending)
                yield break;

            elapsed += Time.deltaTime;
            yield return null;
        }
    }

    /// <summary>
    /// Debug shortcut: skips the main menu, lobby, and all cutscenes, then spawns the player
    /// directly in the booth with the shift switch primed and ready.
    /// Mirrors <see cref="EndIntroCutsceneSequence"/> but also handles the menu-to-gameplay
    /// transition since we're entering from the title screen.
    /// Call this from <see cref="DebugConsole"/> after starting the host and creating the lobby.
    /// </summary>
    public void SkipToBoothReady()
    {
        if (IsServer)
            SkipToBoothReadyClientRpc();
        else
            StartCoroutine(SkipToBoothReadySequence());
    }

    /// <summary>
    /// Debug shortcut. Runs the full booth-ready setup and then immediately activates
    /// <paramref name="targetDay"/> on the server before <see cref="OnDayStart"/> fires,
    /// so the day's <see cref="DayBase.DayActivated"/> is subscribed in time to catch it.
    /// </summary>
    public void SkipToBoothReadyOnDay(int targetDay)
    {
        if (IsServer)
            SkipToBoothReadyOnDayClientRpc(targetDay);
        else
            StartCoroutine(SkipToBoothReadySequence(targetDay));
    }

    /// <summary>
    /// Debug shortcut. Runs the full environment-reset setup and places the player at the
    /// outside-bunker spawn point instead of the booth — simulating the start of a new day
    /// from outside the bunker. Call <see cref="CampaignManager.JumpToDay"/> before this so
    /// the NetworkVariable propagates to all clients before <see cref="PlayShiftStartFanfare"/>
    /// fires (mirrors the <see cref="SkipToBoothReady"/> / <see cref="DebugConsole.SkipToDay"/>
    /// pattern).
    /// </summary>
    public void SkipToOutsideBunker()
    {
        if (IsServer)
            SkipToOutsideBunkerClientRpc();
        else
            StartCoroutine(SkipToOutsideBunkerSequence());
    }

    /// <summary>
    /// Debug shortcut. Runs the full environment-reset setup and places the player at the
    /// inside-bunker spawn point with the bunker door forced closed — mirroring the natural
    /// start-of-day position reached at the end of <see cref="InBetweenShiftSequence"/>.
    /// Call <see cref="CampaignManager.JumpToDay"/> before this so the NetworkVariable
    /// propagates to all clients before <see cref="PlayShiftStartFanfare"/> fires (mirrors the
    /// <see cref="SkipToOutsideBunker"/> / <see cref="DebugConsole.SkipToDay"/> pattern).
    /// </summary>
    public void SkipToInsideBunker()
    {
        if (IsServer)
            SkipToInsideBunkerClientRpc();
        else
            StartCoroutine(SkipToInsideBunkerSequence());
    }

    [ClientRpc]
    private void SkipToInsideBunkerClientRpc()
    {
        StartCoroutine(SkipToInsideBunkerSequence());
    }

    private IEnumerator SkipToInsideBunkerSequence()
    {
        MainMenuController.Instance.TransitionToGameplay();
        MainMenuController.Instance.FadeOutCutsceneMusic();
        AudioManager.Instance.StartAmbientAudio();

        yield return new WaitForEndOfFrame();

        if (_playingDirector != null)
        {
            _playingDirector.gameObject.SetActive(false);
            _playingDirector = null;
        }
        else if (introCutscene != null)
        {
            introCutscene.gameObject.SetActive(false);
        }

        ResetShiftData();
        ResetSuspectsProcessed();
        ResetEnvironment();
        SuspectController.Instance.ResetSuspects();

        // Wait for a valid PlayerInstance — same guard as SkipToBoothReadySequence.
        yield return new WaitUntil(() => PlayerInstance.Instance != null && PlayerSpawner.Instance != null);

        Transform bunkerSpawn = PlayerSpawner.Instance.GetInsideBunkerSpawnPoint(PlayerInstance.Instance.OwnerClientId);
        PlayerInstance.Instance.SetPosition(bunkerSpawn);
        PlayerInstance.Instance.SetIsOutside(false);

        // Force the bunker door closed so the new day always starts locked inside,
        // matching InBetweenShiftSequence's natural day-transition behaviour.
        _bunkerDoorController?.Reset();

        // Safety net: explicitly flip every Start Shift Gate into post-intro mode rather than
        // relying solely on OnShiftReady's event ordering (mirrors DebugConsole's day-skip commands).
        ForceCompleteAllStartShiftGates();

        UIController.Instance.ShowPlayerUI();
        EnablePlayerControl();
        GameManager.Instance.OnGameStart?.Invoke();
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
        RaiseIsolated(OnDayStart, nameof(OnDayStart));
        PlayShiftStartFanfare();
    }

    /// <summary>
    /// Resumes a loaded save that is already past Day 1. Skips the outside-lobby spawn, the
    /// Start Shift Gate's Day 1 onboarding (walking up to the gate, the start-shift screen, and
    /// the intro cutscene — see <see cref="GateStartShiftController"/>), and the main menu's
    /// intro cinematic entirely: the player is dropped straight into the bunker as if resuming
    /// mid-campaign. Also restores every pickable object's saved transform and force-unlocks the
    /// Day 1 tutorial-only interactables (stack of folders, stamp slots, hammer) so they behave
    /// normally even though Day 1 itself never activates for a resumed day. The Start Shift
    /// Gate's intro-complete flag is also explicitly force-completed here (not just left to
    /// <see cref="OnShiftReady"/>'s event ordering), so gate interactions just open/close the
    /// gate instead of opening the start-shift screen.
    /// Called by <see cref="MainMenuController.ContinueGame"/> in place of
    /// <see cref="GameManager.TransitionToLobby"/> whenever the active save slot's day is
    /// greater than 1. Server initiates; every step below runs identically on every connected
    /// client via <see cref="ResumeSavedDayClientRpc"/> for network sync, with save-file reads
    /// and pickable/tutorial state changes gated to the server.
    /// </summary>
    public void ResumeSavedDay()
    {
        if (IsServer)
        {
            // The host's save is authoritative; tell every peer whether this resume lands at
            // Dusk so they all pick the same spawn point and skip the day-start beats.
            SaveDataManager save = SaveDataManager.Instance;
            bool atDusk = save != null && save.IsResumingAtDusk(save.CurrentDay);
            ResumeSavedDayClientRpc(atDusk);
        }
        else
            StartCoroutine(ResumeSavedDaySequence(false));
    }

    [ClientRpc]
    private void ResumeSavedDayClientRpc(bool atDusk)
    {
        StartCoroutine(ResumeSavedDaySequence(atDusk));
    }

    /// <param name="atDusk">
    /// True when resuming from the day's Dusk checkpoint: players land in the booth with the door
    /// unlocked, and the day-start beats (<see cref="OnShiftReady"/>, <see cref="OnDayStart"/>, the
    /// day-number fanfare) are skipped. Those would re-arm clock-in, replay scripted day openings
    /// (e.g. Day 2's Vlad intro) and re-run day-start spawns/restocks. The Dusk banner is shown instead.
    /// </param>
    private IEnumerator ResumeSavedDaySequence(bool atDusk)
    {
        // Objective rows are added and torn down by several systems while the day bootstraps
        // (timecard reset/restore, HUDTaskList registry sync, task restores). None of those
        // removals is a player completion, so mute the completion chime until things settle.
        // Upper bound only — EndResumeCueSuppressionWhenSettled shortens it once restore is done.
        TaskSuccessCue.SuppressCompletionCuesFor(ResumeCueSuppressionMaxSeconds);

        // Players were spawned at the outside lobby point and are only moved into the bunker
        // below. Hold the screen fully black from here until the reveal so that position is
        // never seen. Callers normally fade first; this snap is the safety net (no-op if black).
        UIController.Instance.SetBlackImmediate();

        MainMenuController.Instance.TransitionToGameplay();
        MainMenuController.Instance.FadeOutCutsceneMusic();
        MainMenuController.Instance.StopMainMenuMusic();
        AudioManager.Instance.StartAmbientAudio();

        yield return new WaitForEndOfFrame();

        if (_playingDirector != null)
        {
            _playingDirector.gameObject.SetActive(false);
            _playingDirector = null;
        }
        else if (introCutscene != null)
        {
            introCutscene.gameObject.SetActive(false);
        }

        ResetShiftData();
        ResetSuspectsProcessed();
        ResetEnvironment();
        SuspectController.Instance.ResetSuspects();

        // Wait for a valid PlayerInstance — same guard as SkipToBoothReadySequence.
        yield return new WaitUntil(() => PlayerInstance.Instance != null && PlayerSpawner.Instance != null);

        Transform bunkerSpawn = atDusk
            ? PlayerSpawner.Instance.GetBoothSpawnPoint(PlayerInstance.Instance.OwnerClientId)
            : PlayerSpawner.Instance.GetInsideBunkerSpawnPoint(PlayerInstance.Instance.OwnerClientId);
        PlayerInstance.Instance.SetPosition(bunkerSpawn);
        PlayerInstance.Instance.SetIsOutside(false);

        // Force the bunker door closed, matching the natural start-of-day state.
        _bunkerDoorController?.Reset();

        // At Dusk the shift is over and post-shift work is outside — never leave the booth locked.
        if (atDusk)
            OnDoorUnlock?.Invoke();

        // Safety net: explicitly flip every Start Shift Gate into post-intro mode rather than
        // relying solely on OnShiftReady's event ordering (mirrors DebugConsole's day-skip commands).
        ForceCompleteAllStartShiftGates();

        if (IsServer)
        {
            // Pickables (including carried items, which are released at the booth's inventory
            // recovery drop point) are restored from the day-start checkpoint by
            // RestoreWorkdaySaveState, kicked off from CampaignManager.StartCampaign.
            // Resolve earlier days through CampaignManager.GetDay, NOT Day_0X.Instance: those
            // statics are assigned in each day's Awake, which never runs when
            // CampaignManager.CollectDays deactivates the day object before it wakes (the normal
            // case for every day before the resumed one). Using Instance here silently skipped
            // these unlocks — leaving stamps/folders/tool locker stuck on a reloaded save.
            CampaignManager campaign = CampaignManager.Instance;

            Day_01 day1 = campaign != null ? campaign.GetDay<Day_01>() : null;
            if (day1 == null)
                Debug.LogWarning("[ShiftManager] ResumeSavedDay — Day_01 component not found; tutorial-gated items could not be force-unlocked.");
            else if (_currentDay == 1 && atDusk)
                day1.UnlockTutorialItemsForDuskResume(); // shovels stay locked for the breach tutorial
            else
                day1.ForceUnlockTutorialItems();

            // CampaignManager.StartCampaign() already restores the coupon total from the active
            // slot, but that only runs once, right as TryStartGame's RPC fires — before this
            // sequence even starts waiting on PlayerInstance. Restore it again here explicitly
            // as a safety net (mirrors RestorePickablesFromSave above) so a resumed save is
            // guaranteed to show the correct cash regardless of that earlier timing.
            GlobalHostVariables.Instance?.SetMoney(SaveDataManager.Instance.CurrentCash);

            // Day 2's tool locker is normally unlocked mid-sequence by Vlad — that sequence only
            // ever runs while Day 2 itself is active, and its padlock has no persistent _lockId,
            // so a save resumed on Day 2+ needs it force-unlocked here too.
            if (_currentDay >= 2)
            {
                Day_02 day2 = campaign != null ? campaign.GetDay<Day_02>() : null;
                if (day2 != null)
                    day2.ForceUnlockToolLocker();
                else
                    Debug.LogWarning("[ShiftManager] ResumeSavedDay — Day_02 component not found; tool locker could not be force-unlocked.");
            }
        }

        UIController.Instance.ShowPlayerUI();

        // Don't reveal until the local player has actually landed in the bunker and the camera
        // has rendered from there, otherwise the first fade-out frames still show the lobby.
        yield return WaitForLocalPlayerAt(bunkerSpawn.position);

        // Dusk resumes fire day events that read CurrentPhase (e.g. the timecard's clock-in
        // guard), so the host must have finished rebuilding the PostShift state first.
        if (atDusk && IsServer)
        {
            yield return new WaitWhile(() =>
                IsRestoringWorkdayState ||
                (CampaignManager.Instance != null && CampaignManager.Instance.HasPendingWorkdayRestore));
        }

        // The screen has been held black since the top of this sequence; this is the only reveal.
        UIController.Instance.FadeOut();

        EnablePlayerControl();
        GameManager.Instance.OnGameStart?.Invoke();
        // OnShiftReady still runs at Dusk (calendar date, fax/newspaper contents, gates); the
        // timecard ignores it outside PreShift so clock-in isn't re-armed after the shift.
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
        if (atDusk)
        {
            OnDuskBegin?.Invoke();

            if (IsServer)
            {
                // OnDayStart is skipped at Dusk, but the day's unpicked pickups (captured in the
                // Dusk snapshot) are still restored by their day-start handler — run it directly.
                DailyPickupSpawnManager.Instance?.EnsureInitializedForCurrentDay();

                if (_currentDay == 1)
                    CampaignManager.Instance?.GetDay<Day_01>()?.BeginDuskResumeTutorial();
            }
        }
        else
        {
            RaiseIsolated(OnDayStart, nameof(OnDayStart));
            PlayShiftStartFanfare();
        }

        // Tasks triggered by the resumed day's DayActivated() (e.g. Day 3's trash/blood tasks)
        // fired well before this HUD element was shown — force a fresh sync with TaskRegistry
        // now instead of relying on OnEnable's one-shot Rebuild catching them.
        FindObjectOfType<HUDTaskList>(true)?.ForceRebuild();

        StartCoroutine(EndResumeCueSuppressionWhenSettled());

        Debug.Log($"[ShiftManager] ResumeSavedDay — resumed on Day {_currentDay} {(atDusk ? "at Dusk inside the booth" : "inside the bunker")}.");
    }

    /// <summary>
    /// Waits (capped, unscaled) until the local player is within a metre of
    /// <paramref name="target"/>, then a few more frames so the camera, NetworkTransform and
    /// CharacterController settle before a reveal. Times out rather than hanging the sequence.
    /// </summary>
    private static IEnumerator WaitForLocalPlayerAt(Vector3 target)
    {
        const float Timeout = 2f;
        const float ArrivalDistanceSqr = 1f;
        const int SettleFrames = 3;

        float elapsed = 0f;
        while (elapsed < Timeout
               && PlayerInstance.Instance != null
               && (PlayerInstance.Instance.transform.position - target).sqrMagnitude > ArrivalDistanceSqr)
        {
            elapsed += Time.unscaledDeltaTime;
            yield return null;
        }

        if (elapsed >= Timeout)
            Debug.LogWarning("[ShiftManager] ResumeSavedDay — local player did not reach the bunker spawn in time; revealing anyway.");

        for (int i = 0; i < SettleFrames; i++)
            yield return null;
    }

    /// <summary>Hard cap on the resume chime mute, in case the resume sequence is interrupted.</summary>
    private const float ResumeCueSuppressionMaxSeconds = 20f;

    /// <summary>
    /// Extra unscaled time the chime stays muted after the host restore finishes, covering
    /// restored NetworkVariables (e.g. the timecard's clock-in flag) replicating to clients.
    /// </summary>
    private const float ResumeCueSuppressionGraceSeconds = 0.75f;

    /// <summary>
    /// Waits for the host-side workday restore (<see cref="RestoreWorkdaySaveState"/>) to finish,
    /// then lifts the completion-chime mute after a short replication grace period.
    /// </summary>
    private IEnumerator EndResumeCueSuppressionWhenSettled()
    {
        yield return new WaitWhile(() =>
            IsRestoringWorkdayState ||
            (CampaignManager.Instance != null && CampaignManager.Instance.HasPendingWorkdayRestore));

        TaskSuccessCue.SuppressCompletionCuesFor(ResumeCueSuppressionGraceSeconds);
    }

    /// <summary>
    /// Explicitly force-completes every <see cref="GateStartShiftController"/> in the scene so
    /// interacting with any of them toggles the gate open/closed instead of opening the
    /// start-shift screen. Used as a safety net on skip/resume paths instead of relying purely
    /// on <see cref="OnShiftReady"/>'s subscriber-ordering to flip each gate's intro-complete
    /// flag — mirrors the same safety net already used by <see cref="DebugConsole"/>'s
    /// day-skip commands.
    /// </summary>
    private void ForceCompleteAllStartShiftGates()
    {
        foreach (GateStartShiftController gate in FindObjectsOfType<GateStartShiftController>(true))
            gate.ForceIntroComplete();
    }

    [ClientRpc]
    private void SkipToBoothReadyClientRpc()
    {
        StartCoroutine(SkipToBoothReadySequence());
    }

    [ClientRpc]
    private void SkipToBoothReadyOnDayClientRpc(int targetDay)
    {
        StartCoroutine(SkipToBoothReadySequence(targetDay));
    }

    [ClientRpc]
    private void SkipToOutsideBunkerClientRpc()
    {
        StartCoroutine(SkipToOutsideBunkerSequence());
    }

    private IEnumerator SkipToOutsideBunkerSequence()
    {
        MainMenuController.Instance.TransitionToGameplay();
        MainMenuController.Instance.FadeOutCutsceneMusic();
        AudioManager.Instance.StartAmbientAudio();

        yield return new WaitForEndOfFrame();

        if (_playingDirector != null)
        {
            _playingDirector.gameObject.SetActive(false);
            _playingDirector = null;
        }
        else if (introCutscene != null)
        {
            introCutscene.gameObject.SetActive(false);
        }

        ResetShiftData();
        ResetSuspectsProcessed();
        ResetEnvironment();
        SuspectController.Instance.ResetSuspects();

        // Wait for a valid PlayerInstance — same guard as SkipToBoothReadySequence.
        yield return new WaitUntil(() => PlayerInstance.Instance != null && PlayerSpawner.Instance != null);

        Transform bunkerSpawn = PlayerSpawner.Instance.GetOutsideBunkerSpawnPoint(PlayerInstance.Instance.OwnerClientId);
        PlayerInstance.Instance.SetPosition(bunkerSpawn);
        PlayerInstance.Instance.SetIsOutside(false);

        UIController.Instance.ShowPlayerUI();
        EnablePlayerControl();
        GameManager.Instance.OnGameStart?.Invoke();
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
        RaiseIsolated(OnDayStart, nameof(OnDayStart));
        PlayShiftStartFanfare();
    }

    private IEnumerator SkipToBoothReadySequence(int targetDay = -1)
    {
        MainMenuController.Instance.TransitionToGameplay();
        MainMenuController.Instance.FadeOutCutsceneMusic();
        AudioManager.Instance.StartAmbientAudio();

        yield return new WaitForEndOfFrame();

        if (_playingDirector != null)
        {
            _playingDirector.gameObject.SetActive(false);
            _playingDirector = null;
        }
        else if (introCutscene != null)
        {
            introCutscene.gameObject.SetActive(false);
        }

        ResetShiftData();
        ResetSuspectsProcessed();
        ResetEnvironment();
        SuspectController.Instance.ResetSuspects();

        // Wait for a valid PlayerInstance — on repeated Play sessions without domain reload
        // the previous session's destroyed instance lingers as null-equivalent, so a bare
        // != null check silently skips SetPosition. WaitUntil correctly blocks until a fresh
        // instance is available regardless of static state from the previous session.
        yield return new WaitUntil(() => PlayerInstance.Instance != null && PlayerSpawner.Instance != null);

        PlayerInstance.Instance.SetPosition(PlayerSpawner.Instance.GetBoothSpawnPoint(PlayerInstance.Instance.OwnerClientId));
        PlayerInstance.Instance.SetIsOutside(false);

        // Jump to a specific day (server only) after the player is in position and before
        // OnDayStart fires, so DayActivated subscribes to OnDayStart in time to catch it.
        if (IsServer && targetDay > 0)
            CampaignManager.Instance?.JumpToDay(targetDay);

        UIController.Instance.ShowPlayerUI();
        EnablePlayerControl();
        GameManager.Instance.OnGameStart?.Invoke();
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
        RaiseIsolated(OnDayStart, nameof(OnDayStart));
        PlayShiftStartFanfare();
    }

    /// <summary>
    /// Debug shortcut: runs the full booth-ready setup then immediately ends the shift,
    /// landing directly in the night phase with tasks assigned.
    /// </summary>
    private IEnumerator DebugSkipToAfterShift()
    {
        SkipToBoothReadyClientRpc();

        yield return new WaitForEndOfFrame();
        yield return null;

        EndShift();
        // Night phase begins automatically via EndShift() — no manual transition needed.
    }

    /// <summary>
    /// Ends the intro cutscene for all connected clients regardless of who calls it.
    /// Safe to call from any client or the server.
    /// </summary>
    /// <summary>
    /// Guards against <see cref="EndIntroCutscene"/> being called by both host and client UI
    /// simultaneously, which would dispatch <see cref="EndIntroCutsceneClientRpc"/> twice and
    /// fire <see cref="OnDayStart"/> twice on the server — starting two tutorial coroutines.
    /// </summary>
    private bool _introCutsceneEnded = false;

    public void EndIntroCutscene()
    {
        ambientAudio.DOFade(1, 2);

        if (IsServer)
        {
            if (_introCutsceneEnded) return;
            _introCutsceneEnded = true;
            EndIntroCutsceneClientRpc();
        }
        else
            EndIntroCutsceneServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void EndIntroCutsceneServerRpc()
    {
        if (_introCutsceneEnded) return;
        _introCutsceneEnded = true;
        ambientAudio.DOFade(1, 2);
        EndIntroCutsceneClientRpc();
    }

    [ClientRpc]
    private void EndIntroCutsceneClientRpc()
    {
        StartCoroutine(EndIntroCutsceneSequence());
    }

    /// <summary>
    /// Transitions from the intro cutscene directly into a "shift ready" state.
    /// Resets the environment and player, then fires <see cref="OnShiftReady"/> so
    /// the switch button is primed — without starting the shift or triggering the
    /// night-phase task system.
    /// </summary>
    private IEnumerator EndIntroCutsceneSequence()
    {
        PlayerPrefs.SetInt("dayNumber", _currentDay);

        UIController.Instance.FadeIn();
        yield return new WaitForSeconds(2f);
        
        if (_playingDirector != null)
        {
            _playingDirector.gameObject.SetActive(false);
            _playingDirector = null;
        }
        else if (introCutscene != null)
        {
            introCutscene.gameObject.SetActive(false);
        }

        ResetShiftData();
        ResetSuspectsProcessed();
        ResetEnvironment(true);
        SuspectController.Instance.ResetSuspects();

        // Wait for a valid PlayerInstance instead of a bare null check — on a client whose
        // local player hasn't finished spawning/reassigning PlayerInstance.Instance yet (e.g.
        // Player Two joining or initializing slightly behind the host), a bare null check
        // silently skipped the teleport for that one frame with no retry, leaving that player
        // stuck outside instead of brought inside with Player One. Mirrors the WaitUntil guard
        // already used in RunInitiateIntroCutsceneSequence/SkipToBoothReadySequence.
        //
        // This teleport IS needed here — it's what brings the player back inside to the booth
        // spawn point after the (Day 1) intro cutscene, distinct from the separate intro
        // cinematic text-panel sequence, which never repositions anyone at all.
        yield return new WaitUntil(() => PlayerInstance.Instance != null && PlayerSpawner.Instance != null);

        PlayerInstance.Instance.SetPosition(PlayerSpawner.Instance.GetBoothSpawnPoint(PlayerInstance.Instance.OwnerClientId));
        PlayerInstance.Instance.RequestSetIsOutside(false);
        // Reset the camera to a neutral forward orientation so the view doesn't snap
        // to whatever angle the player was looking at before or during the cutscene.
        PlayerInstance.Instance.ResetCameraOrientation();
        // Re-enable the player's own CinemachineCamera now, while the screen is still
        // fully black, so the brain has already settled on it before FadeOut reveals
        // the world again.
        PlayerInstance.Instance.SetOwnCameraActive(true);

        yield return new WaitForSeconds(1f);
        UIController.Instance.FadeOut();
        yield return new WaitForSeconds(1f);

        UIController.Instance.ShowPlayerUI();
        EnablePlayerControl();
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
        RaiseIsolated(OnDayStart, nameof(OnDayStart));
        PlayShiftStartFanfare();
    }

    /// <summary>
    /// Debug helper — enables clock-out on the timecard machine as if all suspects had been
    /// processed, without ending the shift or skipping any suspects. Server only.
    /// </summary>
    public void DebugEnableClockOut()
    {
        if (!IsServer) return;

        // Latch the same guard the normal path uses, so a debug prime followed by a real
        // TryEnableClockOut() (or vice versa) can't hand out a second clock-out objective.
        if (_clockOutEnabledThisCycle)
        {
            Debug.Log("[ShiftManager] DebugEnableClockOut: already primed this cycle — ignored.");
            return;
        }

        _clockOutEnabledThisCycle = true;

        if (_timecardMachine != null)
            _timecardMachine.EnableClockOut();

        NotifyClockOutReadyClientRpc();
        Debug.Log("[ShiftManager] DebugEnableClockOut: timecard machine primed for clock-out.");
    }

    public void SetNextShiftReady()
    {
        if (IsServer)
        {
            SetNextShiftReadyClientRpc();
        }
        RunSetNextShiftReady();
    }

    [ClientRpc]
    private void SetNextShiftReadyClientRpc()
    {
        if (IsServer) return;
        RunSetNextShiftReady();
    }

    private void RunSetNextShiftReady()
    {
        UIController.Instance.HideEndOfShiftReport();
        UIController.Instance.FadeIn();

        ResetShiftData();
        ResetSuspectsProcessed();
        SuspectController.Instance.ResetSuspects();

        PlayerPrefs.SetInt("dayNumber", _currentDay);

        EnablePlayerControl();
        RaiseIsolated(OnShiftReady, nameof(OnShiftReady));
    }
}
