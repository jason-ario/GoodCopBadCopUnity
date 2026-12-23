using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Turns any <see cref="ShopItem"/> placed freely in the world into a purchasable interactable.
/// Add this component alongside <see cref="ShopItem"/> on the item's root GameObject.
/// The GameObject must have a <see cref="NetworkObject"/>, a collider on the interact layer,
/// and a <see cref="HighlightEffect"/> (auto-required by the <see cref="Interactable"/> base).
///
/// When the player interacts with the item:
///   - Player movement and interaction are suppressed.
///   - The optional <see cref="_itemZoomCamera"/> blends in, framing the item.
///   - The shared purchase popup is shown.
///   - On confirm: the item is despawned for all clients.
///   - On cancel or day start: the item is restocked for all clients.
/// </summary>
[RequireComponent(typeof(ShopItem))]
public class WorldShopItemInteractable : Interactable
{
    [Header("Zoom Camera")]
    [Tooltip("Optional CinemachineCamera that activates and zooms in on this item during purchase. Leave empty to skip zoom.")]
    [SerializeField] private CinemachineCamera _itemZoomCamera;

    [Header("Despawn Behaviour")]
    [Tooltip("When true, the item is hidden for all clients after a successful purchase (default shop behaviour). " +
             "Set to false for pile-style items that should remain in the world regardless of how many times they are purchased.")]
    [SerializeField] private bool _despawnOnPurchase = true;

    [Header("Drawer Lock")]
    [Tooltip("Optional drawer to lock for all clients while the purchase view is open. " +
             "Assign this when the item lives inside a drawer that should not be moved during purchase.")]
    [SerializeField] private Drawer _drawerToLock;

    [Header("Anomaly Unlock Gate")]
    [Tooltip("Optional. A sibling object (e.g. a drawer 'Tape' label) that should only be visible while " +
             "this item's ShopItem.IsUnlockRequirementMet() is true — i.e. it shows and hides in lockstep " +
             "with this pile as its anomaly category unlocks.")]
    [SerializeField] private GameObject _unlockLabel;

    // ─── Runtime state ────────────────────────────────────────────────────────

    private ShopItem _shopItem;
    private PlayerInteractionController _currentPlayer;
    private bool _popupOpen;
    public event System.Action CheckoutChanged;
    public bool CheckingOut => _popupOpen;
    protected override bool WhiteHoverOutline => true;

    // ─── Constants ────────────────────────────────────────────────────────────

    private static string HoldingObjectMessage   => Loc.T("Put down what you're holding first!");
    private static string PurchaseSuccessMessage => Loc.T("Item purchased!");
    private static string NotEnoughMoneyMessage  => Loc.T("Not enough coupons!");
    private const float  ZoomPaddingMultiplier  = 1.5f;

    // ─── Lifecycle ────────────────────────────────────────────────────────────

    protected override void Awake()
    {
        base.Awake();
        _shopItem = GetComponent<ShopItem>();

        // Mirror the shop item's name as the interaction tooltip.
        if (_shopItem != null && string.IsNullOrEmpty(interactText))
            interactText = _shopItem.Name;

        // The unlock gate is purely local presentation derived from the (day-driven) anomaly
        // unlock state, so it must not depend on the network spawn lifecycle. Subscribing here
        // (paired with OnDestroy) keeps the pile and its tape label correct on late joiners even
        // if OnNetworkSpawn is skipped or runs before the client's day has been applied.
        AnomalyUnlockManager.OnAnomalyUnlocked += OnAnomalyUnlocked;
        CampaignManager.OnDayChanged += OnCampaignDayChanged;
    }

    private void Start()
    {
        // Authored scene state has every tape label visible; hide gated labels immediately on
        // every peer instead of waiting for a network spawn (the pile itself waits for spawn).
        ApplyUnlockGate();
    }

    public override void OnNetworkSpawn()
    {
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart += OnDayStart;

        ApplyUnlockGate();
    }

