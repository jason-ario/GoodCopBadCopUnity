using System.Collections;
using DG.Tweening;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// A pickable polaroid camera that supports a two-phase flow:
///
///   1. Pick up the camera (LMB — standard <see cref="PickableObject"/> pickup).
///   2. LMB while holding → enter camera mode: enables the viewfinder Unity Camera,
///      sets the "usingTool" animator bool, disables world interaction.
///   3. LMB inside camera mode → take a photo: captures the viewfinder render texture,
///      JPG-encodes it, spawns a polaroid <see cref="NetworkObject"/> at <see cref="_photoSpawnPoint"/>,
///      broadcasts the encoded photo bytes to every client so all players see the same image,
///      DOTweens it to <see cref="_photoFinalPoint"/>, then locks it to the camera via
///      <see cref="PickableObject.SetSocketFollowWithLocalOffset"/>.
///   4. Escape inside camera mode → exit camera mode.
///   5. Drop the camera.
///   6. E near the placed camera → extract the polaroid into the player's hands
///      (clears socket follow, routes the already-spawned object directly to the player).
///
/// Prefab requirements
/// ─────────────────────────────────────────────────────────────────────────────
///   • NetworkObject + NetworkTransform
///   • HighlightEffect   (required by <see cref="Interactable"/>)
///   • ParentConstraint  (required by <see cref="PickableObject"/>)
///   • Collider on the Interactable layer
///   • Child <see cref="Camera"/> (Viewfinder Camera) → assign to <see cref="_viewfinderCamera"/>.
///     No RenderTexture — renders directly to the player's screen. Starts disabled.
///   • Child <see cref="Camera"/> (Render Camera) → assign to <see cref="_renderCamera"/>.
///     Must have <c>Photo.renderTexture</c> set as its Target Texture. Stays disabled
///     until the shutter fires; enabled for exactly one frame to capture the photo.
///   • Two child Transforms → <see cref="_photoSpawnPoint"/> (eject origin) and
///     <see cref="_photoFinalPoint"/> (resting slot on the camera body).
///   • <see cref="_polaroidPrefab"/> → a prefab with NetworkObject + NetworkTransform
///     + PickableObject (+ ParentConstraint + HighlightEffect + Collider) that is
///     registered in the NetworkManager's NetworkPrefabs list.
///   • "Item Data" field → Camera.asset  (<see cref="PickableItemData"/>)
/// </summary>
[RequireComponent(typeof(NetworkObject))]
public class CameraPickup : PickableObject
{
    // ── Inspector ─────────────────────────────────────────────────────────────

    [Header("Camera Mode")]
    [Tooltip("Child Unity Camera used as the viewfinder. Renders directly to the player's screen — no RenderTexture needed. Starts disabled.")]
    [SerializeField] private Camera _viewfinderCamera;
    [Tooltip("Child Unity Camera used exclusively for photo capture. Must have Photo.renderTexture assigned as its Target Texture. Stays disabled until the shutter fires.")]
    [SerializeField] private Camera _renderCamera;

    [Header("Photo Polaroid")]
    [Tooltip("Prefab for the polaroid photo. Must have NetworkObject + NetworkTransform + PickableObject + ParentConstraint. Registered in NetworkManager prefabs.")]
    [SerializeField] private GameObject _polaroidPrefab;
    [Tooltip("Child Transform that the polaroid actually follows. Animated from spawn to final position in local space.")]
    [SerializeField] private Transform _photoFollowPoint;
    [Tooltip("Reference child Transform: local-space start of the eject animation.")]
    [SerializeField] private Transform _photoSpawnPoint;
    [Tooltip("Reference child Transform: local-space end of the eject animation (resting slot).")]
    [SerializeField] private Transform _photoFinalPoint;
    [Tooltip("Duration in seconds for the eject DOTween.")]
    [SerializeField] private float _photoAnimDuration = 1.55f;

