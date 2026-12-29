#if UNITY_EDITOR
using GoodCopBadCop.PhonePlay;
#endif
using System;
using System.Collections;
using System.Collections.Generic;
using GoodCopBadCop.Ambient;
using GoodCopBadCop.Effects;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;


public class DebugConsole : MonoBehaviour
{
    public bool skipMainMenu; 
    public bool skipLobby;
    public bool skipInitialShiftTransition;
    public bool cutsceneMode;

    [SerializeField] private float FastTimescale = 5f;
    private bool _isFastForwarding;

    [Tooltip("Skips the main menu, all cutscenes, and spawns the player directly in the booth with the shift switch ready. Equivalent to skipping main menu + F10.")]
    public bool skipToBoothReady;

    [Tooltip("Skips the main menu and spawns the player directly in the booth at the start of Day 1, " +
             "with Day 1 fully activated (Vlad's opening sequence fires automatically after the 7 s shutter delay).")]
    public bool skipToDay1Booth;

    [Tooltip("Skips straight to after the shift ends — triggers EndShift and auto-dismisses the report, landing in the night phase with tasks assigned.")]
    public bool skipToAfterShift;

    [Tooltip("Starts as host, creates a lobby, and begins a new shift automatically. Skips the entire main menu and lobby flow and lands you in the game with the player spawned.")]
    public bool autoStart;

    [Header("Telephone Debug")]
    [Tooltip("Index into Telephone._availableTasks to deliver when pressing F4.")]
    [SerializeField] private int _debugPhoneTaskIndex = 0;

    [Tooltip("Index into Telephone._availableTasks for the Go Hunting task. Triggered with F10.")]
    [SerializeField] private int _goHuntingPhoneTaskIndex = 1;

    [Header("Mutant Debug")]
    [Tooltip("Spawner used by O to force-spawn a guaranteed aggroed mutant.")]
    [SerializeField] private MutantSpawner _debugMutantSpawner;

    [Header("Full Mutant Debug")]
    [Tooltip("SuspectData for the Butcher. Assign in Inspector. Used by the B hack.")]
    [SerializeField] private SuspectData _butcherSuspectData;

    [Tooltip("ElectricityController scene object. Assign in Inspector. The B hack calls PowerOn() to guarantee lights are on at Day 4.")]
    [SerializeField] private ElectricityController _electricityController;

    [Header("Lineup Debug")]
    [Tooltip("SuspectData for Nona. Used by the cheat console's 'Force Nona as Next Suspect'.")]
    [SerializeField] private SuspectData _nonaSuspectData;

    [Header("Power Station Debug")]
    [Tooltip("Spawn point at the power station. Assign 'Player Spawn Pos - At Power Station' from the scene. Used by the P key and the cheat console button.")]
    [SerializeField] private Transform _powerStationSpawnPoint;

    [Tooltip("The power plant's MutantSpawner ('--- ENV_Power_station/Power Plant Mutant Spawner'). Seeded with full-mutant suspects by the 'Day 3 Power Station + Full Mutants' skip. If empty, it's found by name at runtime.")]
    [SerializeField] private MutantSpawner _powerPlantMutantSpawner;

    [Tooltip("How many suspects the 'Day 3 Power Station + Full Mutants' skip turns into full mutants and spawns at the power plant.")]
    [SerializeField, Min(1)] private int _powerPlantFullMutantCount = 6;

    [Header("Lamp Day Debug")]
    [Tooltip("Where the 'Day 5 — Lamp Day Procession' skip places the local player. Assign the scene's 'Lamp day pos skip'. If empty, it's found by name at runtime.")]
    [SerializeField] private Transform _lampDayProcessionSpawnPoint;

    [Header("Gate Debug")]
    [Tooltip("Start Shift Gate — forced into post-intro state by the F12 skip so interactions toggle it instead of opening the start-shift screen.")]
    [SerializeField] private GateStartShiftController _startShiftGate;

    [SerializeField] private MainMenuController _mainMenuController;
    [SerializeField] private GameObject mainMenuScreen;

    public static DebugConsole Instance;

    private DebugTask _debugTask;
    
    void Awake()
    {
        Instance = this;

        bool hideMainMenu = cutsceneMode;
#if UNITY_EDITOR
        // The "Game Start Point" editor window jumps straight into gameplay — the main menu
        // screen must never be shown, same as cutsceneMode.
        // Phone Play uses the normal boot flow without changing the saved editor start point.
        if (PhonePlayStream.IsActive)
        {
            skipMainMenu = skipLobby = skipInitialShiftTransition = cutsceneMode = false;
            skipToBoothReady = skipToDay1Booth = skipToAfterShift = autoStart = false;
            hideMainMenu = PhonePlayStream.StartPoint != DebugStartPoint.None;
        }
        else hideMainMenu |= DebugStartPointPrefs.Selected != DebugStartPoint.None;

        // The "Quick Play" window also skips straight to gameplay. Clear every serialized skip
        // flag on this runtime instance so ShiftManager/PlayerTutorialUI don't run their own
        // skip sequences on top of it (play-mode only; the scene asset is untouched).
        if (QuickPlaySession.IsActive)
        {
            hideMainMenu = true;
            skipMainMenu = skipLobby = skipInitialShiftTransition = cutsceneMode = false;
            skipToBoothReady = skipToDay1Booth = skipToAfterShift = autoStart = false;
        }
#endif

        if (hideMainMenu)
        {
            // MainMenuController.Start won't run, so the splash would never be played or
            // dismissed and its black backdrop would cover the screen. Cancel it outright.
            MainMenuSplashScreen.Suppress();

            _mainMenuController.enabled = false;
            mainMenuScreen.SetActive(false);
        }
    }
    
    private async void Start()
    {
#if UNITY_EDITOR

        // Editor-only "Good Cop Bad Cop > Quick Play" window: highest priority. Spawns the player
        // at the scene's Quick Play marker with no campaign/day activation at all.
        if (QuickPlaySession.IsActive)
        {
            StartQuickPlay();
            return;
        }

        // Editor-only override set by the "Good Cop Bad Cop > Game Start Point" window.
        // Takes priority over every other skip flag below — it bootstraps a host session
        // and jumps straight to the chosen point, skipping the main menu and lobby flow.
        var editorStartPoint = PhonePlayStream.IsActive ? PhonePlayStream.StartPoint : DebugStartPointPrefs.Selected;
        if (editorStartPoint != DebugStartPoint.None)
        {
            ApplyEditorDebugStartPoint(editorStartPoint);
            return;
        }
#endif

        if (skipToBoothReady || skipToAfterShift || autoStart || skipToDay1Booth)
        {
            if (!await LobbyManager.Instance.CreateLobby())
                return;

            GameManager.Instance.TryStartGame(true);

            if (autoStart)
                GameManager.Instance.OnGameStart += OnGameStartAutoStart;

            // Deferred skip logic runs in ShiftManager.OnNetworkSpawn once all NetworkObjects are ready.
            return;
        }

        if (skipMainMenu)
        {
            if (cutsceneMode)
            {
                UIController.Instance.ClosePlayerUI();
                return;
            }
            if (!await LobbyManager.Instance.CreateLobby())
                return;

            GameManager.Instance.TryStartGame(true);
        }
        
        if (cutsceneMode)
        {
            UIController.Instance.ClosePlayerUI();
        }
        
        if (skipLobby)
        {
            ShiftManager.Instance.StartNewShift();
        }
    }

    private void Update()
    {
        if (!GameSettings.Instance.DebugConsoleEnabled)
        {
            // Make sure we don't get stuck at fast timescale if disabled mid-hold.
            if (_isFastForwarding)
            {
                _isFastForwarding = false;
                Time.timeScale = 1f;
            }
            return;
        }

        if (Input.GetKeyDown(KeyCode.Alpha0))
        {
            GlobalHostVariables.Instance.AddMoney(1000);
        }

        // F1 — prime the timecard machine for clock-out (simulates all suspects processed).
        if (Input.GetKeyDown(KeyCode.F1))
        {
            EnableClockOut();
        }

        if (Input.GetKeyDown(KeyCode.F2))
        {
            SkipToDay(1);
        }

        // F3 — force the next suspect to spawn as a mutant intruder.
        if (Input.GetKeyDown(KeyCode.F3))
        {
            ForceNextMutantIntruder();
        }

        // F4 — trigger an incoming telephone call with the configured task index.
        if (Input.GetKeyDown(KeyCode.F4))
        {
            TriggerDebugPhoneCall();
        }

        // F10 — trigger an incoming telephone call for the Go Hunting task.
        if (Input.GetKeyDown(KeyCode.F10))
        {
            TriggerGoHuntingCall();
        }

        if (Input.GetKeyDown(KeyCode.F8))
        {
            ShiftManager.Instance.EndShift();
        }

        if (Input.GetKeyDown(KeyCode.F9))
        {
            BetweenShiftTaskManager.Instance.ForceCompleteAllTasks();
        }

        // Insert — queue the test day (Day_Test) as the destination of the next AdvanceDay call.
        if (Input.GetKeyDown(KeyCode.Insert))
        {
            ForceTestDay();
        }

        if (Input.GetKeyDown(KeyCode.F7))
        {
            ShiftManager.Instance.EndIntroCutscene();
        }

        // F5 — inject a debug task into the guidebook task list.
        if (Input.GetKeyDown(KeyCode.F5))
        {
            AddDebugTask();
        }

        // F6 — mark the injected debug task as complete.
        if (Input.GetKeyDown(KeyCode.F6))
        {
            CompleteDebugTask();
        }

        // K — kill the local player.
        if (Input.GetKeyDown(KeyCode.K))
        {
            KillLocalPlayer();
        }

        // H — deal a small hit to the local player to test the hit animation.
        if (Input.GetKeyDown(KeyCode.H))
        {
            HitLocalPlayer();
        }

        // P — spawn a fake teammate in front of you (Shift+P removes all). L — kill the nearest one.
        // Host only; see FakeTeammateTester.
        if (Input.GetKeyDown(KeyCode.P))
        {
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (shift) FakeTeammateTester.DespawnAll();
            else FakeTeammateTester.Spawn();
        }

        if (Input.GetKeyDown(KeyCode.L))
        {
            FakeTeammateTester.KillNearest();
        }

        // J — drop the local player's held item straight down (no mouse needed).
        if (Input.GetKeyDown(KeyCode.J))
        {
            DropLocalPlayerHeldItem();
        }

        // O — force-spawn a guaranteed aggroed mutant from the debug spawner.
        if (Input.GetKeyDown(KeyCode.O))
        {
            SpawnDebugAggroedMutant();
        }

        // F11 is owned by TrailerConsoleUI (gated by GameSettings.TrailerConsoleEnabled, not
        // DebugConsoleEnabled). Do not bind gameplay debug actions to F11.

        // M — make the next eligible civilian suspect use the full-mutant booth flow.
        if (Input.GetKeyDown(KeyCode.M))
        {
            ForceNextSuspectFullMutant();
        }

        // F12 is handled by CheatConsoleUI — it opens the overlay cheat menu.

        // Hold + (equals key) to run at 3x timescale; release to restore normal speed.
        // Skipped while a single-player pause owns Time.timeScale (UIController restores it on resume).
        if (UIController.Instance != null && UIController.Instance.IsGameTimeFrozen)
            return;

        if (Input.GetKey(KeyCode.Equals) && !_isFastForwarding)
        {
            _isFastForwarding = true;
            Time.timeScale = FastTimescale;
        }
        else if (!Input.GetKey(KeyCode.Equals) && _isFastForwarding)
        {
            _isFastForwarding = false;
            Time.timeScale = 1f;
        }
    }

