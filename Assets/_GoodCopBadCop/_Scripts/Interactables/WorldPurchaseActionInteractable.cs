using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// A world-space purchasable interactable that fires a <see cref="UnityEvent"/> on successful
/// purchase instead of giving the player a physical item. Designed for scene-level actions such
/// as repairing the booth glass, unlocking a fixture, or triggering any one-off effect.
///
/// Requires a <see cref="ShopItem"/> component on the same GameObject to supply the display
/// name and price shown in the shared purchase popup. Does NOT use the ShopItem's pickable data.
///
/// Availability is server-authoritative and replicated via a NetworkVariable, so it is identical on
/// every peer including late joiners. Call <see cref="SetAvailable"/> from the server (or from an
/// already-synchronised context such as inside a ClientRpc); <see cref="SetAvailableServerRpc"/>
/// routes a request from a client to the server.
///
/// The GameObject must also have a <see cref="NetworkObject"/> component and MUST be authored ACTIVE
/// in the scene. NGO only registers in-scene NetworkObjects that are active when a client synchronises
/// the scene; an inactive one is never found on remote clients, so its spawn fails there ("soft
/// synchronization failure") and every client purchase is refused with "Not available yet".
/// Stands that should start hidden (e.g. the glass repair) untick <see cref="_startAvailable"/>
/// instead: they stay active until spawned, then hide themselves from the replicated availability.
///
/// The purchase popup is opened by the Interact key (E / gamepad West), which works whether
/// or not the player is holding an item (e.g. a package or tool).
/// </summary>
[RequireComponent(typeof(ShopItem))]
public class WorldPurchaseActionInteractable : Interactable
{
    [Header("Zoom Camera")]
    [Tooltip("Optional CinemachineCamera that blends in to frame this object during purchase. Leave empty to skip.")]
    [SerializeField] private CinemachineCamera _itemZoomCamera;

    [Header("Drawer Lock")]
    [Tooltip("Optional drawer to lock while the purchase view is open.")]
    [SerializeField] private Drawer _drawerToLock;

    [Header("Purchase Action")]
    [Tooltip("Title shown in the purchase popup. When empty, falls back to the ShopItem name (without the 'Buy ' prefix).")]
    [SerializeField, LocalizeField] private string _popupTitle;

    [Tooltip("Fired on all clients after a successful purchase.")]
    [SerializeField] private UnityEvent _onPurchaseConfirmed;

    [Tooltip("Initial availability. Untick for stands that must start hidden (e.g. the glass repair). " +
             "Do NOT author such a stand inactive in the scene: it must stay active until its " +
             "NetworkObject spawns so remote clients can register it, and it hides itself on spawn.")]
    [SerializeField] private bool _startAvailable = true;

    [Header("Persistence")]
    [Tooltip("Optional. When set, this purchase is remembered permanently across play sessions via " +
             "SaveDataManager. Use a stable, unique ID per interactable (e.g. 'BoothPC', 'BoothRadio', " +
             "'BoothTV'). Leave empty for purchases that should only last for the current session.")]
    [SerializeField] private string _persistentUnlockId;

    // ─── Runtime state ─────────────────────────────────────────────────────────

    private ShopItem _shopItem;
    private PlayerInteractionController _currentPlayer;
    private bool _popupOpen;

    // ─── Networked state ───────────────────────────────────────────────────────

    /// <summary>
    /// Server-authoritative visibility of this interactable. Replicated so that a client can never
    /// end up with the object active while another has it hidden (the reported Purchase Glass bug):
    /// availability used to be driven only by ClientRpcs, which are dropped for peers that are not
    /// connected yet and are never replayed for late joiners.
    /// </summary>
    private readonly NetworkVariable<bool> _netAvailable = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Server-authoritative "this persistent purchase has already been made". Only meaningful when
    /// <see cref="_persistentUnlockId"/> is set. Replicated so the host's save file is the single
    /// source of truth — previously every peer read its OWN save, so two players with different
    /// local saves would disagree about which purchases had been unlocked.
    /// </summary>
    private readonly NetworkVariable<bool> _netPurchased = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Local mirror of <see cref="_netAvailable"/>, valid before/without a live session.</summary>
    private bool _availableLocal = true;