    [Header("Audio")]
    [Tooltip("Played locally when the shutter fires.")]
    [SerializeField] private AudioClip _shutterSound;
    [Tooltip("Played locally when the photo ejects.")]
    [SerializeField] private AudioClip _ejectSound;

    [Header("Flash")]
    [Tooltip("Light flashed briefly when the shutter fires. Starts disabled.")]
    [SerializeField] private Light _flashLight;
    [Tooltip("Peak intensity the flash light is set to when it fires.")]
    [SerializeField] private float _flashIntensity = 25f;
    [Tooltip("Total duration in seconds the flash stays lit (fades out over this time).")]
    [SerializeField] private float _flashDuration = 0.15f;

    // ── Constants ─────────────────────────────────────────────────────────────

    private const string UsingToolBool = "UsingTool";
    private static readonly string InteractTextDefault = Loc.N("Camera");
    private static readonly string InteractTextHasPhoto = Loc.N("Grab photo");

    /// <summary>
    /// Brief window after entering camera mode during which LMB does not fire the shutter,
    /// preventing the same click that activated camera mode from immediately taking a photo.
    /// </summary>
    private const float CameraModeCooldown = 0.3f;

    /// <summary>JPG encode quality used when broadcasting the captured photo to all clients.</summary>
    private const int PhotoJpegQuality = 85;

    // ── Runtime state ─────────────────────────────────────────────────────────

    private bool _inCameraMode;
    public bool IsCaptureCamera(Camera camera) =>
        camera != null && (camera == _viewfinderCamera || camera == _renderCamera);
    private float _cameraModeEnterTime;
    private bool _isAnimatingPhoto;
    private Sequence _printSequence;
    private float _printWeight;
    private Coroutine _flashCoroutine;
    private PlayerInteractionController _interactionController;
    private PlayerInstance _cutscenePlayer;

