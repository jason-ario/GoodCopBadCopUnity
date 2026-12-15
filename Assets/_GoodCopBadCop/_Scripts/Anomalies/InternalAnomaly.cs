/// <summary>
/// Base class for internal physical anomalies — things happening inside the body
/// (parasites, internal growths, foreign objects). The X-ray machine is the tool for this
/// category. Maps to the "Internal" exam notebook checklist (<see cref="AnomalyCategory.Internal"/>).
/// Attach to a suspect and add it to <see cref="AnomalyController"/>'s Internal pool.
/// </summary>
public class InternalAnomaly : Anomaly
{
}