    /// <summary>
    /// Primes the timecard machine for clock-out as if all suspects had been processed.
    /// The shift does not end until the player physically interacts with the machine.
    /// Server only — no-op on clients.
    /// </summary>
    private void EnableClockOut()
    {
        if (ShiftManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] ShiftManager not available — start the game first.");
            return;
        }

        ShiftManager.Instance.DebugEnableClockOut();
        Debug.Log("[DebugConsole] Timecard machine primed for clock-out (F1).");
    }

    /// <summary>
    /// Executes <paramref name="onReady"/> immediately if the game is already running,
    /// otherwise bootstraps a host session, explicitly spawns the local player, and defers the
    /// callback until the player is fully spawned.
    /// </summary>
    /// <remarks>
    /// This intentionally does NOT wait on <see cref="GameManager.OnGameStart"/>: that event is
    /// only ever raised by <see cref="GameManager.TransitionToLobby"/>'s lobby-transition
    /// coroutine (the normal main-menu "Play" flow calls both <c>TransitionToLobby()</c> and
    /// <c>TryStartGame()</c> together, which also plays a fade and the intro cinematic — too
    /// slow/visible for an instant debug skip). <see cref="GameManager.TryStartGame"/> alone —
    /// which is all cheat/skip flows call — never spawns a player by itself and never raises
    /// <c>OnGameStart</c>, so this spawns the local (host) player directly via
    /// <see cref="GameManager.SpawnPlayerAtLobbyServer"/> — the same per-client path
    /// <see cref="Networking.LobbyManager"/> uses for late joiners — then waits for the same
    /// signal <see cref="ShiftManager"/>'s own debug skip sequences (<c>SkipToBoothReadySequence</c>,
    /// <c>SkipToInsideBunkerSequence</c>, etc.) rely on: a live <see cref="PlayerInstance"/>/
    /// <see cref="PlayerSpawner"/> pair.
    /// </remarks>
    public async void EnsureGameStartedThen(Action onReady)
    {
        if (GameManager.Instance.HasGameStarted)
        {
            onReady();
            return;
        }

        if (!await LobbyManager.Instance.CreateLobby())
            return;

        GameManager.Instance.TryStartGame(true);

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
            GameManager.Instance.SpawnPlayerAtLobbyServer(NetworkManager.Singleton.LocalClientId);

        StartCoroutine(EnsureGameStartedThenWaitForPlayer(onReady));
    }

    private IEnumerator EnsureGameStartedThenWaitForPlayer(Action onReady)
    {
        // Also wait for CampaignManager's initial StartCampaign() (fired asynchronously by
        // GameManager.TryStartGame's StartGameClientRpc, even for the host) to have actually
        // applied Day 1 — ActiveDay is only set once ApplyDay runs. Without this, PlayerInstance/
        // PlayerSpawner can become ready BEFORE the queued StartGameClientRpc is processed, so
        // onReady() (e.g. a debug JumpToDay(2)) would run first and then get silently stomped
        // back to the save's Day 1 when StartCampaign() finally arrives — the exact bug where
        // the "Game Start Point" window's later-day options still showed "Day 1".
        yield return new WaitUntil(() =>
            PlayerInstance.Instance != null &&
            PlayerSpawner.Instance != null &&
            CampaignManager.Instance != null &&
            CampaignManager.Instance.ActiveDay != null);
        onReady();
    }

