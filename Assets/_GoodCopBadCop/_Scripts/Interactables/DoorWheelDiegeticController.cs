using System.Collections;
using GoodCopBadCop.Input;
using HighlightPlus;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Both sides use the same wheel view. Drag with the mouse or hold Use Item and
/// circle the right stick. Counterclockwise opens and clockwise closes.
/// </summary>
public class DoorWheelDiegeticController : DiegeticViewController
{
    [Header("Wheel")]
    [Tooltip("The Transform that visually spins (the wheel mesh root).")]
    [SerializeField] private Transform _wheelTransform;

    [Tooltip("The wheel's own collider — clicking and dragging on this (while the view is open) spins the wheel.")]
    [SerializeField] private Collider _wheelCollider;

    [Tooltip("The BunkerDoorController to call Open() on when the door is unlocked.")]
    [SerializeField] private BunkerDoorController _bunkerDoor;

    [Tooltip("Hover highlight shown while the cursor is over the wheel (and kept on while dragging) " +
             "inside the view. Falls back to the HighlightEffect on this GameObject if left empty.")]
    [SerializeField] private HighlightEffect _wheelHighlight;

    [Tooltip("Replicates this wheel's spin across the network so other players see it turn. " +
             "Optional — if unassigned, rotation stays purely local to this client.")]
    [SerializeField] private DoorWheelNetworkSync _networkSync;

    [Header("Rotation Limits")]
    [Tooltip("Full rotations required to open (CCW) or close (CW) the door.")]
    [SerializeField] private float _rotationsToUnlock = 2f;

    [Tooltip("Maximum reverse travel in degrees from the starting angle.")]
    [SerializeField] private float _maxClockwiseDegrees = 90f;

    [Header("Feel")]
    [Tooltip("Sensitivity multiplier applied to the raw mouse-angle delta. "
           + "Increase for a faster-responding wheel; decrease for a heavier feel.")]
    [SerializeField] private float _sensitivity = 1f;

    [Tooltip("Wheel travel per degree of right-stick rotation, for opening and closing.")]
    [SerializeField, Range(0.1f, 1f)] private float _stickSensitivity = 1f;

    [Tooltip("Distance from the wheel hub for either door position.")]
    [SerializeField] private float _viewDistance = 1.24f;

    [Tooltip("Multiplier applied to visual spin on both devices (independent of unlock progress). "
           + "1 = matches input 1:1; lower values (e.g. 0.5) make the wheel feel heavier/more tactile.")]
    [SerializeField] private float _visualRotationSpeedMultiplier = 0.3f;

    [Tooltip("Tracks occupancy of this door so it can be released when the view closes.")]
    [SerializeField] private DiegeticOccupancy _occupancy;

    [Header("Audio")]
    [Tooltip("Audio source that plays the looping spin sound while the wheel is being turned.")]
    [SerializeField] private AudioSource _spinAudioSource;

    [Tooltip("Looping sound played for as long as the player is dragging the wheel.")]
    [SerializeField] private AudioClip _spinLoopSound;

    [Tooltip("Minimum angular velocity (degrees/second) the wheel must be spinning at for the loop sound to play.")]
    [SerializeField] private float _spinAudioVelocityThreshold = 0.1f;

    [Tooltip("Cinemachine impulse fired when the wheel is fully spun and the door unlocks.")]
    [SerializeField] private CinemachineImpulseSource _openImpulseSource;

    [Tooltip("Delay (seconds) after the wheel finishes spinning before the view closes and " +
             "player look control is restored. Lets the player's mouse motion settle so the " +
             "camera doesn't jolt from residual spin input when control hands back.")]
    [SerializeField] private float _closeDelayAfterUnlock = 1f;

    [Header("Prompt")]
    // Renamed from _openPromptText ("to open") on purpose, so stale serialized values don't override the new text.
    [Tooltip("Prompt sentence while the view is open (keyboard/mouse); {0} is the LMB icon.")]
    [SerializeField, LocalizeField] private string _rotatePromptText = "Hold {0} to rotate";

    [SerializeField, LocalizeField] private string _turnOpenPrompt = "Hold {0} + rotate RS CCW";
    [SerializeField, LocalizeField] private string _turnClosePrompt = "Hold {0} + rotate RS CW";

