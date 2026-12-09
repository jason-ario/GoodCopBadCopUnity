using System;
using Unity.Netcode;
using UnityEngine;

public class PlayerSpawner : NetworkBehaviour
{
    public static PlayerSpawner Instance;

    /// <summary>Fired on the server the first time a player is spawned at a lobby spawn point.</summary>
    public static event Action<ulong> OnPlayerSpawnedAtLobby;

    [Header("Player Prefab")]
    [SerializeField] private GameObject playerPrefab;

    [Header("Lobby Spawn Points")]
    [SerializeField] private Transform singlePlayerLobbySpawnPoint;
    [SerializeField] private Transform[] multiplayerLobbySpawnPoints;

    [Header("Gameplay Spawn Points")]
    [SerializeField] private Transform singlePlayerSpawnPoint;
    [SerializeField] private Transform[] multiplayerSpawnPoints;

    [Header("Outside Bunker Spawn Points")]
    [Tooltip("Single-player spawn used when waking up at the start of each new day (inside the bunker area).")]
    [SerializeField] private Transform singlePlayerOutsideBunkerSpawnPoint;
    [Tooltip("Per-client spawns used when waking up at the start of each new day (inside the bunker area).")]
    [SerializeField] private Transform[] multiplayerOutsideBunkerSpawnPoints;

    [Header("Inside Bunker Spawn Points")]
    [Tooltip("Single-player spawn used when waking up at the start of each new day (interior of the bunker, behind the closed door).")]
    [SerializeField] private Transform singlePlayerInsideBunkerSpawnPoint;
    [Tooltip("Per-client spawns used when waking up at the start of each new day (interior of the bunker, behind the closed door).")]
    [SerializeField] private Transform[] multiplayerInsideBunkerSpawnPoints;

