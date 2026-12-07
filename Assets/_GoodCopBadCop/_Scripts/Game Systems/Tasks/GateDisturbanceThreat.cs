/// <summary>
/// Day 5 "Gate Disturbance" guidebook/HUD task. Added locally on every client by
/// <see cref="CultGateEvent"/> from its replicated phase, so it shows identically for host,
/// clients and late joiners.
/// </summary>
public class GateDisturbanceThreat : ISystemicThreat
{
    public enum Step
    {
        Investigate,
        Talking,
        Dispersed,
    }

    private Step _step = Step.Investigate;

    public string ThreatName => Loc.N("Gate Disturbance");

    public string ThreatDescription => _step switch
    {
        Step.Investigate => Loc.N("A crowd has gathered at the gate and someone keeps ringing the bell. Go and find out what they want."),
        Step.Talking => Loc.N("Hear the crowd out."),
        Step.Dispersed => Loc.N("The bell has stopped ringing."),
        _ => string.Empty,
    };

    public float ThreatLevel => _step == Step.Dispersed ? 0f : 1f;
    public float ScoreWeight => 1f;

    public void BeginNightPhase() { }
    public void EndNightPhase() { }

    public void SetStep(Step step)
    {
        if (_step == step) return;
        _step = step;
        TaskRegistry.Instance?.NotifyTaskStateChanged();
    }
}