    protected override string ActionPromptText => _rotatePromptText;
    protected override string GamepadActionPromptText => _turningToClose ? _turnClosePrompt : _turnOpenPrompt;

    // ─── Runtime state ────────────────────────────────────────────────────────

    /// <summary>True while the wheel is grabbed.</summary>
    private bool _isDragging;

    /// <summary>True once the wheel has fully unlocked and the view is waiting to close.</summary>
    private bool _closing;

    /// <summary>Screen-space angle (degrees) of the mouse relative to the wheel centre on the previous frame.</summary>
    private float _lastMouseAngle;

    /// <summary>
    /// Net rotation toward the requested state.
    /// Clamped in the reverse direction by <see cref="_maxClockwiseDegrees"/>.
    /// </summary>
    private float _accumulatedRotation;

    private bool _turningToClose;
    private Vector2 _previousStick;

    /// <summary>
    /// The door's interactable. Its Children-group HighlightEffect covers this wheel's renderers, so any
    /// persistent hold glow on the door is suppressed while this view is open (see <see cref="OnOpened"/>).
    /// </summary>
    private BunkerDoorInteractable _doorInteractable;

    // ─── DiegeticViewController overrides ────────────────────────────────────

    // This view has a single target. Cursor pan would move the hub even on a gamepad.
    protected override bool SuppressCameraMovement => true;
    protected override bool HidePlayerArms => false;
    protected override bool HideHeldItems => true;

    private readonly DoorWheelGrip _grip = new DoorWheelGrip();
    private readonly System.Collections.Generic.List<SkinnedMeshRenderer> _hiddenDuringBlend = new();
    private float _originalNearClip;
    internal DiegeticOccupancy Occupancy => _occupancy;
    internal Transform WheelTransform => _wheelTransform;

    internal void PoseArms(Animator arms)
    {
        if (ViewCamera == null || _wheelTransform == null) return;
        _grip.Pose(arms, ViewCamera.transform, _wheelTransform, _isDragging, _closing);
        // The hands are posed at the destination while the rendering camera is still
        // travelling through the shoulders. Reveal the rig only once the view catches up.
        if (_hiddenDuringBlend.Count > 0 && RaycastCamera is Camera cam &&
            cam.TryGetComponent<CinemachineBrain>(out var brain) &&
            !brain.IsBlending && ReferenceEquals(brain.ActiveVirtualCamera, ViewCamera))
            RevealArms();
        _networkSync?.PublishPose(_grip.Hands, _grip.Reach);
    }

    private void RevealArms()
    {
        foreach (var mesh in _hiddenDuringBlend)
            if (mesh) mesh.forceRenderingOff = false;
        _hiddenDuringBlend.Clear();
    }

    private void CenterCamera()
    {
        if (ViewCamera == null || _wheelTransform == null) return;
        Vector3 outward = _wheelTransform.forward;
        ViewCamera.transform.SetPositionAndRotation(_wheelTransform.position + outward * _viewDistance,
            Quaternion.LookRotation(-outward, Vector3.up));
    }

    // ─── MonoBehaviour ────────────────────────────────────────────────────────

    /// <summary>
    /// The wheel's own collider sits directly in front of the door's interaction collider,
    /// so it must stay disabled outside this view — otherwise it blocks raycasts/clicks
    /// meant for <see cref="BunkerDoorInteractable"/>. It's only re-enabled while this
    /// diegetic view is open (see <see cref="OnOpened"/>/<see cref="OnClosed"/>), when it's
    /// needed for <see cref="IsPointerOverWheel"/>.
    /// </summary>
    private void Awake()
    {
        if (_wheelCollider != null)
            _wheelCollider.enabled = false;

        if (_wheelHighlight == null)
            _wheelHighlight = GetComponent<HighlightEffect>();

        _doorInteractable = _bunkerDoor != null
            ? _bunkerDoor.GetComponent<BunkerDoorInteractable>()
            : GetComponentInParent<BunkerDoorInteractable>();
    }