    /// <summary>Guards the persistent-unlock replay so its effect is only invoked once.</summary>
    private bool _persistentUnlockReplayed;

    // ─── Constants ─────────────────────────────────────────────────────────────

    // English source text: these may be sent to clients over RPC (Loc.N keeps English on the wire),
    // and every display site translates with Loc.T / Loc.TranslateSource.
    private static readonly string PurchaseSuccessMessage = Loc.N("Done!");
    private static readonly string NotEnoughMoneyMessage  = Loc.N("Not enough coupons!");
    private static readonly string AlreadyPurchasedMessage = Loc.N("Already purchased!");
    private static readonly string PurchaseUnavailableMessage = Loc.N("Not available yet, try again in a moment.");

    // ─── Lifecycle ──────────────────────────────────────────────────────────────

    protected override void Awake()
    {
        base.Awake();
        _shopItem = GetComponent<ShopItem>();

        if (_shopItem != null && string.IsNullOrEmpty(interactText))
            interactText = _shopItem.Name;

        // Record the initial availability WITHOUT deactivating the GameObject: an inactive in-scene
        // NetworkObject is never registered on remote clients and could not spawn there. The visible
        // state is applied in OnNetworkSpawn; until then the ShopItem just refuses interaction.
        _availableLocal = _startAvailable;
        _shopItem?.SetAvailable(_startAvailable);
    }

    private void Start()
    {
        // Deferred from Awake: replaying hides this stand, and an in-scene NetworkObject that is
        // deactivated before it spawns is never registered on remote clients. Networked sessions
        // replay from OnNetworkSpawn instead; this only covers play with no NetworkManager at all.
        ApplySavedUnlockState();
    }

    public override void OnNetworkSpawn()
    {
        _netAvailable.OnValueChanged += HandleNetAvailableChanged;
        _netPurchased.OnValueChanged += HandleNetPurchasedChanged;

        if (IsServer)
        {
            // The host publishes its own state as the authority for everyone, and replays a saved
            // purchase explicitly rather than relying on OnValueChanged firing for the initial write.
            bool purchased = HasPersistentUnlockInSave();
            _netPurchased.Value = purchased;
            if (purchased)
                ReplayPersistentUnlock();

            _netAvailable.Value = _availableLocal;
            ApplyAvailableLocal(_availableLocal);
        }
        else
        {
            // Adopt the host's state, including for a late joiner that missed every RPC.
            if (_netPurchased.Value)
                ReplayPersistentUnlock();

            ApplyAvailableLocal(_netAvailable.Value);
        }
    }

    public override void OnNetworkDespawn()
    {
        _netAvailable.OnValueChanged -= HandleNetAvailableChanged;
        _netPurchased.OnValueChanged -= HandleNetPurchasedChanged;
    }

    private void HandleNetAvailableChanged(bool previous, bool current) => ApplyAvailableLocal(current);

    private void HandleNetPurchasedChanged(bool previous, bool current)
    {
        if (current) ReplayPersistentUnlock();
    }

    // ─── Persistence ────────────────────────────────────────────────────────────

    /// <summary>
    /// If <see cref="_persistentUnlockId"/> was already purchased in a previous session, replays the
    /// purchase effect immediately (without charging) and hides this interactable.
    ///
    /// Only used when there is no NetworkManager at all. With networking, the host replays from
    /// <see cref="OnNetworkSpawn"/> and connected clients adopt <see cref="_netPurchased"/>, so a
    /// client whose local save disagrees with the host's can no longer show a different world state.
    /// </summary>
    private void ApplySavedUnlockState()
    {
        if (string.IsNullOrEmpty(_persistentUnlockId)) return;
        if (NetworkManager.Singleton != null) return;

        if (!HasPersistentUnlockInSave()) return;

        ReplayPersistentUnlock();
    }

    /// <summary>True when this interactable has a persistent ID that is already unlocked in the local save.</summary>
    private bool HasPersistentUnlockInSave()
    {
        return !string.IsNullOrEmpty(_persistentUnlockId) &&
               SaveDataManager.Instance != null &&
               SaveDataManager.Instance.IsWorldObjectUnlocked(_persistentUnlockId);
    }

