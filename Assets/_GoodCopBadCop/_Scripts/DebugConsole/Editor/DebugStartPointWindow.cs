using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor window that lets you pick a specific point in the game to start at.
/// Two ways to pick a start:
/// <list type="bullet">
/// <item><b>Day Start</b>: a dropdown of every campaign day (found from <see cref="DayBase"/> subclasses)
/// plus a landing mode (inside bunker / booth ready / shift running). Uses <see cref="DebugStartPoint.CustomDay"/>.</item>
/// <item><b>Scripted Points</b>: hand-authored skip points, grouped by day, with radio behavior.</item>
/// </list>
/// The selection is stored in EditorPrefs via <see cref="DebugStartPointPrefs"/> and is
/// read by <see cref="DebugConsole"/> on Play — it bootstraps a host session and jumps
/// straight to the chosen point, skipping the main menu, lobby screen, and lobby start.
/// Scripted points are seeded from the F12 in-game cheat console (<see cref="CheatConsoleUI"/>);
/// keep both lists in sync when adding new skip points.
/// </summary>
public class DebugStartPointWindow : EditorWindow
{
    // Group 0 = Day 1, etc. EndOfDemo uses group int.MaxValue ("Other").
    private static readonly (DebugStartPoint Point, int Day, string Label)[] Entries =
    {
        (DebugStartPoint.Day1BoothStart, 1, "Booth Start"),
        (DebugStartPoint.FreePlayDay1NoTutorial, 1, "Free Play (No Tutorial)"),
        (DebugStartPoint.Day1SoldierAlexeiCutscene, 1, "Soldier / Alexei Cutscene"),
        (DebugStartPoint.Day1MutantBreach, 1, "Mutant Breach"),
        (DebugStartPoint.EndOfDay1, 1, "End of Day"),
        (DebugStartPoint.Day2StartInsideBunker, 2, "Start (Inside Bunker)"),
        (DebugStartPoint.Day2VladOutBackCutscene, 2, "Vlad Out Back Cutscene"),
        (DebugStartPoint.Day2OchoBoothEncounter, 2, "Ocho Booth Encounter"),
        (DebugStartPoint.Day3StartInsideBunker, 3, "Start (Inside Bunker)"),
        (DebugStartPoint.Day3InBoothAllSuspectsProcessed, 3, "In Booth, All Suspects Processed"),
        (DebugStartPoint.Day3PowerStationFullMutants, 3, "Power Station + Full Mutants"),
        (DebugStartPoint.EndOfDay4BeforeMutantBreach, 4, "End of Day — Before Mutant Breach"),
        (DebugStartPoint.FreePlayDay4Booth, 4, "Free Play — Booth"),
        (DebugStartPoint.FreePlayDay5Booth, 5, "Free Play — Booth"),
        (DebugStartPoint.Day5DuskInBooth, 5, "Dusk In Booth (Lamp Day Procession)"),
        (DebugStartPoint.Day5LampDayProcession, 5, "Lamp Day Procession (At The Bridge)"),
        (DebugStartPoint.Day6RadioStationMission, Day_06.RepairDay, "Radio Station Mission (HQ Call)"),
        (DebugStartPoint.Day8FarmerEvacuation, 8, "Farmer Evacuation (At the Barn)"),
        (DebugStartPoint.EndOfDemo, int.MaxValue, "End of Demo (Thanks For Playing)"),
    };

    private static readonly (DebugDayStartMode Mode, string Label, string Description)[] Modes =
    {
        (DebugDayStartMode.InsideBunker, "Inside Bunker (Day Start)",
            "Natural start of the day — inside the bunker with the door closed, as after the night transition."),
        (DebugDayStartMode.BoothReady, "Booth — Shift Ready",
            "In the booth with the shift switch primed. The shift has not started yet."),
        (DebugDayStartMode.ShiftRunning, "Booth — Shift Running",
            "In the booth with the shift already running and the tool locker unlocked (free play)."),
    };

    private static readonly Color SelectedColor = new Color(0.25f, 0.55f, 0.95f, 1f);

    private Vector2 _scroll;
    private string _search = string.Empty;
    private readonly HashSet<int> _collapsedGroups = new HashSet<int>();

    private int[] _days;
    private string[] _dayLabels;

    // NonSerialized: domain reload otherwise restores these styles in a broken state (no font size/alignment).
    [NonSerialized] private GUIStyle _statusStyle;
    [NonSerialized] private GUIStyle _sectionHeaderStyle;

    protected virtual DebugStartPoint Selected { get => DebugStartPointPrefs.Selected; set => DebugStartPointPrefs.Selected = value; }
    protected virtual int StartDay { get => DebugStartPointPrefs.Day; set => DebugStartPointPrefs.Day = value; }
    protected virtual DebugDayStartMode StartMode { get => DebugStartPointPrefs.DayMode; set => DebugStartPointPrefs.DayMode = value; }

