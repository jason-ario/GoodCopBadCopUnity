using System;
using System.Collections.Generic;
using DG.Tweening;
using GoodCopBadCop.Input;
using GoodCopBadCop.Effects;
using GoodCopBadCop.Settings;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using Cursor = UnityEngine.Cursor;

public interface IPlayerControlsSettingsReceiver
{
    void ApplyControlSettings(PlayerControlSettings settings);
}

[RequireComponent(typeof(CharacterController))]
public partial class PlayerMovementController : NetworkBehaviour, IPlayerControlsSettingsReceiver
{
    private CharacterController _characterController;
    [SerializeField] private float characterSpeed;
    [SerializeField] private float runSpeed = 8f;
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private float mouseSensitivity = 2f;
    [SerializeField] private float maxLookAngle = 80f;
    [SerializeField] private float mouseSmoothing = 10f;
    [SerializeField] private float acceleration = 20f;
    [SerializeField] private float drag = 5f;

    [Header("Controller Settings")]
    [Tooltip("Degrees per second for right stick look at full deflection.")]
    [SerializeField] private float controllerLookSensitivity = 200f;
    private Vector3 targetLookEuler;

    [Header("Recoil Settings")]
    [SerializeField] private float recoilVerticalAmount = 3f;
    [SerializeField] private float recoilHorizontalAmount = 1.5f;
    [SerializeField] private float recoilKickDuration = 0.07f;
    [SerializeField] private float recoilRecoverDuration = 0.2f;

    [Header("Camera Look Down Settings")]
    [SerializeField] private Transform cameraBasePos;
    [SerializeField] private Transform cameraLookDownPos;
    [SerializeField] private float lookDownLerpSpeed = 5f;
    [Tooltip("Camera offset magnitude (local units) at which body lean reaches its maximum. Tune to match your cameraLookDownPos distance.")]
    [SerializeField] private float maxCameraOffsetForLean = 0.3f;

    [Header("Dialogue Zoom Settings")]
    [Tooltip("Fixed horizontal distance (meters) from the conversation target (head) the camera dollies to for outside-world scripted dialogues (e.g. EnterScriptedDialogueModeOutside). If the camera is already closer than this, it does not dolly at all.")]
    [SerializeField] private float dialogueZoomDistance = 1.0f;
    [Tooltip("Duration of the dolly-in/dolly-out tween.")]
    [SerializeField] private float dialogueZoomDuration = 0.6f;
    [Tooltip("Minimum clearance kept between the camera and any obstruction (wall, prop) discovered along the dolly path.")]
    [SerializeField] private float dialogueZoomClearance = 0.15f;
    [Tooltip("How far (meters) below the look target (head) the camera aims during dialogue zoom. ~0.35 aims at the chest, softening the upward pitch and framing more of the character. 0 = aim at the head.")]
    [SerializeField] private float dialogueAimDropBelowHead = 0.35f;
    [Tooltip("When an obstruction (gate, fence) stops the dialogue dolly short of the standoff, narrow the FOV so the speaker is still framed like a close-up.")]
    [SerializeField] private bool dialogueFovCompensation = true;
    [Tooltip("Narrowest vertical FOV (degrees) the obstruction compensation may zoom to.")]
    [SerializeField] private float dialogueMinZoomFov = 18f;

    // Pre-dialogue pose, restored on exit.
    private Vector3 _preDialogueZoomLocalPos;
    private Quaternion _preDialogueCamLocalRot;
    private Quaternion _preDialogueBodyRot;
    private float _preDialogueCameraPitch;
    private bool _isDialogueZoomed;

    // Untargeted blend tween — deliberately NOT bound to cameraTransform/transform so the
    // DOKill() calls in SetCanControl/LookAtTarget callers can't cut it short.
    private Tween _dialogueCamTween;
    private bool _isDialogueCamBlendingOut;

    private Vector3 _recoilRotation; // Procedural offset for recoil
    private float _cameraPitch = 0f;
    private Vector3 _currentVelocity;
    private float _smoothedMouseX;
    private float _smoothedMouseY;
    private float _verticalVelocity;
    private PlayerFall _fall;
    private readonly NetworkVariable<bool> _longFall = new(writePerm: NetworkVariableWritePermission.Owner);
    public bool IsInLongFall => IsLocalPlayer ? _fall.LongFall : _longFall.Value;
    private float _baseMouseSensitivity;
    private float _settingsMouseSensitivity = 50f;
    private bool _invertYAxis;
    // Right-stick look settings (1-100 scale, 50 = controllerLookSensitivity as authored). Independent of the mouse.
    private float _settingsControllerLookSensitivity = 50f;
    private bool _controllerInvertYAxis;
    private EInputActivationMode _crouchMode = EInputActivationMode.Hold;
    private EInputActivationMode _sprintMode = EInputActivationMode.Hold;
    private bool _sprintToggleActive;

    [Header("Gravity Settings")]
    [SerializeField] private float gravity = -40f;

    [Header("Underwater Settings")]
    [Tooltip("Gravity multiplier applied when the camera is inside an underwater zone.")]
    [SerializeField] private float underwaterGravityMultiplier = 0.2f;
    [Tooltip("Movement speed multiplier applied when underwater.")]
    [SerializeField] private float underwaterSpeedMultiplier = 0.55f;
    [Tooltip("Maximum downward velocity while underwater (must be negative).")]
    [SerializeField] private float underwaterTerminalVelocity = -3f;
    [Tooltip("Target upward velocity reached when holding Jump underwater.")]
    [SerializeField] private float underwaterSwimUpSpeed = 6f;
    [Tooltip("How quickly vertical velocity ramps toward swim speed when Jump is held.")]
    [SerializeField] private float underwaterSwimAcceleration = 16f;

    private bool _isUnderwater;

    /// <summary>True while underwater swim physics are active (Jump swims upward).</summary>
    public bool IsUnderwater => _isUnderwater;

    /// <summary>
    /// True while underwater and actively swimming (movement input or holding Jump to swim up).
    /// False while underwater but idle, which plays the tread-water animation instead.
    /// </summary>
    public bool IsSwimmingActive =>
        _isUnderwater && CanControl &&
        (MoveXRaw * MoveXRaw + MoveZRaw * MoveZRaw > 0.01f || (IsJumpHeld && !_isCrouching));

    /// <summary>
    /// True while swimming with backward input (S / stick down) and no stronger sideways input,
    /// which plays the Swim Backward animation instead of the forward stroke.
    /// </summary>
    public bool IsSwimmingBackward =>
        IsSwimmingActive && MoveZRaw < -0.1f && -MoveZRaw >= Mathf.Abs(MoveXRaw);

    [Header("Jump Settings")]
    [SerializeField] private float jumpForce = 10f;
    [SerializeField] private AudioClip jumpSound;
    [SerializeField] private AudioClip landSound;
    // Renamed from "landSoundAnticipation" (intentionally no FormerlySerializedAs) so the old
    // early-trigger value serialized on the Player prefab is dropped and touchdown timing is used.
    [Tooltip("Optional lead time (seconds) to play the land sound before actual ground contact, predicted from the current fall speed and a lookahead ground scan. 0 = play exactly on touchdown.")]
    [SerializeField, Min(0f)] private float landSoundLeadTime = 0f;
    [Tooltip("Minimum downward speed (m/s) for a landing sound after a drop beyond step height.")]
    [SerializeField] private float minFallSpeedForLandSound = 4f;

    // Gravity can build up enough speed during a single stair step. Require
    // actual downward travel beyond the step and the grounding probe's reach.
    private bool CanPlayLandSound => !_landSoundPlayedForCurrentFall
        && _verticalVelocity < -minFallSpeedForLandSound
        && _fall.DropDistance > _characterController.stepOffset + groundCheckDistance;

    private bool _wasGrounded;
    private bool _landSoundPlayedForCurrentFall;

    [Header("Knockback Settings")]
    [Tooltip("How quickly (units/sec^2) a horizontal knockback shove decays back to zero.")]
    [SerializeField] private float knockbackRecoveryRate = 20f;
    [Tooltip("Upper bound (m/s) on the accumulated horizontal knockback speed. Repeated hits stack, " +
             "and an uncapped shove can drive the CharacterController through thin/mesh walls.")]
    [SerializeField] private float maxKnockbackSpeed = 12f;

    /// <summary>Extra horizontal velocity from knockback impulses (e.g. HazardHitbox), decays over time.</summary>
    private Vector3 _externalVelocity;

    private static readonly RaycastHit[] KnockbackCastBuffer = new RaycastHit[8];

    /// <summary>
    /// Vertical knockback speed waiting to be applied on the next <see cref="Move"/> call.
    /// Applied after the grounded/jump logic (rather than written directly to
    /// <see cref="_verticalVelocity"/>) so it isn't immediately clobbered by the "snap to -2 while
    /// grounded" reset if the knockback lands on the same frame the player is still touching ground.
    /// </summary>
    private float _pendingKnockbackVerticalVelocity;

