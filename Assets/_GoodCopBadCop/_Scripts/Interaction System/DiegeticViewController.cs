using System.Collections.Generic;
using GoodCopBadCop.Input;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Reusable base class for any diegetic first-person view (tool locker, puzzle panels, etc.).
/// Handles the camera, mouse panning, player state (movement, cursor, arms, body) and exit key.
/// Subclasses override <see cref="OnOpened"/>, <see cref="OnClosed"/>, and <see cref="OnUpdate"/>
/// to add their own interaction logic.
/// </summary>
public abstract class DiegeticViewController : MonoBehaviour
{
    [Header("View Camera")]
    [Tooltip("The CinemachineCamera that becomes active while this view is open.")]
    [SerializeField] private CinemachineCamera _viewCamera;

    [Header("Camera Pan")]
    [Tooltip("Maximum horizontal pan distance (world units) from the camera's resting position.")]
    [SerializeField] private float _maxPanX = 0.15f;

    [Tooltip("Maximum vertical pan distance (world units) when the cursor is above centre.")]
    [SerializeField] private float _maxPanUp = 0.05f;

    [Tooltip("Maximum vertical pan distance (world units) when the cursor is below centre.")]
    [SerializeField] private float _maxPanDown = 0.2f;

    [Header("Controls")]
    [Tooltip("Key the player presses to exit this view.")]
    [SerializeField] private KeyCode _exitKey = KeyCode.Q;

    // ─── Protected access for subclasses ─────────────────────────────────────

    /// <summary>Whether this view is currently open.</summary>
    protected bool IsActive { get; private set; }

    /// <summary>Public read of <see cref="IsActive"/> (used by <see cref="DiegeticOccupancy"/>'s leak guard).</summary>
    public bool IsOpen => IsActive;

    /// <summary>
    /// True while ANY diegetic view is open on this client.
    /// Used by external systems (e.g. <see cref="UIController"/>) to suppress
    /// input handling that would conflict with the view's own exit-key logic.
    /// </summary>
    public static bool IsAnyViewActive { get; private set; }

    /// <summary>
    /// The currently active diegetic view instance, or null if none is open.
    /// Use <c>DiegeticViewController.Current?.Close()</c> to dismiss whichever
    /// view is open without knowing its concrete type.
    /// </summary>
    public static DiegeticViewController Current { get; private set; }

