using UnityEngine;

public class Day_06 : DayBase
{
    public const int RepairDay = 6;

    [SerializeField] private ScriptedDialogue _xRayAnnouncement;

    public override void DayActivated()
    {
        base.DayActivated();
        TimecardMachine.OnClockInServer -= AnnounceRepair;
        TimecardMachine.OnClockInServer += AnnounceRepair;
        FaxMachine.DeferDailyFaxForDay = DayNumber;
    }

    public override void DayDeactivated()
    {
        Disarm();
        base.DayDeactivated();
    }

    private void OnDestroy() => Disarm();

    private void Disarm()
    {
        TimecardMachine.OnClockInServer -= AnnounceRepair;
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
