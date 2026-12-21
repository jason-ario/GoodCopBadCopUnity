using UnityEngine;

public class Day_07 : DayBase
{
    [SerializeField] private ScriptedDialogue _briefing;
    public bool BriefingInProgress { get; private set; }

    public override void DayActivated()
    {
        base.DayActivated();
        FaxMachine.DeferDailyFaxForDay = DayNumber;
        TimecardMachine.OnClockInServer -= AnnounceInspection;
        TimecardMachine.OnClockInServer += AnnounceInspection;
    }

    private void AnnounceInspection()
    {
        TimecardMachine.OnClockInServer -= AnnounceInspection;
        var runner = ScriptedDialogueRunner.Instance;
        if (runner == null || _briefing == null || _briefing.nodes == null || _briefing.nodes.Length == 0)
        {
            Debug.LogWarning("[Day_07] Missing inspection announcement or dialogue runner.", this);
            FaxMachine.ReleaseDeferredDailyFax(DayNumber);
            return;
        }

        BriefingInProgress = true;
        runner.PlayMegaphoneDialogue(_briefing,
            onComplete: Finish,
            speakerNameOverride: "???",
            speakerColorOverride: new Color(0.6f, 0.85f, 0.75f),
            useAlternateVoice: true);
    }

    private void Finish()
    {
        if (!BriefingInProgress) return;
        BriefingInProgress = false;
        ShiftManager.Instance.TryStartShift();
        FaxMachine.ReleaseDeferredDailyFax(DayNumber);
    }

    private void Disarm()
    {
        TimecardMachine.OnClockInServer -= AnnounceInspection;
        BriefingInProgress = false;
        if (FaxMachine.DeferDailyFaxForDay == DayNumber) FaxMachine.DeferDailyFaxForDay = -1;
    }

    private void OnDestroy() => Disarm();

    public override void DayDeactivated()
    {
        Disarm();
        base.DayDeactivated();
    }
}
