using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

public class GameManager : NetworkBehaviour
{
    public static GameManager Instance;

    public UnityAction OnGameStart;

    [SerializeField] private AudioClip transitionToGameplayStinger;
    [SerializeField] private Transform folderPos;
    public Transform FolderPos => folderPos;

    public StampContainer.StampType verdictDelivered;

    public GateController GateController;

    /// <summary>
    /// Whether this session only has one connected player. Written by the server only, but
    /// replicated via NetworkVariable so every client can read a correct value — plain
    /// <c>NetworkManager.Singleton.ConnectedClients</c> checks are unreliable on non-host
    /// clients (that collection is only fully populated on the server), which previously
    /// caused non-host clients to always evaluate as single-player and use the wrong
    /// (single-player) spawn transform, e.g. during bunker/day-transition teleports.
    /// </summary>
    private readonly NetworkVariable<bool> _networkIsSinglePlayer = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool IsSinglePlayer => _networkIsSinglePlayer.Value;

    /// <summary>
    /// Set to true on the server before a Restart Day scene reload so that
    /// <see cref="OnNetworkSpawn"/> can auto-trigger the game start sequence after reload.
    /// Retry always restores the current day's immutable start baseline; partial workday state is
    /// deliberately discarded when every player has died.
    /// Static so it survives the scene reload within the same AppDomain.
    /// </summary>
    private static bool _isRestartingDay;

    /// <summary>
    /// Replicated copy of <see cref="_isRestartingDay"/> for the reloaded scene. The server sets it
    /// in <see cref="OnNetworkSpawn"/> right after a Restart Day reload, so every client's freshly
    /// loaded GameManager spawns with it already true and covers its default main menu with black
    /// (and locks it) until <see cref="RestartDaySequence"/> moves everyone back into gameplay.
    /// </summary>
    private readonly NetworkVariable<bool> _networkIsRestartingDay = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// SERVER: upper bound on how long the restart waits for every client to finish loading the
    /// reloaded scene. NGO's own LoadSceneTimeOut normally reports timed-out clients first.
    /// </summary>
    private const float RestartClientLoadWaitCap = 60f;

    /// <summary>SERVER: set by <see cref="OnRestartSceneLoadCompleted"/> once all clients loaded.</summary>
    private bool _restartSceneLoadCompleted;


    private readonly NetworkVariable<bool> _networkHasGameStarted = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool HasGameStarted => _networkHasGameStarted.Value;

    /// <summary>
    /// Whether the Day 1 intro cutscene has been initiated. Server-authoritative so late joiners
    /// can reliably distinguish a live Day 1 session from unstarted onboarding.
    /// </summary>
    private readonly NetworkVariable<bool> _networkHasIntroCutsceneStarted = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool HasIntroCutsceneStarted => _networkHasIntroCutsceneStarted.Value;

    /// <summary>
    /// Server-authoritative: true once the host has shown the Day 1 "Go to the booth to start your
    /// shift" prompt (and the movement tutorial that follows it). Late joiners read it so they don't
    /// replay onboarding the session has already moved past — clients have no active save slot, so
    /// <see cref="SaveDataManager.HasSeenIntroTutorial"/> can't gate them.
    /// </summary>
    private readonly NetworkVariable<bool> _networkHasShownIntroBoothPrompt = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool HasShownIntroBoothPrompt => _networkHasShownIntroBoothPrompt.Value;

    /// <summary>SERVER ONLY. Marks the Day 1 booth prompt as shown on the host.</summary>
    public void MarkIntroBoothPromptShownServer()
    {
        if (!IsServer) return;
        _networkHasShownIntroBoothPrompt.Value = true;
    }

    /// <summary>
    /// Marks the intro cutscene as started. Call this server-side when the cutscene is initiated.
    /// </summary>
    public void SetIntroCutsceneStarted()
    {
        if (!IsServer) return;
        _networkHasIntroCutsceneStarted.Value = true;
        IsIntroCutsceneEntering = true;
    }

    /// <summary>
    /// True only for the brief server-side window between <see cref="SetIntroCutsceneStarted"/>
    /// and the moment the host's own player has actually been repositioned inside for the
    /// cutscene (<see cref="ClearIntroCutsceneEntering"/>). The host's <c>PlayerInstance.IsOutside</c>
    /// NetworkVariable doesn't flip to false until partway through the cutscene's fade-in, so a
    /// client connecting during this window would otherwise read a stale "host is outside" value
    /// in <see cref="Networking.LobbyManager"/>'s late-join spawn check and get routed to the lobby
    /// instead of the booth. See <see cref="ClearIntroCutsceneEntering"/>.
    /// </summary>
    public bool IsIntroCutsceneEntering { get; private set; }

