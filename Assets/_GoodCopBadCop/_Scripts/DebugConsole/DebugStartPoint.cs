#if UNITY_EDITOR
using System;
using UnityEditor;
#endif

/// <summary>
/// Named points in the game that the "Game Start Point" editor window (and
/// <see cref="DebugConsole"/> at runtime) can jump straight into on Play,
/// skipping the main menu and lobby flow entirely.
/// Seeded from the F12 cheat console entries in <see cref="CheatConsoleUI"/> —
/// keep the two lists in sync when adding new skip points.
/// </summary>
public enum DebugStartPoint
{
    None,
    Day1BoothStart,
    FreePlayDay1NoTutorial,
    Day1SoldierAlexeiCutscene,
    Day1MutantBreach,
    EndOfDay1,
    Day2StartInsideBunker,
    Day2VladOutBackCutscene,
    Day2OchoBoothEncounter,
    Day3StartInsideBunker,
    Day3InBoothAllSuspectsProcessed,
    Day3PowerStationFullMutants,
    EndOfDay4BeforeMutantBreach,
    FreePlayDay4Booth,
    FreePlayDay5Booth,
    EndOfDemo,
    // Appended (not inserted) so EditorPrefs names stay valid; order here doesn't affect the window.
    Day5DuskInBooth,
    /// <summary>Generic "start on Day N" — day and mode come from <c>DebugStartPointPrefs.Day</c>/<c>DayMode</c>.</summary>
    CustomDay,
    /// <summary>Day 5 Dusk, Lamp Day procession gathered at the bridge, player at "Lamp day pos skip".</summary>
    Day5LampDayProcession,
    Day6RadioStationMission,
    Day8FarmerEvacuation,
}

/// <summary>Where the player lands when <see cref="DebugStartPoint.CustomDay"/> is selected.</summary>
public enum DebugDayStartMode
{
    /// <summary>Natural start of the day: inside the bunker, door closed (JumpToDay + SkipToInsideBunker).</summary>
    InsideBunker,
    /// <summary>In the booth with the shift switch primed, shift not yet started (DebugConsole.SkipToDay).</summary>
    BoothReady,
    /// <summary>In the booth with the shift already running and the tool locker unlocked (free play).</summary>
    ShiftRunning,
}

#if UNITY_EDITOR
/// <summary>
/// Persists the currently selected <see cref="DebugStartPoint"/> in EditorPrefs so the
/// selection survives domain reloads and is readable both by the editor window
/// (<c>DebugStartPointWindow</c>) and by <see cref="DebugConsole"/> at Play-mode Start().
/// </summary>
public static class DebugStartPointPrefs
{
    public const string PrefKey = "GCBC_DebugStartPoint";

    public static DebugStartPoint Selected
    {
        get
        {
            var raw = EditorPrefs.GetString(PrefKey, DebugStartPoint.None.ToString());
            return Enum.TryParse(raw, out DebugStartPoint result) ? result : DebugStartPoint.None;
        }
        set => EditorPrefs.SetString(PrefKey, value.ToString());
    }

    public const string DayPrefKey = "GCBC_DebugStartDay";
    public const string DayModePrefKey = "GCBC_DebugStartDayMode";

    /// <summary>Day number used by <see cref="DebugStartPoint.CustomDay"/>.</summary>
    public static int Day
    {
        get => Math.Max(1, EditorPrefs.GetInt(DayPrefKey, 1));
        set => EditorPrefs.SetInt(DayPrefKey, Math.Max(1, value));
    }

    /// <summary>Landing mode used by <see cref="DebugStartPoint.CustomDay"/>.</summary>
    public static DebugDayStartMode DayMode
    {
        get
        {
            var raw = EditorPrefs.GetString(DayModePrefKey, DebugDayStartMode.InsideBunker.ToString());
            return Enum.TryParse(raw, out DebugDayStartMode result) ? result : DebugDayStartMode.InsideBunker;
        }
        set => EditorPrefs.SetString(DayModePrefKey, value.ToString());
    }
}
#endif
