public class Day_08 : DayBase
{
    public override void DayActivated()
    {
        base.DayActivated();
        TimecardMachine.OnClockInAllClients -= IntroduceBoard;
        TimecardMachine.OnClockInAllClients += IntroduceBoard;
    }

    private static void IntroduceBoard()
    {
        TimecardMachine.OnClockInAllClients -= IntroduceBoard;
        TutorialOverlay.Instance?.ShowHuntingBoardTutorial();
    }

    private void OnDisable() => TimecardMachine.OnClockInAllClients -= IntroduceBoard;
}