    /// <summary>
    /// NetworkObjectId of the currently attached polaroid (0 = none).
    /// Server-authoritative; all clients read it to drive reticle text and extraction.
    /// </summary>
    private readonly NetworkVariable<ulong> _netPolaroidId = new(
        0UL,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    protected override void Awake()
    {
        base.Awake();

        if (_viewfinderCamera != null)
            _viewfinderCamera.gameObject.SetActive(false);

        if (_renderCamera != null)
            _renderCamera.gameObject.SetActive(false);

        if (_flashLight != null)
            _flashLight.enabled = false;

        interactText = InteractTextDefault;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _netPolaroidId.OnValueChanged += OnNetPolaroidIdChanged;
        // Sync reticle text for late-joining clients.
        interactText = _netPolaroidId.Value != 0UL ? InteractTextHasPhoto : InteractTextDefault;
    }

    public override void OnNetworkDespawn()
    {
        FinishPrint();
        base.OnNetworkDespawn();
        _netPolaroidId.OnValueChanged -= OnNetPolaroidIdChanged;
        UnsubscribeFromCutsceneState();
    }

    private void Update()
    {
        // Only execute on the local owning player while in camera mode.
        if (playerPickupController == null || !playerPickupController.IsOwner) return;
        if (!_inCameraMode) return;

        // Guard: don't take a photo on the same frame we entered camera mode
        bool cooldownElapsed = Time.time >= _cameraModeEnterTime + CameraModeCooldown;
        if (!cooldownElapsed) return;

        // Handle shutter (LMB) manually because InteractionController is disabled in this mode.
        // We check GetMouseButtonDown(0) directly here.
        if (Input.GetMouseButtonDown(0) || GoodCopBadCop.Input.RebindableInput.GetGamepadDown(GoodCopBadCop.Input.GameAction.UseItem))
        {
            if (!_isAnimatingPhoto && _netPolaroidId.Value == 0UL)
            {
                TakePhoto();
            }
        }
    }

    // ── Camera Mode ───────────────────────────────────────────────────────────

    /// <summary>
    /// Called by <see cref="PlayerPickupController"/> when the player LMBs while holding the camera.
    /// Enables the viewfinder camera, sets the "usingTool" animator bool, and suppresses world interaction.
    /// </summary>
    /// <summary>First LMB / RT enters camera mode, where it then takes the photo.</summary>
    public override string GetHeldUseVerb() => _inCameraMode ? Loc.N("Take photo") : Loc.N("Use camera");

    public override void OnStartUse()
    {
        if (_inCameraMode || _isAnimatingPhoto) return;
        base.OnStartUse();
        EnterCameraMode();
    }

    /// <summary>Overridden so mouse-up does not exit camera mode; the Back control handles manual exit.</summary>
    public override void OnStopUse()
    {
        if (_inCameraMode) return;
        base.OnStopUse();
    }

    private void EnterCameraMode()
    {
        _inCameraMode = true;
        _cameraModeEnterTime = Time.time;

        if (_viewfinderCamera != null)
            _viewfinderCamera.gameObject.SetActive(true);

        // Keep the render camera running alongside the viewfinder so its RT is continuously
        // updated. Capturing mid-Update then reads the previous frame's fully-composed result
        // without needing a coroutine or WaitForEndOfFrame.
        if (_renderCamera != null)
            _renderCamera.gameObject.SetActive(true);

        playerPickupController.PlayerAnimationController.SetAnimBool(UsingToolBool, true);

        _interactionController ??= playerPickupController.GetComponent<PlayerInteractionController>();
        _interactionController?.SetSuspectCamMode(true);
        SubscribeToCutsceneState();
        UIController.Instance?.ShowBackButton(() => ExitCameraMode());
    }

    private void SubscribeToCutsceneState()
    {
        _cutscenePlayer = PlayerInstance.Instance;
        if (_cutscenePlayer != null)
            _cutscenePlayer.OnCutsceneStateChanged += HandleCutsceneStateChanged;
    }

    private void UnsubscribeFromCutsceneState()
    {
        if (_cutscenePlayer != null)
            _cutscenePlayer.OnCutsceneStateChanged -= HandleCutsceneStateChanged;

        _cutscenePlayer = null;
    }

    private void HandleCutsceneStateChanged(bool isInCutscene)
    {
        if (isInCutscene && _inCameraMode)
            ExitCameraMode();
    }


    private void ExitCameraMode(bool restoreInteractionImmediately = false)
    {
        _inCameraMode = false;
        isUsing = false;
        UnsubscribeFromCutsceneState();

        if (_viewfinderCamera != null)
            _viewfinderCamera.gameObject.SetActive(false);

        if (_renderCamera != null)
            _renderCamera.gameObject.SetActive(false);

        if (playerPickupController != null)
            playerPickupController.PlayerAnimationController.SetAnimBool(UsingToolBool, false);

        UIController.Instance?.HideBackButton();

        if (restoreInteractionImmediately)
        {
            _interactionController?.SetSuspectCamMode(false);
            return;
        }

        // Defer re-enabling interaction by one frame.
        // If we restore _canInteract immediately, PlayerInteractionController.Update() may
        // run later in the same frame, see the same LMB click, call OnStartUse(), and
        // immediately re-enter camera mode. Deferring keeps _canInteract false for the
        // remainder of this frame so that click is never processed as an item-use.
        StartCoroutine(RestoreInteractionNextFrame());
    }

    private IEnumerator RestoreInteractionNextFrame()
    {
        yield return null;
        if (PlayerInstance.Instance == null || !PlayerInstance.Instance.IsInCutscene)
            _interactionController?.SetSuspectCamMode(false);
    }

    // ── Equip / Unequip ───────────────────────────────────────────────────────

    public override void OnStowed()
    {
        FinishPrint();
        // Stowing immediately deactivates this GameObject. Restore interaction now rather than
        // via the normal next-frame coroutine, which would be stopped by that deactivation.
        if (_inCameraMode)
            ExitCameraMode(restoreInteractionImmediately: true);
    }

    public override void OnEquipped(PlayerPickupController player)
    {
        base.OnEquipped(player);
        _interactionController = player.GetComponent<PlayerInteractionController>();
    }

    public override void OnUnequip(PlayerPickupController player)
    {
        FinishPrint();
        if (_inCameraMode)
            ExitCameraMode();

        base.OnUnequip(player);
    }

    // ── Photo Capture ─────────────────────────────────────────────────────────

    private void TakePhoto()
    {
        if (_polaroidPrefab == null)
        {
            Debug.LogWarning("[CameraPickup] _polaroidPrefab is not assigned — cannot take a photo.");
            return;
        }

        if (_renderCamera == null || _renderCamera.targetTexture == null)
        {
            Debug.LogWarning("[CameraPickup] _renderCamera or its Target Texture is not assigned — cannot capture photo.", this);
            return;
        }

        _isAnimatingPhoto = true;

        // The render camera has been running alongside the viewfinder since EnterCameraMode,
        // so its RT holds the previous frame's fully-composed scene — exactly what the player
        // last saw through the viewfinder. Capture it now, before ExitCameraMode shuts the camera down.
        byte[] photoData = CaptureAndEncodePhoto();

        ExitCameraMode();

        // Send spawn/final positions in the follow point's parent local space (i.e. camera local space).
        Vector3    localSpawnPos = _photoSpawnPoint.localPosition;
        Quaternion localSpawnRot = _photoSpawnPoint.localRotation;
        Vector3    localFinalPos = _photoFinalPoint.localPosition;
        Quaternion localFinalRot = _photoFinalPoint.localRotation;

        SpawnPhotoServerRpc(localSpawnPos, localSpawnRot, localFinalPos, localFinalRot, photoData);
    }

    /// <summary>
    /// Briefly lights up <see cref="_flashLight"/> to simulate a camera flash: snaps to
    /// <see cref="_flashIntensity"/> then fades out linearly over <see cref="_flashDuration"/>.
    /// </summary>
    private IEnumerator FlashCoroutine()
    {
        _flashLight.enabled = true;
        _flashLight.intensity = _flashIntensity;

        float elapsed = 0f;
        while (elapsed < _flashDuration)
        {
            elapsed += Time.deltaTime;
            _flashLight.intensity = Mathf.Lerp(_flashIntensity, 0f, elapsed / _flashDuration);
            yield return null;
        }

        _flashLight.enabled = false;
        _flashCoroutine = null;
    }

    /// <summary>
    /// Reads the current contents of <see cref="_renderCamera"/>'s target RenderTexture and
    /// JPG-encodes it into a byte array suitable for broadcasting over the network.
    ///
    /// The intermediate Texture2D is created with <c>linear = true</c> because URP writes
    /// linear-space values into the <c>R8G8B8A8_UNorm</c> render texture (no automatic gamma
    /// encoding). JPG encoding operates on the raw pixel bytes regardless of that flag, so it
    /// does not affect the resulting file — the flag matters again on the receiving end, where
    /// the decoded texture must also be marked linear to avoid a double sRGB conversion in the
    /// polaroid material shader.
    /// </summary>
    private byte[] CaptureAndEncodePhoto()
    {
        RenderTexture rt   = _renderCamera.targetTexture;
        RenderTexture prev = RenderTexture.active;

        var texture = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false, true);
        RenderTexture.active = rt;
        texture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        texture.Apply();
        RenderTexture.active = prev;

        byte[] data = ImageConversion.EncodeToJPG(texture, PhotoJpegQuality);
        Destroy(texture);
        return data;
    }