    /// <summary>The networked player prefab (read by debug tooling such as <see cref="FakeTeammateTester"/>).</summary>
    public GameObject PlayerPrefab => playerPrefab;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
    }

    /// <summary>
    /// Spawns the player prefab for the given client at the lobby spawn point.
    /// SERVER ONLY.
    /// </summary>
    public void SpawnPlayerAtLobby(ulong clientId, bool isSinglePlayer)
    {
        if (SpawnPlayerAtPoint(clientId, GetLobbySpawnPoint(clientId, isSinglePlayer), isOutside: true) != null)
            OnPlayerSpawnedAtLobby?.Invoke(clientId);
    }

    /// <summary>
    /// Replaces a client's current player object with a newly spawned player at the lobby.
    /// The previous player object remains spawned as a regular NetworkObject, which lets a
    /// dead body persist safely as a server-owned corpse.
    /// SERVER ONLY.
    /// </summary>
    public bool ReplacePlayerAtLobby(ulong clientId, bool isSinglePlayer)
    {
        NetworkObject replacement = SpawnPlayerAtPoint(
            clientId,
            GetLobbySpawnPoint(clientId, isSinglePlayer),
            isOutside: true,
            replaceExistingPlayerObject: true);

        if (replacement == null)
            return false;

        OnPlayerSpawnedAtLobby?.Invoke(clientId);
        return true;
    }

    /// <summary>
    /// Spawns the player prefab for the given client at the gameplay spawn point.
    /// SERVER ONLY.
    /// </summary>
    public void SpawnPlayer(ulong clientId, bool isSinglePlayer)
    {
        SpawnPlayerAtPoint(clientId, GetSpawnPoint(clientId, isSinglePlayer), isOutside: false);
    }

    /// <summary>
    /// Spawns the player prefab for the given client at the booth gameplay spawn point.
    /// SERVER ONLY.
    /// </summary>
    public void SpawnPlayerAtBooth(ulong clientId)
    {
        SpawnPlayerAtPoint(clientId, GetBoothSpawnPoint(clientId), isOutside: false);
    }

    /// <summary>
    /// Replaces a client's current player object with a newly spawned player at the booth
    /// gameplay spawn point while keeping the previous object spawned as a corpse.
    /// Used for mid-shift revives on Day 1 (see <see cref="ReviveManager"/>).
    /// SERVER ONLY.
    /// </summary>
    public bool ReplacePlayerAtBooth(ulong clientId)
    {
        return SpawnPlayerAtPoint(
            clientId,
            GetBoothSpawnPoint(clientId),
            isOutside: false,
            replaceExistingPlayerObject: true) != null;
    }

    /// <summary>
    /// Spawns the player prefab for the given client at the outside bunker spawn point.
    /// Used when a dead player is revived at the start of a new day.
    /// SERVER ONLY.
    /// </summary>
    public void SpawnPlayerAtOutsideBunker(ulong clientId)
    {
        SpawnPlayerAtPoint(clientId, GetOutsideBunkerSpawnPoint(clientId), isOutside: false);
    }

    /// <summary>
    /// Replaces a client's current player object with a newly spawned player at the
    /// outside-bunker point while keeping the previous object spawned as a corpse.
    /// SERVER ONLY.
    /// </summary>
    public bool ReplacePlayerAtOutsideBunker(ulong clientId)
    {
        return SpawnPlayerAtPoint(
            clientId,
            GetOutsideBunkerSpawnPoint(clientId),
            isOutside: false,
            replaceExistingPlayerObject: true) != null;
    }

    /// <summary>
    /// Spawns the player prefab for the given client at the inside-bunker spawn point.
    /// Used for late joiners entering an already-running Day 2+ session.
    /// SERVER ONLY.
    /// </summary>
    public void SpawnPlayerAtInsideBunker(ulong clientId)
    {
        SpawnPlayerAtPoint(clientId, GetInsideBunkerSpawnPoint(clientId), isOutside: false);
    }

    /// <summary>
    /// Replaces a client's current player object with a newly spawned player at the
    /// inside-bunker point while keeping the previous object spawned as a corpse.
    /// Used when a dead player is revived for a new day, which always starts locked inside.
    /// SERVER ONLY.
    /// </summary>
    public bool ReplacePlayerAtInsideBunker(ulong clientId)
    {
        return SpawnPlayerAtPoint(
            clientId,
            GetInsideBunkerSpawnPoint(clientId),
            isOutside: false,
            replaceExistingPlayerObject: true) != null;
    }

    /// <summary>
    /// Spawns the player prefab for the given client at an arbitrary world pose. Unlike
    /// <see cref="SpawnPlayerAtLobby"/>, this does NOT raise <see cref="OnPlayerSpawnedAtLobby"/>,
    /// so no lobby-arrival sequences (e.g. the bus cutscene) start. Used by editor Quick Play.
    /// SERVER ONLY.
    /// </summary>
    public NetworkObject SpawnPlayerAtPose(ulong clientId, Vector3 position, Quaternion rotation, bool isOutside)
    {
        return SpawnPlayerCore(clientId, position, rotation, "Quick Play Spawn", isOutside, replaceExistingPlayerObject: false);
    }

    private NetworkObject SpawnPlayerAtPoint(ulong clientId, Transform spawnPoint, bool isOutside, bool replaceExistingPlayerObject = false)
    {
        if (spawnPoint == null)
        {
            Debug.LogError($"[PlayerSpawner] No spawn point is configured for client {clientId}.");
            return null;
        }

        return SpawnPlayerCore(clientId, spawnPoint.position, spawnPoint.rotation, spawnPoint.name, isOutside, replaceExistingPlayerObject);
    }

    private NetworkObject SpawnPlayerCore(ulong clientId, Vector3 position, Quaternion rotation, string spawnLabel, bool isOutside, bool replaceExistingPlayerObject)
    {
        if (!NetworkManager.Singleton.IsServer)
        {
            Debug.LogWarning("[PlayerSpawner] SpawnPlayerAtPoint called on client. Ignored.");
            return null;
        }

        // Hidden developer spectators never get a player object, whichever spawn path asks.
        if (DevSpectatorRegistry.IsSpectator(clientId))
            return null;

        // Normal spawns must not create a second player object. Intentional replacements are
        // supported by Netcode: SpawnAsPlayerObject demotes the previous object to a regular
        // NetworkObject while atomically assigning the new PlayerObject to the client.
        if (!replaceExistingPlayerObject &&
            NetworkManager.Singleton.ConnectedClients.TryGetValue(clientId, out var existingClient) &&
            existingClient.PlayerObject != null)
        {
            Debug.LogWarning($"[PlayerSpawner] Client {clientId} already has a player object — skipping duplicate spawn.");
            return null;
        }

        if (playerPrefab == null)
        {
            Debug.LogError("[PlayerSpawner] playerPrefab is not assigned.");
            return null;
        }

        var go = Instantiate(playerPrefab, position, rotation);
        var networkObject = go.GetComponent<NetworkObject>();
        if (networkObject == null)
        {
            Debug.LogError($"[PlayerSpawner] Player prefab {playerPrefab.name} has no NetworkObject component.");
            Destroy(go);
            return null;
        }

        // A player who died today and left (e.g. Back to Menu) must not bypass death by rejoining:
        // their new player object spawns already dead and they go straight to spectating. Revives
        // clear the record first (ReviveManager), so replacement/revive spawns are never affected.
        bool spawnDead = !replaceExistingPlayerObject
            && ReviveManager.Instance != null
            && ReviveManager.Instance.ShouldSpawnAsDeadServer(clientId);
        if (spawnDead && go.TryGetComponent(out PlayerHealth playerHealth))
        {
            playerHealth.PrepareToSpawnDeadServer();
            Debug.Log($"[PlayerSpawner] Client {clientId} died earlier today and rejoined — spawning as dead spectator.");
        }

        networkObject.SpawnAsPlayerObject(clientId);

        var playerInstance = go.GetComponent<PlayerInstance>();
        if (playerInstance != null)
            playerInstance.SetIsOutside(isOutside);

        Debug.Log($"[PlayerSpawner] Spawned player for client {clientId} at {spawnLabel} (isOutside: {isOutside})");
        return networkObject;
    }

    /// <summary>
    /// Determines the correct gameplay spawn point for the given client.
    /// </summary>
    public Transform GetSpawnPoint(ulong clientId, bool isSinglePlayer)
    {
        if (isSinglePlayer || multiplayerSpawnPoints.Length == 0)
            return singlePlayerSpawnPoint;

        int index = (int)(clientId % (ulong)multiplayerSpawnPoints.Length);
        return multiplayerSpawnPoints[index];
    }

    /// <summary>
    /// Determines the correct lobby spawn point for the given client.
    /// </summary>
    public Transform GetLobbySpawnPoint(ulong clientId, bool isSinglePlayer)
    {
        if (isSinglePlayer || multiplayerLobbySpawnPoints.Length == 0)
            return singlePlayerLobbySpawnPoint != null ? singlePlayerLobbySpawnPoint : singlePlayerSpawnPoint;

        int index = (int)(clientId % (ulong)multiplayerLobbySpawnPoints.Length);
        return multiplayerLobbySpawnPoints[index];
    }

    /// <summary>
    /// Returns the booth (gameplay) spawn point used for mid-shift and end-of-shift resets.
    /// Falls back to <see cref="singlePlayerSpawnPoint"/> if no multiplayer booth spawns are
    /// assigned — without this guard, an empty <see cref="multiplayerSpawnPoints"/> array threw
    /// a divide-by-zero exception here, which silently aborted the calling coroutine
    /// (e.g. the post-intro-cutscene teleport) partway through, leaving that player stuck
    /// wherever the cutscene left them instead of teleported to their booth position.
    /// </summary>
    public Transform GetBoothSpawnPoint(ulong clientId)
    {
        if (multiplayerSpawnPoints == null || multiplayerSpawnPoints.Length == 0)
            return singlePlayerSpawnPoint;

        int index = (int)(clientId % (ulong)multiplayerSpawnPoints.Length);
        return multiplayerSpawnPoints[index];
    }

    /// <summary>
    /// Returns the outside (lobby) spawn point used when transitioning between days.
    /// Players are placed here after the end-of-shift report so they re-enter the booth
    /// themselves to begin the next shift.
    /// </summary>
    public Transform GetOutsideSpawnPoint(ulong clientId)
    {
        bool isSinglePlayer = GameManager.Instance != null && GameManager.Instance.IsSinglePlayer;
        return GetLobbySpawnPoint(clientId, isSinglePlayer);
    }

    /// <summary>
    /// Returns the outside-bunker spawn point used when waking up at the start of each new day.
    /// Falls back to <see cref="singlePlayerSpawnPoint"/> if no bunker points are assigned.
    /// </summary>
    public Transform GetOutsideBunkerSpawnPoint(ulong clientId)
    {
        // Read the server-replicated single-player flag rather than recomputing from
        // NetworkManager.Singleton.ConnectedClients — that collection is only reliably
        // populated on the server, so non-host clients would always see a count of 1 here
        // and incorrectly fall back to the single-player spawn transform.
        bool isSinglePlayer = GameManager.Instance != null && GameManager.Instance.IsSinglePlayer;
        if (isSinglePlayer || multiplayerOutsideBunkerSpawnPoints == null || multiplayerOutsideBunkerSpawnPoints.Length == 0)
            return singlePlayerOutsideBunkerSpawnPoint != null ? singlePlayerOutsideBunkerSpawnPoint : singlePlayerSpawnPoint;

        int index = (int)(clientId % (ulong)multiplayerOutsideBunkerSpawnPoints.Length);
        return multiplayerOutsideBunkerSpawnPoints[index];
    }

    /// <summary>
    /// Returns the inside-bunker spawn point used when waking up at the start of each new day.
    /// Falls back to <see cref="singlePlayerSpawnPoint"/> if no inside-bunker points are assigned.
    /// </summary>
    public Transform GetInsideBunkerSpawnPoint(ulong clientId)
    {
        // See GetOutsideBunkerSpawnPoint — use the replicated flag, not a local recompute.
        bool isSinglePlayer = GameManager.Instance != null && GameManager.Instance.IsSinglePlayer;
        if (isSinglePlayer || multiplayerInsideBunkerSpawnPoints == null || multiplayerInsideBunkerSpawnPoints.Length == 0)
            return singlePlayerInsideBunkerSpawnPoint != null ? singlePlayerInsideBunkerSpawnPoint : singlePlayerSpawnPoint;

        int index = (int)(clientId % (ulong)multiplayerInsideBunkerSpawnPoints.Length);
        return multiplayerInsideBunkerSpawnPoints[index];
    }
}
