/// <summary>
/// Day 5 "Protect the Residents" guidebook/HUD task. Added locally on every client by
/// <see cref="LampDayEvent"/> from its replicated phase, so it shows identically for host,
/// clients and late joiners. The mutant count comes from the event's replicated NetworkVariable.
/// The task is framed as protecting the procession, but villagers can't be hurt: mutants hunt the
/// players, who kill each one and survive to the bonfire.
/// </summary>
public class ChaperoneProcessionThreat : ISystemicThreat
{
    public enum Step
    {
        MeetProcession,
        Escort,
        Arrived,
    }

    private Step _step = Step.MeetProcession;
    private int _mutantsRemaining;

    public string ThreatName => _step == Step.MeetProcession
        ? Loc.N("Go to the Lamp Day Festival")
        : Loc.N("Protect the Residents");

    // English text (translated at display time).
    public string ThreatDescription => _step switch
    {
        Step.MeetProcession => Loc.N("Go to the Lamp Day festival at the edge of the woods and talk to one of the villagers."),
        Step.Escort when _mutantsRemaining > 0 => Loc.N("Mutants are attacking the procession! Kill them and stay alive."),
        Step.Escort => Loc.N("Walk with the procession to the bonfire. Kill any mutants that come out of the woods."),
        Step.Arrived => Loc.N("The procession reached the bonfire."),
        _ => string.Empty,
    };

    public float ThreatLevel => _step == Step.Arrived ? 0f : 1f;
    public float ScoreWeight => 1f;

    public void BeginNightPhase() { }
    public void EndNightPhase() { }

    public void SetState(Step step, int mutantsRemaining)
    {
        if (_step == step && _mutantsRemaining == mutantsRemaining)
            return;

        _step = step;
        _mutantsRemaining = mutantsRemaining;
        TaskRegistry.Instance?.NotifyTaskStateChanged();
    }
}