    public override void OnNetworkDespawn()
    {
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart -= OnDayStart;
    }

    public override void OnDestroy()
    {
        AnomalyUnlockManager.OnAnomalyUnlocked -= OnAnomalyUnlocked;
        CampaignManager.OnDayChanged -= OnCampaignDayChanged;
        base.OnDestroy();
    }

    // ─── Interactable override ────────────────────────────────────────────────

    /// <summary>
    /// Keeps unavailable world shop items out of the player's targeting pass as well as blocking
    /// their purchase popup. This prevents tutorial-gated piles from showing an interaction prompt
    /// before the relevant tutorial unlocks their <see cref="ShopItem"/>.
    /// </summary>
    public override bool IsInteractable => _onDisplay && base.IsInteractable && _shopItem != null && _shopItem.IsAvailable;

    private bool _onDisplay = true;

    // A different customer can change a shared display during checkout.
    public void SetOnDisplay(bool visible)
    {
        _onDisplay = visible;
        if (visible) return;
        ClosePurchaseView();
        Highlight(false);
    }


    protected override string DefaultInteractVerb => Loc.N("Buy");

    /// <summary>Opens the purchase view when the player clicks or presses E on this item.</summary>
    public override void Interact(PlayerInteractionController player)
    {
        if (_popupOpen || !IsInteractable) return;
        _currentPlayer = player;
        OpenPurchaseView();
    }

    // ─── Purchase view ────────────────────────────────────────────────────────

    private void OpenPurchaseView()
    {
        _popupOpen = true;
        CheckoutChanged?.Invoke();
        _shopItem.SetHighlightBlocked(true);

        // Suspend player movement and standard interaction.
        _currentPlayer.playerMovementController.SetCanControl(false);
        _currentPlayer.SetSuspectCamMode(true);

        UIController.Instance.ShowCursor();
        UIController.Instance.ClosePlayerUI();
        UIController.Instance.HideBackButton();
        UIController.Instance.ShowBackButton(ClosePurchaseView);
        UIController.OnPauseMenuOpened += ClosePurchaseView;
        DialogueChoiceSystem.OnDialogueModeEntering += ClosePurchaseView;

        ActivateZoomCamera();
        UIController.Instance.OpenShopItemPurchasePopup(_shopItem, OnBuyConfirmed, ClosePurchaseView);
        _drawerToLock?.SetLocked(true);
    }

