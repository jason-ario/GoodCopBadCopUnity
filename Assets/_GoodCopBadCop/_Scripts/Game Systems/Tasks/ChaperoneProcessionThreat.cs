/// <summary>
/// Day 5 "Chaperone the Procession" guidebook/HUD task. Added locally on every client by
/// <see cref="LampDayEvent"/> from its replicated phase, so it shows identically for host,
/// clients and late joiners. Counts come from the event's replicated NetworkVariables.
/// </summary>
public class ChaperoneProcessionThreat : ISystemicThreat
{
    public enum Step
    {
        MeetProcession,
        Escort,
        Arrived,
        Failed,
    }

    private Step _step = Step.MeetProcession;
    private int _alive;
    private int _total;
    private int _mutantsRemaining;

    public string ThreatName => _step == Step.MeetProcession
        ? Loc.N("Go to the Lamp Day Festival")
        : Loc.N("Chaperone the Procession");

    // English text (translated at display time); counts use "{0}" source rows so
    // Loc.TranslateFormatted can still match them once the live numbers are filled in.
    public string ThreatDescription => _step switch
    {
        Step.MeetProcession => Loc.N("Go to the Lamp Day festival at the edge of the woods and talk to one of the villagers."),
        Step.Escort when _mutantsRemaining > 0 => string.Format(
            Loc.N("Mutants are attacking the procession! Kill them. Villagers alive: {0}/{1}"), _alive, _total),
        Step.Escort => string.Format(
            Loc.N("Walk with the procession to the bonfire and keep them safe. Villagers alive: {0}/{1}"), _alive, _total),
        Step.Arrived => Loc.N("The procession reached the bonfire."),
        Step.Failed => Loc.N("The procession was slaughtered."),
        _ => string.Empty,
    };

    public float ThreatLevel => _step == Step.Arrived || _step == Step.Failed ? 0f : 1f;
    public float ScoreWeight => 1f;

    public void BeginNightPhase() { }
    public void EndNightPhase() { }

    public void SetState(Step step, int alive, int total, int mutantsRemaining)
    {
        if (_step == step && _alive == alive && _total == total && _mutantsRemaining == mutantsRemaining)
            return;

        _step = step;
        _alive = alive;
        _total = total;
        _mutantsRemaining = mutantsRemaining;
        TaskRegistry.Instance?.NotifyTaskStateChanged();
    }
}