    /// <summary>
    /// Call this server-side once the host has been positioned inside for the intro cutscene
    /// (right after the first <c>ResetEverything</c> pass in <see cref="Game_Systems.ShiftManager"/>'s
    /// PlayIntroCutscene, or the equivalent point in EndIntroCutsceneSequence). Ends the race window
    /// described on <see cref="IsIntroCutsceneEntering"/>.
    /// </summary>
    public void ClearIntroCutsceneEntering() => IsIntroCutsceneEntering = false;

    /// <summary>
    /// True while a lobby transition sequence is in progress and the spawn is being deferred.
    /// Set before CreateLobby() so OnClientConnected skips the immediate spawn.
    /// </summary>
    public bool IsTransitioningToLobby { get; private set; }

    /// <summary>
    /// LOCAL: true from the start of this client's <see cref="LobbyTransitionSequence"/> until its
    /// screen has faded back in after the intro story cinematic. Gameplay prompts that fire on
    /// spawn (e.g. <see cref="PlayerTutorialUI"/>'s "Go to the booth") wait on this, because players
    /// now spawn before the cinematic starts.
    /// </summary>
    public bool IsLocalLobbyRevealPending { get; private set; }

    [Tooltip("SERVER: safety cap (seconds) on how long lobby events (the bus) wait for every player to finish the intro story cinematic.")]
    [SerializeField] private float maxIntroCinematicWait = 180f;

    /// <summary>SERVER: clients that were spawned at the lobby but haven't finished their intro cinematic yet.</summary>
    private readonly System.Collections.Generic.HashSet<ulong> _introCinematicPendingClients = new();
    private float _introCinematicWaitDeadline;