    protected override void OnOpened()
    {
        _accumulatedRotation = 0f;
        _turningToClose = _bunkerDoor != null && _bunkerDoor.IsOpen;
        _previousStick = Vector2.zero;
        CenterCamera();
        var socket = Player.transform.Find("CinemachineCamera/Arms_Socket");
        _grip.Begin(socket);
        if (ViewCamera != null)
        {
            _originalNearClip = ViewCamera.Lens.NearClipPlane;
            // Shoulders sit 12.5 cm in front of the view, well behind the wrists.
            ViewCamera.Lens.NearClipPlane = Mathf.Max(0.27f, _originalNearClip);
            if (socket != null)
            {
                foreach (var mesh in socket.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (mesh.forceRenderingOff) continue;
                    mesh.forceRenderingOff = true;
                    _hiddenDuringBlend.Add(mesh);
                }
            }
        }
        if (_networkSync != null) _networkSync.IsLocalAuthority = true;
        _isDragging          = false;
        _closing             = false;

        if (_wheelCollider != null)
            _wheelCollider.enabled = true;

        // The door's persistent glow (e.g. Day 1 tutorial arrow) would otherwise mask the wheel hover outline.
        if (_doorInteractable != null)
            _doorInteractable.SetWheelViewOpen(true);
    }

    protected override void OnClosed()
    {
        RevealArms();
        if (ViewCamera != null) ViewCamera.Lens.NearClipPlane = _originalNearClip;
        _grip.End();
        if (_networkSync != null) _networkSync.IsLocalAuthority = false;
        SetDragging(false);
        SetWheelHighlighted(false);

        if (_doorInteractable != null)
            _doorInteractable.SetWheelViewOpen(false);

        _occupancy?.Release();
        _closing = false;
        StopAllCoroutines();

        if (_wheelCollider != null)
            _wheelCollider.enabled = false;
    }

    protected override void OnUpdate()
    {
        // Waiting out the post-unlock delay: ignore all further input until we close.
        if (_closing)
        {
            SetWheelHighlighted(false);
            return;
        }

        // If the door changed state by another means while this view is active, exit cleanly.
        if (_bunkerDoor != null && _bunkerDoor.IsOpen != _turningToClose)
        {
            Close();
            return;
        }

        // The door can still be swinging when the view is entered.
        CenterCamera();
        Camera cam = RaycastCamera;
        if (cam == null || _wheelTransform == null) return;

        // Hover highlight: on while the cursor is over the wheel, and held on for the whole drag
        // (the cursor often leaves the collider while circling it).
        // With a gamepad there's no cursor to aim, so the wheel (the view's only target) stays lit.
        bool gamepadActive = ActiveInputDeviceTracker.IsGamepad;
        SetWheelHighlighted(_isDragging || gamepadActive || IsPointerOverWheel(cam));

        bool padHeld = RebindableInput.GetGamepadHeld(GameAction.UseItem);
        Vector2 stick = padHeld ? Gamepad.current?.rightStick.ReadValue() ?? Vector2.zero : Vector2.zero;
        float mouseAngle = GetMouseAngleAroundWheel(cam);
        if (!_isDragging)
        {
            if (!padHeld && !(Input.GetMouseButtonDown(0) && IsPointerOverWheel(cam))) return;
            SetDragging(true);
            _lastMouseAngle = mouseAngle;
        }

        if (!padHeld && !Input.GetMouseButton(0))
        {
            SetDragging(false);
            return;
        }

        float delta = padHeld ? StickDelta(ref _previousStick, stick) * _stickSensitivity
            : Mathf.DeltaAngle(_lastMouseAngle, mouseAngle) * _sensitivity;
        if (!padHeld) _previousStick = Vector2.zero;
        _lastMouseAngle = mouseAngle;

        // Count net travel toward the requested state. Reversing unwinds progress.
        float direction = _turningToClose ? -1f : 1f;
        float goal = _rotationsToUnlock * 360f;
        float progress = Mathf.Clamp(_accumulatedRotation + direction * delta, -_maxClockwiseDegrees, goal);
        delta = (progress - _accumulatedRotation) * direction;
        _accumulatedRotation = progress;
        UpdateSpinAudio(Mathf.Abs(delta) / Mathf.Max(Time.deltaTime, 0.0001f));
        if (delta == 0f) return;

        Vector3 euler = _wheelTransform.localEulerAngles;
        float visualDelta = delta * _visualRotationSpeedMultiplier;
        euler.z -= visualDelta;
        _grip.Turn(visualDelta);
        _wheelTransform.localEulerAngles = euler;

        if (progress >= goal)
            FinishTurn();
    }

