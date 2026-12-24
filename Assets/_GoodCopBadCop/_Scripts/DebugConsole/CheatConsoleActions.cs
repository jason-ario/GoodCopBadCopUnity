using System;
using System.Collections.Generic;

/// <summary>
/// Single source of truth for the list of cheat actions shown both by the in-game
/// F12 overlay (<see cref="CheatConsoleUI"/>) and the in-editor "Cheat Console"
/// window (<c>CheatConsoleWindow</c>, Editor-only). Add new cheats here once and
/// both surfaces pick them up automatically.
/// </summary>
public static class CheatConsoleActions
{
    /// <summary>
    /// Builds the ordered list of (label, callback) cheat entries. Callbacks only
    /// touch runtime singletons when invoked, so building this list is always safe,
    /// even outside Play mode.
    /// </summary>
    public static List<(string Label, Action Callback)> BuildCheats()
    {
        var cheats = new List<(string Label, Action Callback)>();

        cheats.Add(("Skip to Day 1 — Booth Start", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToDay(1))));

        cheats.Add(("Free Play — Day 1 Booth (No Tutorial)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.StartFreePlayDay1())));

        cheats.Add(("Skip to Day 1 — Soldier / Alexei Cutscene", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToSoldierSlot())));

        cheats.Add(("Skip to Day 1 — Mutant Breach", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToMutantBreach())));

        cheats.Add(("Skip to End of Day 1", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToEndOfDay1())));

        cheats.Add(("Skip to Day 2 — Start (Inside Bunker)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToStartOfDay2())));

        cheats.Add(("Skip to Day 2 — Vlad Out Back Cutscene", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToEndOfDay2())));

        cheats.Add(("Skip to Day 2 — Ocho Booth Encounter", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToOchoBoothEncounter())));

        cheats.Add(("Skip to Day 3 — Start (Inside Bunker)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToStartOfDay3())));

        cheats.Add(("Skip to Day 3 — In Booth, All Suspects Processed", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToDay3PostShiftBooth())));

        cheats.Add(("Skip to End of Day 4 — Before Mutant Breach", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToEndOfDay4())));

        cheats.Add(("Free Play — Day 4 Booth", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.StartFreePlay())));

        cheats.Add(("Free Play — Day 5 Booth", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.StartFreePlayDay5())));

        cheats.Add(("Skip to Day 5 — Dusk In Booth (Lamp Day Procession)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToDay5DuskBooth())));

        cheats.Add(("Skip to Day 5 — Lamp Day Procession (At The Bridge)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToDay5LampDayProcession())));

        cheats.Add(("Skip to Day 6 — Radio Station Mission (HQ Call)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(DebugConsole.Instance.SkipToDay6RadioStation)));
        cheats.Add(("Skip to Day 8 — Farmer Evacuation (At the Barn)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(DebugConsole.Instance.SkipToDay8Farmer)));

        cheats.Add(("Skip to End of Demo (Thanks For Playing)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => DebugConsole.Instance.SkipToEndOfDemo())));

        cheats.Add(("Teleport to Power Station", () =>
            DebugConsole.Instance.TeleportToPowerStation()));

        cheats.Add(("Skip to Day 3 — Power Station + Full Mutants", () =>
            DebugConsole.Instance.SkipToPowerStationWithFullMutants()));

        cheats.Add(("Unlock All Anomalies + Guidebook Pages", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() =>
            {
                AnomalyUnlockManager.Instance?.UnlockAllAnomalies();
            })));

        cheats.Add(("Smash Booth Glass", () =>
            DebugConsole.Instance.SmashGlass()));

        cheats.Add(("Trigger End of Shift Report", () =>
            ShiftManager.Instance?.DebugShowEndOfShiftReport()));

        cheats.Add(("Trigger Mail Delivery Task", () =>
        {
            // SortMailTask adds/updates its own "Sort the mail" tutorial objective row
            // automatically as soon as the delivery triggers — no extra call needed here.
            SortMailTask.Instance?.TriggerDailyTask();
        }));

        cheats.Add(("Trigger Day 3 Power Outage (Fuse Box)", () =>
            DebugConsole.Instance.TriggerDay3PowerOutage()));

        cheats.Add(("Trigger Day 5 Lamp Day Procession (HQ Call)", () =>
            LampDayEvent.Instance?.DebugStartProcession()));

        cheats.Add(("Day 5 Procession: Skip To March", () => LampDayEvent.Instance?.DebugSkipToMarch()));

        cheats.Add(("Force Next Suspect Bribe", () =>
            DebugConsole.Instance.EnsureGameStartedThen(DebugConsole.Instance.ForceNextSuspectBribe)));

        cheats.Add(("Force Next Civilian Suspect — Full Mutant (M)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(DebugConsole.Instance.ForceNextSuspectFullMutant)));

        cheats.Add(("Force Next Suspect — Giorgi Phantom (Jumpscare)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(() => GiorgiPhantomVisitController.Instance?.DebugForceNextVisit())));

        cheats.Add(("Force Nona as Next Suspect", () =>
            DebugConsole.Instance.EnsureGameStartedThen(DebugConsole.Instance.ForceNonaNext)));

        cheats.Add(("Trigger Mutant Breach", () =>
            DebugConsole.Instance.DebugForceMutantBreach()));
        // Fake multiplayer: a host-owned teammate body for testing co-op death/corpse flows solo.
        cheats.Add(("Fake Teammate — Spawn (P)", () =>
            DebugConsole.Instance.EnsureGameStartedThen(FakeTeammateTester.Spawn)));

        cheats.Add(("Fake Teammate — Kill Nearest (L)", () => FakeTeammateTester.KillNearest()));

        cheats.Add(("Fake Teammate — Remove All (Shift+P)", () => FakeTeammateTester.DespawnAll()));

        cheats.Add(("Cockroach Swarm — Spawn 250 Behind Me", () =>
            GoodCopBadCop.CockroachSwarm.CockroachSwarmManager.Instance?.SpawnBehindLocalPlayer(250)));

        cheats.Add(("Cockroach Swarm — Spawn 1000 Behind Me", () =>
            GoodCopBadCop.CockroachSwarm.CockroachSwarmManager.Instance?.SpawnBehindLocalPlayer(1000, 18f, 7f)));

        cheats.Add(("Cockroach Swarm — Clear All", () =>
            GoodCopBadCop.CockroachSwarm.CockroachSwarmManager.Instance?.ClearSwarm()));



        // Localization: LQA testers switch language without a menu. Equivalent of a "language <code>" command.
        cheats.Add(("Language — Cycle Next (current shown in log)", () =>
        {
            var langs = Loc.AvailableLanguages();
            int next = (langs.IndexOf(Loc.CurrentLanguage) + 1) % langs.Count;
            Loc.SetLanguage(langs[next]);
            UnityEngine.Debug.Log("[Loc] Language set to '" + Loc.CurrentLanguage + "'.");
        }));

        foreach (var code in Loc.AvailableLanguages())
        {
            string captured = code;
            cheats.Add(("Language — " + captured, () => Loc.SetLanguage(captured)));
        }

        return cheats;
    }
}