    /// <summary>
    /// Re-applies an already-completed persistent purchase: fires the effect and hides the stand.
    /// Idempotent — unlike a repeatable purchase (e.g. the glass repair, which has no persistent ID)
    /// a persistent unlock must only ever be replayed once per session.
    /// </summary>
    private void ReplayPersistentUnlock()
    {
        if (_persistentUnlockReplayed) return;
        _persistentUnlockReplayed = true;

        _onPurchaseConfirmed?.Invoke();
        SetAvailable(false);
    }

    /// <summary>Persists <see cref="_persistentUnlockId"/> to save data, if one is configured. No-op otherwise.</summary>
    private void PersistUnlock()
    {
        if (string.IsNullOrEmpty(_persistentUnlockId) || SaveDataManager.Instance == null) return;
        SaveDataManager.Instance.UnlockWorldObject(_persistentUnlockId);
    }

    // ─── Interactable override ─────────────────────────────────────────────────

    protected override string DefaultInteractVerb => Loc.N("Buy");

    /// <summary>Opens the purchase popup when the player clicks or presses E on this object.</summary>
    public override void Interact(PlayerInteractionController player)
    {
        if (_popupOpen || _shopItem == null || !_shopItem.IsAvailable) return;
        _currentPlayer = player;
        OpenPurchaseView();
    }

    // ─── Purchase view ─────────────────────────────────────────────────────────

    private void OpenPurchaseView()
    {
        _popupOpen = true;
        _shopItem.SetHighlightBlocked(true);

        _currentPlayer.playerMovementController.SetCanControl(false);
        _currentPlayer.SetSuspectCamMode(true);

        UIController.Instance.ShowCursor();
        UIController.Instance.ClosePlayerUI();
        UIController.Instance.HideBackButton();
        UIController.Instance.ShowBackButton(ClosePurchaseView);
        UIController.OnPauseMenuOpened += ClosePurchaseView;
        DialogueChoiceSystem.OnDialogueModeEntering += ClosePurchaseView;

        ActivateZoomCamera();
        string title = string.IsNullOrEmpty(_popupTitle) ? _shopItem.Name : _popupTitle;
        UIController.Instance.OpenShopItemPurchasePopup(_shopItem, OnBuyConfirmed, ClosePurchaseView, title);
        _drawerToLock?.SetLocked(true);
    }

    private void ClosePurchaseView()
    {
        if (!_popupOpen) return;
        _popupOpen = false;
        _shopItem.SetHighlightBlocked(false);

        UIController.OnPauseMenuOpened -= ClosePurchaseView;
        DialogueChoiceSystem.OnDialogueModeEntering -= ClosePurchaseView;

        if (_itemZoomCamera != null)
            _itemZoomCamera.gameObject.SetActive(false);

        UIController.Instance.CloseShopItemPurchasePopup();
        UIController.Instance.HideBackButton();
        UIController.Instance.HideCursor();
        UIController.Instance.ShowPlayerUI();
        _drawerToLock?.SetLocked(false);

        if (_currentPlayer != null)
        {
            _currentPlayer.SetSuspectCamMode(false);
            _currentPlayer.playerMovementController.SetCanControl(true);
            _currentPlayer = null;
        }
    }

    private void OnBuyConfirmed() => TryPurchase();

    // ─── Purchase logic ─────────────────────────────────────────────────────────

