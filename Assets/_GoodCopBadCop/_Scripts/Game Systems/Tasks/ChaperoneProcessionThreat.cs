/// <summary>
/// Day 5 "Protect the Residents" guidebook/HUD task. Added locally on every client by
/// <see cref="LampDayEvent"/> from its replicated phase, so it shows identically for host,
/// clients and late joiners. Combat warnings come from the villagers.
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

    public string ThreatName => _step == Step.MeetProcession
        ? Loc.N("Go to the Lamp Day Festival")
        : Loc.N("Protect the Residents");

    // English text (translated at display time).
    public string ThreatDescription => _step switch
    {
        Step.MeetProcession => Loc.N("Go to the Lamp Day festival at the edge of the woods and talk to one of the villagers."),
        Step.Escort => Loc.N("Walk with the procession to the bonfire. Kill the attacking mutants so the residents can keep moving."),
        Step.Arrived => Loc.N("The procession reached the bonfire."),
        _ => string.Empty,
    };

    public float ThreatLevel => _step == Step.Arrived ? 0f : 1f;
    public float ScoreWeight => 1f;

    public void BeginNightPhase() { }
    public void EndNightPhase() { }

    public void SetState(Step step)
    {
        if (_step == step)
            return;

        _step = step;
        TaskRegistry.Instance?.NotifyTaskStateChanged();
    }
}