    // Domain reload is disabled for Play Mode, so statics survive between sessions. Without this,
    // exiting Play while a view was open would leave IsAnyViewActive stuck true next session and
    // block every interactable that checks it.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        IsAnyViewActive = false;
        Current = null;
    }

    /// <summary>The interaction controller of the player who opened this view.</summary>
    protected PlayerInteractionController Player { get; private set; }

    // Cursor-driven views share the same hit tests and Use Item binding on both devices.
    protected virtual bool UsesPointer => false;
    protected virtual bool StickPansView => false;
    protected virtual bool PointerBlocked => false;
    private Vector2 _padPosition;
    private Image _padCursor;
    private bool _padActive;
    public Vector2 PointerPosition => _padActive ? Vector2.Scale(_padPosition, new Vector2(Screen.width, Screen.height))
        : (Vector2)Input.mousePosition;
    protected bool PointerDown => _padActive ? RebindableInput.GetGamepadDown(GameAction.UseItem) : Input.GetMouseButtonDown(0);
    protected bool PointerHeld => _padActive ? RebindableInput.GetGamepadHeld(GameAction.UseItem) : Input.GetMouseButton(0);

    private void UpdatePointer()
    {
        var pad = Gamepad.current;
        _padActive = ActiveInputDeviceTracker.IsGamepad && pad != null;
        if (_padCursor) _padCursor.enabled = _padActive && !PointerBlocked;
        if (PointerBlocked) return;
        if (!_padActive)
        {
            if (!Cursor.visible) UIController.Instance.ShowCursor();
            return;
        }
        // Keep the mouse free for device switching without drawing two pointers.
        if (Cursor.visible) Cursor.visible = false;

        if (!_padCursor)
        {
            var hud = UIController.Instance.GetComponentInParent<Canvas>().rootCanvas;
            _padCursor = new GameObject("Controller pointer", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            _padCursor.transform.SetParent(hud.transform, false);
            _padCursor.gameObject.layer = hud.gameObject.layer;
            _padCursor.raycastTarget = false;
            _padCursor.sprite = Player.reticle.reticle.sprite;
            _padCursor.rectTransform.sizeDelta = Vector2.one * 24f;
            var edge = _padCursor.gameObject.AddComponent<Outline>();
            edge.effectColor = Color.black;
        }
        Vector2 stick = pad.leftStick.ReadValue();
        if (stick.sqrMagnitude < .01f) stick = pad.rightStick.ReadValue();
        Vector2 dpad = pad.dpad.ReadValue();
        if (dpad != Vector2.zero) stick = dpad * .65f;
        Vector2 delta = stick * (stick.magnitude * Time.unscaledDeltaTime * .95f);
        _padPosition.x = Mathf.Clamp(_padPosition.x + delta.x * Screen.height / Screen.width, .005f, .995f);
        _padPosition.y = Mathf.Clamp(_padPosition.y + delta.y, .01f, .99f);
        _padCursor.rectTransform.position = PointerPosition;
    }

    /// <summary>
    /// The rendering camera (CinemachineBrain) that subclasses should use for
    /// screen-to-world raycasts. This is the camera that actually composites the
    /// active virtual camera, so its perspective matches what the player sees.
    /// </summary>
    protected Camera RaycastCamera => PlayerInstance.Instance?.GetCamera();

    /// <summary>The CinemachineCamera that becomes active while this view is open.</summary>
    protected CinemachineCamera ViewCamera => _viewCamera;

    // ─── Private state ────────────────────────────────────────────────────────

    private Quaternion _baseCameraRotation;
    private Vector3 _baseCameraPosition;
    private GameObject _playerArms;
    private GameObject _playerBody;
    private PlayerInstance _playerInstance;

    /// <summary>
    /// Other connected players' body meshes hidden locally (on this client only) for the
    /// duration of the view, so they can't visually stand between the camera and the
    /// diegetic view's contents (e.g. the tool locker's shelves). Restored on <see cref="Close"/>.
    /// </summary>
    private readonly List<GameObject> _hiddenOtherPlayerBodies = new();

    /// <summary>
    /// Renderers disabled locally by <see cref="HideHeldItems"/>: the local held item, the
    /// player-root LineRenderers (throw arc), and other players' proxy held items. Restored on close.
    /// </summary>
    private readonly List<Renderer> _hiddenHeldItemRenderers = new();

    /// <summary>Local held item whose renderers are currently hidden; used to catch items acquired mid-view.</summary>
    private PickableObject _hiddenLocalHeldObject;
    private PlayerPickupController _localPickup;

    /// <summary>Cached outdoor/indoor state at the moment this view opened, restored on close.</summary>
    private bool _preOpenLightActive;

    /// <summary>Player whose cutscene-state event this view listens to while open (dialogue kick-out).</summary>
    private PlayerInstance _cutsceneWatchPlayer;

    /// <summary>
    /// True while the local player is in any dialogue: a locked dialogue mode, a scripted
    /// runner sequence (incl. megaphone), a world conversation, or an unlocked megaphone
    /// (which only sets the cutscene flag). Diegetic views must not stay open in any of these.
    /// </summary>
    public static bool IsLocalPlayerInDialogue()
    {
        if (DialogueChoiceSystem.IsInDialogueMode) return true;
        if (SuspectWorldDialogue.IsLocalPlayerInConversation) return true;
        PlayerInstance local = PlayerInstance.Instance;
        return local != null && local.IsInCutscene;
    }

    private void HandleCutsceneStateChanged(bool isInCutscene)
    {
        if (isInCutscene && IsActive)
            Close();
    }

    // ─── Public API ──────────────────────────────────────────────────────────

    /// <summary>
    /// Opens this diegetic view for <paramref name="player"/>.
    /// Activates the view camera, disables player movement and standard interaction,
    /// shows the cursor, and hides the player arms and body mesh.
    /// Calls <see cref="OnOpened"/> after setup is complete.
    /// </summary>
    /// <returns>
    /// True if the view actually opened. False if it was refused (already active, or the local
    /// player is in dialogue) — callers that claimed occupancy or opened networked state before
    /// calling this must roll it back, otherwise the interactable stays "busy" forever.
    /// </returns>
    public bool Open(PlayerInteractionController player)
    {
        if (IsActive) return false;

        // Never open while the local player is in any dialogue (locked or unlocked megaphone,
        // scripted runner sequence, world conversation). The dialogue's exit path restores
        // gameplay state (hides the back button/cursor, unlocks movement) without knowing about
        // the view, which would leave the view's camera latched on with no way out.
        if (IsLocalPlayerInDialogue()) return false;

        // Put the guidebook away (with full control restore) before taking the lock below.
        // Otherwise hiding Player_Arms trips the guidebook's hidden-rig safety net, which closes
        // it WITHOUT restoring movement/look — and Close() here only restores CanControl, leaving
        // the player frozen after exiting the view until the book is toggled again.
        GuidebookController.CloseLocalGuidebook();

        Player = player;
        IsActive = true;
        IsAnyViewActive = true;
        Current = this;
        _padPosition = new Vector2(.5f, .5f);
        _padActive = false;

        // Activate the view camera — Cinemachine blends to it automatically.
        if (_viewCamera != null)
        {
            _baseCameraRotation = _viewCamera.transform.rotation;
            _baseCameraPosition = _viewCamera.transform.position;
            _viewCamera.gameObject.SetActive(true);
        }

        // Disable movement and camera look; the view camera is the authority.
        player.playerMovementController.SetCanControl(false);

        // Suppress the standard interaction/reticle system.
        player.SetSuspectCamMode(true);

        // Show cursor so the player can point at objects.
        UIController.Instance.ShowCursor();
        if (ShowBackButton)
            UIController.Instance.ShowBackButton(Close);

        // Hide the main HUD while any diegetic view (tool locker, mini fridge, task
        // checklist, etc.) is open — it has no reason to be visible over these close-up,
        // cursor-driven views, and it would otherwise overlap the view's own UI.
        // The back button above is tracked independently of playerUI, so it still works.
        UIController.Instance.ClosePlayerUI();

        // Hide first-person arms so they don't occlude the view.
        _playerArms = HidePlayerArms
            ? player.transform.Find("CinemachineCamera/Arms_Socket/Player_Arms")?.gameObject
            : null;
        if (_playerArms != null)
            _playerArms.SetActive(false);

        // Hide the body mesh to prevent it clipping into the camera view.
        _playerBody = player.transform.Find("Art")?.gameObject;
        if (_playerBody != null)
            _playerBody.SetActive(false);

        // Hide every other connected player's body too — this is a local, client-side-only
        // toggle (like the one above), so it doesn't affect what anyone else sees. Without it,
        // the other player standing near this locker/panel would visually block the view's contents.
        HideOtherPlayers();

        if (HideHeldItems)
            HideHeldItemRenderers(player);

        // Diegetic views must never leave the player's point light off — force it on
        // regardless of any indoor/outdoor state or other system that may have hidden it,
        // and remember whether it was already off so Close() can restore the true state.
        _playerInstance = ForcePlayerLightOn ? player.GetComponent<PlayerInstance>() : null;
        if (_playerInstance != null)
        {
            _preOpenLightActive = _playerInstance.IsOutsideLocal;
            _playerInstance.SetPlayerLightActive(true);
        }

        // Kick the player out of this view the moment any dialogue starts. Every dialogue entry
        // (DialogueChoiceSystem lock paths, ScriptedDialogueRunner incl. unlocked megaphone,
        // SuspectWorldDialogue) flags the local player as in-cutscene, so this one hook covers all.
        _cutsceneWatchPlayer = player.GetComponent<PlayerInstance>();
        if (_cutsceneWatchPlayer != null)
            _cutsceneWatchPlayer.OnCutsceneStateChanged += HandleCutsceneStateChanged;

        OnOpened();

        // "{0} {text}" prompt ({0} = LMB / RT icon) on the shared ControlHintsOverlay (outside the hidden Player HUD).
        string prompt = ActionPromptText;
        if (!string.IsNullOrEmpty(prompt))
        {
            _actionPromptHint ??= new ControlHint { useAction = true, action = GameAction.UseItem };
            _actionPromptHint.text = prompt;
            _actionPromptHint.gamepadText = GamepadActionPromptText;
            _actionPromptHint.gamepadSprite = GamepadActionPromptSprite;
            if (UsesPointer)
                ControlHintsOverlay.Show(this, new[] {
                    new ControlHint { text = Loc.N("{0} to move"), gamepadControlPath = "dpad/vertical", showFor = ControlHintDevice.GamepadOnly },
                    _actionPromptHint
                });
            else ControlHintsOverlay.Show(this, _actionPromptHint);
        }

        return true;
    }

    /// <summary>Reused hint for the view's LMB / RT prompt (Use Item, rebind-aware on both devices).</summary>
    private ControlHint _actionPromptHint;

    /// <summary>
    /// Closes this view and fully restores normal player controls.
    /// Calls <see cref="OnClosed"/> before tearing down generic state so subclasses
    /// still have access to <see cref="Player"/> during their cleanup.
    /// </summary>
    public void Close()
    {
        if (!IsActive) return;
        IsActive = false;
        IsAnyViewActive = false;
        Current = null;

        if (_cutsceneWatchPlayer != null)
        {
            _cutsceneWatchPlayer.OnCutsceneStateChanged -= HandleCutsceneStateChanged;
            _cutsceneWatchPlayer = null;
        }

        if (_padCursor) Destroy(_padCursor.gameObject);
        _padActive = false;
        // Give subclass a chance to clean up while Player is still valid.
        OnClosed();

        ControlHintsOverlay.Hide(this);

        if (_viewCamera != null)
        {
            _viewCamera.transform.SetPositionAndRotation(_baseCameraPosition, _baseCameraRotation);
            _viewCamera.gameObject.SetActive(false);
        }

        // Cache before nulling so we can re-apply pickup state after arms are re-enabled.
        PlayerInteractionController closingPlayer = Player;
        if (Player != null)
        {
            Player.playerMovementController.SetCanControl(true);
            Player.SetSuspectCamMode(false);
            Player = null;
        }

        UIController.Instance.HideCursor();
        if (ShowBackButton)
            UIController.Instance.HideBackButton();

        // Restore the main HUD. ShowPlayerUI() itself guards against popping the HUD
        // back up mid-cutscene/dialogue, so this is safe even if a scripted sequence
        // started while the view was open.
        UIController.Instance.ShowPlayerUI();

        // Restore the point light to whatever the real outdoor/indoor state dictates —
        // do not leave it force-enabled beyond the lifetime of this view.
        if (_playerInstance != null)
        {
            _playerInstance.SetPlayerLightActive(_preOpenLightActive);
            _playerInstance = null;
        }

        if (_playerArms != null)
        {
            _playerArms.SetActive(true);
            _playerArms = null;

            // On host, SpawnAndPickUpClientRpc fires synchronously within the purchase
            // call stack while the arms Animator is inactive. Unity resets all Animator
            // parameters to defaults on re-enable (keepAnimatorStateOnDisable = false),
            // which clears any pickupAnimBool set during that window. Re-apply it now
            // so the hold animation matches the actual held item.
            ReapplyHeldItemAnimatorState(closingPlayer);
        }

        if (_playerBody != null)
        {
            _playerBody.SetActive(true);
            _playerBody = null;
        }

        ShowOtherPlayers();
        RestoreHeldItemRenderers();
    }

    /// <summary>
    /// Locally disables renderers on the local player's held world item, the player-root
    /// LineRenderers (throw arc), and every other player's proxy held item. Held items follow
    /// the hand socket via ParentConstraint rather than parenting, so hiding Player_Arms/Art
    /// leaves them floating in front of the view camera. Renderer-only: the item is a live
    /// NetworkObject and must never be SetActive(false).
    /// </summary>
    private void HideHeldItemRenderers(PlayerInteractionController player)
    {
        _localPickup = player.GetComponent<PlayerPickupController>();
        HideLocalHeldObject();

        foreach (LineRenderer line in player.GetComponentsInChildren<LineRenderer>())
            HideRenderer(line);

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null) return;

        NetworkObject localPlayerObject = player.GetComponent<NetworkObject>();
        foreach (var client in networkManager.ConnectedClientsList)
        {
            NetworkObject playerObject = client.PlayerObject;
            if (playerObject == null || playerObject == localPlayerObject) continue;

            PickableObject otherHeld = playerObject.GetComponent<PlayerPickupController>()?.ProxyHeldObject;
            if (otherHeld != null)
                HideRenderersUnder(otherHeld.gameObject);
        }
    }

    /// <summary>Hides the local held item's renderers and remembers which item was hidden.</summary>
    private void HideLocalHeldObject()
    {
        _hiddenLocalHeldObject = _localPickup != null ? _localPickup.HeldObject : null;
        if (_hiddenLocalHeldObject != null)
            HideRenderersUnder(_hiddenLocalHeldObject.gameObject);
    }

    private void HideRenderersUnder(GameObject root)
    {
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            HideRenderer(r);
    }

    private void HideRenderer(Renderer r)
    {
        if (r == null || !r.enabled || _hiddenHeldItemRenderers.Contains(r)) return;
        r.enabled = false;
        _hiddenHeldItemRenderers.Add(r);
    }

    /// <summary>Re-enables only the renderers hidden by <see cref="HideHeldItemRenderers"/>.</summary>
    private void RestoreHeldItemRenderers()
    {
        foreach (Renderer r in _hiddenHeldItemRenderers)
            if (r != null)
                r.enabled = true;

        _hiddenHeldItemRenderers.Clear();
        _hiddenLocalHeldObject = null;
        _localPickup = null;
    }

    /// <summary>
    /// Re-applies the currently held item's <see cref="PickableItemData.pickupAnimBool"/>
    /// to the local animators directly. Called after the arm GameObject is re-enabled to
    /// counteract the Animator parameter reset that Unity performs on re-activation.
    /// Uses <see cref="PlayerAnimationController.SetAnimBoolLocal"/> to avoid sending a
    /// redundant RPC (the original RPC from <see cref="PickableObject.OnEquipped"/> already
    /// handles all other clients).
    /// </summary>
    internal static void ReapplyHeldItemAnimatorState(PlayerInteractionController player)
    {
        if (player == null) return;
        PlayerPickupController pickup = player.GetComponent<PlayerPickupController>();
        PickableItemData itemData = pickup?.HeldObject?.ItemData;
        if (itemData == null || string.IsNullOrEmpty(itemData.pickupAnimBool)) return;
        PlayerAnimationController pac = player.GetComponent<PlayerAnimationController>();
        pac?.SetAnimBoolLocal(itemData.pickupAnimBool, true);
    }

    /// <summary>
    /// Hides the body mesh ("Art" child) of every connected player other than the one opening
    /// this view. Purely a local visibility toggle on this client — it never touches network
    /// state — so it's safe even though only the opening client runs this view at all.
    /// Tracks what it hid so <see cref="ShowOtherPlayers"/> can restore exactly that set.
    /// </summary>
    private void HideOtherPlayers()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null) return;

        NetworkObject localPlayerObject = Player?.GetComponent<NetworkObject>();

        foreach (var client in networkManager.ConnectedClientsList)
        {
            NetworkObject playerObject = client.PlayerObject;
            if (playerObject == null || playerObject == localPlayerObject) continue;

            GameObject otherBody = playerObject.transform.Find("Art")?.gameObject;
            if (otherBody == null || !otherBody.activeSelf) continue;

            otherBody.SetActive(false);
            _hiddenOtherPlayerBodies.Add(otherBody);
        }
    }

    /// <summary>Restores visibility of every player body hidden by <see cref="HideOtherPlayers"/>.</summary>
    private void ShowOtherPlayers()
    {
        foreach (GameObject body in _hiddenOtherPlayerBodies)
            if (body != null)
                body.SetActive(true);

        _hiddenOtherPlayerBodies.Clear();
    }

    // ─── Subclass hooks ──────────────────────────────────────────────────────

    /// <summary>Called once after all generic open logic has run. Override to set up subclass state.</summary>
    protected virtual void OnOpened() { }

    /// <summary>
    /// Called at the start of <see cref="Close"/>, before generic teardown.
    /// <see cref="Player"/> is still valid here.
    /// Override to perform subclass-specific cleanup.
    /// </summary>
    protected virtual void OnClosed() { }

    /// <summary>
    /// Called every frame while this view is active, after the exit-key check and camera pan.
    /// Override to handle custom interaction logic (raycasts, input, etc.).
    /// </summary>
    protected virtual void OnUpdate() { }

    /// <summary>
    /// When overridden to return true, suppresses camera panning for that frame.
    /// Use this to freeze the view while a popup or overlay is open.
    /// </summary>
    protected virtual bool SuppressCameraMovement => false;

    /// <summary>
    /// When overridden to return false, the back button is not shown while this view
    /// is open. Useful for views that exit via their own input (e.g. mouse release).
    /// Defaults to true.
    /// </summary>
    protected virtual bool ShowBackButton => true;

    /// <summary>
    /// When overridden to return false, the first-person arms stay visible while this view
    /// is open (e.g. zooming on a document the player is still holding). Defaults to true.
    /// Read once inside <see cref="Open"/>.
    /// </summary>
    protected virtual bool HidePlayerArms => true;

    /// <summary>
    /// When overridden to return true, held world items (local + other players' proxies) and the
    /// throw arc are hidden locally while this view is open, including items acquired mid-view.
    /// Defaults to false. Read once inside <see cref="Open"/>.
    /// </summary>
    protected virtual bool HideHeldItems => false;

    /// <summary>
    /// When true (default), the player's point light is forced on for the lifetime of the view
    /// and restored on close. Views that must not affect scene lighting (held item zoom) return false.
    /// </summary>
    protected virtual bool ForcePlayerLightOn => true;

    /// <summary>
    /// Full prompt sentence for the LMB / RT row (a <see cref="ControlHintsOverlay"/> row) while this view is open,
    /// with "{0}" where the icon goes (<see cref="IconPrompt"/>), e.g. "{0} to interact" or "Hold {0} to rotate".
    /// Return null for look-only views where LMB does nothing.
    /// Read once inside <see cref="Open"/>; the prompt is hidden on <see cref="Close"/>.
    /// </summary>
    protected virtual string ActionPromptText => Loc.N("{0} to interact");

    /// <summary>
    /// Optional sentence used instead of <see cref="ActionPromptText"/> while a gamepad is active
    /// (e.g. "{0} to pull" for the lever's stick control). Null = same text as keyboard/mouse.
    /// </summary>
    protected virtual string GamepadActionPromptText => null;

    /// <summary>
    /// Optional icon used instead of the Use Item (RT) icon while a gamepad is active
    /// (e.g. the left stick for the lever). Null = rebind-aware Use Item icon.
    /// </summary>
    protected virtual Sprite GamepadActionPromptSprite => null;

    /// <summary>
    /// Called when the player presses the exit key. Defaults to <see cref="Close"/>.
    /// Override to intercept the key — for example, to dismiss a popup before closing the view.
    /// </summary>
    protected virtual void OnExitKeyPressed() => Close();

    // ─── MonoBehaviour ───────────────────────────────────────────────────────

    /// <summary>
    /// Virtual so subclasses can poll their own open input while inactive
    /// (see <see cref="HeldItemZoomView"/>). Overrides must call base.Update().
    /// </summary>
    protected virtual void Update()
    {
        if (!IsActive) return;

        // Safety net for any dialogue path that bypasses the cutscene event: never leave a
        // view open underneath a dialogue (soft-lock: exit input/back button get taken over).
        if (IsLocalPlayerInDialogue())
        {
            Close();
            return;
        }

        // Catch items acquired while the view is open (e.g. a shop purchase that keeps the view up).
        if (_localPickup != null && _localPickup.HeldObject != _hiddenLocalHeldObject)
            HideLocalHeldObject();

        // Don't process any input or interaction while the game is paused.
        if (UIController.Instance != null && UIController.Instance.IsPaused)
        {
            if (_padCursor) _padCursor.enabled = false;
            return;
        }
        if (UsesPointer) UpdatePointer();

        if (Input.GetKeyDown(_exitKey))
        {
            OnExitKeyPressed();
            return;
        }

        if (!SuppressCameraMovement)
            HandleCameraMovement();
        OnUpdate();
    }

    // ─── Private helpers ─────────────────────────────────────────────────────

    /// <summary>
    /// Translates the view camera based on cursor position relative to the screen centre.
    /// Cursor at centre = no offset; cursor at screen edge = full pan limit.
    /// The offset is expressed in the camera's local XY plane so it works regardless
    /// of the camera's world orientation.
    /// </summary>
    private void HandleCameraMovement()
    {
        if (_viewCamera == null) return;

        // Phone Play can leave the desktop pointer several screens outside the Game view.
        Vector2 pointer = PointerPosition;
        if (StickPansView && ActiveInputDeviceTracker.IsGamepad && Gamepad.current != null)
            pointer = Vector2.Scale(Gamepad.current.rightStick.ReadValue() * .49f + Vector2.one * .5f, new Vector2(Screen.width, Screen.height));
        else if ((!UsesPointer && ActiveInputDeviceTracker.IsGamepad) || !new Rect(0, 0, Screen.width, Screen.height).Contains(pointer))
        {
            _viewCamera.transform.position = _baseCameraPosition;
            return;
        }
        float normX = pointer.x / Screen.width * 2f - 1f;
        float normY = pointer.y / Screen.height * 2f - 1f;

        float panY = normY >= 0f ? normY * _maxPanUp : normY * _maxPanDown;
        Vector3 localOffset = new Vector3(normX * _maxPanX, panY, 0f);
        _viewCamera.transform.position = _baseCameraPosition + _baseCameraRotation * localOffset;
    }
}