    // Input helpers — combine legacy Input Manager with gamepad polling so both
    // keyboard/mouse and controller work simultaneously without migrating to
    // the new Input System's action map callbacks. Gamepad buttons follow RebindableInput bindings.
    private bool _menuOwnsJump;
    private bool IsJumpHeld => Input.GetButton("Jump") || (!_menuOwnsJump && RebindableInput.GetGamepadHeld(GameAction.Jump));
    private bool IsJumpDown => Input.GetButtonDown("Jump") || (!_menuOwnsJump && RebindableInput.GetGamepadDown(GameAction.Jump));

    private void UpdateMenuJumpGuard(bool menuActive)
    {
        var jump = RebindableInput.GetGamepadControl(GameAction.Jump);
        if (jump == null || (!jump.isPressed && !jump.wasPressedThisFrame))
            _menuOwnsJump = false;
        else if (menuActive || GamepadMenuNavigator.OwnsSubmit)
            _menuOwnsJump = true;
    }

    [Header("Ground Check")]
    [Tooltip("Extra distance below the capsule base to scan for ground. Lower = stricter.")]
    [SerializeField] private float groundCheckDistance = 0.08f;
    [Tooltip("Layers treated as ground. Exclude the Player layer to avoid self-detection.")]
    [SerializeField] private LayerMask groundMask = ~0;

    [Header("Co-op Player Separation")]
    [Tooltip("Horizontal distance (m) between two living players' centres below which they softly push apart. Living players never physically block each other (pairwise Physics.IgnoreCollision); this only stops them standing inside one another.")]
    [SerializeField, Min(0.01f)] private float separationDistance = 1.0f;
    [Tooltip("Self-push speed (m/s) when fully overlapping another player, scaling linearly to 0 at separationDistance. Keep below walk speed so players can still squeeze past each other in tight spaces.")]
    [SerializeField, Min(0f)] private float separationMaxSpeed = 3f;

    [Header("Mutant Body Separation")]
    [Tooltip("Self-push speed (m/s) out of a hostile mutant's body (NavMeshAgent radius + own radius). Replaces hard collision with mutant root colliders, which shoved players through walls via CharacterController overlap recovery.")]
    [SerializeField, Min(0f)] private float mutantSeparationMaxSpeed = 5f;

    /// <summary>All spawned player bodies on this machine (local + remote), for pairwise collision ignores and separation.</summary>
    private static readonly List<PlayerMovementController> s_spawnedPlayers = new List<PlayerMovementController>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => s_spawnedPlayers.Clear();

    /// <summary>
    /// True for a living player body. Dead (ragdoll) and resurrected (mutant) corpses are excluded so they
    /// keep normal collision with players and don't push them.
    /// </summary>
    private bool IsLivingPlayerBody =>
        (_playerHealth == null || !_playerHealth.IsDead)
        && (_corpseResurrection == null || !_corpseResurrection.IsResurrected);

    [Header("Crouch Settings")]
    [SerializeField] private Transform camCrouchPos;
    [SerializeField] private Transform camCrouchLookDownPos;
    [SerializeField] private float crouchSpeed = 2f;
    [SerializeField] private float crouchControllerHeight = 1.2f;
    [SerializeField] private float crouchControllerCenterY = 0.6f;

    private float _standingControllerHeight;
    private float _standingControllerCenterY;
    private bool _isCrouching = false;
    public bool IsCrouching => _isCrouching;

    public bool CanMove;
    public bool CanLook;
    
    // Public properties for animation controller to access
    public float MoveXRaw { get; private set; }
    public float MoveZRaw { get; private set; }
    public bool IsRunning { get; private set; }
    public bool IsGrounded { get; private set; }

    /// <summary>
    /// Raw physics ground check result for this frame, unaffected by the jump
    /// animation suppression window that <see cref="IsGrounded"/> applies.
    /// </summary>
    public bool RawGrounded { get; private set; }
    public bool GroundedForAnimation => _isUnderwater ? RawGrounded : _fall.GroundedForAnimation;

    /// <summary>
    /// Current vertical look pitch in degrees, clamped to [-maxLookAngle, maxLookAngle].
    /// Negative values = looking up, positive = looking down.
    /// </summary>
    public float CameraPitch => _cameraPitch;
    
    private Vector3 camStartPos;
    private Quaternion camStartRot;
        
    bool canControl = true;

    [Header("Sitting and Standing")]
    [SerializeField] private Transform camSitPos;
    [SerializeField] private Transform camStandPos;
    [SerializeField] private float sitStandDuration = 0.4f;
    [SerializeField] AudioClip sitSound;
    [SerializeField] AudioClip standSound;

    private bool _isSitting = false;
    public bool IsSitting => _isSitting;
    private Chair chairSeatedAt;

    public Transform CameraTransform => cameraTransform;
    
    bool _canSitOrStand = true;

    /// <summary>False while a scripted sequence blocks standing up (see <see cref="SetCantSitOrStand"/>).</summary>
    public bool CanSitOrStand => _canSitOrStand;

    public void SetCantSitOrStand(bool value)
    {
        _canSitOrStand = value;
    }
    public bool CanControl
    {
        get => canControl;
        set
        {
            // Guard: never re-enable control while a scripted cutscene or dialogue session
            // is active. Interaction coroutines (phone grab, diegetic-view close, etc.) use
            // delayed WaitForSeconds and can call SetCanControl(true) after EnterScriptedDialogueMode
            // has locked things, re-locking the cursor and restoring look. Disabling calls are
            // always allowed so the cutscene entry path works correctly.
            // Uses IsLocalPlayerDialogueLocked (not IsScriptedModeActive): a participant the sequence
            // leaves free to move must get control back after e.g. the pause menu closes.
            if (value && (ScriptedDialogueRunner.IsLocalPlayerDialogueLocked || DialogueChoiceSystem.IsInDialogueMode))
                return;

            // Players spawn behind the intro story cinematic; the spawn restore (and any other
            // late writer) must not hand control back until the cinematic releases it.
            if (value && IntroCinematicController.Instance != null && IntroCinematicController.Instance.IsPlaying)
                return;

            // Same for the end-of-shift report: late UI teardown (e.g. the non-confirming player's
            // bed view closing after the report already appeared) must not re-lock the cursor or
            // hand movement back underneath it. HideEndOfShiftReport clears this before
            // InBetweenShiftSequence / ForceDismissEndOfShiftReport restore control.
            if (value && UIController.Instance != null && UIController.Instance.IsEndOfShiftReportOpen)
                return;

            // While paused, gameplay writes go into the pause snapshot so ClosePauseMenu
            // restores the up-to-date value rather than the stale pre-pause one.
            if (UIController.Instance != null && UIController.Instance.TryCaptureControlWhilePaused(this, value))
                return;

            // Submit can close the menu before this player's Update sees the same A press.
            if (value && !canControl && IsLocalPlayer) UpdateMenuJumpGuard(true);
            canControl = value;

            if (canControl)
            {
                if (!CanLook) return;
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                GetComponent<PlayerInteractionController>().SetReticleActive(true);

            }
            else
            {
                // Every disable path (SetCanControl, the end-of-shift report, cutscenes writing the
                // property directly) must drop cached input, otherwise Move() stops refreshing it and
                // FootstepsAudio / PlayerAnimationController keep reading the last walk values.
                ClearMovementInput();

                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                GetComponent<PlayerInteractionController>().SetReticleActive(false);
            }
        }
    }

    /// <summary>
    /// Zeroes cached raw input and running state so footsteps, walk/run animation and running
    /// camera effects stop while movement isn't being processed.
    /// </summary>
    private void ClearMovementInput()
    {
        MoveXRaw = 0f;
        MoveZRaw = 0f;
        IsRunning = false;
        _sprintToggleActive = false;
        if (_playerCameraController != null)
            _playerCameraController.UpdateMovementShake(false, false);
    }

    private PlayerAnimationController _playerAnimationController;
    public PlayerAnimationController PlayerAnimationController => _playerAnimationController;

    private FootstepsAudio _footstepsAudio;
    private PlayerCameraController _playerCameraController;
    private CorpseResurrectionController _corpseResurrection;
    private PlayerHealth _playerHealth;
    [SerializeField] private Camera camera;
    public Camera Camera => camera;

    // Syncs the camera's LOCAL position and rotation (relative to the player root) so
    // spectating clients derive world position from the same interpolated NetworkTransform
    // root as the body mesh — eliminating the camera/body drift caused by tick-rate mismatch.
    private NetworkVariable<Vector3> _netCameraLocalPos =
        new NetworkVariable<Vector3>(writePerm: NetworkVariableWritePermission.Owner);

    private NetworkVariable<Quaternion> _netCameraLocalRot =
        new NetworkVariable<Quaternion>(Quaternion.identity, writePerm: NetworkVariableWritePermission.Owner);

