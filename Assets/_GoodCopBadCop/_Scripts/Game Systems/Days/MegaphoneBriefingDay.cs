using UnityEngine;

/// <summary>Holds the shift and daily fax until the clock-in briefing ends.</summary>
public abstract class MegaphoneBriefingDay : DayBase
{
    [SerializeField] private ScriptedDialogue _briefing;
    public bool BriefingInProgress { get; private set; }

    public override void DayActivated()
    {
        base.DayActivated();
        FaxMachine.DeferDailyFaxForDay = DayNumber;
        TimecardMachine.OnClockInServer -= BeginBriefing;
        TimecardMachine.OnClockInServer += BeginBriefing;
    }

    private void BeginBriefing()
    {
        TimecardMachine.OnClockInServer -= BeginBriefing;
        var runner = ScriptedDialogueRunner.Instance;
        if (runner == null || _briefing == null || _briefing.nodes == null || _briefing.nodes.Length == 0)
        {
            Debug.LogWarning($"[Day {DayNumber}] Missing clock-in briefing or dialogue runner.", this);
            FaxMachine.ReleaseDeferredDailyFax(DayNumber);
            return;
        }

        BriefingInProgress = true;
        runner.PlayMegaphoneDialogue(_briefing,
            onComplete: Finish,
            speakerNameOverride: "???",
            speakerColorOverride: new Color(0.6f, 0.85f, 0.75f),
            useAlternateVoice: true,
            lockOutsidePlayers: true);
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
        TimecardMachine.OnClockInServer -= BeginBriefing;
        BriefingInProgress = false;
        if (FaxMachine.DeferDailyFaxForDay == DayNumber) FaxMachine.DeferDailyFaxForDay = -1;
    }

    protected void OnDestroy() => Disarm();

    public override void DayDeactivated()
    {
        Disarm();
        base.DayDeactivated();
    }
}
