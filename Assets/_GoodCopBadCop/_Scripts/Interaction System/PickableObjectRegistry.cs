using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Tracks every live <see cref="PickableObject"/> in the scene so their transforms can be
/// captured to, and restored from, the active save file. Used for:
///   - day-start checkpoint persistence (see <see cref="SaveDataManager.CommitDayStartCheckpoint"/>), and
///   - resetting pickables back to their last checkpoint position when a player dies and
///     retries, instead of leaving them wherever they were thrown/dropped mid-attempt.
///
/// Registration is automatic — every <see cref="PickableObject"/> registers itself in
/// OnNetworkSpawn and unregisters in OnNetworkDespawn. No manual scene setup required.
/// Self-instantiates on first access, mirroring <see cref="TaskRegistry"/>.
/// </summary>
public class PickableObjectRegistry : MonoBehaviour
{
    public static PickableObjectRegistry Instance => GetOrCreate();

    private static PickableObjectRegistry _instance;

    private readonly Dictionary<string, PickableObject> _pickables = new();
    private readonly HashSet<string> _knownPickableIds = new();

    private static PickableObjectRegistry GetOrCreate()
    {
        if (_instance != null) return _instance;

        _instance = FindFirstObjectByType<PickableObjectRegistry>();
        if (_instance != null) return _instance;

        var go = new GameObject("[PickableObjectRegistry]");
        DontDestroyOnLoad(go);
        _instance = go.AddComponent<PickableObjectRegistry>();
        return _instance;
    }

    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(gameObject);
            return;
        }

        _instance = this;
        DontDestroyOnLoad(gameObject);
    }

    private void OnDestroy()
    {
        UnsubscribeFromDisconnects();
        if (_instance == this) _instance = null;
    }

    /// <summary>Registers a pickable so it is included in future captures/restores. Safe to call repeatedly.</summary>
    public void Register(PickableObject pickable)
    {
        if (pickable == null || string.IsNullOrEmpty(pickable.SaveId)) return;
        _pickables[pickable.SaveId] = pickable;

        // Non-persistent items stay resolvable (disconnect rescue) but never produce save
        // entries or tombstones.
        if (pickable.IsPersistedInSave)
            _knownPickableIds.Add(pickable.SaveId);

        // Hook the disconnect sweep here rather than in Awake: this registry self-instantiates
        // before NetworkManager.Singleton necessarily exists, whereas a pickable registering
        // always means the network session is up.
        SubscribeToDisconnects();
    }

    /// <summary>Unregisters a pickable, e.g. when it despawns.</summary>
    public void Unregister(PickableObject pickable)
    {
        if (pickable == null || string.IsNullOrEmpty(pickable.SaveId)) return;
        _pickables.Remove(pickable.SaveId);

        // A despawn caused by the network session ending (quit, return to menu, NGO shutdown)
        // is not the item being consumed. Keeping its id would turn it into an Exists=false
        // tombstone on any later capture, wiping the item on the next load.
        if (IsNetworkSessionEnding())
            _knownPickableIds.Remove(pickable.SaveId);
    }

    private static bool IsNetworkSessionEnding()
    {
        NetworkManager nm = NetworkManager.Singleton;
        return nm == null || !nm.IsListening || nm.ShutdownInProgress;
    }

    /// <summary>
    /// Captures the current transform and existence of every pickable observed this session.
    /// Keeping tombstones for despawned scene items prevents a scene reload from silently
    /// recreating an item that was consumed earlier in the workday.
    /// </summary>
    public PickableObjectSaveData[] CaptureAll()
    {
        var result = new List<PickableObjectSaveData>(_knownPickableIds.Count);
        var liveIds = new HashSet<string>();

        foreach (KeyValuePair<string, PickableObject> kvp in _pickables)
        {
            if (kvp.Value == null || !kvp.Value.IsPersistedInSave) continue;
            liveIds.Add(kvp.Key);
            result.Add(kvp.Value.CaptureSaveData());
        }

        foreach (string id in _knownPickableIds)
        {
            if (liveIds.Contains(id)) continue;
            result.Add(new PickableObjectSaveData
            {
                HasExistenceState = true,
                Exists = false,
                Id = id
            });
        }

        return result.ToArray();
    }

    /// <summary>Resolves a currently spawned pickable by its durable workday save identifier.</summary>
    public bool TryGetPickable(string saveId, out PickableObject pickable)
    {
        pickable = null;
        return !string.IsNullOrEmpty(saveId) &&
               _pickables.TryGetValue(saveId, out pickable) &&
               pickable != null;
    }

    /// <summary>Returns whether a snapshot explicitly records this pickable as live.</summary>
    public static bool IsMarkedExisting(PickableObjectSaveData[] data, string saveId)
    {
        if (data == null || string.IsNullOrEmpty(saveId)) return false;
        foreach (PickableObjectSaveData entry in data)
        {
            if (entry != null && entry.Id == saveId)
                return !entry.HasExistenceState || entry.Exists;
        }
        return false;
    }

    /// <summary>Restores backpack membership after all saved world poses and item state are applied.</summary>
    public void RestoreBackpackContents(PickableObjectSaveData[] data)
    {
        if (data == null) return;

        foreach (PickableObjectSaveData entry in data)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id) || entry.StringState == null || entry.StringState.Length == 0)
                continue;
            if (!TryGetPickable(entry.Id, out PickableObject pickable) || pickable is not BackpackPickable backpack)
                continue;

            backpack.RestoreStoredItemsServer(entry.StringState);
        }
    }


    /// <summary>
    /// Server-only. Puts items that were saved inside a supply box back into that box's slot.
    /// Must run after <see cref="RestoreAll"/>: that pass restores the box's open state and
    /// detaches every item, so re-slotting before it would be undone.
    /// </summary>
    public void RestoreSupplyBoxContents(PickableObjectSaveData[] data)
    {
        if (data == null) return;
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        int restored = 0;
        foreach (PickableObjectSaveData entry in data)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id) || string.IsNullOrEmpty(entry.SupplyBoxId))
                continue;
            if (entry.HasExistenceState && !entry.Exists) continue;
            if (!TryGetPickable(entry.Id, out PickableObject item)) continue;

            if (!TryGetPickable(entry.SupplyBoxId, out PickableObject boxPickable) || boxPickable is not SupplyBox box)
            {
                Debug.LogWarning($"[PickableObjectRegistry] '{entry.Id}' was saved inside supply box '{entry.SupplyBoxId}', which wasn't restored — leaving it loose.", item);
                continue;
            }

            try
            {
                if (box.RestoreContainedItemServer(item, entry.SupplyBoxSlotPath))
                    restored++;
            }
            catch (Exception e)
            {
                Debug.LogError($"[PickableObjectRegistry] Failed to restore '{entry.Id}' into supply box '{entry.SupplyBoxId}': {e}", item);
            }
        }

        if (restored > 0)
            Debug.Log($"[PickableObjectRegistry] Restored {restored} item(s) into their supply box.");
    }

    /// <summary>
    /// Restores every registered pickable that has a matching saved entry to its saved
    /// position/rotation. Entries for pickables no longer present in the scene are ignored.
    /// Actual transform writes only happen server-side — see <see cref="PickableObject.ApplySaveData"/>.
    /// </summary>
    public void RestoreAll(PickableObjectSaveData[] data)
    {
        if (data == null || data.Length == 0) return;

        // Runtime-spawned items (purchases etc.) don't exist after a scene load — recreate them
        // first so the pass below can apply their saved pose and state like any scene item.
        int respawnedCount = RespawnMissingRuntimeItems(data);

        int restoredCount = 0;
        int failedCount = 0;
        var missingIds = new List<string>();
        foreach (PickableObjectSaveData entry in data)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id)) continue;
            if (!_pickables.TryGetValue(entry.Id, out PickableObject pickable) || pickable == null)
            {
                if (!entry.HasExistenceState || entry.Exists)
                    missingIds.Add(entry.Id);
                continue;
            }

            // Also guards against older saves that still contain stamp entries/tombstones.
            if (!pickable.IsPersistedInSave) continue;

            // One misbehaving item must never abort the whole restore — that left every item
            // after it at its scene-authored position.
            try
            {
                pickable.ApplySaveData(entry);
                restoredCount++;
            }
            catch (Exception e)
            {
                failedCount++;
                Debug.LogError($"[PickableObjectRegistry] Failed to restore '{entry.Id}': {e}", pickable);
            }
        }

        Debug.Log($"[PickableObjectRegistry] Restored {restoredCount}/{data.Length} pickable object(s) from checkpoint " +
                  $"(respawned {respawnedCount} runtime item(s), {failedCount} failed, {missingIds.Count} unmatched).");
        if (missingIds.Count > 0)
            Debug.LogWarning($"[PickableObjectRegistry] Saved pickables with no live match: {string.Join(", ", missingIds)}");
    }

    /// <summary>
    /// Server-only. Instantiates <paramref name="itemData"/>'s pickup prefab, gives it a durable
    /// runtime save identity, spawns it, and wires ExamNotebook pages. Every runtime spawn of an
    /// <see cref="ItemDatabase"/> item should go through here so it survives save/load.
    /// </summary>
    /// <param name="configureBeforeSpawn">Optional server-side setup run on the instance right before
    /// Spawn (e.g. writing NetworkVariables so they arrive in the spawn message).</param>
    public static NetworkObject SpawnRuntimeItemServer(PickableItemData itemData, Vector3 position, Quaternion rotation, string saveId = null, Action<GameObject> configureBeforeSpawn = null)
    {
        if (itemData == null || itemData.PickUpPrefab == null)
        {
            Debug.LogError("[PickableObjectRegistry] SpawnRuntimeItemServer: item data or pickup prefab is missing.");
            return null;
        }

        GameObject instance = Instantiate(itemData.PickUpPrefab, position, rotation);
        NetworkObject networkObject = instance.GetComponent<NetworkObject>();
        if (networkObject == null)
        {
            Debug.LogError($"[PickableObjectRegistry] Pickup prefab for '{itemData.name}' has no NetworkObject component.");
            Destroy(instance);
            return null;
        }

        // Must happen before Spawn: OnNetworkSpawn registers the item under its SaveId.
        if (instance.TryGetComponent(out PickableObject pickable))
            pickable.AssignRuntimeItemIdentity(itemData, saveId);

        configureBeforeSpawn?.Invoke(instance);

        networkObject.Spawn(true);

        // NGO only supports nested NetworkObjects for scene-placed objects; dynamically spawned
        // notebooks must spawn their pages from the registered page prefab.
        if (instance.TryGetComponent(out ExamNotebook notebook))
        {
            List<NetworkObject> spawnedPages = notebook.SpawnAndWirePages();
            if (spawnedPages.Count > 0)
            {
                var pageRefs = new NetworkObjectReference[spawnedPages.Count];
                for (int i = 0; i < spawnedPages.Count; i++)
                    pageRefs[i] = new NetworkObjectReference(spawnedPages[i]);
                notebook.SetPageReferencesClientRpc(pageRefs);
            }
        }

        return networkObject;
    }

    private int RespawnMissingRuntimeItems(PickableObjectSaveData[] data)
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return 0;

        int count = 0;
        foreach (PickableObjectSaveData entry in data)
        {
            if (entry == null || !entry.HasRuntimeSource || string.IsNullOrEmpty(entry.Id)) continue;
            if (entry.HasExistenceState && !entry.Exists) continue;
            if (TryGetPickable(entry.Id, out _)) continue;

            PickableItemData itemData = ResolveRuntimeItemData(entry);
            if (itemData == null)
            {
                Debug.LogWarning($"[PickableObjectRegistry] Cannot respawn saved item '{entry.Id}': ItemDatabase entry '{entry.RuntimeItemName}' (index {entry.RuntimeItemIndex}) not found.");
                continue;
            }

            try
            {
                if (SpawnRuntimeItemServer(itemData, entry.Position, Quaternion.Euler(entry.EulerRotation), entry.Id) != null)
                    count++;
            }
            catch (Exception e)
            {
                Debug.LogError($"[PickableObjectRegistry] Failed to respawn saved item '{entry.Id}': {e}");
            }
        }

        return count;
    }

    private static PickableItemData ResolveRuntimeItemData(PickableObjectSaveData entry)
    {
        ItemDatabase db = ItemDatabase.Instance;
        if (db == null || db.allItems == null) return null;

        // Prefer the asset name so reordering the database never respawns the wrong item.
        if (!string.IsNullOrEmpty(entry.RuntimeItemName))
        {
            foreach (PickableItemData item in db.allItems)
            {
                if (item != null && item.name == entry.RuntimeItemName)
                    return item;
            }
        }

        return db.GetItemByIndex(entry.RuntimeItemIndex);
    }

    // ── Disconnect rescue ─────────────────────────────────────────────────────

    private bool _subscribedToDisconnects;

    private void SubscribeToDisconnects()
    {
        if (_subscribedToDisconnects) return;

        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        nm.OnClientDisconnectCallback += OnClientDisconnected;
        _subscribedToDisconnects = true;
    }

    private void UnsubscribeFromDisconnects()
    {
        if (!_subscribedToDisconnects) return;

        NetworkManager nm = NetworkManager.Singleton;
        if (nm != null) nm.OnClientDisconnectCallback -= OnClientDisconnected;
        _subscribedToDisconnects = false;
    }

    /// <summary>
    /// Server-side rescue for items a leaving player was carrying. A disconnecting client can no
    /// longer deliver its own release/drop ServerRpcs (the ones
    /// <see cref="PlayerInventory.OnNetworkDespawn"/> attempts), so anything it held or had
    /// stowed stayed pinned to a client id that never returns — invisible if stowed, and
    /// unpickable either way. Hand every such item back to the world instead.
    /// </summary>
    private void OnClientDisconnected(ulong clientId)
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        // The host also receives this callback for its own shutdown; nothing to rescue then.
        if (clientId == nm.LocalClientId) return;

        int releasedCount = 0;
        foreach (PickableObject pickable in new List<PickableObject>(_pickables.Values))
        {
            if (pickable == null || !pickable.IsSpawned) continue;
            if (pickable.HolderClientId != clientId) continue;

            pickable.ForceReleaseToWorldServer();
            releasedCount++;
        }

        if (releasedCount > 0)
            Debug.Log($"[PickableObjectRegistry] Released {releasedCount} item(s) back to the world after client {clientId} disconnected.");
    }
}