    [MenuItem("Good Cop Bad Cop/Game Start Point")]
    public static void ShowWindow()
    {
        var window = Resources.FindObjectsOfTypeAll<DebugStartPointWindow>()
            .FirstOrDefault(w => w.GetType() == typeof(DebugStartPointWindow));
        if (!window) window = CreateWindow<DebugStartPointWindow>("Start Point");
        window.Focus();
        window.minSize = new Vector2(400f, 420f);
    }

    protected virtual void OnEnable()
    {
        wantsMouseMove = true;
        RefreshDays();
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    protected void OnDisable()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
    }

    private void OnPlayModeChanged(PlayModeStateChange _) => Repaint();

    /// <summary>
    /// Builds the day list from every <see cref="DayBase"/> subclass named <c>Day_NN</c>,
    /// plus <see cref="Day_Test"/>. Whether a day is actually placed under CampaignManager
    /// is only known at runtime — <see cref="CampaignManager.JumpToDay"/> warns if it isn't.
    /// </summary>
    private void RefreshDays()
    {
        var dayRegex = new Regex(@"^Day_(\d+)$");
        var days = new SortedSet<int>();

        foreach (Type type in TypeCache.GetTypesDerivedFrom<DayBase>())
        {
            if (type.IsAbstract) continue;
            Match match = dayRegex.Match(type.Name);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int day) && day > 0)
                days.Add(day);
        }

        if (days.Count == 0)
            days.Add(1);

        days.Add(Day_Test.TestDayNumber);

        _days = days.ToArray();
        _dayLabels = _days.Select(FormatDay).ToArray();
    }

    private static string FormatDay(int day) =>
        day == Day_Test.TestDayNumber ? $"Day {day} (Test Day)" : $"Day {day}";

    private void EnsureStyles()
    {
        if (_statusStyle != null) return;

        _statusStyle = new GUIStyle(EditorStyles.wordWrappedLabel)
        {
            richText = true,
            fontSize = 12,
            padding = new RectOffset(6, 6, 4, 4),
        };

        _sectionHeaderStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 12 };
    }

    protected virtual void OnGUI()
    {
        EnsureStyles();
        if (_days == null) RefreshDays();

        var selected = Selected;

        EditorGUILayout.Space(4f);
        DrawPlayButton(selected);
        EditorGUILayout.Space(6f);

        DrawStatusBar(selected);
        EditorGUILayout.Space(4f);

        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        DrawDayStartSection(selected);
        EditorGUILayout.Space(8f);
        DrawScriptedPointsSection(selected);
        EditorGUILayout.Space(4f);
        EditorGUILayout.EndScrollView();

        DrawFooter(selected);
    }

    // ---------------------------------------------------------------------
    // Status
    // ---------------------------------------------------------------------

    private void DrawStatusBar(DebugStartPoint selected)
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            string text = selected == DebugStartPoint.None
                ? "<b>Normal start</b> — main menu and lobby flow play as usual."
                : $"<b>Play starts at:</b> {GetSelectionLabel(selected)}";
            EditorGUILayout.LabelField(text, _statusStyle);

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.LabelField(
                    "In Play Mode — changes take effect the next time you press Play.",
                    EditorStyles.centeredGreyMiniLabel);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Day Start
    // ---------------------------------------------------------------------

    private void DrawDayStartSection(DebugStartPoint selected)
    {
        bool active = selected == DebugStartPoint.CustomDay;

        var prevBg = GUI.backgroundColor;
        if (active) GUI.backgroundColor = SelectedColor;

        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            GUI.backgroundColor = prevBg;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Day Start", _sectionHeaderStyle);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Refresh", "Rescan Day_NN scripts"), EditorStyles.miniButton, GUILayout.Width(60f)))
                    RefreshDays();
            }

            EditorGUILayout.Space(2f);

            // --- Day dropdown with prev/next stepping ---
            int currentDay = StartDay;
            int index = Array.IndexOf(_days, currentDay);
            if (index < 0) index = 0;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("Day");

                using (new EditorGUI.DisabledScope(index <= 0))
                {
                    if (GUILayout.Button("<", EditorStyles.miniButtonLeft, GUILayout.Width(24f)))
                        index--;
                }

                int newIndex = EditorGUILayout.Popup(index, _dayLabels);
                if (newIndex != index) index = newIndex;

                using (new EditorGUI.DisabledScope(index >= _days.Length - 1))
                {
                    if (GUILayout.Button(">", EditorStyles.miniButtonRight, GUILayout.Width(24f)))
                        index++;
                }
            }

            if (_days[index] != currentDay)
                StartDay = _days[index];

            // --- Mode dropdown ---
            DebugDayStartMode mode = StartMode;
            int modeIndex = Math.Max(0, Array.FindIndex(Modes, m => m.Mode == mode));
            int newModeIndex = EditorGUILayout.Popup("Start In", modeIndex, Modes.Select(m => m.Label).ToArray());
            if (newModeIndex != modeIndex)
                StartMode = Modes[newModeIndex].Mode;

            EditorGUILayout.LabelField(Modes[newModeIndex].Description, EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space(4f);

            // --- Activate ---
            if (active) GUI.backgroundColor = SelectedColor;
            string buttonLabel = active
                ? $"Active: {FormatDay(StartDay)} — {Modes[newModeIndex].Label}"
                : $"Use {FormatDay(StartDay)} — {Modes[newModeIndex].Label}";
            bool pressed = GUILayout.Toggle(active, buttonLabel, "Button", GUILayout.Height(28f));
            GUI.backgroundColor = prevBg;

            if (pressed != active)
                Selected = pressed ? DebugStartPoint.CustomDay : DebugStartPoint.None;
        }
    }

    // ---------------------------------------------------------------------
    // Scripted points
    // ---------------------------------------------------------------------

    private void DrawScriptedPointsSection(DebugStartPoint selected)
    {
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Scripted Points", _sectionHeaderStyle, GUILayout.Width(110f));
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
            }

            EditorGUILayout.Space(2f);

            bool searching = !string.IsNullOrWhiteSpace(_search);
            bool anyShown = false;

            foreach (var group in Entries.GroupBy(e => e.Day).OrderBy(g => g.Key))
            {
                string groupName = group.Key == int.MaxValue ? "Other" : $"Day {group.Key}";

                var items = group
                    .Where(e => !searching ||
                                e.Label.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                groupName.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();

                if (items.Count == 0) continue;
                anyShown = true;

                bool groupHasSelection = items.Any(e => e.Point == selected);
                bool expanded = searching || groupHasSelection || !_collapsedGroups.Contains(group.Key);

                string header = groupHasSelection ? $"{groupName}  •" : groupName;
                bool newExpanded = EditorGUILayout.Foldout(expanded, header, true, EditorStyles.foldoutHeader);
                if (!searching && newExpanded != expanded)
                {
                    if (newExpanded) _collapsedGroups.Remove(group.Key);
                    else _collapsedGroups.Add(group.Key);
                }

                if (!newExpanded) continue;

                EditorGUI.indentLevel++;
                foreach (var (point, _, label) in items)
                    DrawPointButton(point, label, selected);
                EditorGUI.indentLevel--;

                EditorGUILayout.Space(2f);
            }

            if (!anyShown)
                EditorGUILayout.LabelField("No points match the search.", EditorStyles.centeredGreyMiniLabel);
        }
    }

    private void DrawPointButton(DebugStartPoint point, string label, DebugStartPoint selected)
    {
        bool isSelected = selected == point;

        var prevColor = GUI.backgroundColor;
        if (isSelected) GUI.backgroundColor = SelectedColor;

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Space(14f);
            bool pressed = GUILayout.Toggle(isSelected, label, "Button", GUILayout.Height(24f));
            if (pressed != isSelected)
                Selected = pressed ? point : DebugStartPoint.None;
        }

        GUI.backgroundColor = prevColor;
    }

    // ---------------------------------------------------------------------
    // Play button (top) + Footer
    // ---------------------------------------------------------------------

    protected virtual void DrawPlayButton(DebugStartPoint selected)
    {
        bool isPlaying = EditorApplication.isPlaying;
        bool enabled = !EditorApplication.isCompiling && !(EditorApplication.isPlayingOrWillChangePlaymode && !isPlaying);

        string title = EditorApplication.isCompiling ? "Compiling..." : isPlaying ? "■  STOP" : "▶  PLAY";
        string subtitle = isPlaying
            ? null
            : selected == DebugStartPoint.None
                ? "Normal start — main menu and lobby"
                : GetSelectionLabel(selected);

        if (BigPlayButton.Draw(title, subtitle, isPlaying ? BigPlayButton.StopColor : BigPlayButton.PlayColor, enabled))
        {
            if (isPlaying) EditorApplication.ExitPlaymode();
            else EditorApplication.EnterPlaymode();
        }
    }

    private void DrawFooter(DebugStartPoint selected)
    {
        EditorGUILayout.Space(2f);
        using (new EditorGUI.DisabledScope(selected == DebugStartPoint.None))
        {
            if (GUILayout.Button("Clear (Normal Start)", GUILayout.Height(26f)))
                Selected = DebugStartPoint.None;
        }
        EditorGUILayout.Space(4f);
    }

    // ---------------------------------------------------------------------

    protected string GetSelectionLabel(DebugStartPoint point)
    {
        if (point == DebugStartPoint.CustomDay)
        {
            DebugDayStartMode mode = StartMode;
            string modeLabel = Modes.FirstOrDefault(m => m.Mode == mode).Label ?? mode.ToString();
            return $"{FormatDay(StartDay)} — {modeLabel}";
        }

        foreach (var (p, day, label) in Entries)
        {
            if (p == point)
                return day == int.MaxValue ? label : $"Day {day} — {label}";
        }

        return point.ToString();
    }
}
