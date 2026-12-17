using UnityEngine;

public class Day_06 : DayBase, IDailyTask
{
    public const int RepairDay = 6;

    [SerializeField] private ScriptedDialogue _xRayAnnouncement;

    public override void DayActivated()
    {
        base.DayActivated();
        ShiftManager.OnLastSuspectProcessed -= TriggerDailyTask;
        ShiftManager.OnLastSuspectProcessed += TriggerDailyTask;
        TimecardMachine.OnClockInServer -= AnnounceRepair;
        TimecardMachine.OnClockInServer += AnnounceRepair;
        FaxMachine.DeferDailyFaxForDay = DayNumber;
    }

    public override void DayDeactivated()
    {
        Disarm();
        ShiftManager.Instance?.EndRadioVisit();
        base.DayDeactivated();
    }

    private void OnDestroy() => Disarm();

    public string DailyTaskId => "Day6_RadioStation";
    public event System.Action OnDailyTaskCompleted;

    public void TriggerDailyTask()
    {
        var shift = ShiftManager.Instance;
        if (shift == null || !shift.IsServer) return;
        ShiftManager.OnLastSuspectProcessed -= TriggerDailyTask;
        shift.RegisterPendingDailyTask(this);
        shift.BeginRadioVisit(() => OnDailyTaskCompleted?.Invoke());
    }

    private void Disarm()
    {
        TimecardMachine.OnClockInServer -= AnnounceRepair;
        ShiftManager.OnLastSuspectProcessed -= TriggerDailyTask;
        if (FaxMachine.DeferDailyFaxForDay == DayNumber)
            FaxMachine.DeferDailyFaxForDay = -1;
    }

    private void AnnounceRepair()
    {
        TimecardMachine.OnClockInServer -= AnnounceRepair;
        var runner = ScriptedDialogueRunner.Instance;
        if (runner == null || _xRayAnnouncement == null || _xRayAnnouncement.nodes == null ||
            _xRayAnnouncement.nodes.Length == 0)
        {
            Debug.LogWarning("[Day_06] Missing X-ray announcement or dialogue runner.", this);
            FaxMachine.ReleaseDeferredDailyFax(DayNumber);
            return;
        }

        runner.PlayMegaphoneDialogue(_xRayAnnouncement,
            onComplete: () => FaxMachine.ReleaseDeferredDailyFax(RepairDay),
            speakerNameOverride: "???",
            speakerColorOverride: new Color(0.6f, 0.85f, 0.75f),
            useAlternateVoice: true);
    }
}