    private static float StickDelta(ref Vector2 previous, Vector2 stick)
    {
        // A new grip starts at the current angle. Crossing the center is not a half turn.
        if (stick.sqrMagnitude < 0.25f * 0.25f)
        {
            previous = Vector2.zero;
            return 0f;
        }

        float delta = previous == Vector2.zero ? 0f : Vector2.SignedAngle(previous, stick);
        previous = stick;
        return Mathf.Abs(delta) >= 179.99f ? 0f : delta;
    }

    // ─── Private helpers ─────────────────────────────────────────────────────

    /// <summary>Local-only hover outline for the wheel; no-op when unchanged.</summary>
    private void SetWheelHighlighted(bool on)
    {
        if (_wheelHighlight == null || _wheelHighlight.highlighted == on) return;
        _wheelHighlight.SetHighlighted(on);
    }

    /// <summary>
    /// Sets the dragging state. Stops the spin loop sound as a safety net whenever
    /// dragging ends; playback while dragging is driven per-frame by <see cref="UpdateSpinAudio"/>
    /// based on actual angular velocity, not merely whether the wheel is held.
    /// </summary>
    private void SetDragging(bool dragging)
    {
        _isDragging = dragging;
        _previousStick = Vector2.zero;

        if (!dragging)
            UpdateSpinAudio(0f);
    }

    /// <summary>
    /// Starts or stops the looping spin sound depending on whether the wheel's current
    /// angular velocity (degrees/second) exceeds <see cref="_spinAudioVelocityThreshold"/>.
    /// </summary>
    private void UpdateSpinAudio(float angularVelocityDegPerSec)
    {
        if (_spinAudioSource == null || _spinLoopSound == null) return;

        bool shouldPlay = angularVelocityDegPerSec > _spinAudioVelocityThreshold;

        if (shouldPlay)
        {
            if (_spinAudioSource.isPlaying && _spinAudioSource.clip == _spinLoopSound) return;
            _spinAudioSource.clip = _spinLoopSound;
            _spinAudioSource.loop = true;
            _spinAudioSource.Play();
        }
        else if (_spinAudioSource.isPlaying)
        {
            _spinAudioSource.Stop();
        }
    }

    /// <summary>
    /// Returns true if the mouse cursor is currently over this wheel's collider.
    /// Used to gate starting a drag so clicks elsewhere in the view don't spin the wheel.
    /// </summary>
    private bool IsPointerOverWheel(Camera cam)
    {
        if (_wheelCollider == null) return false;
        Ray ray = cam.ScreenPointToRay(Input.mousePosition);
        return _wheelCollider.Raycast(ray, out _, 100f);
    }

    /// <summary>
    /// Returns the screen-space angle (degrees) of the mouse cursor relative to the
    /// wheel's projected screen position. Uses <c>Atan2</c> so the range is [-180, 180].
    /// </summary>
    private float GetMouseAngleAroundWheel(Camera cam)
    {
        Vector3 screenPos   = cam.WorldToScreenPoint(_wheelTransform.position);
        Vector2 fromCentre  = (Vector2)Input.mousePosition - (Vector2)screenPos;
        return Mathf.Atan2(fromCentre.y, fromCentre.x) * Mathf.Rad2Deg;
    }

    private void FinishTurn()
    {
        if (_closing) return;

        _openImpulseSource?.GenerateImpulse();

        // Stop responding to further drag input immediately, but keep the view open
        // (and camera pan frozen) for a moment so the player's mouse motion from
        // spinning the wheel settles before look control hands back — avoids a
        // camera jolt from residual spin input on the frame control is restored.
        SetDragging(false);
        _closing = true;
        if (_turningToClose) _bunkerDoor?.Close();
        else _bunkerDoor?.Open();
        StartCoroutine(CloseAfterDelay());
    }

    private IEnumerator CloseAfterDelay()
    {
        yield return new WaitForSeconds(_closeDelayAfterUnlock);
        Close();
    }
}
