/// <summary>
/// Things that can happen to a suspect at the booth and may trigger a reaction
/// (line and/or one-shot animation) via <see cref="SuspectReactionController"/>.
/// Values are explicit because the enum is sent over RPCs; never renumber existing entries.
/// </summary>
public enum SuspectStimulus
{
    Idle = 0,
    TemperatureTaken = 1,
    RadiationScanned = 2,
    HeartRateScanned = 3,
    FlashlightInFace = 4,
    UVLightInFace = 5,
    DocumentsTaken = 6,
    WindowHit = 7,
    TakingTooLong = 8,
    TakingWayTooLong = 9,
}