    /// <summary>
    /// SERVER: true while at least one connected player is still watching the intro story
    /// cinematic (capped by <see cref="maxIntroCinematicWait"/>). Lobby-world events such as the
    /// bus wait on this so nobody hears or misses them behind the black screen.
    /// </summary>
    public bool IsWaitingForIntroCinematics
    {
        get
        {
            if (!IsServer || _introCinematicPendingClients.Count == 0) return false;
            if (Time.unscaledTime >= _introCinematicWaitDeadline)
            {
                _introCinematicPendingClients.Clear();
                return false;
            }

            var connected = NetworkManager.Singleton != null ? NetworkManager.Singleton.ConnectedClients : null;
            if (connected != null)
                _introCinematicPendingClients.RemoveWhere(id => !connected.ContainsKey(id));

            return _introCinematicPendingClients.Count > 0;
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void NotifyIntroCinematicFinishedServerRpc(RpcParams rpcParams = default)
    {
        _introCinematicPendingClients.Remove(rpcParams.Receive.SenderClientId);
    }

    private void Awake()
    {
        Instance = this;
    }

    /// <summary>Reserves the lobby spawn for the transition sequence. Call before CreateLobby().</summary>
    public void BeginLobbyTransition() => IsTransitioningToLobby = true;

    /// <summary>Clears the transition flag without running the sequence. Call on lobby creation failure.</summary>
    public void CancelLobbyTransition() => IsTransitioningToLobby = false;

    /// <summary>
    /// Plays the transition-to-gameplay stinger immediately.
    /// Call this at the same moment the screen-fade starts so audio and visual are in sync.
    /// </summary>
    public void PlayTransitionStinger()
    {
        SFXController.Instance.Play(transitionToGameplayStinger);
    }

    public void TryStartGame(bool skipTransition = false)
    {
        if (IsServer)
            StartGameServer(skipTransition);
        else
            RequestStartGameServerRpc(skipTransition);
    }

    /// <summary>
    /// Runs the visual transition from the main menu into the lobby area on all clients.
    /// Does not start the game or move players to the booth — call TryStartGame for that.
    /// SERVER ONLY.
    /// </summary>
    public void TransitionToLobby()
    {
        if (!IsServer) return;
        TransitionToLobbyClientRpc();
    }

    [ClientRpc]
    private void TransitionToLobbyClientRpc()
    {
        GoodCopBadCop.Networking.JoinLoaderOverlay.Complete();
        StartCoroutine(LobbyTransitionSequence());
    }

    /// <summary>
    /// Hides the main menu screen on every client immediately, for the Day 2+ resumed-day retry
    /// path (see <see cref="RestartDaySequence"/>), which does not run the Day 1
    /// <see cref="LobbyTransitionSequence"/> that would otherwise hide it.
    /// </summary>
    [ClientRpc]
    private void HideMainMenuForResumedDayClientRpc()
    {
        // Players are about to be spawned at the lobby and moved into the bunker; go black
        // before the menu disappears so the outside camera is never shown.
        UIController.Instance?.SetBlackImmediate();
        GoodCopBadCop.Networking.JoinLoaderOverlay.Complete();
        MainMenuController.Instance?.TransitionToGameplay();
        MainMenuController.Instance?.StopMainMenuMusic();
    }

    /// <summary>
    /// Starts the fade-to-black on every non-host client ahead of a resumed (Day 2+) start, so
    /// party members' screens are dark before players spawn at the lobby. The host drives its own
    /// fade via <see cref="UIController.FadeInAndWait"/>. SERVER ONLY.
    /// </summary>
    public void FadeClientsToBlackForResumedDay()
    {
        if (!IsServer) return;
        FadeClientsToBlackForResumedDayClientRpc();
    }

    [ClientRpc]
    private void FadeClientsToBlackForResumedDayClientRpc()
    {
        // The host is already fading itself; restarting here would replay the fade from clear.
        if (IsServer) return;
        MainMenuController.Instance?.LockForGameStart();
        UIController.Instance?.FadeIn();
    }

    /// <summary>
    /// Set to true by <see cref="LobbySpawnCompleteClientRpc"/> once the server has finished
    /// spawning all players. Clients wait on this before starting the fade-out so the camera
    /// never switches mid-reveal.
    /// </summary>
    private bool _lobbyRevealReady;

    private IEnumerator LobbyTransitionSequence()
    {
        IsLocalLobbyRevealPending = true;

        // The menu (incl. the pre-game lobby screen) stays up until the screen is black —
        // lock its input now so nobody can back out of the lobby mid-fade.
        MainMenuController.Instance?.LockForGameStart();

        AudioManager.Instance.FadeOutAmbientAudio();
        SFXController.Instance.Play(transitionToGameplayStinger);

        // Wait until the screen is fully dark before spawning or moving anything.
        yield return StartCoroutine(UIController.Instance.FadeInAndWait());

        // Stop the main menu cutscene's visual playback now that the screen is black, before the
        // intro story cinematic starts — its background music keeps playing (see
        // MainMenuController.FadeOutCutsceneMusic below) so it doesn't cut off abruptly.
        MainMenuController.Instance.TransitionToGameplay();

        // Spawn everyone as soon as the server's screen is black — BEFORE the server's own intro
        // cinematic. The cinematic is per-player and self-paced, so the spawn/reveal signal must
        // never wait on the host reading it; otherwise every client's fade-out would be gated on
        // the host finishing. Each client's local player input is locked by
        // IntroCinematicController while its own cinematic is still showing.
        if (IsServer)
        {
            // Register everyone who is about to watch the cinematic BEFORE spawning, so the bus
            // (triggered by the first lobby spawn) already sees them as pending.
            _introCinematicPendingClients.Clear();
            foreach (ulong clientId in NetworkManager.Singleton.ConnectedClientsIds)
                _introCinematicPendingClients.Add(clientId);
            _introCinematicWaitDeadline = Time.unscaledTime + maxIntroCinematicWait;

            SpawnAllPlayersAtLobby();
            IsTransitioningToLobby = false;
            // Signal all clients (including self) that all players are spawned
            // and it is safe to start the reveal.
            LobbySpawnCompleteClientRpc();
        }

        // Plays the intro story cinematic while the screen is still black. Local/client-side
        // only (no network sync needed) and a no-op after the first time it has played this
        // application session — see IntroCinematicController.PlayIfNeeded.
        if (IntroCinematicController.Instance != null)
            yield return StartCoroutine(IntroCinematicController.Instance.PlayIfNeeded());

        // Tell the server this player is done (also sent when the cinematic was a no-op) so
        // lobby-world events like the bus can start once nobody is behind the black screen.
        NotifyIntroCinematicFinishedServerRpc();

        // The main menu's background music has been playing underneath the black screen and
        // the intro cutscene above — stop it now that the intro cutscene has finished.
        MainMenuController.Instance.StopMainMenuMusic();

        // All clients — including the server-as-host — wait for the server's spawn-complete
        // signal before calling FadeOut. This prevents the camera from switching mid-fade
        // on non-server clients whose spawn RPC arrives after their fade completes. The signal
        // is sent before the cinematic, so it has normally already arrived by the time a
        // player finishes reading — each player reveals at their own pace.
        yield return new WaitUntil(() => _lobbyRevealReady);
        _lobbyRevealReady = false;

        AudioManager.Instance.StartAmbientAudio();
        UIController.Instance.FadeOut();

        // The main menu cutscene's visual playback already stopped when the screen went black
        // (see MainMenuController.TransitionToGameplay above); its background music keeps
        // playing until now, then fades out alongside the reveal so it doesn't cut off
        // abruptly behind the black screen.
        MainMenuController.Instance.FadeOutCutsceneMusic();

        // Wait for the fade-out animation to finish before revealing the HUD.
        const float FadeOutDuration = 0.8f;
        yield return new WaitForSeconds(FadeOutDuration);

        UIController.Instance.ShowPlayerUI();
        IsLocalLobbyRevealPending = false;
        OnGameStart?.Invoke();
    }

    /// <summary>
    /// Sent by the server after all players have been spawned in the lobby.
    /// Sets the reveal-ready flag so every client's transition coroutine can proceed.
    /// </summary>
    [ClientRpc]
    private void LobbySpawnCompleteClientRpc()
    {
        _lobbyRevealReady = true;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestStartGameServerRpc(bool skipTransition)
    {
        StartGameServer(skipTransition);
    }

    private void StartGameServer(bool skipTransition = false)
    {
        if (!IsServer) return;
        _networkHasGameStarted.Value = true;
        StartGameClientRpc(skipTransition);
    }

    /// <summary>
    /// Initializes gameplay UI for a single late-joining client without restarting the game.
    /// SERVER ONLY.
    /// </summary>
    public void InitializeLateJoinClient(ulong clientId)
    {
        if (!IsServer) return;

        ClientRpcParams rpcParams = new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
        };

        // The night phase's threats (e.g. MutantThreat, FenceThreat) only ever get registered
        // into a client's local TaskRegistry via BetweenShiftTaskManager.ActivateTasks(), which
        // is normally broadcast once via ShiftManager.AddShiftTasksClientRpc — a client that
        // wasn't connected yet when that RPC fired (a late joiner, or a player rejoining after
        // dropping mid-night-phase) never receives it and never runs ActivateTasks() locally,
        // so its TaskRegistry stays empty and the HUD never shows those already-active tasks.
        // Read the server's own night-phase flag (authoritative — the host runs ActivateTasks()
        // directly rather than through this RPC) so the client can be told to catch up.
        bool nightPhaseActive = BetweenShiftTaskManager.Instance != null
            && BetweenShiftTaskManager.Instance.IsNightPhaseActive;

        // Quarantine verdicts reach clients only via a one-shot ClientRpc at verdict time, so a
        // late joiner's Quarantine Board would stay empty. Send the host's active quarantines.
        string quarantineNames = string.Empty;
        int[] quarantineDays = System.Array.Empty<int>();
        if (SuspectRunRecords.Instance != null && CampaignManager.Instance != null)
        {
            SuspectRunRecords.Instance.BuildQuarantineSnapshot(
                CampaignManager.Instance.CurrentDay, out quarantineNames, out quarantineDays);
        }

        InitializeLateJoinClientRpc(nightPhaseActive, quarantineNames, quarantineDays, rpcParams);
    }

    /// <summary>
    /// Runs the lobby transition sequence for a single client that joined while the host
    /// is already waiting in the lobby (game not yet started). SERVER ONLY.
    /// Pass <paramref name="gameAlreadyStarted"/> = true when the game has already begun
    /// (e.g. host started before this client connected) so the client bootstraps the
    /// current day immediately rather than waiting for StartGameClientRpc.
    /// </summary>
    public void InitializeLobbyJoinClient(ulong clientId, bool gameAlreadyStarted = false)
    {
        if (!IsServer) return;

        Debug.Log($"[GameManager] InitializeLobbyJoinClient sending RPC to clientId={clientId} gameAlreadyStarted={gameAlreadyStarted}");

        ClientRpcParams rpcParams = new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
        };

        InitializeLobbyJoinClientRpc(gameAlreadyStarted, rpcParams);
    }

    [ClientRpc]
    private void InitializeLobbyJoinClientRpc(bool gameAlreadyStarted, ClientRpcParams clientRpcParams = default)
    {
        Debug.Log($"[GameManager] InitializeLobbyJoinClientRpc received — starting lobby join sequence (gameAlreadyStarted={gameAlreadyStarted})");
        StartCoroutine(LobbyJoinClientSequence(gameAlreadyStarted));
    }

    private IEnumerator LobbyJoinClientSequence(bool gameAlreadyStarted)
    {
        if (!gameAlreadyStarted)
        {
            // Host hasn't pressed Start Game yet — show the same ready-up screen the host is
            // using instead of dropping the client straight into gameplay. Player info and
            // ready state are already kept in sync via LobbyManager (Steam lobby members) and
            // PlayerReadyManager, so simply switching screens here is enough.
            Debug.Log("[GameManager] LobbyJoinClientSequence: host still in pre-game lobby — opening ready-up screen");
            MainMenuController.Instance.OpenPreGameLobbyScreen(multiplayerMode: true);
            GoodCopBadCop.Networking.JoinLoaderOverlay.Complete();
            yield break;
        }

        Debug.Log("[GameManager] LobbyJoinClientSequence: fading in");
        AudioManager.Instance.FadeOutAmbientAudio();

        // Wait until the screen is fully dark before transitioning.
        yield return StartCoroutine(UIController.Instance.FadeInAndWait());

        Debug.Log("[GameManager] LobbyJoinClientSequence: waiting for local player spawn");

        // The server spawns this client's player object around the same time it sends
        // this RPC, but the NetworkObject spawn message may arrive a frame or two later.
        // Wait until PlayerInstance is live before revealing to avoid a mid-fade camera cut.
        const float SpawnTimeout = 5f;
        float spawnWaited = 0f;
        while (PlayerInstance.Instance == null && spawnWaited < SpawnTimeout)
        {
            yield return null;
            spawnWaited += Time.unscaledDeltaTime;
        }

        Debug.Log("[GameManager] LobbyJoinClientSequence: transitioning to gameplay");
        MainMenuController.Instance.TransitionToGameplay();
        MainMenuController.Instance.FadeOutCutsceneMusic();
        MainMenuController.Instance.StopMainMenuMusic();
        UIController.Instance.ShowPlayerUI();
        AudioManager.Instance.StartAmbientAudio();
        UIController.Instance.FadeOut();

        // The game was already running when this client joined (missed StartGameClientRpc),
        // so bootstrap the current day here so DayActivated() fires and all tutorial
        // subscriptions are set up.
        CampaignManager.Instance.StartCampaign();

        GoodCopBadCop.Networking.JoinLoaderOverlay.Complete();
        OnGameStart?.Invoke();
    }

    [ClientRpc]
    private void InitializeLateJoinClientRpc(bool nightPhaseActive, string quarantineNames, int[] quarantineDays,
        ClientRpcParams clientRpcParams = default)
    {
        // Apply before StartCampaign so the OnDayChanged board refresh already sees the host's state.
        if (!IsServer)
            SuspectRunRecords.ApplyQuarantineSnapshotFromServer(quarantineNames, quarantineDays);

        ShiftManager.Instance.StopIntroCutscene();

        // Day 1 late joiner: skip the booth prompt + movement tutorial if the host already saw it.
        if (!IsServer && PlayerTutorialUI.Instance != null)
            PlayerTutorialUI.Instance.CancelIntroPromptIfHostAlreadyShown();

        UIController.Instance.ShowPlayerUI();
        MainMenuController.Instance.TransitionToGameplay();
        MainMenuController.Instance.FadeOutCutsceneMusic();
        MainMenuController.Instance.StopMainMenuMusic();
        // Bootstrap the current day on this client — it joined after StartGameClientRpc was
        // already sent, so DayActivated() was never called and no tutorial state was set up.
        CampaignManager.Instance.StartCampaign();

        // Catch this client up on any night-phase threats/tasks that were already active on
        // the host before it (re)connected — see the comment in InitializeLateJoinClient.
        // ActivateTasks() re-populates this client's local TaskRegistry from the current
        // (already-replicated) threat state without redoing any server-only work.
        if (nightPhaseActive && BetweenShiftTaskManager.Instance != null)
            BetweenShiftTaskManager.Instance.ActivateTasks();

        FindObjectOfType<HUDTaskList>(true)?.ForceRebuild();

        // Day 2+ joiners land here once the (chunked) synchronization and day bootstrap are done.
        GoodCopBadCop.Networking.JoinLoaderOverlay.Complete();
    }

    [ClientRpc]
    private void StartGameClientRpc(bool skipTransition = false)
    {
        CampaignManager.Instance.StartCampaign();
    }

    /// <summary>
    /// Spawns a single connecting player at the lobby spawn point.
    /// Call this from the networking layer when a client joins (server only).
    /// </summary>
    public void SpawnPlayerAtLobbyServer(ulong clientId)
    {
        if (!IsServer) return;

        bool isSinglePlayer = DevSpectatorRegistry.PlayerClientCount(NetworkManager.Singleton) == 1;
        _networkIsSinglePlayer.Value = isSinglePlayer;

        PlayerSpawner.Instance.SpawnPlayerAtLobby(clientId, isSinglePlayer);
    }

    /// <summary>
    /// Editor Quick Play entry point. Marks the session as started and spawns the host player at
    /// an arbitrary pose WITHOUT calling <see cref="CampaignManager.StartCampaign"/> — no day is
    /// activated, so no DayActivated scripts, day pop-ups, tutorials, intro cinematic or bus run.
    /// SERVER ONLY.
    /// </summary>
    public void StartQuickPlayServer(Vector3 position, Quaternion rotation, bool isOutside)
    {
        if (!IsServer) return;

        _networkIsSinglePlayer.Value = true;
        _networkHasGameStarted.Value = true;
        PlayerSpawner.Instance.SpawnPlayerAtPose(NetworkManager.Singleton.LocalClientId, position, rotation, isOutside);
    }

    /// <summary>
    /// Spawns a single late-joining player at the inside-bunker spawn point (Day 2+ sessions).
    /// Refreshes the replicated single-player flag first so the joiner gets a multiplayer
    /// bunker point instead of the host's single-player one.
    /// SERVER ONLY.
    /// </summary>
    public void SpawnPlayerInBunkerServer(ulong clientId)
    {
        if (!IsServer) return;

        _networkIsSinglePlayer.Value = DevSpectatorRegistry.PlayerClientCount(NetworkManager.Singleton) == 1;

        PlayerSpawner.Instance.SpawnPlayerAtInsideBunker(clientId);
    }

    private void SpawnAllPlayersAtLobby()
    {
        bool isSinglePlayer = DevSpectatorRegistry.PlayerClientCount(NetworkManager.Singleton) == 1;
        _networkIsSinglePlayer.Value = isSinglePlayer;

        foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
        {
            PlayerSpawner.Instance.SpawnPlayerAtLobby(client.ClientId, isSinglePlayer);
        }
    }

    /// <summary>
    /// Public wrapper around <see cref="SpawnAllPlayersAtLobby"/> for callers that need to
    /// guarantee every connected client has a spawned player without running the full
    /// lobby-transition coroutine (<see cref="TransitionToLobby"/>) — namely resuming a save
    /// past Day 1, where <see cref="ShiftManager.ResumeSavedDay"/> repositions the player from
    /// this lobby spawn straight into the bunker instead. Without an explicit spawn here, a
    /// client whose connection was deferred while <see cref="IsTransitioningToLobby"/> was true
    /// (see <see cref="LobbyManager.OnClientConnected"/>'s last branch) would never get a
    /// player object at all if <see cref="TransitionToLobby"/> is skipped. Safe to call even if
    /// some clients already have a player object — <see cref="PlayerSpawner"/> skips duplicates.
    /// SERVER ONLY.
    /// </summary>
    public void SpawnAllPlayersForResumedDay()
    {
        if (!IsServer) return;
        SpawnAllPlayersAtLobby();
    }

    /// <summary>
    /// Teleports all connected players from the lobby to their gameplay spawn points.
    /// Called after the intro cutscene begins so players land at the booth for Day 1.
    /// SERVER ONLY.
    /// </summary>
    public void TeleportPlayersToGameplaySpawnPoints()
    {
        if (!IsServer) return;

        bool isSinglePlayer = NetworkManager.Singleton.ConnectedClientsList.Count == 1;

        foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject != null)
            {
                Transform spawnPoint = PlayerSpawner.Instance.GetSpawnPoint(client.ClientId, isSinglePlayer);
                client.PlayerObject.transform.SetPositionAndRotation(spawnPoint.position, spawnPoint.rotation);

                PlayerInstance playerInstance = client.PlayerObject.GetComponent<PlayerInstance>();
                if (playerInstance != null)
                    playerInstance.SetIsOutside(false);
            }
        }
    }

    private IEnumerator TransitionToGameplay(bool skipTransition = false)
    {
        if (IsServer)
            _networkIsSinglePlayer.Value = NetworkManager.Singleton.ConnectedClientsList.Count == 1;

        if (skipTransition)
        {
            MainMenuController.Instance.TransitionToGameplay();
            MainMenuController.Instance.FadeOutCutsceneMusic();
            MainMenuController.Instance.StopMainMenuMusic();

            if (IsServer)
            {
                SpawnAllPlayersAtLobby();
                TeleportPlayersToGameplaySpawnPoints();
            }

            // StartCampaign is called from StartGameClientRpc on all clients — no duplicate call here.
            yield break;
        }

        UIController.Instance.FadeIn();
        AudioManager.Instance.FadeOutAmbientAudio();
        SFXController.Instance.Play(transitionToGameplayStinger);

        yield return new WaitForSeconds(1);

        MainMenuController.Instance.TransitionToGameplay();
        MainMenuController.Instance.FadeOutCutsceneMusic();
        MainMenuController.Instance.StopMainMenuMusic();
        AudioManager.Instance.StartAmbientAudio();

        if (IsServer)
        {
            SpawnAllPlayersAtLobby();
        }

        UIController.Instance.FadeOut();
        OnGameStart?.Invoke();
    }
    
    public void ResetPlayerPositions()
    {
        PlayerInstance.Instance.transform.position =
            PlayerSpawner.Instance.GetSpawnPoint(
                PlayerInstance.Instance.OwnerClientId,
                IsSinglePlayer
            ).position;

        PlayerInstance.Instance.SetIsOutside(false);
    }

    // -------------------------------------------------------------------------
    // Restart Day
    // -------------------------------------------------------------------------

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // After a Restart Day scene reload the server auto-runs the full lobby
        // transition + game start sequence so all clients land back in gameplay
        // on the same saved day, without any manual interaction.
        if (IsServer && _isRestartingDay)
        {
            _isRestartingDay = false;
            _networkIsRestartingDay.Value = true;

            // OnNetworkSpawn of in-scene objects runs before NGO registers the host as loaded,
            // so this subscription can't miss the completion event.
            _restartSceneLoadCompleted = false;
            if (NetworkManager.Singleton.SceneManager != null)
                NetworkManager.Singleton.SceneManager.OnLoadEventCompleted += OnRestartSceneLoadCompleted;
            else
                _restartSceneLoadCompleted = true;

            StartCoroutine(RestartDaySequence());
        }
        else if (!IsServer)
        {
            if (_networkIsRestartingDay.Value)
                StartCoroutine(CoverMainMenuForRestart());
            _networkIsRestartingDay.OnValueChanged += OnNetworkIsRestartingDayChanged;
        }
    }

    public override void OnNetworkDespawn()
    {
        _networkIsRestartingDay.OnValueChanged -= OnNetworkIsRestartingDayChanged;
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.SceneManager != null)
            NetworkManager.Singleton.SceneManager.OnLoadEventCompleted -= OnRestartSceneLoadCompleted;

        base.OnNetworkDespawn();
    }

    private void OnNetworkIsRestartingDayChanged(bool previous, bool current)
    {
        if (current && !previous)
            StartCoroutine(CoverMainMenuForRestart());
    }

    private void OnRestartSceneLoadCompleted(string sceneName, LoadSceneMode loadSceneMode,
        System.Collections.Generic.List<ulong> clientsCompleted, System.Collections.Generic.List<ulong> clientsTimedOut)
    {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.SceneManager != null)
            NetworkManager.Singleton.SceneManager.OnLoadEventCompleted -= OnRestartSceneLoadCompleted;

        if (clientsTimedOut != null && clientsTimedOut.Count > 0)
            Debug.LogWarning($"[GameManager] Restart Day: {clientsTimedOut.Count} client(s) timed out loading the reloaded scene; continuing without waiting for them.");

        _restartSceneLoadCompleted = true;
    }

    /// <summary>
    /// LOCAL: after a Restart Day reload, the main menu is shown by default (MainMenuController.Start).
    /// Snap to black and lock it so nobody sees or clicks the home screen while the host waits for
    /// every client to load. The Day 1 lobby transition and the Day 2+ resumed-day path both start
    /// from black, so they continue seamlessly from here.
    /// </summary>
    private IEnumerator CoverMainMenuForRestart()
    {
        // Let Start() run first (it opens the home screen and resets the menu/fade state).
        yield return null;

        MainMenuController.Instance?.LockForGameStart();
        if (UIController.Instance != null && MainMenuController.Instance != null)
            UIController.Instance.SetBlackImmediate();
    }

    /// <summary>
    /// Restarts the current day for every connected player: reloads the active scene through NGO's
    /// network scene manager (preserving the network session, party and active save slot) and then
    /// runs <see cref="RestartDaySequence"/> to put everyone back into gameplay. A day loss discards
    /// every change made since the last checkpoint so the day replays from it. SERVER ONLY.
    /// </summary>
    public void RestartDay()
    {
        if (!IsServer) return;

        // Ignore repeated clicks while a restart is already under way.
        if (_isRestartingDay || _networkIsRestartingDay.Value) return;

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening || networkManager.SceneManager == null)
        {
            // Without a running network session there is nothing that could auto-start the day
            // after a reload; never leave the static flag armed for the next session.
            Debug.LogError("[GameManager] Restart Day requires an active network session with scene management enabled.");
            return;
        }

        _isRestartingDay = true;
        SaveDataManager.Instance?.RevertToLastCheckpoint();

        // Cover the death screen on every peer for the brief window between despawning the old
        // players and the reload swapping scenes.
        PrepareForRestartClientRpc();

        DespawnSessionObjectsForRestart();

        string sceneName = SceneManager.GetActiveScene().name;
        SceneEventProgressStatus status = networkManager.SceneManager.LoadScene(sceneName, LoadSceneMode.Single);
        if (status != SceneEventProgressStatus.Started)
        {
            _isRestartingDay = false;
            Debug.LogError($"[GameManager] Restart Day: reloading '{sceneName}' failed to start ({status}).");
        }
    }

    [ClientRpc]
    private void PrepareForRestartClientRpc()
    {
        if (UIController.Instance != null && MainMenuController.Instance != null)
            UIController.Instance.SetBlackImmediate();
    }

    /// <summary>
    /// SERVER: despawns every dynamically spawned NetworkObject that NGO would otherwise carry
    /// into the reloaded scene. Single-mode scene loads keep spawned objects whose
    /// <see cref="NetworkObject.DestroyWithScene"/> is false — notably every player object
    /// (<c>SpawnAsPlayerObject</c> defaults to false), retained corpses, and suspects. Keeping the
    /// dead player objects meant <see cref="PlayerSpawner"/> skipped respawning ("already has a
    /// player object"), leaving every player dead on top of the freshly loaded main menu instead
    /// of back in the day. In-scene placed objects and DestroyWithScene objects are left to NGO.
    /// </summary>
    private void DespawnSessionObjectsForRestart()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.SpawnManager == null) return;

        var spawned = new System.Collections.Generic.List<NetworkObject>(networkManager.SpawnManager.SpawnedObjectsList);
        int despawned = 0;

        foreach (NetworkObject networkObject in spawned)
        {
            if (networkObject == null || !networkObject.IsSpawned) continue;
            if (networkObject.InScenePlaced || networkObject.DestroyWithScene) continue;

            try
            {
                networkObject.Despawn(true);
                despawned++;
            }
            catch (Exception e)
            {
                Debug.LogException(e, networkObject);
            }
        }

        Debug.Log($"[GameManager] Restart Day: despawned {despawned} session object(s) before reloading the scene.");
    }

    private IEnumerator RestartDaySequence()
    {
        // Wait one frame for the new scene's objects to fully initialize (Start runs first).
        yield return null;

        // Hide and lock the default main menu on the host while clients finish loading.
        yield return CoverMainMenuForRestart();

        // Multiplayer: every RPC and spawn below must reach clients that have actually loaded the
        // new scene. Starting immediately raced remote clients' (slower) async load.
        float waited = 0f;
        while (!_restartSceneLoadCompleted && waited < RestartClientLoadWaitCap)
        {
            waited += Time.unscaledDeltaTime;
            yield return null;
        }

        if (!_restartSceneLoadCompleted)
        {
            Debug.LogWarning($"[GameManager] Restart Day: gave up waiting for clients to load after {RestartClientLoadWaitCap:0}s; continuing.");
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.SceneManager != null)
                NetworkManager.Singleton.SceneManager.OnLoadEventCompleted -= OnRestartSceneLoadCompleted;
        }

        _networkIsRestartingDay.Value = false;
        BeginLobbyTransition();

        // A retry on Day 2+ must follow the same direct-to-bunker route as loading a
        // saved campaign past Day 1. Running the lobby transition here instead spawned
        // players at the Day 1 tutorial/lobby positions before the resumed-day setup
        // could move them into the bunker.
        if (SaveDataManager.Instance != null && SaveDataManager.Instance.ShouldResumeDirectlyIntoSavedDay)
        {
            // The main menu screen is visible by default after every scene reload (see
            // MainMenuController.Start). The Day 1 lobby-transition path hides it via
            // LobbyTransitionSequence -> MainMenuController.TransitionToGameplay on every client
            // (via TransitionToLobbyClientRpc), but this resumed-day path skips that coroutine
            // entirely — without hiding it here on every client, retrying on Day 2+ reloaded the
            // scene but left all players (host and party members alike) staring at the main menu
            // instead of gameplay, even though the network session and party were preserved.
            HideMainMenuForResumedDayClientRpc();

            TryStartGame();
            CancelLobbyTransition();
            SpawnAllPlayersForResumedDay();
            ShiftManager.Instance?.ResumeSavedDay();
            yield break;
        }

        TransitionToLobby();
        TryStartGame();
    }
}