    private void TryPurchase()
    {
        if (_shopItem == null || !_shopItem.IsAvailable) return;
        if (!HasEnoughMoney()) return;

        if (NetworkObject != null && NetworkObject.IsSpawned)
        {
            // Server-authoritative: the server re-validates availability and funds, charges once,
            // then broadcasts the effect. Two players buying at the same moment can no longer both
            // be charged or both fire the effect.
            ExecutePurchaseServerRpc();
        }
        else if (HasLocalAuthority())
        {
            // Offline, or the host before this stand's NetworkObject has spawned (e.g. a cheat
            // console smash before a session is running). The effect itself (e.g.
            // BreakableGlassController.ResetGlass) publishes any replicated state from here.
            GlobalHostVariables.Instance?.SubtractMoneyFromClient(_shopItem.Price);
            _onPurchaseConfirmed?.Invoke();
            SetAvailable(false);
            PersistUnlock();
        }
        else if (GlobalHostVariables.Instance != null && GlobalHostVariables.Instance.IsSpawned && RelayKey != 0)
        {
            // This client's copy of the stand never spawned (NGO skips in-scene NetworkObjects that
            // are inactive when the client synchronises the scene), so its own RPCs can't reach the
            // host. Relay through the always-spawned GlobalHostVariables instead; the server applies
            // the purchase on its spawned copy and the effect replicates back (for the glass, via
            // the replicated glass hit count).
            Debug.LogWarning($"[WorldPurchaseActionInteractable] '{name}' is not network-spawned on this client " +
                             $"(activeInHierarchy={gameObject.activeInHierarchy}); relaying purchase via GlobalHostVariables.");
            GlobalHostVariables.Instance.RelayWorldPurchase(RelayKey);
        }
        else
        {
            // No route to the host at all. Never apply the effect locally — that would only change
            // THIS player's world.
            Debug.LogWarning($"[WorldPurchaseActionInteractable] '{name}' is not network-spawned on this client and no relay is available; purchase not sent.");
            UIController.Instance.ShowShopNotification(Loc.T(PurchaseUnavailableMessage));
            ClosePurchaseView();
            return;
        }

        UIController.Instance.ShowPurchaseNotification(Loc.T(PurchaseSuccessMessage));
        ClosePurchaseView();
    }

    /// <summary>True on the host/server, or when there is no live network session.</summary>
    private static bool HasLocalAuthority()
    {
        var nm = NetworkManager.Singleton;
        return nm == null || !nm.IsListening || nm.IsServer;
    }

    private bool HasEnoughMoney()
    {
        if (GlobalHostVariables.Instance != null &&
            GlobalHostVariables.Instance.money.Value < _shopItem.Price)
        {
            UIController.Instance.ShowShopNotification(Loc.T(NotEnoughMoneyMessage));
            return false;
        }
        return true;
    }

    // ─── Networking ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Stable identifier for this stand that is identical on every peer (the in-scene
    /// NetworkObject's GlobalObjectIdHash). Used to relay a purchase through
    /// <see cref="GlobalHostVariables"/> when this stand isn't spawned on the buying client.
    /// </summary>
    public uint RelayKey
    {
        get
        {
            var netObj = GetComponent<NetworkObject>();
            return netObj != null ? netObj.PrefabIdHash : 0u;
        }
    }

    /// <summary>Server-side lookup for <see cref="RelayKey"/>, including inactive stands.</summary>
    public static WorldPurchaseActionInteractable FindByRelayKey(uint key)
    {
        if (key == 0) return null;
        foreach (var stand in FindObjectsByType<WorldPurchaseActionInteractable>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (stand.RelayKey == key) return stand;
        }
        return null;
    }

    /// <summary>Shown when a relayed purchase targets a stand the server can't resolve.</summary>
    public static string UnavailableMessage => PurchaseUnavailableMessage;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ExecutePurchaseServerRpc(RpcParams rpcParams = default)
    {
        ServerExecutePurchase(rpcParams.Receive.SenderClientId, relayed: false);
    }

    /// <summary>
    /// Server-only. Validates, charges and applies a purchase requested by <paramref name="buyer"/>.
    /// <paramref name="relayed"/> is true when the request arrived through
    /// <see cref="GlobalHostVariables"/> because the buyer's copy of this stand isn't spawned, so
    /// refusals must be routed back through that always-spawned object too.
    /// </summary>
    public void ServerExecutePurchase(ulong buyer, bool relayed)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return;

        // Another player may have bought it a moment earlier (e.g. the glass was already repaired).
        if (!_availableLocal || _shopItem == null || !_shopItem.IsAvailable)
        {
            RejectPurchase(buyer, AlreadyPurchasedMessage, relayed);
            return;
        }

