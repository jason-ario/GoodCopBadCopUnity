using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Day 5 — Lamp Day.
///
/// At Dusk (the instant the last suspect is processed) the <see cref="LampDayEvent"/> spawns the
/// lantern procession at the start of its spline and HQ phones the booth asking the inspectors to
/// chaperone it. Talking to any villager starts the march; mutants attack along the way. The
/// event is registered as a pending post-shift daily task, so clock-out/sleep stays blocked until
/// it completes.
/// </summary>
public class Day_05 : DayBase
{
    public static Day_05 Instance { get; private set; }

    [Header("Day 5 — Lamp Day")]
    [Tooltip("Scene LampDayEvent. Falls back to LampDayEvent.Instance if unassigned.")]
    [SerializeField] private LampDayEvent _lampDayEvent;

    [Tooltip("Turn off to skip the Dusk procession entirely (e.g. while testing the shift).")]
    [SerializeField] private bool _enableLampDayProcession = true;

    private LampDayEvent Event => _lampDayEvent != null ? _lampDayEvent : LampDayEvent.Instance;

    private void Awake() => Instance = this;

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;
    }

    public override void DayActivated()
    {
        base.DayActivated();

        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;
        ShiftManager.OnLastSuspectProcessed += OnAllSuspectsProcessed_Day5;
    }

    public override void DayDeactivated()
    {
        base.DayDeactivated();

        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
        {
            // Scripted calls never time out, so drop any queued/ringing HQ call from this day.
            Telephone.Instance?.CancelScriptedCall();
            Event?.ResetEventServer();
        }
    }

    public override void ShiftEnded() => base.ShiftEnded();
    public override void NightPhaseStarted() => base.NightPhaseStarted();
    public override void DayCompleted() => base.DayCompleted();

    /// <summary>Server-only (<see cref="ShiftManager.OnLastSuspectProcessed"/>). One-shot per shift.</summary>
    private void OnAllSuspectsProcessed_Day5()
    {
        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;

        if (!_enableLampDayProcession) return;
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        LampDayEvent lampDay = Event;
        if (lampDay == null)
        {
            Debug.LogWarning("[Day_05] No LampDayEvent in the scene — skipping the Dusk procession.");
            return;
        }

        ShiftManager.Instance?.RegisterPendingDailyTask(lampDay);
        ((IDailyTask)lampDay).TriggerDailyTask();
    }

    /// <summary>Debug (F12): start the procession now, bypassing the last-suspect gate. Server-only.</summary>
    public void DebugTriggerProcession()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
        {
            Debug.LogWarning("[Day_05] DebugTriggerProcession: server-only — run this on the host.");
            return;
        }

        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;
        Event?.DebugStartProcession();
    }
}
