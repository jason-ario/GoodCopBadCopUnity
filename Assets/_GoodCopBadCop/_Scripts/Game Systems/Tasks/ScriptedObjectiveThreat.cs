/// <summary>
/// Simple guidebook/HUD task row for a scripted step (e.g. Day 5's "Get the Gate Key" /
/// "Use Key on Gate"). Added and removed locally on every client by the owning event from its
/// replicated state, like <see cref="AnswerPhoneThreat"/>. Pass English source text marked with
/// <c>Loc.N</c>; it is translated at display time.
/// </summary>
public class ScriptedObjectiveThreat : ISystemicThreat
{
    public ScriptedObjectiveThreat(string threatName, string threatDescription)
    {
        ThreatName = threatName;
        ThreatDescription = threatDescription;
    }

    public string ThreatName { get; private set; }
    public string ThreatDescription { get; private set; }

    // Keep the same HUD row while its progress changes. Removing it plays the completion animation.
    public void UpdateText(string name, string description)
    {
        if (ThreatName == name && ThreatDescription == description) return;
        ThreatName = name;
        ThreatDescription = description;
        if (TaskRegistry.IsRegistered(this)) TaskRegistry.Instance.NotifyTaskStateChanged();
    }

    /// <summary>Always active while shown — removed outright once the step is done.</summary>
    public float ThreatLevel => 1f;

    public float ScoreWeight => 0f;

    public void BeginNightPhase() { }
    public void EndNightPhase() { }
}