        // Charge on the server so the funds check and the deduction are atomic.
        var host = GlobalHostVariables.Instance;
        if (host != null && !host.SubtractMoney(_shopItem.Price))
        {
            RejectPurchase(buyer, NotEnoughMoneyMessage, relayed);
            return;
        }

        if (!IsSpawned)
        {
            // The host's own copy isn't spawned either, so no ClientRpc can be sent. Apply the
            // effect authoritatively here; replicated effects (e.g. the glass hit count and
            // _netAvailable) still reach every client.
            Debug.LogWarning($"[WorldPurchaseActionInteractable] '{name}' is not spawned on the server; applying relayed purchase locally.", this);
            PersistUnlock();
            _onPurchaseConfirmed?.Invoke();
            SetAvailable(false);
            return;
        }

        // Runs only on the server — the correct, authoritative place to persist the unlock.
        PersistUnlock();

        // Record the purchase authoritatively so a late joiner gets it too, not just the clients
        // that happen to be connected right now.
        if (!string.IsNullOrEmpty(_persistentUnlockId))
        {
            _persistentUnlockReplayed = true;
            _netPurchased.Value = true;
        }

        // Close the window for any concurrent request immediately, before the ClientRpc lands.
        _availableLocal = false;

        ExecutePurchaseClientRpc();
    }

    /// <summary>
    /// Fires the purchase event and deactivates this interactable on all clients.
    /// </summary>
    [ClientRpc]
    private void ExecutePurchaseClientRpc()
    {
        // A persistent purchase must not be replayed again from _netPurchased later this session.
        if (!string.IsNullOrEmpty(_persistentUnlockId))
            _persistentUnlockReplayed = true;

        _onPurchaseConfirmed?.Invoke();
        SetAvailable(false);
    }

    /// <summary>Tells only the requesting client that its purchase was refused by the server.</summary>
    private void RejectPurchase(ulong clientId, string message, bool relayed = false)
    {
        if (relayed || !IsSpawned)
        {
            GlobalHostVariables.Instance?.NotifyWorldPurchaseRejected(clientId, message);
            return;
        }

        PurchaseRejectedClientRpc(message, new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
        });
    }

    [ClientRpc]
    private void PurchaseRejectedClientRpc(string message, ClientRpcParams clientRpcParams = default)
    {
        UIController.Instance?.ShowShopNotification(Loc.TranslateSource(message));
    }

    /// <summary>
    /// Shows or hides this interactable. On the server this also writes the replicated availability
    /// so every client — current and future — converges on the same state; on a client it applies
    /// locally and is superseded by the server's value if the two ever disagree.
    /// </summary>
    public void SetAvailable(bool available)
    {
        // Write the replicated value BEFORE deactivating, so the change is queued while this
        // behaviour's GameObject is still active.
        if (IsSpawned && IsServer && _netAvailable.Value != available)
            _netAvailable.Value = available;

        ApplyAvailableLocal(available);
    }

    /// <summary>Applies availability to the local instance only, without touching networked state.</summary>
    private void ApplyAvailableLocal(bool available)
    {
        _availableLocal = available;
        _shopItem?.SetAvailable(available);

        if (gameObject.activeSelf != available)
            gameObject.SetActive(available);
    }

    /// <summary>
    /// Requests an availability change from any peer. The server propagates to all clients.
    /// Use this from server-only code when the change does not originate inside a ClientRpc.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void SetAvailableServerRpc(bool available) => SetAvailable(available);

    // ─── Camera framing ─────────────────────────────────────────────────────────

    /// <summary>
    /// Activates <see cref="_itemZoomCamera"/> using the transform already authored on it in the
    /// prefab. Unlike <see cref="WorldShopItemInteractable"/>'s equivalent method — which
    /// auto-frames a physical pickup item using renderer bounds — a purchase stand's camera is a
    /// fixed, designer-placed shot of the stand/kiosk itself, so it must always win outright and
    /// never be recomputed or skipped based on renderer/ray-camera lookups.
    /// </summary>
    private void ActivateZoomCamera()
    {
        if (_itemZoomCamera == null) return;
        _itemZoomCamera.gameObject.SetActive(true);
    }
}