    // ── Photo Spawn RPC ───────────────────────────────────────────────────────

    /// <summary>
    /// Spawns the polaroid NetworkObject on the server and broadcasts positioning data to all clients.
    /// Spawn/final positions are in the camera's local space (follow-point parent space).
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SpawnPhotoServerRpc(
        Vector3 localSpawnPos, Quaternion localSpawnRot,
        Vector3 localFinalPos, Quaternion localFinalRot,
        byte[] photoData,
        RpcParams rpcParams = default)
    {
        if (_polaroidPrefab == null) return;

        // Broadcast the shutter click + flash to every client (including the photographer) so
        // the effect is synchronized for everyone, not just played locally.
        PlayShutterEffectsClientRpc();

        // Spawn the polaroid at the spawn point's current world position.
        GameObject spawned = Instantiate(_polaroidPrefab, _photoSpawnPoint.position, _photoSpawnPoint.rotation);
        NetworkObject no = spawned.GetComponent<NetworkObject>();
        if (no == null)
        {
            Debug.LogError("[CameraPickup] _polaroidPrefab is missing a NetworkObject component.");
            Destroy(spawned);
            return;
        }

        no.Spawn(true);
        _netPolaroidId.Value = no.NetworkObjectId;

        ulong photographerId = rpcParams.Receive.SenderClientId;

        AttachPolaroidClientRpc(
            new NetworkObjectReference(no),
            localSpawnPos, localSpawnRot,
            localFinalPos, localFinalRot,
            photographerId,
            photoData);
    }