    private void Awake()
    {
        _characterController = GetComponent<CharacterController>();
        _playerAnimationController = GetComponent<PlayerAnimationController>();
        _footstepsAudio = GetComponent<FootstepsAudio>();
        _playerCameraController = GetComponent<PlayerCameraController>();
        _corpseResurrection = GetComponent<CorpseResurrectionController>();
        _playerHealth = GetComponent<PlayerHealth>();
        
        CanMove = true;
        CanLook = true;

        _standingControllerHeight = _characterController.height;
        _standingControllerCenterY = _characterController.center.y;
        _baseMouseSensitivity = mouseSensitivity;

        // Players pass through each other, so another player's head must never count as ground.
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0)
            groundMask &= ~(1 << playerLayer);
    }

    private void Start()
    {
        camStartPos = cameraTransform.localPosition;
        camStartRot = cameraTransform.localRotation;
        
        // If transforms aren't assigned, create virtual positions
        if (cameraBasePos == null)
        {
            cameraBasePos = cameraTransform;
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!s_spawnedPlayers.Contains(this))
            s_spawnedPlayers.Add(this);

        if (!IsLocalPlayer)
        {
            // Deactivate the VCam so it doesn't influence any client's CinemachineBrain.
            cameraTransform.gameObject.SetActive(false);
            // Deactivate the Unity Camera (CinemachineBrain + AudioListener) so remote
            // players don't produce extra render passes or duplicate AudioListener warnings.
            if (camera != null)
            {
                camera.gameObject.SetActive(false);

                // Belt-and-suspenders: explicitly disable the AudioListener too, rather than
                // relying solely on the GameObject's active state cascading to it. This is the
                // exact component PlayerInstance.EnsureRemotePlayerCamerasDisabled re-affirms on
                // an interval to self-heal the relay-latency race documented there.
                AudioListener remoteListener = camera.GetComponent<AudioListener>();
                if (remoteListener != null)
                    remoteListener.enabled = false;
            }
        }
        else if (camera != null)
        {
            // Defensive: guarantee the local player's own AudioListener starts enabled, in case
            // this object is a revive replacement whose camera/listener was left disabled by the
            // previous PlayerObject's death/spectate state.
            AudioListener ownListener = camera.GetComponent<AudioListener>();
            if (ownListener != null)
                ownListener.enabled = true;
        }

        if (IsLocalPlayer)
        {
            GoodCopBadCop.EnvironmentSystem.UnderwaterZone.RegisterPlayerBody(transform, camera);
            // Entry activates on camera submersion (head goes under) so the player
            // falls at full speed through the surface before physics slow down.
            GoodCopBadCop.EnvironmentSystem.UnderwaterZone.OnUnderwaterStateChanged += HandleCameraUnderwaterChanged;
            // Exit + jump fires when the body root (feet) leave the zone so the
            // player swims all the way to the top before launching out.
            GoodCopBadCop.EnvironmentSystem.UnderwaterZone.OnPlayerBodyUnderwaterStateChanged += HandleBodyUnderwaterChanged;
            // Day transitions can happen while the player is mid-sit-animation (e.g. asleep
            // in a chair at end of day); force the animator out of the sitting pose so the
            // next day never starts with a stuck "Sitting" animation.
            CampaignManager.OnDayChanged += HandleDayChanged;
        }
    }

    public override void OnNetworkDespawn()
    {
        _fall = default;
        if (_ladder != null) LeaveLadder();
        base.OnNetworkDespawn();
        s_spawnedPlayers.Remove(this);
        GoodCopBadCop.EnvironmentSystem.UnderwaterZone.UnregisterPlayerBody(transform);
        GoodCopBadCop.EnvironmentSystem.UnderwaterZone.OnUnderwaterStateChanged -= HandleCameraUnderwaterChanged;
        GoodCopBadCop.EnvironmentSystem.UnderwaterZone.OnPlayerBodyUnderwaterStateChanged -= HandleBodyUnderwaterChanged;
        CampaignManager.OnDayChanged -= HandleDayChanged;
    }

    public override void OnDestroy()
    {
        s_spawnedPlayers.Remove(this);
        base.OnDestroy();
    }

    /// <summary>
    /// Local player only. Ignores CharacterController-vs-CharacterController collision with every other
    /// living player so remote (interpolated, lagging) bodies never act as walls. Re-checked every frame
    /// because Unity drops an ignore pair whenever either collider is disabled (death, ragdoll, revive),
    /// and resurrected corpses must collide again.
    /// </summary>
    private void UpdatePlayerCollisionIgnores()
    {
        for (int i = 0; i < s_spawnedPlayers.Count; i++)
        {
            PlayerMovementController other = s_spawnedPlayers[i];
            if (other == null || other == this) continue;

            CharacterController otherController = other._characterController;
            if (otherController == null || !otherController.enabled) continue;

            bool shouldIgnore = other.IsLivingPlayerBody;
            if (Physics.GetIgnoreCollision(_characterController, otherController) != shouldIgnore)
                Physics.IgnoreCollision(_characterController, otherController, shouldIgnore);
        }
    }

    /// <summary>
    /// Local player only. Horizontal self-push away from overlapping living players. Each owner only
    /// moves itself, so it stays owner-authoritative and needs no RPCs. Routed through
    /// CharacterController.Move, so it can never push a player into walls.
    /// </summary>
    private Vector3 ComputePlayerSeparationVelocity()
    {
        if (separationMaxSpeed <= 0f || _isSitting) return Vector3.zero;

        Bounds myBounds = _characterController.bounds;
        Vector3 myPosition = transform.position;
        Vector3 push = Vector3.zero;

        for (int i = 0; i < s_spawnedPlayers.Count; i++)
        {
            PlayerMovementController other = s_spawnedPlayers[i];
            if (other == null || other == this || !other.IsLivingPlayerBody) continue;

            CharacterController otherController = other._characterController;
            if (otherController == null || !otherController.enabled) continue;

            // Only push when the capsules overlap vertically (not when one player is on a floor above).
            Bounds otherBounds = otherController.bounds;
            if (myBounds.min.y > otherBounds.max.y || myBounds.max.y < otherBounds.min.y) continue;

            Vector3 away = myPosition - other.transform.position;
            away.y = 0f;
            float distance = away.magnitude;
            if (distance >= separationDistance) continue;

            if (distance < 0.0001f)
            {
                // Exactly stacked: pick opposite world directions on each machine by object id.
                away = NetworkObjectId < other.NetworkObjectId ? Vector3.right : Vector3.left;
            }
            else
            {
                away /= distance;
            }

            push += away * (1f - distance / separationDistance);
        }

        if (push.sqrMagnitude > 1f) push.Normalize();
        return push * separationMaxSpeed;
    }

    /// <summary>
    /// Local player only. Ignores collision between this CharacterController and the root body
    /// colliders of every hostile (active, living) mutant. Those colliders have no Rigidbody and are
    /// teleported by the NavMeshAgent; when a mutant closes in to attack, they overlap the player and
    /// the CharacterController's overlap recovery shoves the player out — through walls when one is
    /// behind them. Separation is handled softly by <see cref="ComputeMutantSeparationVelocity"/>.
    /// Re-checked every frame since Unity drops ignore pairs when a collider is disabled, and dormant
    /// suspects / dead mutants must collide normally. Raycasts and overlap queries are unaffected.
    /// </summary>
    private void UpdateMutantCollisionIgnores()
    {
        IReadOnlyList<MutantEnemy> mutants = MutantEnemy.ActiveInstances;
        for (int i = 0; i < mutants.Count; i++)
        {
            MutantEnemy mutant = mutants[i];
            if (mutant == null) continue;

            bool shouldIgnore = mutant.IsHostileBody;
            Collider[] blockers = mutant.BodyBlockers;
            for (int j = 0; j < blockers.Length; j++)
            {
                Collider blocker = blockers[j];
                if (blocker == null || !blocker.enabled || !blocker.gameObject.activeInHierarchy) continue;

                if (Physics.GetIgnoreCollision(_characterController, blocker) != shouldIgnore)
                    Physics.IgnoreCollision(_characterController, blocker, shouldIgnore);
            }
        }
    }

    /// <summary>
    /// Local player only. Horizontal self-push out of hostile mutants' bodies (NavMeshAgent radius +
    /// own radius), replacing their hard collision. Routed through CharacterController.Move, so it
    /// slides along walls instead of ever pushing the player through them.
    /// </summary>
    private Vector3 ComputeMutantSeparationVelocity()
    {
        if (mutantSeparationMaxSpeed <= 0f || _isSitting) return Vector3.zero;

        Bounds myBounds = _characterController.bounds;
        Vector3 myPosition = transform.position;
        float myRadius = _characterController.radius;
        Vector3 push = Vector3.zero;

        IReadOnlyList<MutantEnemy> mutants = MutantEnemy.ActiveInstances;
        for (int i = 0; i < mutants.Count; i++)
        {
            MutantEnemy mutant = mutants[i];
            if (mutant == null || !mutant.IsHostileBody) continue;

            Vector3 mutantPosition = mutant.transform.position;
            // Skip mutants on a different floor (roughly: their feet above our head or far below our feet).
            if (mutantPosition.y > myBounds.max.y || mutantPosition.y < myBounds.min.y - 2f) continue;

            float contactDistance = mutant.BodyRadius + myRadius;
            Vector3 away = myPosition - mutantPosition;
            away.y = 0f;
            float distance = away.magnitude;
            if (distance >= contactDistance) continue;

            away = distance < 0.0001f ? -transform.forward : away / distance;
            push += away * (1f - distance / contactDistance);
        }

        if (push.sqrMagnitude > 1f) push.Normalize();
        return push * mutantSeparationMaxSpeed;
    }

    // Ensures the player animator never carries the "Sitting" pose across a day boundary.
    private void HandleDayChanged(int newDay)
    {
        _isSitting = false;
        _playerAnimationController?.SetAnimBool("Sitting", false);
    }

    // Camera crosses INTO zone → activate underwater physics (player is fully submerged)
    private void HandleCameraUnderwaterChanged(bool isUnderwater)
    {
        if (!isUnderwater || _isUnderwater) return;

        _isUnderwater = true;
        _fall = default;
        if (_verticalVelocity < -2f)
            _verticalVelocity *= 0.15f;
    }

    // Body root crosses OUT of zone → deactivate and jump if surfacing
    private void HandleBodyUnderwaterChanged(bool isUnderwater)
    {
        if (isUnderwater || !_isUnderwater) return;

        _isUnderwater = false;

        if (IsJumpHeld && !_isCrouching && _verticalVelocity > 0f)
        {
            _verticalVelocity = jumpForce;
            _playerAnimationController?.TriggerJumpAnim();
            SFXController.Instance?.Play(jumpSound);
        }
    }
    

    private void Update()
    {
        if(IsLocalPlayer == false) return;

        UpdateMenuJumpGuard(!canControl || ConfirmationDialogController.IsAnyOpen ||
            (UIController.Instance != null && (UIController.Instance.IsPaused ||
                UIController.Instance.IsStartShiftScreenOpen || UIController.Instance.IsEndOfShiftReportOpen ||
                UIController.Instance.IsPurchaseViewOpen || UIController.Instance.IsGameplayConfirmationOpen)));

        if (IsClimbing)
        {
            if ((_playerHealth && _playerHealth.IsDead) || !_characterController.enabled) LeaveLadder();
            else TickLadder();
            return;
        }

        // A resurrected corpse is driven by the server's NavMeshAgent (MutantEnemy) — the dead
        // owner's gravity-only CharacterController.Move must not fight it.
        if (_corpseResurrection != null && _corpseResurrection.IsResurrected) return;

        // A dead player is a ragdoll: RagdollController.ActivateRagdoll disables the root
        // CharacterController, so every Move() (including the gravity-only pass below) would log
        // "CharacterController.Move called on inactive controller". Nothing here should drive it.
        if ((_playerHealth != null && _playerHealth.IsDead) || !_characterController || !_characterController.enabled)
        {
            _fall = default;
            return;
        }

        UpdatePlayerCollisionIgnores();
        UpdateMutantCollisionIgnores();

        if (MutantEnemy.TryGetLift(this, out _, out var hold))
        {
            ClearMovementInput();
            _verticalVelocity = 0;
            _fall = default;
            _characterController.Move(Vector3.ClampMagnitude(hold - transform.position, 7f * Time.deltaTime));
            if (canControl && CanLook) Rotate();
            return;
        }

        if (canControl == false)
        {
            // Pausing (or any other canControl=false state) only disables player input —
            // gravity and falling must keep running so the player doesn't freeze mid-air.
            ApplyGravityOnly();
            return;
        }
        
        if (MutantEnemy.TryGetBite(this, out _, out _))
        {
            if (IsJumpDown && ShiftManager.Instance && ShiftManager.Instance.Broadcast.Fighting)
                ShiftManager.Instance.StruggleFreeRpc();
            ClearMovementInput();
            ApplyGravityOnly();
            if (CanLook) Rotate();
            return;
        }

        if (CanMove) Move();
        if (CanLook) Rotate();

        if (!_isSitting && CanMove)
        {
            UpdateCrouchInput();
        }

        if (_isSitting && _canSitOrStand)
        {
            bool standUpInput = IsJumpDown;
            if (standUpInput && UIController.Instance.IsPaused == false)
            {
                StandUp();
            }
        }
    }

    /// <summary>
    /// Vertical-only counterpart to <see cref="Move"/>, run instead of it while
    /// canControl is false (e.g. pause menu open). Keeps gravity/falling and ground
    /// contact working correctly without processing any player input, so the player
    /// doesn't freeze mid-air just because controls are disabled.
    /// </summary>
    private void ApplyGravityOnly()
    {
        bool isGrounded = CheckGrounded();
        RawGrounded = isGrounded;

        if (isGrounded)
        {
            _verticalVelocity = -2f; // Small constant to keep grounded
        }
        else
        {
            float effectiveGravity = _isUnderwater ? gravity * underwaterGravityMultiplier : gravity;
            _verticalVelocity += effectiveGravity * Time.deltaTime;

            if (_isUnderwater && _verticalVelocity < underwaterTerminalVelocity)
                _verticalVelocity = underwaterTerminalVelocity;
        }

        _wasGrounded = isGrounded;

        bool jumpAnimActive = _playerAnimationController != null && _playerAnimationController.IsJumpAnimPlaying;
        IsGrounded = isGrounded && !jumpAnimActive && !_isUnderwater;

        Vector3 moveVector = Vector3.up * _verticalVelocity;
        CollisionFlags collisionFlags = MoveCapsule(moveVector * Time.deltaTime);

        if (_verticalVelocity > 0f && (collisionFlags & CollisionFlags.Above) != 0)
            _verticalVelocity = 0f;
    }

    // Both normal movement and gravity-only movement run on the owning player.
    // Use actual floor contact here, not the early grounding probe used by audio.
    private CollisionFlags MoveCapsule(Vector3 displacement)
    {
        float before = transform.position.y;
        var flags = _characterController.Move(displacement);
        if (_isUnderwater)
        {
            _fall = default;
            return flags;
        }

        bool landed = (flags & CollisionFlags.Below) != 0;
        int damage = _fall.RecordMove(before, transform.position.y, landed);
        _fall.UpdateAnimationGrounding(RawGrounded, landed, displacement.y, _characterController.stepOffset);
        if (damage > 0 && _playerHealth)
            _playerHealth.TakeDamage(damage, EffectKeys.HazardDamage);
        return flags;
    }

    private void Move(bool jumpingFromLadder = false)
    {
        // Keyboard/D-pad input (legacy Input Manager)
        float keyboardXRaw = Input.GetAxisRaw("Horizontal");
        float keyboardZRaw = Input.GetAxisRaw("Vertical");
        float keyboardX    = Input.GetAxis("Horizontal");
        float keyboardZ    = Input.GetAxis("Vertical");

        // Gamepad left stick — combined with keyboard so both devices work simultaneously
        Vector2 leftStick = Gamepad.current?.leftStick.ReadValue() ?? Vector2.zero;
        float MoveX = Mathf.Clamp(keyboardX + leftStick.x, -1f, 1f);
        float MoveZ = Mathf.Clamp(keyboardZ + leftStick.y, -1f, 1f);

        // Store raw values for animation
        MoveXRaw = Mathf.Clamp(keyboardXRaw + leftStick.x, -1f, 1f);
        MoveZRaw = Mathf.Clamp(keyboardZRaw + leftStick.y, -1f, 1f);

        // Check run input - blocked while crouching
        if (_isCrouching)
        {
            _sprintToggleActive = false;
        }

        bool isRunning = !_isCrouching && IsSprintInputActive();
        IsRunning = isRunning;
        // Running camera FOV/speed-line polish should only kick in while the player is
        // actually moving forward, not just holding sprint while stationary or strafing/backpedaling.
        bool isMovingForward = MoveZ > 0.1f;
        if (_playerCameraController != null)
            _playerCameraController.UpdateMovementShake(isRunning, isMovingForward, _playerHealth && _playerHealth.HasCoffee);

        // Pick speed
        float currentSpeed = _isCrouching ? crouchSpeed : (isRunning ? runSpeed : characterSpeed);
        if (_playerHealth && _playerHealth.HasCoffee) currentSpeed *= 1.2f;
        if (_isUnderwater) currentSpeed *= underwaterSpeedMultiplier;

        // Calculate desired direction based on input
        Vector3 inputDir = new Vector3(MoveX, 0, MoveZ);
        inputDir = transform.TransformDirection(inputDir);

        // Apply gravity
        bool isGrounded = CheckGrounded();
        RawGrounded = isGrounded;

        if (isGrounded)
        {
            if (!_wasGrounded && _verticalVelocity < -4f && IsOwner)
                GoodCopBadCop.Ambient.FarmerEvacuation.Instance?.TryStomp();

            if (!_wasGrounded && CanPlayLandSound)
                SFXController.Instance.Play(landSound);

            _landSoundPlayedForCurrentFall = false;

            if (_isUnderwater && IsJumpHeld && !_isCrouching)
            {
                // Swim up from the seafloor — ramp toward swim speed instead of snapping to -2
                _verticalVelocity = Mathf.MoveTowards(_verticalVelocity, underwaterSwimUpSpeed, underwaterSwimAcceleration * Time.deltaTime);
            }
            else
            {
                _verticalVelocity = -2f; // Small constant to keep grounded

                if (!jumpingFromLadder && !_isUnderwater && IsJumpDown && !_isCrouching)
                {
                    _verticalVelocity = jumpForce;
                    _playerAnimationController.TriggerJumpAnim();
                    SFXController.Instance.Play(jumpSound);
                }
            }
        }
        else
        {
            float effectiveGravity = _isUnderwater ? gravity * underwaterGravityMultiplier : gravity;
            _verticalVelocity += effectiveGravity * Time.deltaTime;

            if (_isUnderwater)
            {
                // Hold Jump to swim upward through the water column
                if (IsJumpHeld && !_isCrouching)
                    _verticalVelocity = Mathf.MoveTowards(_verticalVelocity, underwaterSwimUpSpeed, underwaterSwimAcceleration * Time.deltaTime);

                if (_verticalVelocity < underwaterTerminalVelocity)
                    _verticalVelocity = underwaterTerminalVelocity;
            }
            else if (landSoundLeadTime > 0f && CanPlayLandSound)
            {
                // Optional: predict how far the player will fall in the next landSoundLeadTime
                // seconds (using basic kinematics under the current gravity) and scan that
                // far below for ground. If found, play the land sound now so it lands on the
                // player's ear roughly landSoundLeadTime seconds before actual contact.
                float fallSpeed = -_verticalVelocity;
                float lookaheadDistance = fallSpeed * landSoundLeadTime
                    + 0.5f * -effectiveGravity * landSoundLeadTime * landSoundLeadTime;

                if (CheckGroundedAhead(lookaheadDistance))
                {
                    SFXController.Instance.Play(landSound);
                    _landSoundPlayedForCurrentFall = true;
                }
            }
        }

        _wasGrounded = isGrounded;

        // Apply any pending knockback lift now — after the grounded/jump logic above has already
        // had its say — so it always takes effect instead of being immediately reset to -2 by the
        // "stay grounded" clamp if the knockback landed while the player was still on the ground.
        if (_pendingKnockbackVerticalVelocity > 0f)
        {
            _verticalVelocity = Mathf.Max(_verticalVelocity, _pendingKnockbackVerticalVelocity);
            _pendingKnockbackVerticalVelocity = 0f;
        }

        // Keep IsGrounded false for the entire jump animation window so systems
        // that read this property (e.g. the animation controller) don't see a
        // grounded flicker the instant the player's feet leave the ground.
        // Also suppress it when underwater: the player is always "swimming", never walking.
        bool jumpAnimActive = _playerAnimationController != null && _playerAnimationController.IsJumpAnimPlaying;
        IsGrounded = isGrounded && !jumpAnimActive && !_isUnderwater;

        // Strip any knockback component that would drive the capsule into a wall this frame, so
        // the shove slides along geometry instead of ramming (and tunnelling) through it.
        ClipKnockbackAgainstObstacles();

        Vector3 moveVector = inputDir * currentSpeed + Vector3.up * _verticalVelocity + _externalVelocity
            + ComputePlayerSeparationVelocity() + ComputeMutantSeparationVelocity();

        // Apply movement
        CollisionFlags collisionFlags = MoveCapsule(moveVector * Time.deltaTime);

        // Decay the horizontal knockback shove back toward zero over time.
        _externalVelocity = Vector3.MoveTowards(_externalVelocity, Vector3.zero, knockbackRecoveryRate * Time.deltaTime);


        // A CharacterController stops at a ceiling but leaves the upward velocity intact.
        // Clear it immediately so the next frame applies gravity and the player falls instead
        // of repeatedly pushing into (or clipping through) the overhead collider.
        if (_verticalVelocity > 0f && (collisionFlags & CollisionFlags.Above) != 0)
            _verticalVelocity = 0f;
    }

    /// <summary>
    /// Sweeps the capsule along the current knockback shove and removes the part of
    /// <see cref="_externalVelocity"/> pointing into whatever it would hit this frame. The bottom
    /// of the cast is lifted by stepOffset so kerbs/steps/floor don't cancel the shove.
    /// </summary>
    private void ClipKnockbackAgainstObstacles()
    {
        float speed = _externalVelocity.magnitude;
        if (speed < 0.01f) return;

        Vector3 direction = _externalVelocity / speed;
        float radius = _characterController.radius;
        float halfSegment = Mathf.Max(_characterController.height * 0.5f - radius, 0f);
        Vector3 center = transform.position + _characterController.center;
        Vector3 top = center + Vector3.up * halfSegment;
        Vector3 bottom = center + Vector3.down * halfSegment
            + Vector3.up * Mathf.Min(_characterController.stepOffset, halfSegment * 2f);

        int mask = GetKnockbackCollisionMask();
        float castDistance = speed * Time.deltaTime + _characterController.skinWidth * 2f;

        int hitCount = Physics.CapsuleCastNonAlloc(
            bottom, top, radius, direction, KnockbackCastBuffer, castDistance, mask,
            QueryTriggerInteraction.Ignore);

        Transform root = transform.root;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = KnockbackCastBuffer[i];
            if (hit.collider == null || hit.collider.transform.IsChildOf(root)) continue;

            // A zero-distance hit means we already start in contact; treat it as a head-on wall.
            Vector3 normal = hit.distance <= 0f ? -direction : hit.normal;
            RemoveKnockbackIntoNormal(normal);
        }
    }

    private int _knockbackMaskLayer = -1;
    private int _knockbackMask;

    /// <summary>Layers the CharacterController collides with (layer matrix minus excludeLayers), cached per layer.</summary>
    private int GetKnockbackCollisionMask()
    {
        int layer = _characterController.gameObject.layer;
        if (layer != _knockbackMaskLayer)
        {
            int mask = 0;
            for (int i = 0; i < 32; i++)
            {
                if (!Physics.GetIgnoreLayerCollision(layer, i))
                    mask |= 1 << i;
            }
            _knockbackMask = mask & ~_characterController.excludeLayers.value;
            _knockbackMaskLayer = layer;
        }
        return _knockbackMask;
    }

    /// <summary>Removes the component of the knockback shove that points into a surface's (horizontal) normal.</summary>
    private void RemoveKnockbackIntoNormal(Vector3 normal)
    {
        normal.y = 0f;
        if (normal.sqrMagnitude < 0.0001f) return;
        normal.Normalize();

        float into = Vector3.Dot(_externalVelocity, normal);
        if (into < 0f)
            _externalVelocity -= normal * into;
    }

    // Safety net for contacts the pre-sweep missed: once the controller actually touches a wall,
    // stop the knockback pushing into it for the rest of its decay.
    private void OnControllerColliderHit(ControllerColliderHit hit)
    {
        if (_externalVelocity.sqrMagnitude < 0.0001f) return;
        if (Mathf.Abs(hit.normal.y) > 0.7f) return; // floor / ceiling
        RemoveKnockbackIntoNormal(hit.normal);
    }

    /// <summary>
    /// Same downward sphere cast as <see cref="CheckGrounded"/>, but with a caller-supplied
    /// scan distance. Used to predict ground contact before it actually happens (e.g. to
    /// anticipate the land sound) rather than to drive the authoritative grounded state.
    /// </summary>
    private bool CheckGroundedAhead(float distance)
    {
        if (distance <= 0f) return false;

        Vector3 bottomSphereCentre = transform.position
            + _characterController.center
            + Vector3.down * (_characterController.height * 0.5f - _characterController.radius);

        return Physics.SphereCast(
            bottomSphereCentre,
            _characterController.radius * 0.9f,
            Vector3.down,
            out _,
            distance,
            groundMask,
            QueryTriggerInteraction.Ignore
        );
    }

    /// <summary>
    /// Casts a sphere downward from the bottom of the CharacterController capsule.
    /// More accurate than <c>CharacterController.isGrounded</c>, which uses skin width
    /// and can register contact before the visual mesh reaches the ground.
    /// </summary>
    private bool CheckGrounded()
    {
        // Centre of the bottom hemisphere of the capsule
        Vector3 bottomSphereCentre = transform.position
            + _characterController.center
            + Vector3.down * (_characterController.height * 0.5f - _characterController.radius);

        // Slightly smaller radius avoids false positives against steep walls
        return Physics.SphereCast(
            bottomSphereCentre,
            _characterController.radius * 0.9f,
            Vector3.down,
            out _,
            groundCheckDistance,
            groundMask,
            QueryTriggerInteraction.Ignore
        );
    }

    private Vector2 ReadLookDelta()
    {
        float appliedMouseSensitivity = _baseMouseSensitivity * (_settingsMouseSensitivity / 50f);
        float verticalDirection = _invertYAxis ? -1f : 1f;

        // Mouse delta — run through smoothing to eliminate jitter
        float mouseX = Input.GetAxis("Mouse X") * appliedMouseSensitivity;
        float mouseY = Input.GetAxis("Mouse Y") * appliedMouseSensitivity * verticalDirection;
        _smoothedMouseX = Mathf.Lerp(_smoothedMouseX, mouseX, mouseSmoothing * Time.deltaTime);
        _smoothedMouseY = Mathf.Lerp(_smoothedMouseY, mouseY, mouseSmoothing * Time.deltaTime);

        // Gamepad right stick — already a continuous axis value; scale by deltaTime for
        // frame-rate-independent rotation. No extra smoothing layer to avoid added latency.
        // Uses the controller-specific sensitivity / invert settings, not the mouse ones.
        Vector2 rightStick = Gamepad.current?.rightStick.ReadValue() ?? Vector2.zero;
        float appliedControllerSensitivity = controllerLookSensitivity * (_settingsControllerLookSensitivity / 50f);
        float controllerVerticalDirection = _controllerInvertYAxis ? -1f : 1f;
        float controllerX =  rightStick.x * appliedControllerSensitivity * Time.deltaTime;
        float controllerY =  rightStick.y * appliedControllerSensitivity * Time.deltaTime * controllerVerticalDirection;

        return new Vector2(_smoothedMouseX + controllerX, _smoothedMouseY + controllerY);
    }

    void Rotate()
    {
        // While the dialogue camera is blending back to the pre-dialogue pose, the blend owns
        // body yaw + camera pos/rot; mouse look resumes once it completes.
        if (_isDialogueCamBlendingOut) return;

        var look = ReadLookDelta();

        // Rotate player (Y axis) based on horizontal look input
        transform.Rotate(Vector3.up * look.x);
        
        // Rotate camera (X axis) based on vertical look input
        if (cameraTransform != null)
        {
            _cameraPitch -= look.y;
            _cameraPitch = Mathf.Clamp(_cameraPitch, -maxLookAngle, maxLookAngle);
            
            // Combine base aim pitch with procedural recoil rotation
            targetLookEuler = new Vector3(_cameraPitch + _recoilRotation.x, _recoilRotation.y, 0f);
            cameraTransform.localEulerAngles = targetLookEuler;
            
            // Update camera position based on look angle
            UpdateCameraPositionBasedOnLook();
        }
    }

    
    public void ApplyRecoil()
    {
        if (!IsLocalPlayer) return;

        // Reset any existing recoil tween to prevent stacking issues
        DOTween.Kill("recoilRotate");

        Vector3 targetRecoil = new Vector3(-recoilVerticalAmount, UnityEngine.Random.Range(-recoilHorizontalAmount, recoilHorizontalAmount), 0);

        // Sequence: Kick up/side then recover to zero
        DOTween.To(() => _recoilRotation, x => _recoilRotation = x, targetRecoil, recoilKickDuration)
            .SetId("recoilRotate")
            .SetEase(Ease.OutQuad)
            .OnComplete(() => {
                DOTween.To(() => _recoilRotation, x => _recoilRotation = x, Vector3.zero, recoilRecoverDuration)
                    .SetId("recoilRotate")
                    .SetEase(Ease.InOutSine);
            });

        // Positional kickback for feel
        cameraTransform.DOComplete();
        cameraTransform.DOPunchPosition(new Vector3(0, 0, -0.05f), recoilKickDuration + recoilRecoverDuration, 2, 0.5f);
    }

    public void ApplyControlSettings(PlayerControlSettings settings)
    {
        _settingsMouseSensitivity = Mathf.Clamp(
            settings.MouseSensitivity,
            SettingsService.MinimumMouseSensitivity,
            SettingsService.MaximumMouseSensitivity);
        _invertYAxis = settings.InvertYAxis;
        _settingsControllerLookSensitivity = Mathf.Clamp(settings.ControllerLookSensitivity, 1f, 100f);
        _controllerInvertYAxis = settings.ControllerInvertYAxis;
        _crouchMode = settings.CrouchMode;
        _sprintMode = settings.SprintMode;

        if (_sprintMode == EInputActivationMode.Hold)
        {
            _sprintToggleActive = false;
        }

        if (_playerCameraController != null)
        {
            _playerCameraController.SetRunningEffectsEnabled(settings.RunningEffectsEnabled);
            _playerCameraController.SetHeadBobEnabled(settings.HeadBobEnabled);
            _playerCameraController.SetCameraShakeEnabled(settings.CameraShakeEnabled);
        }
    }

    public void SetCanControl(bool value)
    {
        CanControl = value;
        cameraTransform.DOKill();
        transform.DOKill();

        // Input clearing on disable happens in the CanControl setter. CanMove is deliberately
        // left unchanged — it's separate state that must survive the cutscene and be restored on exit.
        if (!value)
            ClearMovementInput();
    }

    public void SetCanMove(bool value)
    {
        CanMove = value;

        if (!value)
            ClearMovementInput();
    }

    public void SetCanLook(bool value)
    {
        // Guard: same race-condition protection as the CanControl setter. Deferred coroutines
        // (dumpster deposit, coin-slot insertion, etc.) call SetCanLook(true) after yielding;
        // if a cutscene started during that yield, look must stay disabled.
        if (value && (ScriptedDialogueRunner.IsLocalPlayerDialogueLocked || DialogueChoiceSystem.IsInDialogueMode))
            return;
        if (value && IntroCinematicController.Instance != null && IntroCinematicController.Instance.IsPlaying)
            return;
        if (UIController.Instance != null && UIController.Instance.TryCaptureLookWhilePaused(this, value))
            return;
        CanLook = value;
    }

    /// <summary>
    /// Resets the camera pitch and local rotation to a neutral forward-looking orientation.
    /// Call this after teleporting the player to a new spawn point so the camera doesn't
    /// retain a stale look angle from a previous location (e.g. after the intro cutscene).
    /// </summary>
    public void ResetCameraRotation()
    {
        if (cameraTransform == null) return;

        _cameraPitch = 0f;
        _recoilRotation = Vector3.zero;
        _smoothedMouseX = 0f;
        _smoothedMouseY = 0f;
        targetLookEuler = Vector3.zero;

        cameraTransform.DOKill();
        cameraTransform.localEulerAngles = Vector3.zero;
    }

    /// <summary>
    /// Locks player movement while still allowing camera look/rotation.
    /// </summary>
    public void SetMovementLocked(bool locked)
    {
        CanMove = !locked;
        CanLook = true;
        if (locked)
            ClearMovementInput();
    }

    public void LookAtTarget(Transform target)
    {
        // Rotate player (Y axis) based on horizontal mouse movement
        Vector3 direction = target.position - transform.position;
        direction.y = 0; // Keep the rotation only on the Y axis
        if (direction != Vector3.zero)
        {
            Quaternion targetRotation = Quaternion.LookRotation(direction);
            transform.DORotateQuaternion(targetRotation, 0.5f);
        }
        
        // Rotate camera (X axis) based on vertical mouse movement
        if (cameraTransform != null)
        {
            // Update _cameraPitch to match the new rotation to prevent snapping when mouse moves
            cameraTransform.DOLookAt(target.position, 0.5f).OnUpdate(SyncPitch);
        }
    }

    /// <summary>
    /// Frames <paramref name="target"/> (normally the NPC's head bone) for an outside-world
    /// scripted conversation (see <see cref="DialogueChoiceSystem.EnterScriptedDialogueModeOutside"/>):
    /// in a single blend it yaws the body to face the target, dollies the camera horizontally to a
    /// fixed <see cref="dialogueZoomDistance"/> standoff from it (no dolly if already closer; clamped
    /// by obstructions), and pitches/aims the
    /// camera at the chest (<see cref="dialogueAimDropBelowHead"/> below the head) from the final dolly position. Movement/look are locked (CanControl false)
    /// for the whole conversation so <see cref="Rotate"/> never fights the blend. Safe to call
    /// multiple times; only the first call caches the pre-dialogue pose. <paramref name="verticalOffset"/>
    /// raises (positive) or lowers (negative) the camera per character height. Call
    /// <see cref="ResetCameraZoomForDialogue"/> on exit to smoothly blend back to the cached pose.
    /// <paramref name="aimDropOverride"/> (any non-NaN value, negative = above) replaces <see cref="dialogueAimDropBelowHead"/>
    /// for this conversation (e.g. 0 to aim straight at a tall speaker's head). <paramref name="allowBackOff"/>
    /// lets the camera step back (not just in) to reach the standoff.
    /// </summary>
    public void ZoomCameraForDialogue(Transform target, float overrideDistance = -1f, float verticalOffset = 0f, float aimDropOverride = float.NaN, bool allowBackOff = false)
    {
        if (cameraTransform == null || target == null) return;

        // Cache the pre-dialogue pose once. If we re-enter while still blending out of a previous
        // conversation, keep the original cache instead of snapshotting a mid-blend pose.
        if (!_isDialogueZoomed && !_isDialogueCamBlendingOut)
        {
            _preDialogueZoomLocalPos = cameraTransform.localPosition;
            _preDialogueCamLocalRot = cameraTransform.localRotation;
            _preDialogueBodyRot = transform.rotation;
            _preDialogueCameraPitch = _cameraPitch;
        }
        _isDialogueZoomed = true;
        _isDialogueCamBlendingOut = false;

        KillDialogueCameraBlend();
        // Kill any stray LookAtTarget/DOTween rotations so they don't fight the blend.
        cameraTransform.DOKill();
        transform.DOKill();

        Vector3 headPos = target.position;

        // --- Body yaw: face the target horizontally.
        Vector3 bodyDir = headPos - transform.position;
        bodyDir.y = 0f;
        Quaternion endBodyRot = bodyDir.sqrMagnitude > 0.0001f
            ? Quaternion.LookRotation(bodyDir.normalized, Vector3.up)
            : transform.rotation;

        // --- Dolly: horizontal move toward the target, clamped by obstructions and a min standoff.
        Vector3 camPos = cameraTransform.position;
        Vector3 direction = headPos - camPos;
        direction.y = 0f;
        float horizontalDist = direction.magnitude;
        if (horizontalDist < 0.0001f)
        {
            direction = cameraTransform.forward;
            direction.y = 0f;
            horizontalDist = 0f;
        }
        direction.Normalize();

        // Dolly to a fixed standoff from the target; if already closer, don't move at all —
        // unless allowBackOff, in which case step back out to the standoff (softens the upward
        // pitch on tall speakers), clamped by obstructions behind the camera.
        float standoff = overrideDistance > 0f ? overrideDistance : dialogueZoomDistance;
        float distance = Mathf.Max(0f, horizontalDist - standoff);

        if (distance > 0f && RaycastTransparentBlocker.Raycast(camPos, direction, out RaycastHit hit, distance, ~0, QueryTriggerInteraction.Ignore))
            distance = Mathf.Max(0f, hit.distance - dialogueZoomClearance);

        if (allowBackOff && horizontalDist < standoff)
        {
            float backOff = standoff - horizontalDist;
            if (RaycastTransparentBlocker.Raycast(camPos, -direction, out RaycastHit backHit, backOff + dialogueZoomClearance, ~0, QueryTriggerInteraction.Ignore))
                backOff = Mathf.Max(0f, backHit.distance - dialogueZoomClearance);
            distance = -backOff;
        }

        // Vertical offset re-frames the shot per character height.
        Vector3 worldTargetPos = camPos + direction * distance + Vector3.up * verticalOffset;

        // Obstruction-blocked dolly (e.g. a gate or fence between the player and the speaker):
        // narrow the FOV so the speaker fills the frame as if the camera had reached the standoff.
        float dialogueFovOffset = 0f;
        if (dialogueFovCompensation && _playerCameraController != null && standoff > 0f)
        {
            Vector3 toHead = headPos - worldTargetPos;
            toHead.y = 0f;
            float remaining = toHead.magnitude;
            if (remaining > standoff * 1.1f)
            {
                float baseFov = _playerCameraController.BaseFieldOfView;
                float halfTan = Mathf.Tan(baseFov * 0.5f * Mathf.Deg2Rad) * standoff / remaining;
                float zoomedFov = Mathf.Max(dialogueMinZoomFov, 2f * Mathf.Atan(halfTan) * Mathf.Rad2Deg);
                dialogueFovOffset = Mathf.Min(0f, zoomedFov - baseFov);
            }
        }
        _playerCameraController?.TweenDialogueFieldOfViewOffset(dialogueFovOffset, dialogueZoomDuration);

        // Convert to camera-parent local space as it will be AFTER the body rotates, so the
        // dolly lands where expected even though the parent yaws during the blend.
        Quaternion bodyDelta = endBodyRot * Quaternion.Inverse(transform.rotation);
        Transform parent = cameraTransform.parent;
        Vector3 endLocalPos;
        Quaternion endParentRot;
        if (parent != null)
        {
            Vector3 pivot = transform.position;
            Matrix4x4 rotateAboutPivot = Matrix4x4.Translate(pivot) * Matrix4x4.Rotate(bodyDelta) * Matrix4x4.Translate(-pivot);
            Matrix4x4 parentAfter = rotateAboutPivot * parent.localToWorldMatrix;
            endLocalPos = parentAfter.inverse.MultiplyPoint3x4(worldTargetPos);
            endParentRot = bodyDelta * parent.rotation;
        }
        else
        {
            endLocalPos = worldTargetPos;
            endParentRot = Quaternion.identity;
        }

        // --- Camera rotation: aim at the chest (below the head) from the final dolly position,
        // which softens the upward pitch and frames more of the character.
        Vector3 aimPos = headPos + Vector3.down * (!float.IsNaN(aimDropOverride) ? aimDropOverride : dialogueAimDropBelowHead);
        Vector3 lookDir = aimPos - worldTargetPos;
        Quaternion endWorldCamRot = lookDir.sqrMagnitude > 0.0001f
            ? Quaternion.LookRotation(lookDir.normalized, Vector3.up)
            : cameraTransform.rotation;
        Quaternion endLocalCamRot = Quaternion.Inverse(endParentRot) * endWorldCamRot;

        StartDialogueCameraBlend(endBodyRot, endLocalPos, endLocalCamRot, onComplete: SyncPitch);
    }

    /// <summary>True while <see cref="ResetCameraZoomForDialogue"/> is still blending the camera back.</summary>
    public bool IsDialogueCameraBlendingOut => _isDialogueCamBlendingOut;

    /// <summary>
    /// Smoothly blends body yaw, camera local position and camera local rotation back to the pose
    /// cached by <see cref="ZoomCameraForDialogue"/>. Mouse look is suppressed until the blend
    /// finishes so it doesn't snap or fight the tween. No-op if the camera was never zoomed.
    /// </summary>
    public void ResetCameraZoomForDialogue()
    {
        if (cameraTransform == null || !_isDialogueZoomed) return;

        _isDialogueZoomed = false;
        _isDialogueCamBlendingOut = true;

        KillDialogueCameraBlend();
        cameraTransform.DOKill();
        transform.DOKill();

        // Restore look state up-front so the first Rotate() after the blend continues seamlessly.
        _cameraPitch = _preDialogueCameraPitch;
        _recoilRotation = Vector3.zero;
        _smoothedMouseX = 0f;
        _smoothedMouseY = 0f;
        targetLookEuler = new Vector3(_cameraPitch, 0f, 0f);

        _playerCameraController?.TweenDialogueFieldOfViewOffset(0f, dialogueZoomDuration);
        StartDialogueCameraBlend(_preDialogueBodyRot, _preDialogueZoomLocalPos, _preDialogueCamLocalRot,
            onComplete: () => _isDialogueCamBlendingOut = false);
    }

    private void StartDialogueCameraBlend(Quaternion endBodyRot, Vector3 endCamLocalPos, Quaternion endCamLocalRot, Action onComplete)
    {
        Quaternion startBodyRot = transform.rotation;
        Vector3 startCamLocalPos = cameraTransform.localPosition;
        Quaternion startCamLocalRot = cameraTransform.localRotation;

        float t = 0f;
        _dialogueCamTween = DOTween.To(() => t, v =>
            {
                t = v;
                transform.rotation = Quaternion.Slerp(startBodyRot, endBodyRot, t);
                cameraTransform.localPosition = Vector3.LerpUnclamped(startCamLocalPos, endCamLocalPos, t);
                cameraTransform.localRotation = Quaternion.Slerp(startCamLocalRot, endCamLocalRot, t);
            }, 1f, dialogueZoomDuration)
            .SetEase(Ease.InOutSine)
            .OnComplete(() =>
            {
                _dialogueCamTween = null;
                onComplete?.Invoke();
            })
            .OnKill(() =>
            {
                // Never leave mouse look suppressed if the tween is killed externally.
                if (_dialogueCamTween == null) return;
                _dialogueCamTween = null;
                _isDialogueCamBlendingOut = false;
            });
    }

    private void KillDialogueCameraBlend()
    {
        if (_dialogueCamTween == null) return;
        Tween tween = _dialogueCamTween;
        _dialogueCamTween = null;
        tween.Kill();
    }

    /// <summary>
    /// Synchronizes the internal _cameraPitch with the actual local X rotation of the camera.
    /// Use this when the camera is moved by external systems (e.g. DOTween) to ensure
    /// the look-down lean and networked pitch remain accurate.
    /// </summary>
    public void SyncPitch()
    {
        if (cameraTransform == null) return;
        float pitch = cameraTransform.localEulerAngles.x;
        if (pitch > 180f) pitch -= 360f;
        _cameraPitch = pitch;
    }

    void UpdateCameraPositionBasedOnLook()
    {
        Vector3 targetPos = GetLookCameraTargetLocalPos(out Transform basePosTransform);

        // Smoothly lerp the camera position
        cameraTransform.localPosition = Vector3.Lerp(cameraTransform.localPosition, targetPos, lookDownLerpSpeed * Time.deltaTime);

        UpdateLeanFromCameraOffset(basePosTransform);
    }

    /// <summary>
    /// The pitch-dependent first-person camera rest position (camera-parent local space) that
    /// <see cref="UpdateCameraPositionBasedOnLook"/> converges to each frame.
    /// </summary>
    private Vector3 GetLookCameraTargetLocalPos(out Transform basePosTransform)
    {
        // Calculate how far down we're looking (0 to 1, where 1 is maximum down)
        float lookDownAmount = Mathf.Clamp01((_cameraPitch) / maxLookAngle);

        // Pick the correct position pair based on crouch state.
        basePosTransform               = (_isCrouching && camCrouchPos         != null) ? camCrouchPos         : cameraBasePos;
        Transform lookDownPosTransform = (_isCrouching && camCrouchLookDownPos != null) ? camCrouchLookDownPos : cameraLookDownPos;

        if (lookDownPosTransform != null)
            return Vector3.Lerp(basePosTransform.localPosition, lookDownPosTransform.localPosition, lookDownAmount);

        return basePosTransform.localPosition + Vector3.forward * lookDownAmount * 0.3f;
    }

    /// <summary>Drives body lean based on how far the camera has moved from its base position.</summary>
    private void UpdateLeanFromCameraOffset(Transform basePosTransform)
    {
        if (_playerAnimationController == null || maxCameraOffsetForLean <= 0f) return;

        float offsetMagnitude = Vector3.Distance(cameraTransform.localPosition, basePosTransform.localPosition);
        float leanFactor = Mathf.Clamp01(offsetMagnitude / maxCameraOffsetForLean);
        _playerAnimationController.SetLocalBodyLeanFactor(leanFactor);
    }

    /// <summary>
    /// Instantly hands the camera back to normal first-person look after a scripted sequence moved
    /// it externally (e.g. the folder stamp). Keeps the current world look direction — the body yaws
    /// to face it and the pitch is adopted — then places the camera exactly where
    /// <see cref="UpdateCameraPositionBasedOnLook"/> would settle it, with matching body lean.
    /// Call this while a cinematic vcam still owns the view so the Cinemachine blend back goes
    /// straight to the correct first-person pose instead of dragging the camera through the body.
    /// Release any <c>LockBodyLeanFactor</c> before calling so the lean update is accepted.
    /// </summary>
    public void SnapCameraToLookPose()
    {
        if (cameraTransform == null) return;

        cameraTransform.DOKill();

        Vector3 lookDir = cameraTransform.forward;
        Vector3 flatDir = new Vector3(lookDir.x, 0f, lookDir.z);
        if (flatDir.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(flatDir.normalized, Vector3.up);

        float pitch = -Mathf.Asin(Mathf.Clamp(lookDir.y, -1f, 1f)) * Mathf.Rad2Deg;
        _cameraPitch = Mathf.Clamp(pitch, -maxLookAngle, maxLookAngle);
        _recoilRotation = Vector3.zero;
        _smoothedMouseX = 0f;
        _smoothedMouseY = 0f;
        targetLookEuler = new Vector3(_cameraPitch, 0f, 0f);
        cameraTransform.localEulerAngles = targetLookEuler;

        cameraTransform.localPosition = GetLookCameraTargetLocalPos(out Transform basePosTransform);
        UpdateLeanFromCameraOffset(basePosTransform);
    }
    
    /// <summary>
    /// Returns the camera to its stand/sit rest position. <paramref name="localOffset"/> is added
    /// on top of the rest position (camera-parent local space) — e.g. the telephone nudges the
    /// camera slightly forward while the phone is held so the player can't see into their own body.
    /// </summary>
    public void ResetCameraPos(bool instant = true, float duration = 0.5f, UnityAction callback = null, Vector3 localOffset = default)
    {
        cameraTransform.DOKill();

        Vector3 targetPos = (_isSitting ? camSitPos.localPosition : camStandPos.localPosition) + localOffset;

        if (instant)
        {
            cameraTransform.localPosition = targetPos;
            callback?.Invoke();
        }
        else
        {
            cameraTransform.DOLocalMove(targetPos, duration).OnComplete(() =>  callback?.Invoke());
            cameraTransform.DOLocalRotate(targetLookEuler, duration);
        }
    }

    private void UpdateCrouchInput()
    {
        bool gamepadCrouchDown = RebindableInput.GetGamepadDown(GameAction.Crouch);
        bool gamepadCrouchHeld = RebindableInput.GetGamepadHeld(GameAction.Crouch);

        if (_crouchMode == EInputActivationMode.Toggle)
        {
            if (RebindableInput.GetKeyDown(GameAction.Crouch) || gamepadCrouchDown)
            {
                SetCrouching(!_isCrouching);
            }

            return;
        }

        bool crouchHeld = RebindableInput.GetKeyHeld(GameAction.Crouch) || gamepadCrouchHeld;
        if (crouchHeld && !_isCrouching)
            SetCrouching(true);
        else if (!crouchHeld && _isCrouching)
            SetCrouching(false);
    }

    private bool IsSprintInputActive()
    {
        bool sprintHeld    = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                             || RebindableInput.GetGamepadHeld(GameAction.Sprint);
        bool sprintPressed = Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift)
                             || RebindableInput.GetGamepadDown(GameAction.Sprint);

        if (_sprintMode == EInputActivationMode.Hold)
        {
            return sprintHeld;
        }

        if (sprintPressed)
        {
            _sprintToggleActive = !_sprintToggleActive;
        }

        return _sprintToggleActive;
    }

    /// <summary>
    /// Sets the crouch state: resizes the CharacterController capsule and drives the animator bool.
    /// Camera position is handled each frame by UpdateCameraPositionBasedOnLook(), which switches
    /// between the standing and crouching position pair automatically.
    /// </summary>
    private void SetCrouching(bool crouch)
    {
        _isCrouching = crouch;

        // Adjust CharacterController capsule height and center.
        _characterController.height = crouch ? crouchControllerHeight : _standingControllerHeight;
        _characterController.center = new Vector3(
            0f,
            crouch ? crouchControllerCenterY : _standingControllerCenterY,
            0f
        );

        // Drive the animator on both body and arms.
        _playerAnimationController.SetAnimBool("IsCrouched", crouch);

        // Procedurally tilt the upper body forward so the spine doesn't curve unnaturally.
        _playerAnimationController.SetCrouchLean(crouch);
    }

    public void Sit(Chair chair)
    {
        if (_isSitting || camSitPos == null) return;

        // Exit crouch cleanly before sitting.
        if (_isCrouching) SetCrouching(false);

        SetMovementLocked(true);
        _isSitting = true;
        chairSeatedAt = chair;
        cameraTransform.DOKill();
        cameraTransform.DOLocalMove(camSitPos.localPosition, sitStandDuration).SetEase(Ease.InOutSine);
        _playerAnimationController.SetAnimBool("Sitting", true);
        SFXController.Instance.Play(sitSound);
    }

    public void StandUp()
    {
        if (!_isSitting || camStandPos == null) return;
        _isSitting = false;

        transform.DOMove(chairSeatedAt.StandingPos.position, sitStandDuration);
        chairSeatedAt.OnStoodUp();
        chairSeatedAt = null;
        
        SFXController.Instance.Play(standSound);
        cameraTransform.DOKill();
        cameraTransform.DOLocalMove(camStandPos.localPosition, sitStandDuration).SetEase(Ease.InOutSine).OnComplete(() => SetMovementLocked(false));
        _playerAnimationController.SetAnimBool("Sitting", false);
    }

    public void StopMoving()
    {
        SetCanControl(false);
        SetCanMove(false);
    }

    public void MoveCameraTo(Transform cameraTransform, float moveTime = 0.5f)
    {
        CameraTransform.DOMove(cameraTransform.position, moveTime);
        CameraTransform.DORotate(cameraTransform.rotation.eulerAngles, moveTime);
    }

    /// <summary>
    /// Called by FootstepsAudio on the local player. Plays the footstep locally
    /// then notifies all other clients to play it on their copy of this player.
    /// </summary>
    public void PlayFootstepNetworked()
    {
        _footstepsAudio.PlayFootstep();
        PlayFootstepRpc();
    }

    // Must be invokable by a non-host owner. A [ClientRpc] can only be sent by the server,
    // so client-owned players' footsteps never reached the host. SendTo.NotMe is relayed
    // through the server to every peer except the sender.
    [Rpc(SendTo.NotMe)]
    private void PlayFootstepRpc()
    {
        // Skip the owner — they already played it above.
        if (IsOwner) return;
        _footstepsAudio.PlayFootstep();
    }

    /// <summary>
    /// Server-only. Shoves this player with <paramref name="horizontalVelocity"/> (world-space,
    /// decays over time — see <see cref="knockbackRecoveryRate"/>) and lifts them with
    /// <paramref name="verticalVelocity"/> (an instantaneous speed, same units as jumpForce).
    /// Routed via a ClientRpc since movement is client-authoritative — only the owning client's
    /// <see cref="Move"/> actually consumes the knockback. Used by e.g. HazardHitbox to push a hit
    /// player back and up, clear of whatever hit them.
    /// </summary>
    public void ApplyKnockbackServer(Vector3 horizontalVelocity, float verticalVelocity)
    {
        if (!IsServer) return;
        ApplyKnockbackClientRpc(horizontalVelocity, verticalVelocity);
    }

    [ClientRpc]
    private void ApplyKnockbackClientRpc(Vector3 horizontalVelocity, float verticalVelocity)
    {
        if (!IsOwner) return;

        horizontalVelocity.y = 0f;
        _externalVelocity = Vector3.ClampMagnitude(_externalVelocity + horizontalVelocity, maxKnockbackSpeed);
        _pendingKnockbackVerticalVelocity = Mathf.Max(_pendingKnockbackVerticalVelocity, verticalVelocity);
    }

    private void LateUpdate()
    {
        if (!IsSpawned) return;

        if (IsOwner)
        {
            _longFall.Value = _fall.LongFall;
            // Publish this client's camera LOCAL position and rotation so spectating
            // clients reconstruct world position as: root.interpolated + local offset.
            // This keeps camera and body in sync because both share the same
            // NetworkTransform root interpolation, eliminating the tick-rate drift.
            if (cameraTransform != null)
            {
                _netCameraLocalPos.Value = cameraTransform.localPosition;
                _netCameraLocalRot.Value = cameraTransform.localRotation;
            }
        }
        else
        {
            // Apply synced local transform so the camera inherits the root's
            // NetworkTransform interpolation automatically.
            if (cameraTransform != null)
            {
                cameraTransform.localPosition = _netCameraLocalPos.Value;
                cameraTransform.localRotation = _netCameraLocalRot.Value;
            }
        }
    }
}