    private void ClosePurchaseView()
    {
        if (!_popupOpen) return;
        _popupOpen = false;
        CheckoutChanged?.Invoke();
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

    // ─── Purchase logic ───────────────────────────────────────────────────────

    private void TryPurchase()
    {
        if (!_popupOpen || !IsInteractable) return;

        PlayerPickupController pickup = GetLocalPlayerPickup();
        if (pickup == null)
        {
            Debug.LogError("WorldShopItemInteractable: could not find local PlayerPickupController.");
            return;
        }

        ShopPurchaseAction customAction = _shopItem.CustomPurchaseAction;

        if (customAction != null)
        {
            if (customAction.RequiresEmptyHands && pickup.IsHoldingObject)
            {
                UIController.Instance.ShowShopNotification(HoldingObjectMessage);
                return;
            }
            if (!customAction.CanExecute(pickup, out string blockedMessage))
            {
                if (!string.IsNullOrEmpty(blockedMessage))
                    UIController.Instance.ShowShopNotification(blockedMessage);
                return;
            }
            if (!HasEnoughMoney()) return;
            customAction.Execute(pickup, _shopItem.Price);
        }
        else
        {
            if (pickup.IsHoldingObject)
            {
                UIController.Instance.ShowShopNotification(HoldingObjectMessage);
                return;
            }
            if (!HasEnoughMoney()) return;
            pickup.PurchaseAndPickUp(_shopItem.pickableItemData, _shopItem.Price, pickup.holdPoint);
        }

        UIController.Instance.ShowPurchaseNotification(PurchaseSuccessMessage);
        if (_despawnOnPurchase)
            DespawnItemServerRpc();
        ClosePurchaseView();
    }

    private bool HasEnoughMoney()
    {
        if (GlobalHostVariables.Instance != null && GlobalHostVariables.Instance.money.Value < _shopItem.Price)
        {
            UIController.Instance.ShowShopNotification(NotEnoughMoneyMessage);
            return false;
        }
        return true;
    }

    // ─── Networking ───────────────────────────────────────────────────────────

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void DespawnItemServerRpc() => DespawnItemClientRpc();

    /// <summary>Hides the item for all clients after a successful purchase.</summary>
    [ClientRpc]
    private void DespawnItemClientRpc()
    {
        _shopItem.SetAvailable(false);
        _shopItem.gameObject.SetActive(false);
    }

    private void OnDayStart()
    {
        if (!IsServer) return;
        RestockClientRpc();
    }

    /// <summary>Re-shows the item for all clients at the start of each new day, unless it is still
    /// gated behind an anomaly-category unlock (see <see cref="ApplyUnlockGate"/>).</summary>
    [ClientRpc]
    private void RestockClientRpc()
    {
        ApplyUnlockGate();
    }

    // ─── Anomaly unlock gating ────────────────────────────────────────────────

    private void OnAnomalyUnlocked(string typeName) => ApplyUnlockGate();

    private void OnCampaignDayChanged(int day) => ApplyUnlockGate();

    /// <summary>
    /// Shows or hides this pile (and its optional <see cref="_unlockLabel"/>) to match
    /// <see cref="ShopItem.IsUnlockRequirementMet"/>. Items with no required anomaly type always
    /// resolve to available/true here, so this is a no-op for ordinary shop items.
    /// </summary>
    private void ApplyUnlockGate()
    {
        if (_shopItem == null) return;

        bool unlocked = _shopItem.IsUnlockRequirementMet();
        _shopItem.SetAvailable(unlocked);

        // Only toggle this NetworkObject's own GameObject once it is spawned: NGO's server start
        // sweep (ServerSpawnSceneObjectsOnStartSweep) skips inactive in-scene objects, and Start()
        // runs in the menu before the host starts, so deactivating early would leave the pile
        // permanently unspawned. The tape label is a plain sibling and is always safe to toggle.
        if (IsSpawned)
            gameObject.SetActive(unlocked);

        if (_unlockLabel != null)
            _unlockLabel.SetActive(unlocked);
    }

    // ─── Camera framing ───────────────────────────────────────────────────────

    private void ActivateZoomCamera()
    {
        if (_itemZoomCamera == null) return;

        // Auto-frame the camera on the item's renderer bounds when possible. This is a
        // best-effort enhancement, not a prerequisite — if renderers or the local player's
        // camera can't be resolved, fall through and activate using the transform already
        // authored on the camera in the prefab instead of leaving it inactive.
        Renderer[] renderers = _shopItem.GetComponentsInChildren<Renderer>();
        Camera rayCam = PlayerInstance.Instance?.GetCamera();
        if (renderers.Length > 0 && rayCam != null)
        {
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer r in renderers)
                bounds.Encapsulate(r.bounds);

            Vector3 dir      = (bounds.center - rayCam.transform.position).normalized;
            float   fovRad   = _itemZoomCamera.Lens.FieldOfView * Mathf.Deg2Rad;
            float   radius   = bounds.extents.magnitude * ZoomPaddingMultiplier;
            float   distance = radius / Mathf.Sin(fovRad * 0.5f);

            _itemZoomCamera.transform.position = bounds.center - dir * distance;
            _itemZoomCamera.transform.LookAt(bounds.center);
        }

        _itemZoomCamera.gameObject.SetActive(true);
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static PlayerPickupController GetLocalPlayerPickup()
    {
        if (PlayerInstance.Instance == null) return null;
        return PlayerInstance.Instance.GetComponent<PlayerPickupController>();
    }
}