    /// <summary>
    /// Received on all clients. Plays the shutter sound and fires the flash light in sync
    /// for every player, regardless of who took the photo.
    /// </summary>
    [ClientRpc]
    private void PlayShutterEffectsClientRpc()
    {
        if (_shutterSound != null)
            SFXController.Instance.PlayAtPosition(_shutterSound, transform.position);

        if (_flashLight != null)
        {
            if (_flashCoroutine != null)
                StopCoroutine(_flashCoroutine);
            _flashCoroutine = StartCoroutine(FlashCoroutine());
        }
    }

    /// <summary>
    /// Received on all clients. Moves <see cref="_photoFollowPoint"/> to the spawn position,
    /// attaches the polaroid to it with zero local offset, decodes and displays the JPG photo
    /// data on every client, then DOTweens the follow point to the final position in local
    /// space on the photographing client (all others snap).
    /// </summary>
    [ClientRpc]
    private void AttachPolaroidClientRpc(
        NetworkObjectReference polaroidRef,
        Vector3 localSpawnPos, Quaternion localSpawnRot,
        Vector3 localFinalPos, Quaternion localFinalRot,
        ulong photographerClientId,
        byte[] photoData)
    {
        if (!polaroidRef.TryGet(out NetworkObject polaroidNO))
        {
            Debug.LogWarning("[CameraPickup] AttachPolaroidClientRpc: could not resolve polaroid NetworkObject.");
            return;
        }

        PickableObject polaroid = polaroidNO.GetComponent<PickableObject>();
        if (polaroid == null)
        {
            Debug.LogWarning("[CameraPickup] AttachPolaroidClientRpc: polaroid prefab has no PickableObject.");
            return;
        }

        // Suppress NetworkTransform — SocketFollow drives position on all clients.
        NetworkTransform nt = polaroidNO.GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = false;

        Rigidbody rb = polaroidNO.GetComponent<Rigidbody>();
        if (rb != null) rb.isKinematic = true;

        polaroidNO.AutoObjectParentSync = false;

        // Place the follow point at the spawn position (local space).
        _photoFollowPoint.localPosition = localSpawnPos;
        _photoFollowPoint.localRotation = localSpawnRot;

        // Attach the polaroid to the follow point with zero local offset.
        // SocketFollow will track _photoFollowPoint.position each frame, so as the
        // follow point animates or the camera moves, the polaroid moves with it.
        polaroid.SetSocketFollowWithLocalOffset(_photoFollowPoint, Vector3.zero, Quaternion.identity);

        // While docked, the polaroid is transparent to the interaction ray so aiming at it
        // targets this camera and shows "Hold E to grab photo".
        if (polaroid is Polaroid dockedPolaroid)
            dockedPolaroid.SetDockedCamera(this);

        // Decode and paint the photo on every client — the JPG bytes travelled through the
        // server RPC round-trip so all clients (not just the photographer) see the same image.
        if (photoData != null && photoData.Length > 0)
        {
            Polaroid polaroidDisplay = polaroidNO.GetComponent<Polaroid>();
            if (polaroidDisplay != null)
            {
                var photo = new Texture2D(2, 2, TextureFormat.RGB24, false, true);
                photo.LoadImage(photoData);
                polaroidDisplay.SetPhoto(photo, takeOwnership: true);
            }
            else
            {
                Debug.LogWarning("[CameraPickup] Spawned polaroid prefab has no Polaroid component.", this);
            }
        }

        bool isPhotographer = NetworkManager.Singleton.LocalClientId == photographerClientId;

        if (isPhotographer && _ejectSound != null)
            SFXController.Instance.PlayAtPosition(_ejectSound, transform.position);

        // The shutter response can arrive after the camera has already left the hand.
        if (!isPhotographer || !playerPickupController || playerPickupController.HeldObject != this)
        {
            _photoFollowPoint.SetLocalPositionAndRotation(localFinalPos, localFinalRot);
            _isAnimatingPhoto = false;
            return;
        }

        // Turn the slot into view before the rollers feed the paper. Keep the
        // finished print visible for a beat before returning to the hold clip.
        _printSequence = DOTween.Sequence()
            .Append(DOVirtual.Float(0f, 1f, .36f, w => _printWeight = w).SetEase(Ease.InOutSine))
            .Append(_photoFollowPoint.DOLocalMove(localFinalPos, _photoAnimDuration).SetEase(Ease.Linear))
            .Join(_photoFollowPoint.DOLocalRotateQuaternion(localFinalRot, _photoAnimDuration).SetEase(Ease.Linear))
            .AppendInterval(.22f)
            .Append(DOVirtual.Float(1f, 0f, .4f, w => _printWeight = w).SetEase(Ease.InOutSine))
            .OnKill(() =>
            {
                _printWeight = 0f;
                _isAnimatingPhoto = false;
                _printSequence = null;
            });
    }