#if UNITY_EDITOR
    /// <summary>
    /// Maps a <see cref="DebugStartPoint"/> selected in the "Game Start Point" editor window
    /// to the matching cheat-console skip flow, bootstrapping a host session first via
    /// <see cref="EnsureGameStartedThen"/>. Mirrors the entries registered in
    /// <see cref="CheatConsoleUI.RegisterCheats"/> — keep both lists in sync.
    /// </summary>
    private void ApplyEditorDebugStartPoint(DebugStartPoint point)
    {
        switch (point)
        {
            case DebugStartPoint.Day1BoothStart:
                EnsureGameStartedThen(() => SkipToDay(1));
                break;
            case DebugStartPoint.FreePlayDay1NoTutorial:
                EnsureGameStartedThen(StartFreePlayDay1);
                break;
            case DebugStartPoint.Day1SoldierAlexeiCutscene:
                EnsureGameStartedThen(SkipToSoldierSlot);
                break;
            case DebugStartPoint.Day1MutantBreach:
                EnsureGameStartedThen(SkipToMutantBreach);
                break;
            case DebugStartPoint.EndOfDay1:
                EnsureGameStartedThen(SkipToEndOfDay1);
                break;
            case DebugStartPoint.Day2StartInsideBunker:
                EnsureGameStartedThen(SkipToStartOfDay2);
                break;
            case DebugStartPoint.Day2VladOutBackCutscene:
                EnsureGameStartedThen(SkipToEndOfDay2);
                break;
            case DebugStartPoint.Day2OchoBoothEncounter:
                EnsureGameStartedThen(SkipToOchoBoothEncounter);
                break;
            case DebugStartPoint.Day3StartInsideBunker:
                EnsureGameStartedThen(SkipToStartOfDay3);
                break;
            case DebugStartPoint.Day3InBoothAllSuspectsProcessed:
                EnsureGameStartedThen(SkipToDay3PostShiftBooth);
                break;
            case DebugStartPoint.Day3PowerStationFullMutants:
                EnsureGameStartedThen(SkipToPowerStationWithFullMutants);
                break;
            case DebugStartPoint.EndOfDay4BeforeMutantBreach:
                EnsureGameStartedThen(SkipToEndOfDay4);
                break;
            case DebugStartPoint.FreePlayDay4Booth:
                EnsureGameStartedThen(StartFreePlay);
                break;
            case DebugStartPoint.FreePlayDay5Booth:
                EnsureGameStartedThen(StartFreePlayDay5);
                break;
            case DebugStartPoint.Day5DuskInBooth:
                EnsureGameStartedThen(SkipToDay5DuskBooth);
                break;
            case DebugStartPoint.Day5LampDayProcession:
                EnsureGameStartedThen(SkipToDay5LampDayProcession);
                break;
            case DebugStartPoint.Day6RadioStationMission:
                UseOfflineTransportForQuickPlay();
                EnsureGameStartedThen(SkipToDay6RadioStation);
                break;
            case DebugStartPoint.Day8FarmerEvacuation:
                UseOfflineTransportForQuickPlay();
                EnsureGameStartedThen(SkipToDay8Farmer);
                break;
            case DebugStartPoint.EndOfDemo:
                EnsureGameStartedThen(SkipToEndOfDemo);
                break;
            case DebugStartPoint.CustomDay:
            {
                int day = PhonePlayStream.IsActive ? PhonePlayStream.StartDay : DebugStartPointPrefs.Day;
                DebugDayStartMode mode = PhonePlayStream.IsActive ? PhonePlayStream.StartMode : DebugStartPointPrefs.DayMode;
                Debug.Log($"[DebugConsole] Game Start Point — Day {day} ({mode}).");
                EnsureGameStartedThen(() => StartOnDay(day, mode));
                break;
            }
            case DebugStartPoint.None:
            default:
                break;
        }
    }

    /// <summary>
    /// "Quick Play" window entry: hosts an offline session (UnityTransport, no Steam lobby wait),
    /// spawns the local player at the <see cref="QuickPlaySpawnMarker"/> and hands over control.
    /// Deliberately never calls <see cref="GameManager.TryStartGame"/>, so
    /// <see cref="CampaignManager.StartCampaign"/> never runs: no day is activated and no
    /// DayActivated scripts, day pop-ups, tutorials, intro cinematic or bus cutscene play.
    /// </summary>
    private async void StartQuickPlay()
    {
        Vector3 position;
        Quaternion rotation;
        bool outside;

        QuickPlaySpawnMarker marker = QuickPlaySpawnMarker.Find();
        if (marker != null)
        {
            // Small lift so the CharacterController never starts intersecting the floor.
            position = marker.transform.position + Vector3.up * 0.05f;
            rotation = marker.SpawnRotation;
            outside = marker.SpawnOutside;
        }
        else
        {
            Transform fallback = PlayerSpawner.Instance != null ? PlayerSpawner.Instance.GetBoothSpawnPoint(0) : null;
            if (fallback == null)
            {
                Debug.LogError("[QuickPlay] No Quick Play Spawn marker and no booth spawn point — cannot spawn the player.");
                return;
            }

            Debug.LogWarning("[QuickPlay] No Quick Play Spawn marker in the scene — using the booth spawn point. " +
                             "Drag one in from Good Cop Bad Cop > Quick Play.");
            position = fallback.position;
            rotation = fallback.rotation;
            outside = false;
        }

        UseOfflineTransportForQuickPlay();

        if (!await LobbyManager.Instance.CreateLobby())
        {
            Debug.LogError("[QuickPlay] Failed to start a host session.");
            return;
        }

        GameManager.Instance.StartQuickPlayServer(position, rotation, outside);
        StartCoroutine(QuickPlayEnterGameplayRoutine());
    }

    /// <summary>Switches the NetworkManager to its UnityTransport (same as Tools > Quick Connect) so hosting is instant and works without Steam.</summary>
    private static void UseOfflineTransportForQuickPlay()
    {
        var nm = NetworkManager.Singleton;
        if (nm == null) return;

        var unityTransport = nm.GetComponent<Unity.Netcode.Transports.UTP.UnityTransport>();
        if (unityTransport == null)
        {
            Debug.LogWarning("[QuickPlay] No UnityTransport on the NetworkManager — hosting through the configured transport instead.");
            return;
        }

        unityTransport.SetConnectionData("127.0.0.1", 7777);
        nm.NetworkConfig.NetworkTransport = unityTransport;

        var facepunch = nm.GetComponent<Netcode.Transports.Facepunch.FacepunchTransport>();
        if (facepunch != null)
            facepunch.enabled = false;

        unityTransport.enabled = true;
    }

    private IEnumerator QuickPlayEnterGameplayRoutine()
    {
        const float timeout = 10f;
        float waited = 0f;
        while (PlayerInstance.Instance == null && waited < timeout)
        {
            waited += Time.unscaledDeltaTime;
            yield return null;
        }

        if (PlayerInstance.Instance == null)
        {
            Debug.LogError("[QuickPlay] Local player never spawned.");
            yield break;
        }

        // Tear down the main menu presentation (menu canvas, menu cutscene camera/music).
        _mainMenuController.TransitionToGameplay();
        _mainMenuController.StopMainMenuMusic();
        _mainMenuController.FadeOutCutsceneMusic(0f);

        // Start Shift Gates would otherwise open the start-shift screen on interact.
        foreach (GateStartShiftController gate in FindObjectsByType<GateStartShiftController>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            gate.ForceIntroComplete();

        UIController.Instance?.ShowPlayerUI();
        AudioManager.Instance?.StartAmbientAudio();

        PlayerInstance player = PlayerInstance.Instance;
        player.CanControl = true;
        player.SetCanInteract(true);
        player.SetCanMove(true);
        player.EnableReticle();

        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;

        // Restores gameplay-only scene state (vignette, breakable glass). No day logic listens to it.
        GameManager.Instance.OnGameStart?.Invoke();

        Debug.Log($"[QuickPlay] Spawned at {player.transform.position} — no day active, campaign not started.");
    }
#endif

    /// <summary>
    /// Called once by <see cref="GameManager.OnGameStart"/> after the lobby join sequence
    /// completes and the player is fully spawned. Starts the shift and unsubscribes immediately.
    /// </summary>
    private void OnGameStartAutoStart()
    {
        GameManager.Instance.OnGameStart -= OnGameStartAutoStart;
        ShiftManager.Instance.StartNewShift();
    }

    /// <summary>
    /// Queues <see cref="Day_Test"/> as the destination of the next <see cref="CampaignManager.AdvanceDay"/> call.
    /// The current shift is unaffected; the override takes effect when the shift ends and the day advances.
    /// </summary>
    private void ForceTestDay()
    {
        CampaignManager.DebugNextDayOverride = Day_Test.TestDayNumber;
        Debug.Log($"[DebugConsole] Next day advance will load Day_Test (Day {Day_Test.TestDayNumber}) — Insert.");
    }

    /// <summary>
    /// Forces the next suspect slot to spawn as a mutant intruder regardless of configured spawn chance.
    /// Takes effect when the current suspect is dismissed and the next one is queued.
    /// </summary>
    private void ForceNextMutantIntruder()
    {
        SuspectController.ForceNextSuspectMutant = true;
        Debug.Log("[DebugConsole] Next suspect will be a mutant intruder (F3).");
    }

    /// <summary>
    /// Triggers the telephone ring for the task at <see cref="_debugPhoneTaskIndex"/>.
    /// Uses the full call flow so the task is registered in the guidebook when answered.
    /// </summary>
    private void TriggerDebugPhoneCall()
    {
        if (Telephone.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] Telephone.Instance not found — is the phone spawned in the scene?");
            return;
        }

        Telephone.Instance.TriggerCallSynced(_debugPhoneTaskIndex);
        Debug.Log($"[DebugConsole] Phone call triggered for task index {_debugPhoneTaskIndex} (F4).");
    }

    /// <summary>
    /// Triggers the telephone ring that delivers the Go Hunting task when answered.
    /// Task index is configured via <see cref="_goHuntingPhoneTaskIndex"/> in the Inspector.
    /// </summary>
    private void TriggerGoHuntingCall()
    {
        if (Telephone.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] Telephone.Instance not found — is the phone spawned in the scene?");
            return;
        }

        Telephone.Instance.TriggerCallSynced(_goHuntingPhoneTaskIndex);
        Debug.Log($"[DebugConsole] Go Hunting phone call triggered (F10).");
    }

    /// <summary>
    /// Skips booth-ready setup and immediately jumps CampaignManager to the given day.
    /// Runs SkipToBoothReady first if the game is not yet in the shift, then applies
    /// the target day on top. Server-only.
    /// For any day other than Day 1, ink stamps and the folder stack are unlocked after
    /// one frame so that Day 1's tutorial locks do not carry over into later-day debug skips.
    /// </summary>
    public void SkipToDay(int targetDay)
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToDay: CampaignManager not available — start the game first.");
            return;
        }

        ShiftManager.SuppressFanfare = true;
        ShiftManager.Instance.SkipToBoothReady();
        CampaignManager.Instance.JumpToDay(targetDay);

        if (targetDay != 1)
            StartCoroutine(UnlockTutorialGatedItemsAfterDelay());
    }

    /// <summary>
    /// Waits one frame (to allow the day's DayActivated to complete), then forces all
    /// InkStamp slots and StackOfFolders instances interactable. Prevents Day 1's
    /// tutorial locks from persisting when skipping to a later day.
    /// </summary>
    private IEnumerator UnlockTutorialGatedItemsAfterDelay()
    {
        yield return null;

        foreach (var stamp in FindObjectsByType<InkStamp>(FindObjectsSortMode.None))
            stamp.SetSlotInteractable(true);

        foreach (var stack in FindObjectsByType<StackOfFolders>(FindObjectsSortMode.None))
            stack.SetInteractable(true);

        Debug.Log("[DebugConsole] Ink stamps and folder stack unlocked for non-Day-1 skip.");
    }

    /// <summary>
    /// Starts an ordinary, fully playable Day 4 shift in the booth. Day 4 has no tutorial
    /// gates or mandatory opening event, and it restores the power before the shift begins.
    /// Intended as the general-purpose sandbox entry from the F12 cheat console.
    /// </summary>
    public void StartFreePlay()
    {
        StartFreePlayOnDay(4);
    }

    /// <summary>
    /// Starts an ordinary, fully playable Day 5 shift in the booth with all stamps unlocked
    /// and the tool locker open. Mirrors StartFreePlay but targets Day 5.
    /// </summary>
    public void StartFreePlayDay5()
    {
        StartFreePlayOnDay(5);
    }

    /// <summary>
    /// Generic free play: skips to <paramref name="day"/> in the booth, then (one frame later,
    /// once the day has activated) unlocks the tool locker and starts the shift so regular
    /// suspects arrive. Used by the Day 4/Day 5 free-play entries and the "Game Start Point"
    /// window's Day Start selector.
    /// </summary>
    public void StartFreePlayOnDay(int day)
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning($"[DebugConsole] StartFreePlayOnDay({day}): CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(day);
        StartCoroutine(StartFreePlayAfterDayLoad(day));
    }

    private IEnumerator StartFreePlayAfterDayLoad(int day)
    {
        // Let CampaignManager activate the day and apply its normal setup (including power on).
        // UnlockTutorialGatedItemsAfterDelay (launched by SkipToDay) also runs this frame.
        yield return null;

        FindFirstObjectByType<ToolsLocker>()?.DebugForceUnlock();
        ShiftManager.Instance?.TryStartShift();
        Debug.Log($"[DebugConsole] Free Play Day {day} started — shift is running, tool locker unlocked, stamps interactable.");
    }

    /// <summary>
    /// Generic "start on Day N" used by the "Game Start Point" window's Day Start selector.
    /// <see cref="DebugDayStartMode.InsideBunker"/> mirrors <see cref="SkipToStartOfDay2"/>
    /// (natural start-of-day position), <see cref="DebugDayStartMode.BoothReady"/> mirrors
    /// <see cref="SkipToDay"/>, and <see cref="DebugDayStartMode.ShiftRunning"/> mirrors free play.
    /// Expects the game to already be started (call via <see cref="EnsureGameStartedThen"/>).
    /// </summary>
    public void StartOnDay(int day, DebugDayStartMode mode)
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning($"[DebugConsole] StartOnDay({day}): CampaignManager not available — start the game first.");
            return;
        }

        switch (mode)
        {
            case DebugDayStartMode.BoothReady:
                SkipToDay(day);
                break;
            case DebugDayStartMode.ShiftRunning:
                StartFreePlayOnDay(day);
                break;
            case DebugDayStartMode.InsideBunker:
            default:
                CampaignManager.Instance.JumpToDay(day);
                ShiftManager.Instance.SkipToInsideBunker();
                if (day != 1)
                    StartCoroutine(UnlockTutorialGatedItemsAfterDelay());
                break;
        }

        // Direct playtest starts skip the earnings from the first four shifts.
        if (day == 5 && GlobalHostVariables.Instance && GlobalHostVariables.Instance.IsServer)
            GlobalHostVariables.Instance.SetMoney(100);
    }

    /// <summary>
    /// Starts a fully playable Day 1 shift with no tutorials, no Alexei cutscene, and
    /// no scripted opening sequence. All tutorial-gated items are unlocked up-front and
    /// regular suspects arrive through the normal queue.
    /// </summary>
    public void StartFreePlayDay1()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] StartFreePlayDay1: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(1);
        StartCoroutine(StartFreePlayDay1AfterDelay());
    }

    private IEnumerator StartFreePlayDay1AfterDelay()
    {
        // Wait one frame for Day_01 to activate and subscribe its events.
        yield return null;

        if (Day_01.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] StartFreePlayDay1: Day_01.Instance not found after SkipToDay(1).");
            yield break;
        }

        // Force the gate into post-intro state so interactions toggle it correctly.
        _startShiftGate?.ForceIntroComplete();

        // Bypass opening sequence, clear Alexei intercept, unlock tutorial-gated items.
        Day_01.Instance.DebugFreePlaySetup();

        // SkipToDay(1) does not call UnlockInkStampsAfterDelay — do it explicitly here.
        foreach (var stamp in FindObjectsByType<InkStamp>(FindObjectsSortMode.None))
            stamp.SetSlotInteractable(true);

        FindFirstObjectByType<ToolsLocker>()?.DebugForceUnlock();
        ShiftManager.Instance?.TryStartShift();

        Debug.Log("[DebugConsole] Free Play Day 1 started — all tutorial gates bypassed, regular suspects will arrive.");
    }

    /// <summary>Adds a one-off DebugTask to TaskRegistry for task testing.</summary>
    private void AddDebugTask()
    {
        if (TaskRegistry.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] TaskRegistry not available.");
            return;
        }

        if (_debugTask == null)
            _debugTask = gameObject.AddComponent<DebugTask>();

        TaskRegistry.Instance.AddThreat(_debugTask);
        Debug.Log("[DebugConsole] Debug task added to registry (F6 to complete).");
    }

    /// <summary>Marks the injected DebugTask as complete.</summary>
    private void CompleteDebugTask()
    {
        if (_debugTask == null)
        {
            Debug.LogWarning("[DebugConsole] No debug task to complete — press F5 first.");
            return;
        }

        _debugTask.Complete();
    }

    /// <summary>Deals a small amount of damage to the local player to test the hit animation.</summary>
    private void HitLocalPlayer()
    {
        if (PlayerInstance.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] PlayerInstance.Instance not found.");
            return;
        }

        if (PlayerInstance.Instance.PlayerHealth == null)
        {
            Debug.LogWarning("[DebugConsole] Local player does not have a PlayerHealth component.");
            return;
        }

        const float DebugHitDamage = 10f;
        PlayerInstance.Instance.PlayerHealth.TakeDamage(DebugHitDamage, EffectKeys.DefaultPlayerDamage);
        Debug.Log($"[DebugConsole] Local player hit for {DebugHitDamage} damage (H).");
    }

    /// <summary>
    /// Drops the local player's held item where it is and lets it fall with real physics.
    /// Reuses the throw release path (<see cref="PlayerPickupController.ReleaseHeldObjectForThrow"/>
    /// + <see cref="PickableObject.ThrowServerRpc"/>) with zero velocity. A normal drop leaves the
    /// item kinematic at the given pose, so dropping from the hand would leave it floating.
    /// Ignores <c>canBeThrown</c> on purpose, since this is a debug tool.
    /// </summary>
    private void DropLocalPlayerHeldItem()
    {
        PlayerPickupController pickup = PlayerInstance.Instance != null
            ? PlayerInstance.Instance.PlayerPickupController
            : null;

        if (pickup == null || !pickup.IsHoldingObject)
        {
            Debug.Log("[DebugConsole] Nothing held to drop (J).");
            return;
        }

        pickup.GetComponent<ThrowController>()?.CancelCharge();

        PickableObject released = pickup.ReleaseHeldObjectForThrow();
        if (released == null) return;

        released.ThrowServerRpc(released.transform.position, Vector3.zero);
        Debug.Log($"[DebugConsole] Dropped held item '{released.name}' (J).");
    }

    /// <summary>Kills the local player for testing death and spectating.</summary>
    private void KillLocalPlayer()
    {
        if (PlayerInstance.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] PlayerInstance.Instance not found.");
            return;
        }

        if (PlayerInstance.Instance.PlayerHealth == null)
        {
            Debug.LogWarning("[DebugConsole] Local player does not have a PlayerHealth component.");
            return;
        }

        PlayerInstance.Instance.PlayerHealth.TakeDamage(999f, EffectKeys.PlayerDeath);
        Debug.Log("[DebugConsole] Local player killed (K).");
    }

    /// <summary>
    /// Skips to Day 1 in the booth with the shift started and the next suspect slot
    /// intercepted to spawn the soldier, triggering the Alexei cutscene sequence.
    /// The soldier arrives after a short delay once the shift is running.
    /// </summary>
    public void SkipToSoldierSlot()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToSoldierSlot: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(1);
        StartCoroutine(SkipToSoldierSlotAfterDelay());
    }

    private IEnumerator SkipToSoldierSlotAfterDelay()
    {
        // Wait one frame for Day_01 to activate and subscribe its events.
        yield return null;

        if (Day_01.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToSoldierSlot: Day_01.Instance not found after SkipToDay(1).");
            yield break;
        }

        // Put the gate in post-intro state so interactions toggle it correctly.
        _startShiftGate?.ForceIntroComplete();

        // Set up booth state (shutter open/locked, lever) and arm the soldier intercept on the
        // next suspect slot. Unlike SkipToEndOfDay1, we intentionally leave the intercept set
        // so the soldier actually spawns.
        Day_01.Instance.DebugSkipToSoldierSlot();

        // Short first-arrival window so the soldier appears a couple of seconds after loading in.
        const float SoldierArrivalDelay = 2f;
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(SoldierArrivalDelay, SoldierArrivalDelay);
        ShiftManager.Instance?.TryStartShift();

        Debug.Log("[DebugConsole] Skipped to soldier slot — soldier will arrive in ~2 s.");
    }

    /// <summary>
    /// Skips to Day 1 and jumps straight to the scripted first mutant breach — bypasses Vlad,
    /// the soldier, and the trash/graffiti tutorials entirely, starts the shift with no suspects
    /// due to arrive, and triggers the breach directly once the shift-start callbacks (door
    /// lock, breach-gate registration) have settled.
    /// </summary>
    public void SkipToMutantBreach()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToMutantBreach: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(1);
        StartCoroutine(SkipToMutantBreachAfterDelay());
    }

    private IEnumerator SkipToMutantBreachAfterDelay()
    {
        // Wait one frame for Day_01 to activate and subscribe its events.
        yield return null;

        if (Day_01.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToMutantBreach: Day_01.Instance not found after SkipToDay(1).");
            yield break;
        }

        // Ensure the gate is in post-intro state so interactions toggle it correctly.
        _startShiftGate?.ForceIntroComplete();

        // Suppress the opening sequence — no suspects will spawn on this skip path.
        Day_01.Instance.DebugSkipToMutantBreach();

        // Start the shift so shiftStarted = true and RegisterMutantBreachGate runs. Use a large
        // first-arrival interval so no suspect can arrive before/during the breach.
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(9999f, 9999f);
        ShiftManager.Instance?.TryStartShift();

        // Mirrors SkipToEndOfDay1AfterDelay: wait past ShiftManager's own shift-start door lock
        // window before doing anything else, so nothing clobbers it afterward.
        yield return new WaitForSeconds(3.5f);

        Day_01.Instance.DebugTriggerFirstBreach();

        Debug.Log("[DebugConsole] Skipped to Day 1 — first mutant breach triggered.");
    }

    /// <summary>
    /// Skips to Day 1 in the booth with the shift already started, the booth door unlocked and
    /// opened, and the end-of-shift trash and graffiti tutorial tasks triggered — mirroring both
    /// <see cref="AlexeiController.TriggerEndOfShiftSetup"/> and the
    /// <see cref="TutorialTaskSync.BroadcastTrashTaskReadyServer"/> call Day_01 makes right after
    /// it, the same production code path used after the real Alexei sequence. No suspects will
    /// arrive. The timecard machine only primes for clock-out once the player actually finishes
    /// both tutorial tasks.
    /// </summary>
    public void SkipToEndOfDay1()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay1: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(1);
        StartCoroutine(SkipToEndOfDay1AfterDelay());
    }

    private IEnumerator SkipToEndOfDay1AfterDelay()
    {
        // Wait one frame for Day_01 to activate and subscribe its events.
        yield return null;

        if (Day_01.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay1: Day_01.Instance not found after SkipToDay(1).");
            yield break;
        }

        // Ensure the gate is in post-intro state so interactions toggle it correctly.
        _startShiftGate?.ForceIntroComplete();

        // Suppress Day1OpeningSequence (Vlad / civilians / quarantine suspect) and open the shutter and lever.
        // This sets _debugSkipActive on Day_01 so OnDayStarted skips the opening coroutine.
        Day_01.Instance.DebugSkipToSoldierSlot();

        // Clear the soldier intercept — no suspects are running in this skip.
        SuspectController.InterceptNextSuspectSpawn = null;

        // Start the shift so shiftStarted = true (prevents bed from being usable before clock-out).
        // Use a large first-arrival interval so no suspect can arrive before the player clocks out.
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(9999f, 9999f);
        ShiftManager.Instance?.TryStartShift();

        // TryStartShift's OpenWindowSequence coroutine locks the booth door on its own (via
        // ShiftManager.OnDoorLock) ~3 s after the shift starts, whenever the active day has
        // IsDoorLockedForShift set — Day 1 does. That lock fires on a delay independent of us,
        // so if we called TriggerEndOfShiftSetup() right away (as before), its unlock would be
        // immediately clobbered a few seconds later when OpenWindowSequence's own lock finally
        // fires, leaving the booth door locked instead of open. Wait past that window first so
        // the natural shift-start lock happens and settles before we unlock for end-of-shift.
        yield return new WaitForSeconds(3.5f);

        // Run the real end-of-shift setup: unlocks/opens the booth door, triggers the trash and
        // graffiti tasks (highlighting trash items), and marks suspects complete so the
        // timecard machine primes once both tasks are actually finished.
        if (AlexeiController.Instance != null)
            AlexeiController.Instance.TriggerEndOfShiftSetup();
        else
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay1: AlexeiController.Instance not found — door and tasks not triggered.");

        // Mirror Day_01's post-Alexei-dialogue callback: broadcast to all clients that the trash
        // task is ready. Day_01.OnTrashTaskReadySync is what actually adds the "throw away trash"
        // and "clean graffiti" tutorial objectives and shows the Checkpoint Integrity tutorial overlay
        // screen — TriggerEndOfShiftSetup alone only spawns/highlights the trash items and
        // registers the tasks, it does not show the tutorials themselves.
        TutorialTaskSync.Instance?.BroadcastTrashTaskReadyServer();

        Debug.Log("[DebugConsole] Skipped to end of Day 1 — booth door opened, trash and graffiti tutorials triggered.");
    }
    /// <summary>
    /// Skips straight to the start of Day 2 with the player positioned inside the bunker,
    /// matching the natural end-of-InBetweenShiftSequence spawn before the player walks out
    /// to begin their shift. JumpToDay is called first so the day NetworkVariable propagates
    /// to all clients before PlayShiftStartFanfare fires (mirrors the SkipToStartOfDay3 /
    /// SkipToOutsideBunker pattern). Routed through <see cref="EnsureGameStartedThen"/> so
    /// calling this cold from the main menu (no host/session running yet — the scene's
    /// persistent NetworkObjects like TakeOutTrashTask/FenceRepairTask haven't
    /// finished spawning) waits for the game to fully start before jumping. Without this,
    /// JumpToDay's DayActivated call can run each task's TriggerTask() before its NetworkObject
    /// has spawned, which silently no-ops on the IsServer guard and leaves every objective
    /// missing. If the game is already running (e.g. jumping here right after a previous day's
    /// skip), EnsureGameStartedThen runs the jump immediately with no extra delay.
    /// </summary>
    public void SkipToStartOfDay2()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToStartOfDay2: CampaignManager not available — start the game first.");
            return;
        }

        EnsureGameStartedThen(() =>
        {
            CampaignManager.Instance.JumpToDay(2);
            ShiftManager.Instance.SkipToInsideBunker();
        });
    }

    /// <summary>
    /// Skips to Day 2 in the booth with the opening Vlad sequence suppressed and every suspect
    /// for the day marked processed, dropping the player straight into the post-shift Vlad
    /// out-back sequence — matching the point at which a normal playthrough would have Vlad
    /// walk out to the gate, unlock it with the Give gesture, and hand off into the Follow The
    /// Trail task.
    /// </summary>
    public void SkipToEndOfDay2()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay2: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(2);
        StartCoroutine(SkipToEndOfDay2AfterDelay());
    }

    private IEnumerator SkipToEndOfDay2AfterDelay()
    {
        // Wait one frame for Day_02 to activate and subscribe its events.
        yield return null;

        if (Day_02.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay2: Day_02.Instance not found after SkipToDay(2).");
            yield break;
        }

        // Put the start-shift gate in post-intro state so interactions toggle it correctly.
        _startShiftGate?.ForceIntroComplete();

        // Suppress the opening Vlad sequence and unlock the tool locker.
        Day_02.Instance.DebugSkipOpening();

        // Start the shift with a huge first-arrival window — no suspects will arrive, so the
        // normal "last suspect processed" path (SetNextSuspectReady exhausting the lineup) will
        // never fire on its own.
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(9999f, 9999f);
        ShiftManager.Instance?.TryStartShift();

        // Wait two frames for the shift ClientRpc and shiftStarted NetworkVariable to propagate.
        yield return null;
        yield return null;

        // Mark every suspect for the day as processed. This is the same "Dusk" entry point the
        // real lineup uses once the last suspect is booked — it fires
        // ShiftManager.OnLastSuspectProcessed, which Day_02.OnAllSuspectsProcessed_Day2 listens
        // for to register and immediately trigger its IDailyTask (PostShiftSetupSequence):
        // megaphone bark → Vlad walks out back → gate unlock → Follow The Trail task starts.
        // EndShift() alone does NOT do this — Day_02 no longer starts the Vlad sequence on
        // clock-out, only on all-suspects-processed.
        ShiftManager.Instance?.MarkSuspectsComplete();

        Debug.Log("[DebugConsole] Skipped to end of Day 2 — all suspects marked processed, post-shift Vlad sequence starting.");
    }

    /// <summary>
    /// Skips to Day 2 with the opening Vlad sequence suppressed, arms Ocho's booth encounter
    /// (fake ID, antagonizing dialogue, verdict rejection, blackout) as the very next suspect,
    /// and auto-summons him a couple of seconds after the shift starts — bypassing the switch
    /// button entirely.
    /// </summary>
    public void SkipToOchoBoothEncounter()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToOchoBoothEncounter: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(2);
        StartCoroutine(SkipToOchoBoothEncounterAfterDelay());
    }

    private IEnumerator SkipToOchoBoothEncounterAfterDelay()
    {
        // Wait one frame for Day_02 to activate and subscribe its events.
        yield return null;

        if (Day_02.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToOchoBoothEncounter: Day_02.Instance not found after SkipToDay(2).");
            yield break;
        }

        _startShiftGate?.ForceIntroComplete();

        // Suppress the opening Vlad sequence (tool locker unlock etc.) and arm/auto-summon Ocho.
        Day_02.Instance.DebugSkipOpening();
        Day_02.Instance.DebugSkipToOchoBoothEncounter();

        const float OchoArrivalDelay = 2f;
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(OchoArrivalDelay, OchoArrivalDelay);
        ShiftManager.Instance?.TryStartShift();

        Debug.Log("[DebugConsole] Skipped to Ocho booth encounter — he will arrive in ~2 s.");
    }

    /// <summary>
    /// Skips to Day 4 in the booth, immediately marks every suspect for the day as processed
    /// (bypassing the normal lineup), then force-triggers Day 4's breach (the Ocho finale breach)
    /// right away instead of waiting for <see cref="MutantBreachManager"/>'s normal random
    /// scheduling delay — we're only skipping the suspect-processing grind, not the breach itself.
    /// </summary>
    public void SkipToEndOfDay4()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay4: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(4);
        StartCoroutine(SkipToEndOfDay4AfterDelay());
    }

    private IEnumerator SkipToEndOfDay4AfterDelay()
    {
        // Wait one frame for Day_04 to activate and subscribe its events.
        yield return null;

        if (Day_04.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay4: Day_04.Instance not found after SkipToDay(4).");
            yield break;
        }

        // Put the start-shift gate in post-intro state so interactions toggle it correctly.
        _startShiftGate?.ForceIntroComplete();

        // Start the shift with a huge first-arrival window — no suspects will arrive, so the
        // normal "last suspect processed" path (SetNextSuspectReady exhausting the lineup) will
        // never fire on its own.
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(9999f, 9999f);
        ShiftManager.Instance?.TryStartShift();

        // Wait two frames for the shift ClientRpc and shiftStarted NetworkVariable to propagate.
        yield return null;
        yield return null;

        // Mark every suspect for the day as processed — this is "Dusk": it fires
        // ShiftManager.OnLastSuspectProcessed and triggers the active day's (empty) PostShiftTasks,
        // which resolves immediately and fires OnPostShiftTasksComplete. MutantBreachManager picks
        // that up and starts its normal random-delay schedule for Day 4's breach.
        ShiftManager.Instance?.MarkSuspectsComplete();

        // We're only skipping the suspect-processing grind, not the breach itself — force it to
        // fire right away instead of waiting out MutantBreachManager's normal scheduling delay.
        // DebugForceTriggerBreach/TriggerBreach cancels that pending schedule and runs immediately,
        // so this is safe to call the same frame MarkSuspectsComplete kicks the schedule off.
        yield return null;

        DayBase activeDay = CampaignManager.Instance.ActiveDay;
        MutantBreachData dayBreachData = (activeDay != null && activeDay.PossibleBreaches != null && activeDay.PossibleBreaches.Length > 0)
            ? activeDay.PossibleBreaches[0]
            : null;

        if (dayBreachData != null)
        {
            MutantBreachManager.Instance?.DebugForceTriggerBreach(dayBreachData);
            Debug.Log($"[DebugConsole] Skipped to end of Day 4 — all suspects marked processed, '{dayBreachData.breachName}' breach triggered immediately.");
        }
        else
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDay4: Day 4 has no PossibleBreaches configured — breach not triggered.");
        }
    }

    /// <summary>
    /// Skips to Day 3 with the player standing inside the booth and every suspect for the
    /// day already marked processed — matching the moment right after a normal playthrough
    /// would have booked the last Day 3 suspect and the shift flipped to PostShift (Dusk).
    /// Mirrors <see cref="SkipToEndOfDay2"/>/<see cref="SkipToEndOfDay4"/>, but uses
    /// <see cref="SkipToDay"/> (which calls <see cref="ShiftManager.SkipToBoothReady"/>) instead
    /// of <see cref="ShiftManager.SkipToInsideBunker"/>, since the target here is "in the booth",
    /// not "at the start of the day inside the bunker".
    /// </summary>
    public void SkipToDay3PostShiftBooth()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToDay3PostShiftBooth: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(3);
        StartCoroutine(SkipToDay3PostShiftBoothAfterDelay());
    }

    private IEnumerator SkipToDay3PostShiftBoothAfterDelay()
    {
        // Wait one frame for Day_03 to activate and subscribe its events.
        yield return null;

        if (Day_03.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToDay3PostShiftBooth: Day_03.Instance not found after SkipToDay(3).");
            yield break;
        }

        // Put the start-shift gate in post-intro state so interactions toggle it correctly.
        _startShiftGate?.ForceIntroComplete();

        // Start the shift with a huge first-arrival window — no suspects will arrive, so the
        // normal "last suspect processed" path (SetNextSuspectReady exhausting the lineup) will
        // never fire on its own.
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(9999f, 9999f);
        ShiftManager.Instance?.TryStartShift();

        // Wait two frames for the shift ClientRpc and shiftStarted NetworkVariable to propagate.
        yield return null;
        yield return null;

        // Mark every suspect for the day as processed. This fires ShiftManager.OnLastSuspectProcessed,
        // flips CurrentPhase to PostShift, saves the dusk checkpoint, and triggers Day 3's
        // post-shift tasks (fuse box power outage etc.) — the same "Dusk" entry point the real
        // lineup uses once the last suspect is booked.
        ShiftManager.Instance?.MarkSuspectsComplete();

        Debug.Log("[DebugConsole] Skipped to Day 3 — player in booth, all suspects marked processed (post-shift/Dusk).");
    }

    /// <summary>
    /// Skips to Day 5 at Dusk with the player in the booth: every suspect is marked processed,
    /// which fires <see cref="ShiftManager.OnLastSuspectProcessed"/> exactly like live play, so
    /// <see cref="Day_05"/> spawns the Lamp Day procession and HQ's call rings. Everything a
    /// Day 5 player would have access to is unlocked: booth door and every other door, the
    /// exterior gates and their padlocks, the Start Shift Gate, the tool locker, stamps and folders.
    /// Mirrors <see cref="SkipToDay3PostShiftBooth"/>. The Day 5 morning beats (bunker megaphone
    /// announcement, cult gate disturbance) and the "Process residents" task are suppressed.
    /// </summary>
    public void SkipToDay5DuskBooth() => SkipToDay5Dusk(atLampDayProcession: false);

    /// <summary>
    /// Same Dusk setup as <see cref="SkipToDay5DuskBooth"/>, but HQ's call and the gate key are
    /// skipped — the procession is left gathered at the start of its path (talk to a villager
    /// to start the march) — and the local player is placed at
    /// <see cref="_lampDayProcessionSpawnPoint"/> ("Lamp day pos skip", by the bridge).
    /// </summary>
    public void SkipToDay5LampDayProcession() => SkipToDay5Dusk(atLampDayProcession: true);

    private void SkipToDay5Dusk(bool atLampDayProcession)
    {
        string label = atLampDayProcession ? nameof(SkipToDay5LampDayProcession) : nameof(SkipToDay5DuskBooth);
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning($"[DebugConsole] {label}: CampaignManager not available — start the game first.");
            return;
        }

        SkipToDay(5);

        // SkipToBoothReady raises OnDayStart at the end of THIS frame, so the morning beats must be
        // suppressed now — the one-frame-delayed coroutine below would already be too late.
        Day_05 day5 = CampaignManager.Instance.GetDay<Day_05>();
        if (day5 != null)
            day5.DebugSkipMorningEvents();
        else
            Debug.LogWarning($"[DebugConsole] {label}: Day_05 not found — morning announcement/cult gate not suppressed.");

        StartCoroutine(SkipToDay5DuskAfterDelay(atLampDayProcession, label));
    }

    private IEnumerator SkipToDay5DuskAfterDelay(bool atLampDayProcession, string label)
    {
        // Wait one frame for Day_05 to activate and subscribe to OnLastSuspectProcessed.
        yield return null;

        if (Day_05.Instance == null)
        {
            Debug.LogWarning($"[DebugConsole] {label}: Day_05.Instance not found after SkipToDay(5).");
            yield break;
        }

        _startShiftGate?.ForceIntroComplete();

        // No suspects will arrive, so the lineup can never exhaust on its own — and the
        // "Process residents" row would otherwise sit in the HUD at 0/N for the whole Dusk.
        ProcessResidentsTask.SuppressNextShiftStart = true;
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(9999f, 9999f);
        ShiftManager.Instance?.TryStartShift();

        // Let the shift ClientRpc and shiftStarted NetworkVariable propagate.
        yield return null;
        yield return null;

        // Dusk: OnLastSuspectProcessed → Day_05 starts the procession + HQ call.
        ShiftManager.Instance?.MarkSuspectsComplete();
        UnlockEverythingForDebugSkip(5);

        if (atLampDayProcession)
        {
            LampDayEvent.Instance?.DebugSkipToGathering();
            TeleportLocalPlayerToLampDayProcession();
        }

        // The shift-start sequence can still lock "lock during shift" doors ~3 s after
        // TryStartShift; re-apply once it has finished.
        yield return new WaitForSeconds(4f);
        UnlockEverythingForDebugSkip(5);

        Debug.Log(atLampDayProcession
            ? "[DebugConsole] Skipped to Day 5 Lamp Day — procession gathered at the bridge, player at 'Lamp day pos skip', doors/gates unlocked."
            : "[DebugConsole] Skipped to Day 5 Dusk — player in booth, all suspects processed, doors/gates/locker unlocked, Lamp Day procession started.");
    }

    private void TeleportLocalPlayerToLampDayProcession()
    {
        Transform point = _lampDayProcessionSpawnPoint;
        if (point == null)
        {
            GameObject found = GameObject.Find("Lamp day pos skip");
            if (found != null) point = found.transform;
        }

        if (point == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToDay5LampDayProcession: no spawn point — assign _lampDayProcessionSpawnPoint ('Lamp day pos skip').");
            return;
        }

        if (PlayerInstance.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToDay5LampDayProcession: PlayerInstance.Instance not found.");
            return;
        }

        PlayerInstance.Instance.SetPosition(point);
        PlayerInstance.Instance.SetIsOutside(true);
    }

    public void SkipToDay6RadioStation()
    {
        var shift = ShiftManager.Instance;
        if (!shift || !shift.IsServer || !CampaignManager.Instance) return;
        if (shift.Broadcast.Visiting || shift.Broadcast.Investigated)
        {
            Debug.LogWarning("[DebugConsole] Radio mission already started or completed in this session.");
            return;
        }

        SkipToDuskMission(Day_06.RepairDay);
    }

    public void SkipToDay8Farmer()
    {
        var shift = ShiftManager.Instance;
        if (!shift || !shift.IsServer || !CampaignManager.Instance) return;
        if (SaveDataManager.Instance?.ActiveSlot is { FarmerDecision: not FarmerDecision.Undecided })
        {
            Debug.LogWarning("[DebugConsole] The farmer's evacuation order is already resolved on this save.");
            return;
        }
        SkipToDuskMission(8);
    }

    private void SkipToDuskMission(int day)
    {
        // Booth setup resets the lineup and pending tasks before raising OnDayStart.
        var shift = ShiftManager.Instance;
        shift.OnDayStart -= StartMissionAtDusk;
        shift.OnDayStart += StartMissionAtDusk;
        SkipToDay(day);
    }

    private void StartMissionAtDusk()
    {
        var shift = ShiftManager.Instance;
        shift.OnDayStart -= StartMissionAtDusk;
        var day = CampaignManager.Instance.ActiveDay;
        if (day is Day_06 or Day_08) StartCoroutine(EnterDuskMission(shift, day));
    }

    private IEnumerator EnterDuskMission(ShiftManager shift, DayBase day)
    {
        // Finish day-start callbacks before firing the normal last-suspect event.
        yield return null;
        if (!shift || !shift.IsServer || CampaignManager.Instance.ActiveDay != day) yield break;
        _startShiftGate?.ForceIntroComplete();
        FindFirstObjectByType<ToolsLocker>()?.DebugForceUnlock();
        ShiftManager.NextSuspectReadyForBell = false;
        shift.OnDoorUnlock?.Invoke();
        if (day is Day_08) FindFirstObjectByType<TimecardMachine>()?.Reset();
        shift.MarkSuspectsComplete();

        if (day is not Day_08) yield break;
        var farmer = FarmerEvacuation.Instance;
        var player = PlayerInstance.Instance;
        if (!farmer || farmer.Status != FarmStatus.AwaitingOrder || !player)
        {
            Debug.LogWarning("[DebugConsole] Farmer evacuation did not start at dusk.");
            yield break;
        }

        // Use the farmer's actual barn position so moving the encounter moves this start too.
        var spawn = new GameObject("Farm debug start").transform;
        spawn.SetPositionAndRotation(farmer.transform.position + farmer.transform.forward * 3f + Vector3.up * .16f,
            Quaternion.LookRotation(-farmer.transform.forward));
        player.SetPosition(spawn);
        player.SetIsOutside(true);
        Destroy(spawn.gameObject);
    }

    /// <summary>
    /// Server-only debug helper: unlocks every door, exterior gate, day-gated padlock, the tool
    /// locker, ink stamps and folder stacks, and flips every Start Shift Gate to post-intro.
    /// </summary>
    private void UnlockEverythingForDebugSkip(int day)
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        ShiftManager.Instance?.OnDoorUnlock?.Invoke();

        foreach (DoorController door in FindObjectsByType<DoorController>(FindObjectsSortMode.None))
        {
            door.SetInteractionBlocked(false);
            if (door.IsLocked) door.Unlock();
        }

        foreach (LockController padlock in FindObjectsByType<LockController>(FindObjectsSortMode.None))
            padlock.TryAutoUnlockForDay(day);

        foreach (GateController gate in FindObjectsByType<GateController>(FindObjectsSortMode.None))
            gate.Unlock();

        foreach (GateStartShiftController startGate in FindObjectsByType<GateStartShiftController>(FindObjectsSortMode.None))
            startGate.ForceIntroComplete();

        FindFirstObjectByType<ToolsLocker>()?.DebugForceUnlock();

        foreach (InkStamp stamp in FindObjectsByType<InkStamp>(FindObjectsSortMode.None))
            stamp.SetSlotInteractable(true);

        foreach (StackOfFolders stack in FindObjectsByType<StackOfFolders>(FindObjectsSortMode.None))
            stack.SetInteractable(true);
    }

    /// <summary>
    /// Skips to the start of Day 3 with the player positioned inside the bunker with the
    /// door closed, matching the natural end-of-InBetweenShiftSequence spawn before the
    /// player walks out to begin their shift (mirrors <see cref="SkipToStartOfDay2"/>).
    /// JumpToDay is called first so the day NetworkVariable propagates to all clients
    /// before PlayShiftStartFanfare fires — this ensures the correct sky colour and
    /// Day 3 title card are shown (mirrors the SkipToDay / SkipToBoothReady pattern).
    /// Using SkipToOutsideBunker here (teleporting the player straight past the door)
    /// would skip the natural walk-out through the bunker door (BunkerDoorController's
    /// OnDoorOpened event never fires unless the player actually opens the door
    /// themselves after spawning inside).
    ///
    /// Routed through <see cref="EnsureGameStartedThen"/> — same reasoning as
    /// <see cref="SkipToStartOfDay2"/>: calling this cold from the main menu, before the
    /// scene's persistent NetworkObjects (TakeOutTrashTask/CleanBloodTask/FenceRepairTask)
    /// have finished spawning, made JumpToDay's DayActivated call trigger each task before
    /// its NetworkObject was ready, silently no-oping on the IsServer guard and leaving every
    /// yard-cleanup objective (and clock-in) missing. Jumping through Day 2 first "worked"
    /// only because it gave the NetworkObjects time to finish spawning before Day 3 was
    /// triggered — not because Day 3 needed Day 2 at all.
    /// </summary>
    public void SkipToStartOfDay3()
    {
        if (CampaignManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToStartOfDay3: CampaignManager not available — start the game first.");
            return;
        }

        EnsureGameStartedThen(() =>
        {
            CampaignManager.Instance.JumpToDay(3);
            ShiftManager.Instance.SkipToInsideBunker();
        });
    }

    /// bypassing normal character spawning and playing the mocking sequence directly.
    /// Useful for testing the soldier event without running through all preceding suspects.
    /// </summary>
    private void ForceAlexeiSequenceOnNextSuspect()
    {
        if (SoldierMockingController.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SoldierMockingController.Instance not found — is the soldier event object in the scene?");
            return;
        }

        SuspectController.ArmDay1OnlyIntercept(() => SoldierMockingController.Instance.BeginSequence());
        Debug.Log("[DebugConsole] Soldier mocking event will intercept the next Day 1 suspect spawn slot.");
    }

    public void ForceNextSuspectBribe()
    {
        var booth = SuspectController.Instance;
        if (booth == null || !booth.IsServer)
        {
            Debug.LogWarning("[DebugConsole] Run Force Next Suspect Bribe on the host.");
            return;
        }

        booth.ForceNextBribe();
        Debug.Log("[DebugConsole] The next eligible suspect to hand over documents will offer a bribe.");
    }

    /// <summary>
    /// Arms the existing one-shot full-mutant override for the next regular or doppelganger
    /// suspect spawned by the host. The lineup, infection records, and day progression are left
    /// unchanged; this is intentionally a visual/encounter-flow debug override only.
    /// Mutant-intruder and scripted-intercept slots do not use SuspectCharacter's full-mutant
    /// booth flow, so the override remains armed until the next eligible civilian spawn.
    /// </summary>
    public void ForceNextSuspectFullMutant()
    {
        if (ShiftManager.Instance == null || !ShiftManager.Instance.IsServer)
        {
            Debug.LogWarning("[DebugConsole] ForceNextSuspectFullMutant: run this cheat on the host after the shift has started.");
            return;
        }

        SuspectController.ForceNextSuspectAsFullMutant = true;
        Debug.Log("[DebugConsole] Next eligible civilian suspect is armed to spawn as a full mutant (M).");
    }

    /// <summary>
    /// Arms <see cref="SuspectController.ForceNextSuspectData"/> with Nona, so the next lineup
    /// slot to spawn is overwritten with her (whoever held it moves to her later slot if she was
    /// already in today's lineup, otherwise they're dropped). Host-only, like the other lineup cheats.
    /// </summary>
    public void ForceNonaNext()
    {
        if (_nonaSuspectData == null)
        {
            Debug.LogWarning("[DebugConsole] ForceNonaNext: _nonaSuspectData not assigned in the Inspector.");
            return;
        }

        ForceSuspectNext(_nonaSuspectData);
    }

    /// <summary>
    /// Arms <see cref="SuspectController.ForceNextSuspectData"/> with any suspect, so the next
    /// lineup slot to spawn is overwritten with them (see <see cref="DailySuspectManager.ForceSuspectIntoSlot"/>).
    /// Scripted intercepts (Vlad, the Soldier, Ocho) still take priority. Pass null to disarm. Host-only.
    /// </summary>
    public void ForceSuspectNext(SuspectData suspect)
    {
        if (ShiftManager.Instance == null || !ShiftManager.Instance.IsServer)
        {
            Debug.LogWarning("[DebugConsole] ForceSuspectNext: run this cheat on the host.");
            return;
        }

        SuspectController.ForceNextSuspectData = suspect;
        Debug.Log(suspect != null
            ? $"[DebugConsole] '{GetSuspectLabel(suspect)}' will overwrite the next lineup slot."
            : "[DebugConsole] Forced next suspect cleared.");
    }

    /// <summary>
    /// Every suspect the "Force Next Suspect" picker can choose: the current lineup pool, every
    /// day's guaranteed suspects, plus the Inspector-assigned Nona/Butcher. De-duplicated, sorted by name.
    /// </summary>
    public List<SuspectData> GetForceableSuspects()
    {
        var set = new HashSet<SuspectData>();

        var pool = DailySuspectManager.Instance != null ? DailySuspectManager.Instance.AllSuspects : null;
        if (pool != null && pool.suspects != null)
            foreach (var s in pool.suspects)
                if (s != null) set.Add(s);

        foreach (var day in FindObjectsByType<DayBase>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (day.GuaranteedSuspects != null)
                foreach (var s in day.GuaranteedSuspects)
                    if (s != null) set.Add(s);

        if (_nonaSuspectData != null) set.Add(_nonaSuspectData);
        if (_butcherSuspectData != null) set.Add(_butcherSuspectData);

        var list = new List<SuspectData>(set);
        list.Sort((a, b) => string.Compare(GetSuspectLabel(a), GetSuspectLabel(b), StringComparison.OrdinalIgnoreCase));
        return list;
    }

    public static string GetSuspectLabel(SuspectData suspect)
    {
        if (suspect == null) return "(none)";
        string full = $"{suspect.FirstName} {suspect.LastName}".Trim();
        return string.IsNullOrEmpty(full) ? suspect.name : full;
    }

    /// <summary>
    /// Forces a single aggroed mutant to spawn from <see cref="_debugMutantSpawner"/>,
    /// bypassing the <see cref="MutantEnemyData.aggroChance"/> roll.
    /// </summary>
    private void SpawnDebugAggroedMutant()
    {
        if (_debugMutantSpawner == null)
        {
            Debug.LogWarning("[DebugConsole] _debugMutantSpawner not assigned — assign it in the Inspector (O).");
            return;
        }

        _debugMutantSpawner.ForceSpawnAggroed();
        Debug.Log("[DebugConsole] Aggroed mutant spawn triggered (O).");
    }

    /// <summary>
    /// Immediately force-starts Day 3's post-shift power outage / fuse-box repair task,
    /// bypassing the "_enablePostShiftPowerOutage" toggle and the last-suspect-processed gate.
    /// Used by the F12 cheat console's "Trigger Day 3 Power Outage" button.
    /// </summary>
    public void TriggerDay3PowerOutage()
    {
        if (Day_03.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] TriggerDay3PowerOutage: Day_03.Instance not found — start Day 3 first (see 'Skip to Day 3').");
            return;
        }

        Day_03.Instance.DebugTriggerPowerOutage();
    }

    /// <summary>
    /// Immediately force-triggers a mutant breach via <see cref="MutantBreachManager"/>,
    /// bypassing day gating, the once-per-day limit, and the random scheduling delay.
    /// Used by the F12 cheat console's "Trigger Mutant Breach" button.
    /// </summary>
    public void DebugForceMutantBreach()
    {
        if (MutantBreachManager.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] MutantBreachManager.Instance not found — is the manager in the scene and has the game started?");
            return;
        }

        MutantBreachManager.Instance.DebugForceTriggerBreach();
        Debug.Log("[DebugConsole] Mutant breach force-triggered via cheat console.");
    }

    /// <summary>
    /// Immediately shows the Thanks For Playing screen as if Day 7 just ended.
    /// Marks the campaign as complete so the shift sequence cannot resume afterward.
    /// </summary>
    public void SkipToEndOfDemo()
    {
        if (UIController.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToEndOfDemo: UIController not available — start the game first.");
            return;
        }

        if (CampaignManager.Instance != null)
            CampaignManager.Instance.DebugForceCampaignComplete();

        UIController.Instance.ShowThanksForPlayingScreen();
        Debug.Log("[DebugConsole] Skipped to end of demo — Thanks For Playing screen shown.");
    }

    /// <summary>
    /// B — skips to Day 4 booth-ready, forces the Butcher's infection score to the fully-mutated
    /// threshold, locks the lineup to the Butcher only, and starts the shift with a short
    /// first-arrival window so he appears at the booth window in ~2 seconds.
    ///
    /// <see cref="SuspectController.ForceNextSuspectAsFullMutant"/> is set so the full-mutant
    /// mesh swap and <see cref="SuspectCharacter.BeginMutantBehavior"/> fire even if
    /// <see cref="SuspectData.fullMutantDialogue"/> is not yet wired up.
    /// </summary>
    private void ForceFullMutantButcher()
    {
        if (_butcherSuspectData == null)
        {
            Debug.LogWarning("[DebugConsole] ForceFullMutantButcher: _butcherSuspectData not assigned in Inspector (B).");
            return;
        }

        if (!GameManager.Instance.HasGameStarted)
        {
            EnsureGameStartedThen(ForceFullMutantButcher);
            return;
        }

        StartCoroutine(ForceFullMutantButcherRoutine());
    }

    private IEnumerator ForceFullMutantButcherRoutine()
    {
        // 1. Spike the Butcher's infection score to the fully-mutated threshold.
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(_butcherSuspectData);
        if (record != null)
        {
            record.infectionScore = AnomalyController.FULLY_MUTATED_THRESHOLD;
            Debug.Log($"[DebugConsole] Butcher infection score set to {AnomalyController.FULLY_MUTATED_THRESHOLD}.");
        }
        else
        {
            Debug.LogWarning("[DebugConsole] ForceFullMutantButcher: could not find SuspectRecord for the Butcher.");
        }

        // 2. Override the shift lineup to contain only the Butcher — self-clears after population.
        var manager = DailySuspectManager.Instance;
        if (manager != null)
        {
            manager.PopulateSuspectOverride = () =>
            {
                manager.PopulateSuspectOverride = null;
                manager.shiftSuspects.Add(_butcherSuspectData);
            };
        }

        // 3. Bypass the fullMutantDialogue null-check so the full-mutant path fires
        //    even if the dialogue hasn't been wired up on the SuspectData asset yet.
        SuspectController.ForceNextSuspectAsFullMutant = true;

        // 4. Skip to Day 4 with the player placed in the booth.
        SkipToDay(4);

        // 5. Wait one frame for Day 4 to activate.
        yield return null;

        // 6. Start the shift — Butcher arrives at the window in ~2 s.
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(2f, 2f);
        ShiftManager.Instance?.TryStartShift();

        // 7. Wait an extra frame for TryStartShift RPCs to propagate before turning power on.
        yield return null;

        // 8. Ensure power is on — _isPowerOn is a NetworkVariable that persists across day
        //    skips, so any prior power outage (e.g. Day 3) would leave it false.
        //    Fall back to FindAnyObjectByType if the Inspector field was not assigned.
        ElectricityController ec = _electricityController != null
            ? _electricityController
            : FindAnyObjectByType<ElectricityController>();

        if (ec != null)
            ec.PowerOn();
        else
            Debug.LogWarning("[DebugConsole] ForceFullMutantButcher: ElectricityController not found — power state unchanged. Assign _electricityController in the Inspector.");

        Debug.Log("[DebugConsole] Full Mutant Butcher hack active — he arrives in ~2 s (B).");
    }

    /// <summary>
    /// Bootstraps the game if needed, skips to Day 3 with the shift running,
    /// then teleports the local player to the power station spawn point.
    /// Assign <see cref="_powerStationSpawnPoint"/> in the Inspector to the
    /// "Player Spawn Pos - At Power Station" scene object.
    /// </summary>
    public void TeleportToPowerStation()
    {
        if (_powerStationSpawnPoint == null)
        {
            Debug.LogWarning("[DebugConsole] TeleportToPowerStation: _powerStationSpawnPoint not assigned — assign it in the Inspector (P).");
            return;
        }

        EnsureGameStartedThen(() =>
        {
            SkipToDay(3);
            StartCoroutine(TeleportToPowerStationAfterDelay());
        });
    }

    /// <summary>
    /// Same as <see cref="TeleportToPowerStation"/> (Day 3, shift running, player at the power
    /// station), then turns <see cref="_powerPlantFullMutantCount"/> suspects into fully mutated
    /// legacy mutants and spawns them all from the power plant's <see cref="MutantSpawner"/>.
    /// The seeded suspects also stay in the legacy pool, so later zone bursts can roll them too.
    /// Host-only. The records aren't saved (see <see cref="SuspectRunRecords.DebugSeedLegacyMutants"/>).
    /// </summary>
    public void SkipToPowerStationWithFullMutants()
    {
        if (_powerStationSpawnPoint == null)
        {
            Debug.LogWarning("[DebugConsole] SkipToPowerStationWithFullMutants: _powerStationSpawnPoint not assigned — assign it in the Inspector.");
            return;
        }

        EnsureGameStartedThen(() =>
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
            {
                Debug.LogWarning("[DebugConsole] SkipToPowerStationWithFullMutants: run this cheat on the host.");
                return;
            }

            SkipToDay(3);
            StartCoroutine(TeleportToPowerStationAfterDelay(SeedPowerPlantFullMutants));
        });
    }

    private void SeedPowerPlantFullMutants()
    {
        MutantSpawner spawner = _powerPlantMutantSpawner != null ? _powerPlantMutantSpawner : FindPowerPlantMutantSpawner();
        if (spawner == null)
        {
            Debug.LogWarning("[DebugConsole] SeedPowerPlantFullMutants: power plant MutantSpawner not found — assign _powerPlantMutantSpawner in the Inspector.");
            return;
        }

        if (SuspectRunRecords.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SeedPowerPlantFullMutants: SuspectRunRecords.Instance not found.");
            return;
        }

        List<SuspectData> seeded = SuspectRunRecords.Instance.DebugSeedLegacyMutants(_powerPlantFullMutantCount);
        if (seeded.Count == 0)
        {
            Debug.LogWarning("[DebugConsole] SeedPowerPlantFullMutants: no eligible suspects to mutate (all killed, replaced, or missing a CharacterPrefab).");
            return;
        }

        spawner.DebugSpawnLegacyMutants(seeded);

        var names = new List<string>(seeded.Count);
        foreach (var s in seeded) names.Add(GetSuspectLabel(s));
        Debug.Log($"[DebugConsole] Seeding power plant spawner '{spawner.name}' with {seeded.Count} full mutants: {string.Join(", ", names)}.");
    }

    private static MutantSpawner FindPowerPlantMutantSpawner()
    {
        foreach (var spawner in FindObjectsByType<MutantSpawner>(FindObjectsSortMode.None))
            if (spawner.name.IndexOf("Power Plant", StringComparison.OrdinalIgnoreCase) >= 0)
                return spawner;
        return null;
    }

    private IEnumerator TeleportToPowerStationAfterDelay(Action onArrived = null)
    {
        // Wait one frame for Day_03 to activate and subscribe its events.
        yield return null;

        _startShiftGate?.ForceIntroComplete();

        // Start the shift with a large first-arrival window so no suspects arrive immediately.
        ShiftManager.OverrideFirstArrivalInterval = new Vector2(9999f, 9999f);
        ShiftManager.Instance?.TryStartShift();

        // Wait two frames for the shift ClientRpc and shiftStarted NetworkVariable to propagate.
        yield return null;
        yield return null;

        if (PlayerInstance.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] TeleportToPowerStation: PlayerInstance.Instance not found after game start.");
            yield break;
        }

        PlayerInstance.Instance.SetPosition(_powerStationSpawnPoint);
        Debug.Log($"[DebugConsole] Teleported local player to power station at {_powerStationSpawnPoint.position} (P).");

        onArrived?.Invoke();
    }

    /// <summary>
    /// Forces the booth window glass into the fully smashed state on the local client.
    /// Useful for testing the glass repair purchase flow without waiting for a mutant visit.
    /// </summary>
    public void SmashGlass()
    {
        if (BreakableGlassController.Instance == null)
        {
            Debug.LogWarning("[DebugConsole] SmashGlass: BreakableGlassController.Instance not found — is the Main scene loaded?");
            return;
        }

        BreakableGlassController.Instance.ForceSmash();
        Debug.Log("[DebugConsole] Glass force-smashed.");
    }

}
