public class Day_07 : DayBase
{
    // Reserve the first guaranteed resident for the replacement-led bench lesson.
    public SuspectData Instructor => GuaranteedSuspects is { Length: > 0 } ? GuaranteedSuspects[0] : null;
}