    private void FinishPrint()
    {
        _printSequence?.Complete();
        _isAnimatingPhoto = false;
    }

    internal void ApplyPrintPose(Animator arms, ObjectContainer hand)
    {
        if (_printWeight <= 0f || !arms || !arms.isActiveAndEnabled || !arms.isHuman || !hand) return;
        Transform view = PlayerInstance.Instance?.CameraTransform;
        int index = hand.ItemIndex(ItemData.Grip);
        if (!view || index < 0) return;

        Transform slot = hand.ItemsHeld[index].transform;
        Transform upper = arms.GetBoneTransform(HumanBodyBones.RightUpperArm);
        Transform elbow = arms.GetBoneTransform(HumanBodyBones.RightLowerArm);
        Transform wrist = arms.GetBoneTransform(HumanBodyBones.RightHand);

        // The lens faces local -Y and the top is +Z. Let the camera pivot
        // in the palm as the fingers slide from the side onto the back.
        Quaternion facing = view.rotation * Quaternion.Euler(-8f, -125f, 0f) * Quaternion.Euler(-90f, 0f, 0f);
        Quaternion pose = Quaternion.Slerp(slot.rotation, facing, _printWeight);
        Quaternion palm = pose * Quaternion.AngleAxis(65f * _printWeight, Vector3.forward);
        Quaternion turn = palm * Quaternion.Inverse(slot.rotation);
        Vector3 center = Vector3.Lerp(slot.position, view.TransformPoint(.14f, .01f, .39f), _printWeight);
        Vector3 target = center + turn * (wrist.position - slot.position);
        Quaternion grip = turn * wrist.rotation;
        Vector3 hint = elbow.position + view.right * (.25f * _printWeight);
        PlayerAnimationController.SolveTwoBoneIK(upper, elbow, wrist, target, hint, 1f);
        wrist.rotation = grip;

        // Ease the supporting hand down and clear of the emerging print.
        Transform left = arms.GetBoneTransform(HumanBodyBones.LeftHand);
        Transform leftElbow = arms.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        PlayerAnimationController.SolveTwoBoneIK(arms.GetBoneTransform(HumanBodyBones.LeftUpperArm),
            leftElbow, left, view.TransformPoint(-.14f, -.4f, .3f), leftElbow.position, _printWeight);

        // ParentConstraint ran before the arm correction. SocketFollow runs next.
        transform.SetPositionAndRotation(center, pose);
    }

    // ── Photo Extraction ──────────────────────────────────────────────────────

    /// <summary>
    /// Hold Interact takes the developed polaroid out of the placed camera (empty-handed only).
    /// Tap Interact picks the camera up (inherited).
    /// </summary>
    public override string GetHoldInteractVerb(PlayerInteractionController player)
    {
        if (_netPolaroidId.Value == 0UL) return null;
        if (player.pickupController.HeldObject != null) return null;
        return Loc.N("grab photo");
    }

    /// <summary>
    /// Hold Interact on the placed camera: routes the already-spawned polaroid NetworkObject
    /// directly into the player's hands.
    /// </summary>
    public override void InteractHold(PlayerInteractionController player)
    {
        if (_netPolaroidId.Value == 0UL) return;
        if (player.pickupController.HeldObject != null) return;

        ExtractPhotoServerRpc();
    }

    /// <summary>
    /// Server detaches the polaroid from the camera on all clients, then routes it to the
    /// requesting player's hands via a targeted ClientRpc.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ExtractPhotoServerRpc(RpcParams rpcParams = default)
    {
        if (_netPolaroidId.Value == 0UL) return;

        if (!NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(
                _netPolaroidId.Value, out NetworkObject polaroidNO))
        {
            Debug.LogWarning("[CameraPickup] ExtractPhotoServerRpc: polaroid NetworkObject not found.");
            _netPolaroidId.Value = 0UL;
            return;
        }

        ulong clientId = rpcParams.Receive.SenderClientId;

        DetachPolaroidClientRpc(new NetworkObjectReference(polaroidNO));
        GivePolaroidToPlayerClientRpc(
            new NetworkObjectReference(polaroidNO),
            new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            });

        _netPolaroidId.Value = 0UL;
    }

    /// <summary>Received on all clients. Clears the socket follow and restores physics.</summary>
    [ClientRpc]
    private void DetachPolaroidClientRpc(NetworkObjectReference polaroidRef)
    {
        FinishPrint();
        if (!polaroidRef.TryGet(out NetworkObject polaroidNO)) return;

        PickableObject polaroid = polaroidNO.GetComponent<PickableObject>();
        if (polaroid != null)
        {
            polaroid.ClearSocketFollow();
            if (polaroid is Polaroid dockedPolaroid)
                dockedPolaroid.SetDockedCamera(null);
        }

        Rigidbody rb = polaroidNO.GetComponent<Rigidbody>();
        if (rb != null) rb.isKinematic = false;
    }

    /// <summary>
    /// Received only by the extracting player. Picks up the polaroid — NT is suppressed again
    /// internally by <see cref="PlayerPickupController.PickUpObject"/> while held.
    /// </summary>
    [ClientRpc]
    private void GivePolaroidToPlayerClientRpc(
        NetworkObjectReference polaroidRef,
        ClientRpcParams rpcParams = default)
    {
        if (!polaroidRef.TryGet(out NetworkObject polaroidNO))
        {
            Debug.LogWarning("[CameraPickup] GivePolaroidToPlayerClientRpc: could not resolve polaroid.");
            return;
        }

        PickableObject polaroid = polaroidNO.GetComponent<PickableObject>();
        if (polaroid == null) return;

        PlayerPickupController ppc = NetworkManager.Singleton.LocalClient?.PlayerObject
            ?.GetComponent<PlayerPickupController>();

        ppc?.PickUpObject(polaroid);
    }

    // ── Network Callbacks ─────────────────────────────────────────────────────

    private void OnNetPolaroidIdChanged(ulong previous, ulong current)
    {
        interactText = current != 0UL ? InteractTextHasPhoto : InteractTextDefault;
    }
}
