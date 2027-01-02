using System.Collections;
using DG.Tweening;
using GoodCopBadCop.Enemies;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

[RequireComponent(typeof(Animator))]
public class PlayerAnimationController : NetworkBehaviour
{
    [SerializeField] private Animator bodyAnimator;
    [SerializeField] private Animator armsAnimator;
    private PlayerMovementController _playerMovementController;
    private PlayerPickupController _playerPickupController;
    [SerializeField] private GameObject armsOnBody;
    
    [SerializeField] private float animLerpSpeed = 5f;
    [Tooltip("How quickly MoveX/MoveZ blend towards the raw input value. Lower = smoother but laggier feel.")]
    [SerializeField] private float moveAnimSmoothSpeed = 8f;
    [Tooltip("Playback speed of the first-person arms' Running state (drives the RunAnimSpeed animator parameter on " +
             "the arms animator only; the body keeps 1 so its legs stay in sync with movement).")]
    [SerializeField, Min(0.1f)] private float armsRunAnimSpeed = 1.5f;
    private static readonly int RunAnimSpeedHash = Animator.StringToHash("RunAnimSpeed");
    [Tooltip("How long the Jump animator bool stays true after a jump is performed.")]
    [SerializeField] private float jumpAnimDuration = 0.15f;

    
    private float currentMoveX = 0f;
    private float currentMoveZ = 0f;
    
    [SerializeField] Transform headLookAtTransform;
    [SerializeField] Transform chestLookAtTransform;

    /// <summary>
    /// When set, overrides the world-space position that is synced as the head look-at target.
    /// Useful for interactables that want to pin the player's gaze to a specific world point.
    /// Set to null to resume normal camera-relative look-at behaviour.
    /// </summary>
    private Vector3? _headLookAtOverride = null;

    /// <summary>
    /// Pins the head look-at target to a fixed world-space position for the duration of an
    /// interaction. Pass null to clear the override and return to normal behaviour.
    /// </summary>
    public void OverrideHeadLookAt(Vector3? worldPos) => _headLookAtOverride = worldPos;

    private float targetLayer1Weight = 0f;
    private float targetLayer2Weight = 0f;
    private float targetLayer3Weight = 0f;
    private float targetLayer4Weight = 0f;
    private float currentLayer1Weight = 0f;
    private float currentLayer2Weight = 0f;
    private float currentLayer3Weight = 0f;
    private float currentLayer4Weight = 0f;

    [Header("Body Arm Rigs")]
    [SerializeField] private Rig bodyRig;
    [SerializeField] private Rig rightArmRig;
    [SerializeField] private Rig leftArmRig;
    [SerializeField] private Rig shoulderRig;

    /// <summary>
    /// Fixed Transform in the player hierarchy that the body right-arm rig constraint targets.
    /// Its world position is driven each frame by <see cref="RightArmIKTarget"/> when that is non-null.
    /// Never reassigned at runtime — use <see cref="RightArmIKTarget"/> to point the arm at something,
    /// or DOTween this directly when you want full manual control (e.g. stamp sequence).
    /// </summary>
    [SerializeField, FormerlySerializedAs("rightArmIKTarget")]
    private Transform rightArmRigIKTarget;

    /// <summary>
    /// Fixed Transform in the player hierarchy that the body left-arm rig constraint targets.
    /// Driven each frame by <see cref="LeftArmIKTarget"/> when that is non-null.
    /// </summary>
    [SerializeField, FormerlySerializedAs("leftArmIKTarget")]
    private Transform leftArmRigIKTarget;

    [Header("Camera Arm Rigs")]
    [SerializeField] private Rig camRightArmRig;
    [SerializeField] private Rig camLeftArmRig;
    [SerializeField] private Transform camRightArmIKTarget;
    [SerializeField] private Transform camLeftArmIKTarget;

    [Header("Left Elbow Pole")]
    [Tooltip("Use a fixed elbow bend direction for the left-arm IK re-solve instead of the animated elbow. " +
             "Stops the elbow flipping upward on two-handed grips (shotgun, flamethrower).")]
    [SerializeField] private bool useStableLeftElbowPole = true;

    [Tooltip("Direction the left elbow points, in the left arm rig's local space (rig axes follow the " +
             "character / first-person camera: +X right, +Y up, +Z forward). Default is down and out to the left.")]
    [SerializeField] private Vector3 leftElbowPoleDirection = new Vector3(-0.5f, -1f, 0f);

    public Rig RightArmRig => rightArmRig;
    public Rig CamRightArmRig => camRightArmRig;

    public Rig LeftArmRig => leftArmRig;
    public Rig CamLeftArmRig => camLeftArmRig;

    /// <summary>Read-only accessor for the fixed rig constraint target. DOTween this directly for full manual control.</summary>
    public Transform RightArmRigIKTarget => rightArmRigIKTarget;

    /// <summary>
    /// Returns the world-space Transform for any humanoid bone on the body animator.
    /// Returns null if the bone is not found or the animator is not humanoid.
    /// </summary>
    public Transform GetBoneTransform(HumanBodyBones bone) => bodyAnimator != null ? bodyAnimator.GetBoneTransform(bone) : null;

    /// <summary>Read-only accessor for the fixed left-arm rig constraint target.</summary>
    public Transform LeftArmRigIKTarget => leftArmRigIKTarget;

    /// <summary>
    /// External IK target for the body right arm. Set to any scene Transform to make the arm reach toward it.
    /// LateUpdate copies its world position/rotation to <see cref="RightArmRigIKTarget"/> each frame.
    /// Set to null to stop the passthrough and drive <see cref="RightArmRigIKTarget"/> directly.
    /// </summary>
    public Transform RightArmIKTarget { get; set; }

    /// <summary>
    /// When true, <see cref="ApplyLocalBodyLean"/> is suppressed so scripted sequences
    /// (e.g. the stamp DOTween) can lock the spine/shoulder without fighting the lean system.
    /// </summary>
    public bool SuppressLocalBodyLean { get; set; }

    /// <summary>
    /// When true, <see cref="SetLocalBodyLeanFactor"/> becomes a no-op so the camera-offset
    /// system cannot override a scripted lean set via <see cref="SetBodyLeanDirect"/>.
    /// Unlike <see cref="SuppressLocalBodyLean"/>, the lean still applies to bones so the
    /// body visibly tilts and the arm IK re-solve can produce a natural elbow bend.
    /// </summary>
    public bool LockBodyLeanFactor { get; set; }

    /// <summary>
    /// When true, <see cref="rightArmRigIKTarget"/> is being driven directly by a local sequence
    /// (e.g. the stamp DOTween) and the network-position proxy passthrough must not overwrite it.
    /// Set to true before DOTweening <see cref="RightArmRigIKTarget"/> directly, and back to false
    /// when the sequence finishes and <see cref="RightArmIKTarget"/> is restored.
    /// </summary>
    public bool DriveRightArmRigTargetDirectly { get; set; }

    /// <summary>
    /// External IK target for the body left arm. Same passthrough pattern as <see cref="RightArmIKTarget"/>.
    /// </summary>
    public Transform LeftArmIKTarget { get; set; }

    public Transform CamRightArmIKTarget
    {
        get => camRightArmIKTarget;
        set => camRightArmIKTarget = value;
    }
    public Transform CamLeftArmIKTarget => camLeftArmIKTarget;
    public Transform CamRightArmRigIKTarget { get; set; }
    public Transform CamLeftArmRigIKTarget { get; set; }


    private NetworkVariable<Vector3> headLookAtPos =
        new NetworkVariable<Vector3>(
            writePerm: NetworkVariableWritePermission.Owner
        );

    private NetworkVariable<Vector3> chestLookAtPos =
        new NetworkVariable<Vector3>(
            writePerm: NetworkVariableWritePermission.Owner
        );

    private NetworkVariable<float> netMoveX =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    private NetworkVariable<float> netMoveZ =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    private NetworkVariable<bool> netIsRunning =
        new NetworkVariable<bool>(writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced ground contact state driving the animator's "Grounded" parameter,
    /// so the Fall/Land transitions react the instant the player's physics
    /// state actually changes rather than relying on the parameter's default.
    /// </summary>
    private NetworkVariable<bool> netGrounded =
        new NetworkVariable<bool>(true, writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>Synced "InWater" animator bool (underwater swim physics active → Tread Water / Swim states).</summary>
    private NetworkVariable<bool> netInWater =
        new NetworkVariable<bool>(writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>Synced "IsSwimming" animator bool (moving while in water → Swim, otherwise Tread Water).</summary>
    private NetworkVariable<bool> netIsSwimming =
        new NetworkVariable<bool>(writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>Synced "SwimBackward" animator bool (swimming with backward input → Swim Backward instead of Swim).</summary>
    private NetworkVariable<bool> netSwimBackward =
        new NetworkVariable<bool>(writePerm: NetworkVariableWritePermission.Owner);

    private static readonly int InWaterHash = Animator.StringToHash("InWater");
    private static readonly int IsSwimmingHash = Animator.StringToHash("IsSwimming");
    private static readonly int SwimBackwardHash = Animator.StringToHash("SwimBackward");

    [Header("First-Person Arms Water Offsets")]
    [Tooltip("View space the water offsets are applied in (the first-person camera). The rotation pivots around this " +
             "transform's origin (the eye). Auto-resolves to the child 'CinemachineCamera' when unassigned.")]
    [SerializeField] private Transform armsViewReference;
    [Tooltip("Euler rotation (view space: X = pitch, negative = up) applied to the first-person arms while swimming.")]
    [SerializeField] private Vector3 swimArmsRotationOffset = new Vector3(-50f, 0f, 0f);
    [Tooltip("Position offset (view space metres: +X right, +Y up, +Z forward) applied to the arms while swimming. " +
             "When anchoring to the chest, this is relative to the chest's normal (out-of-water) first-person position.")]
    [SerializeField] private Vector3 swimArmsPositionOffset = new Vector3(0f, -0.1f, 0.1f);
    [Tooltip("While swimming, keep the arms rig's chest bone where it normally sits in first person so the rotation " +
             "only changes the stroke direction instead of swinging the whole rig around the eye.")]
    [SerializeField] private bool anchorSwimArmsToChest = true;
    [Tooltip("Euler rotation (view space: X = pitch, negative = up) applied to the first-person arms while swimming " +
             "backward. Pivots around the anchored chest, so negative X raises the paddling hands into view.")]
    [SerializeField] private Vector3 swimBackArmsRotationOffset = new Vector3(-35f, 0f, 0f);
    [Tooltip("Position offset (view space metres) applied to the arms while swimming backward, relative to the chest's " +
             "normal first-person position (the reclined Swim Backward pose otherwise sits ~0.5 m behind the camera).")]
    [SerializeField] private Vector3 swimBackArmsPositionOffset = new Vector3(0f, 0.05f, 0.1f);
    [Tooltip("Euler rotation (view space) applied to the first-person arms while treading water.")]
    [SerializeField] private Vector3 treadArmsRotationOffset = Vector3.zero;
    [Tooltip("Position offset (view space metres) applied to the arms while treading water. Negative Z pushes them back " +
             "so the shoulders stay out of view.")]
    [SerializeField] private Vector3 treadArmsPositionOffset = new Vector3(0f, 0f, -0.2f);
    [Tooltip("How quickly the water arm offsets blend in/out (roughly matches the animator crossfade).")]
    [SerializeField, Min(0.1f)] private float armsWaterOffsetBlendSpeed = 6f;

    private Vector3 _armsBaseLocalPos;
    private Quaternion _armsBaseLocalRot;
    private bool _armsBaseCaptured;
    private bool _armsWaterOffsetApplied;
    private float _axeWeight;
    private float _axeSwingStart = float.NegativeInfinity;
    private bool _axeSwinging;
    private static readonly int MeleeSwingTag = Animator.StringToHash("MeleeSwing");
    private float _swimArmsWeight;
    private float _swimBackArmsWeight;
    private float _treadArmsWeight;
    private Transform _armsChestBone;
    private Vector3 _armsRestChestV;
    private bool _armsRestChestCaptured;

    [Header("Swimming Body")]
    [Tooltip("While swimming, fade out everything that holds the third-person body upright so the swim clip drives " +
             "the whole torso: the masked override layers (held-item arm poses, upper-body emotes), the Body Rig " +
             "spine/chest/head look-at constraints, and the procedural spine pitch/lean/crouch tilt. " +
             "Only affects the body animator; the first-person arms keep their layers.")]
    [SerializeField] private bool releaseBodyWhileSwimming = true;
    [Tooltip("How quickly the body is released / restored when swimming starts or stops.")]
    [SerializeField, Min(0.1f)] private float swimBodyReleaseBlendSpeed = 6f;
    [Tooltip("Metres the whole body is shifted backwards (along the body's facing) while swimming, so the horizontal " +
             "swim pose's shoulders/back sit behind the first-person camera instead of rising into view.")]
    [SerializeField] private float swimBodyBackOffset = 0.45f;
    [Tooltip("How much of the camera pitch the whole swimming body follows (1 = body points exactly where the camera " +
             "looks, so looking up swims the body upwards). The body pivots around the camera so it stays behind the view.")]
    [SerializeField, Range(0f, 1f)] private float swimBodyPitchFollow = 1f;
    [Tooltip("Maximum body pitch (degrees, up or down) while swimming.")]
    [SerializeField, Range(0f, 90f)] private float swimBodyPitchMax = 80f;
    [Tooltip("Proxies only: smoothing rate for the synced pitch and camera pivot used by the swim body pose. Those values " +
             "arrive at the network tick rate, so without smoothing the whole body would visibly step on other clients.")]
    [SerializeField, Min(1f)] private float proxySwimPoseSmoothing = 15f;

    private float _proxySwimPitch;
    private Vector3 _proxySwimPivotLocal;
    private bool _proxySwimPoseInitialised;

    private Transform _hipsBone;

    // 0 = normal, 1 = fully released to the swim clip.
    private float _swimBodyRelease;
    // Weight the Body Rig should have when not swimming (1 on the local player, 0 on proxies unless spectating).
    private float _bodyRigBaseWeight = 1f;

    private NetworkVariable<float> netLayer1Weight =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    private NetworkVariable<float> netLayer2Weight =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    private NetworkVariable<float> netLayer4Weight =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    private NetworkVariable<float> netLayer3Weight =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced vertical look pitch in degrees. Owner writes local camera pitch;
    /// proxy clients read it to drive procedural head/neck/spine bone rotation.
    /// </summary>
    private NetworkVariable<float> netPitch =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced body lean factor [0, 1]. Owner writes whenever a scripted interaction
    /// drives a lean; proxy clients read it to replicate the bone bend.
    /// </summary>
    private NetworkVariable<float> netLeanFactor =
        new NetworkVariable<float>(writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced lean direction: +1 = forward, -1 = backward.
    /// </summary>
    private NetworkVariable<float> netLeanDirection =
        new NetworkVariable<float>(1f, writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced flag: true while the body right-arm IK rig is active (weight > 0).
    /// Owner writes when enabling/disabling the rig; proxy clients read to suppress
    /// the arm-pitch bone override that would otherwise fight the IK result.
    /// </summary>
    private NetworkVariable<bool> netRightArmRigActive =
        new NetworkVariable<bool>(false, writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced flag: true while the body left-arm IK rig is active (weight > 0).
    /// </summary>
    private NetworkVariable<bool> netLeftArmRigActive =
        new NetworkVariable<bool>(false, writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced flag indicating the owner currently has the guidebook open.
    /// Proxy clients read this to show or hide the body-space guidebook mesh.
    /// </summary>
    private NetworkVariable<bool> netGuidebookOpen =
        new NetworkVariable<bool>(false, writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Raised on every client (including the owner) when <see cref="netGuidebookOpen"/> changes.
    /// Subscribe to this to drive the body guidebook mesh visibility.
    /// </summary>
    public event System.Action<bool> OnGuidebookOpenChanged;

    /// <summary>
    /// Synced page position (left-stack sheet count) of the owner's guidebook, so observers can
    /// flip the body-space guidebook along with the owner.
    /// </summary>
    private NetworkVariable<int> netGuidebookPage =
        new NetworkVariable<int>(0, writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>Raised on every client when <see cref="netGuidebookPage"/> changes.</summary>
    public event System.Action<int> OnGuidebookPageChanged;

    /// <summary>The owner's current (target) guidebook page, as last synced.</summary>
    public int GuidebookPage => netGuidebookPage.Value;

    /// <summary>
    /// Synced world-space position of the right-arm IK target.
    /// Owner writes each frame when <see cref="RightArmIKTarget"/> is assigned;
    /// proxy clients read it to keep <see cref="rightArmRigIKTarget"/> up to date
    /// without needing a direct Transform reference.
    /// </summary>
    private NetworkVariable<Vector3> netRightArmIKPos =
        new NetworkVariable<Vector3>(writePerm: NetworkVariableWritePermission.Owner);

    /// <summary>
    /// Synced world-space rotation of the right-arm IK target.
    /// </summary>
    private NetworkVariable<Quaternion> netRightArmIKRot =
        new NetworkVariable<Quaternion>(Quaternion.identity, writePerm: NetworkVariableWritePermission.Owner);

    [Header("Vertical Look Bone Rotation")]
    [SerializeField] [Range(0f, 1f)] private float headPitchWeight  = 0.40f;
    [SerializeField] [Range(0f, 1f)] private float neckPitchWeight  = 0.30f;
    [SerializeField] [Range(0f, 1f)] private float spinePitchWeight = 0.30f;
    [Tooltip("How much the upper arm rotates toward the look direction when holding an object. Only applied on proxy clients.")]
    [SerializeField] [Range(0f, 1f)] private float armHoldPitchWeight = 0.50f;
    [Tooltip("Maximum downward arm pitch (positive degrees) applied when holding an object. Clamps the arm from rotating too far down.")]
    [SerializeField] private float armPitchClampDown = 20f;
    [Tooltip("Maximum upward arm pitch (positive degrees) applied when holding an object. Stored as a positive value and applied as a negative clamp.")]
    [SerializeField] private float armPitchClampUp   = 30f;
    [Tooltip("Maximum downward pitch (positive degrees) that body bones will follow. Clamps the body from bending too far down.")]
    [SerializeField] private float pitchClampDown = 40f;
    [Tooltip("Maximum upward pitch (positive degrees) that body bones will follow. Stored as a positive value and applied as a negative clamp.")]
    [SerializeField] private float pitchClampUp   = 30f;

    [Header("Local Body Lean (Camera Offset)")]
    [Tooltip("Maximum pitch (degrees) applied to the spine bone at full lean.")]
    [SerializeField] private float leanSpineMax  = 12f;
    [Tooltip("Maximum pitch (degrees) applied to the neck bone at full lean.")]
    [SerializeField] private float leanNeckMax   = 6f;
    [Tooltip("How quickly the lean smooths in and out.")]
    [SerializeField] private float leanLerpSpeed = 6f;

    // Current smoothed lean factor [0, 1] set by PlayerMovementController each frame.
    private float _targetLeanFactor;
    private float _currentLeanFactor;
    // +1 = lean forward/down, -1 = lean back/up. Derived from camera pitch by default.
    private float _leanDirection = 1f;

    [Header("Crouch Lean")]
    [Tooltip("Degrees of forward spine tilt applied at full crouch.")]
    [SerializeField] private float crouchSpineLean = 20f;
    [Tooltip("Fraction of the spine tilt applied as a counter-rotation on the neck to keep the head more upright. 0 = head follows fully, 1 = head stays fully upright.")]
    [SerializeField] [Range(0f, 1f)] private float crouchNeckCounterFraction = 0.4f;
    [Tooltip("How quickly the crouch lean smooths in and out.")]
    [SerializeField] private float crouchLeanLerpSpeed = 6f;

    // 0 = standing, 1 = fully crouched. Drives the forward spine tilt.
    private float _crouchLeanTarget;
    private float _currentCrouchLean;

    [Header("IK Reach Lean (Proxy)")]
    [Tooltip("Degrees of forward spine tilt applied per unit the IK target exceeds arm reach.")]
    [SerializeField] private float ikLeanResponseScale = 40f;
    [Tooltip("Maximum forward lean angle (degrees) the IK reach system can apply.")]
    [SerializeField] [Range(0f, 45f)] private float ikLeanMaxAngle = 20f;
    [Tooltip("How quickly the IK reach lean smooths in and out.")]
    [SerializeField] private float ikLeanSpeed = 8f;

    // Cached arm reach (upper arm + forearm lengths) measured once after spawn.
    private float _rightArmReach;
    // Smoothed spine tilt angle driven by the IK reach lean system.
    private float _currentIKLeanAngle;

    // Cached bone transforms resolved once after spawn.
    private Transform _headBone;
    private Transform _neckBone;
    private Transform _spineBone;
    private Transform _rightUpperArmBone;
    private Transform _leftUpperArmBone;
    private Transform _rightForeArmBone;
    private Transform _rightHandBone;
    private Transform _leftForeArmBone;
    private Transform _leftHandBone;

    // First-person (camera) left arm chain, read from the cam left-arm TwoBoneIKConstraint so
    // it does not depend on the arms avatar being humanoid.
    private Transform _camLeftUpperArmBone;
    private Transform _camLeftForeArmBone;
    private Transform _camLeftHandBone;
    private TwoBoneIKConstraint _camRightGrip;

    private Coroutine rightRigOnOffCoroutine;
    private Coroutine leftRigOnOffCoroutine;

    private PlayerHealth _playerHealth;
    private float _previousHealth;
    private Quaternion _leftBootRest, _rightBootRest;
    private readonly DoorWheelObserver _wheelObserver = new DoorWheelObserver();

    private void Awake()
    {
        GoodCopBadCop.Effects.ActorRimRenderer.Register(bodyAnimator);
        _playerMovementController = GetComponent<PlayerMovementController>();
        _playerPickupController   = GetComponent<PlayerPickupController>();
        _playerHealth             = GetComponent<PlayerHealth>();
        if (camRightArmRig != null)
            _camRightGrip = camRightArmRig.GetComponentInChildren<TwoBoneIKConstraint>(true);

        // Capture the level soles before locomotion or the ladder IK rotates the shins.
        if (bodyAnimator && bodyAnimator.isHuman)
        {
            var inverse = Quaternion.Inverse(transform.rotation);
            _leftBootRest = inverse * bodyAnimator.GetBoneTransform(HumanBodyBones.LeftFoot).rotation;
            _rightBootRest = inverse * bodyAnimator.GetBoneTransform(HumanBodyBones.RightFoot).rotation;
        }

        TwoBoneIKConstraint camLeftIK = camLeftArmRig != null
            ? camLeftArmRig.GetComponentInChildren<TwoBoneIKConstraint>(true)
            : null;
        if (camLeftIK != null)
        {
            _camLeftUpperArmBone = camLeftIK.data.root;
            _camLeftForeArmBone  = camLeftIK.data.mid;
            _camLeftHandBone     = camLeftIK.data.tip;
        }
    }
    

    /// <summary>
    /// Gates Update()/LateUpdate() while ragdoll physics is in control. Previously
    /// <see cref="RagdollController"/> disabled this component's own Unity 'enabled' flag —
    /// but this component is a NetworkBehaviour, and toggling that flag at runtime made its
    /// inclusion in Netcode's scene/spawn-object synchronization diverge between the server
    /// (disabled once the player died) and any client that joins afterward (freshly-loaded,
    /// still enabled), corrupting that client's sync buffer and crashing it. This flag is
    /// purely local — it only stops writing bone transforms in Update()/LateUpdate() — so it
    /// never needs to be perfectly synced to late joiners the way real networked state does.
    /// </summary>
    private bool _disabledForRagdoll;

    /// <summary>Call from RagdollController to stop this component from writing bone
    /// transforms once ragdoll physics takes over, without touching this NetworkBehaviour's
    /// own Unity 'enabled' flag. See <see cref="_disabledForRagdoll"/>.</summary>
    public void SetActiveForRagdoll(bool active) => _disabledForRagdoll = !active;

    /// <summary>
    /// Freezes/unfreezes the body and arm animators in place by toggling their Unity 'enabled'
    /// flag. Note: this freezes the CURRENT pose (e.g. mid-walk) — to stop movement animation,
    /// lock control via PlayerMovementController.SetCanControl(false) instead so it blends to idle.
    /// </summary>
    public void SetAnimatorsEnabled(bool enabled)
    {
        if (bodyAnimator != null)
            bodyAnimator.enabled = enabled;

        if (armsAnimator != null)
            armsAnimator.enabled = enabled;
    }

    /// <summary>
    /// Feeds all IK rig targets their current-frame world position and rotation.
    /// Must run in Update so Animation Rigging — which evaluates between Update and LateUpdate —
    /// solves the constraint against up-to-date data rather than the previous frame's values.
    /// </summary>
    private void Update()
    {
        if (_disabledForRagdoll) return;

        if (RightArmIKTarget != null)
        {
            rightArmRigIKTarget.position = RightArmIKTarget.position;
            rightArmRigIKTarget.rotation = RightArmIKTarget.rotation;

            // Publish the world-space target so proxy clients can mirror it without needing
            // a direct Transform reference to the button's ikTarget.
            if (IsOwner)
            {
                netRightArmIKPos.Value = RightArmIKTarget.position;
                netRightArmIKRot.Value = RightArmIKTarget.rotation;
            }
        }
        else if (!IsOwner && netRightArmRigActive.Value && !DriveRightArmRigTargetDirectly)
        {
            // Proxy: no local target set, but the rig is active — drive the rig target from
            // the synced world position so the arm reaches toward the same point as the owner.
            // Suppressed when a local sequence (e.g. stamp DOTween) is driving the target directly.
            rightArmRigIKTarget.position = netRightArmIKPos.Value;
            rightArmRigIKTarget.rotation = netRightArmIKRot.Value;
        }

        if (LeftArmIKTarget != null)
        {
            leftArmRigIKTarget.position = LeftArmIKTarget.position;
            leftArmRigIKTarget.rotation = LeftArmIKTarget.rotation;
        }

        if (CamRightArmRigIKTarget != null)
        {
            camRightArmIKTarget.position = CamRightArmRigIKTarget.position;
            camRightArmIKTarget.rotation = CamRightArmRigIKTarget.rotation;
        }

        if (CamLeftArmRigIKTarget != null)
        {
            camLeftArmIKTarget.position = CamLeftArmRigIKTarget.position;
            camLeftArmIKTarget.rotation = CamLeftArmRigIKTarget.rotation;
        }
    }

    private readonly ReloadPose reloadPose = new ReloadPose();

    private void OnDisable() => reloadPose.Clear();

    private void LateUpdate()
    {
        reloadPose.Clear();
        if (!IsOwner && IsSpawned && !_disabledForRagdoll)
        {
            var remoteWheel = DoorWheelNetworkSync.OperatedBy(OwnerClientId);
            if (remoteWheel)
            {
                UpdateAnimations();
                _wheelObserver.Apply(bodyAnimator, remoteWheel, _playerPickupController?.ProxyHeldObject,
                    _leftBootRest, _rightBootRest);
                return;
            }
            var clock = TimecardMachine.OperatedBy(OwnerClientId);
            if (clock)
            {
                UpdateAnimations();
                _wheelObserver.Apply(bodyAnimator, clock, _playerPickupController?.ProxyHeldObject,
                    _leftBootRest, _rightBootRest);
                return;
            }
        }
        _wheelObserver.Clear();
        if (_disabledForRagdoll) return;

        if (_playerMovementController != null && _playerMovementController.IsClimbing)
        {
            ApplyLadderPose(bodyAnimator, false);
            if (IsOwner) ApplyLadderPose(armsAnimator, true);
            return;
        }

        if (IsOwner == false)
        {
            // Proxy: drive animations from NetworkVariables, then apply bone-level pitch.
            UpdateAnimations();
            ApplySwimBodyPose();
            ApplyProxyPitchBones();
            if (_playerPickupController && _playerPickupController.ProxyHeldObject is PickableObject remoteGun && remoteGun.IsReloading)
                reloadPose.Apply(bodyAnimator, transform, remoteGun, remoteGun.ReloadProgress, true);
            if (_playerPickupController != null && _playerPickupController.ProxyHeldObject is Envelope proxyEnvelope)
                proxyEnvelope.ApplyLeftHand(this, bodyAnimator);
            ApplyMutantReaction();
            return;
        }

        UpdateAnimations();
        ApplySwimBodyPose();

        // Snapshot the IK-solved elbow world position before any lean modifies spine bones.
        // After ApplyLocalBodyLean shifts the shoulder forward, SolveTwoBoneIK re-aims the arm
        // from the new (closer) shoulder position, producing a naturally bent elbow.
        bool rightIKActiveOwner = rightArmRig.weight > 0.01f;
        Vector3 rightElbowHintOwner = rightIKActiveOwner && _rightForeArmBone != null
            ? _rightForeArmBone.position
            : Vector3.zero;

        bool leftIKActiveOwner = leftArmRig.weight > 0.01f;
        Vector3 leftElbowHintOwner = leftIKActiveOwner && _leftForeArmBone != null
            ? GetLeftElbowHint(_leftUpperArmBone, _leftForeArmBone, leftArmRig)
            : Vector3.zero;

        ApplyLocalBodyLean();
        ApplyCrouchLean();

        // Re-solve only when the lean has actually moved the spine (avoids subtle deviations
        // from the Animation Rigging solver on frames where the body is upright).
        if (rightIKActiveOwner && (_currentLeanFactor > 0.001f || _currentCrouchLean > 0.001f)
            && _rightUpperArmBone != null && _rightForeArmBone != null
            && _rightHandBone != null && rightArmRigIKTarget != null)
        {
            SolveTwoBoneIK(
                _rightUpperArmBone, _rightForeArmBone, _rightHandBone,
                rightArmRigIKTarget.position, rightElbowHintOwner, rightArmRig.weight);
        }

        // Left arm re-solve, for the general lean-correction reasons above, and additionally
        // to fix a one-frame lag on two-handed weapons (e.g. shotgun): LeftArmIKTarget is a
        // child transform riding on the gun, which itself is parented under the right hand
        // bone. Update() copies LeftArmIKTarget's world position into leftArmRigIKTarget
        // BEFORE Animation Rigging solves the right arm this frame, so it always reads last
        // frame's hand pose. Re-solving here, after the right arm has already moved for the
        // current frame, lets the left hand target the gun's up-to-date position instead of
        // trailing behind it.
        if (leftIKActiveOwner && LeftArmIKTarget != null
            && _leftUpperArmBone != null && _leftForeArmBone != null
            && _leftHandBone != null && leftArmRigIKTarget != null)
        {
            SolveTwoBoneIK(
                _leftUpperArmBone, _leftForeArmBone, _leftHandBone,
                LeftArmIKTarget.position, leftElbowHintOwner, leftArmRig.weight);
        }

        // First-person arms: same one-frame lag. A held item's left-hand target (e.g. the
        // shotgun's "Left IK") rides on the world item, which follows the cam right-hand slot
        // via a ParentConstraint. Constraints evaluate after Animation Rigging, so the target
        // Update() fed to the cam rig is last frame's pose and the hand trails the gun while
        // moving/looking. By LateUpdate the constraint has run, so re-solve toward the
        // up-to-date target (position + rotation, matching the rig's zero-offset setup).
        if (CamLeftArmRigIKTarget != null && camLeftArmRig != null && camLeftArmRig.weight > 0.01f
            && _camLeftUpperArmBone != null && _camLeftForeArmBone != null && _camLeftHandBone != null)
        {
            SolveTwoBoneIK(
                _camLeftUpperArmBone, _camLeftForeArmBone, _camLeftHandBone,
                CamLeftArmRigIKTarget.position,
                GetLeftElbowHint(_camLeftUpperArmBone, _camLeftForeArmBone, camLeftArmRig),
                camLeftArmRig.weight);
            _camLeftHandBone.rotation = Quaternion.Slerp(
                _camLeftHandBone.rotation, CamLeftArmRigIKTarget.rotation, camLeftArmRig.weight);
        }
        // The axe rides the left wrist. Follow its upper grip after the slot constraint
        // moves this frame, including the fastest part of the downswing.
        if (_playerPickupController != null && _playerPickupController.HeldObject is AxePickable
            && CamRightArmRigIKTarget != null && _camRightGrip != null && camRightArmRig.weight > 0.01f)
        {
            var chain = _camRightGrip.data;
            float weight = camRightArmRig.weight;
            SolveTwoBoneIK(chain.root, chain.mid, chain.tip, CamRightArmRigIKTarget.position,
                chain.root.position + camRightArmRig.transform.TransformDirection(
                    Vector3.Reflect(leftElbowPoleDirection, Vector3.right)), weight);
            chain.tip.rotation = Quaternion.Slerp(chain.tip.rotation, CamRightArmRigIKTarget.rotation, weight);
        }
        if (DiegeticViewController.Current is TimecardLeverView clockView)
        {
            clockView.PoseArms(armsAnimator);
            return;
        }
        // The wheel owns both local hands, including when an item is still equipped.
        if (DiegeticViewController.Current is DoorWheelDiegeticController wheel)
        {
            wheel.PoseArms(armsAnimator);
            return;
        }
        if (_playerPickupController && _playerPickupController.HeldObject is PickableObject gun && gun.IsReloading)
        {
            reloadPose.Apply(bodyAnimator, transform, gun, gun.ReloadProgress, false);
            if (_playerMovementController && _playerMovementController.Camera)
                reloadPose.Apply(armsAnimator, _playerMovementController.Camera.transform, gun, gun.ReloadProgress, true);
            return;
        }
        if (_playerPickupController != null && _playerPickupController.HeldObject is Envelope envelope)
            envelope.ApplyLeftHand(this, armsAnimator);
        if (_playerPickupController && _playerPickupController.HeldObject is ExamNotebook book && book.isActiveAndEnabled)
            book.ApplyWritingPose(armsAnimator);
        if (_playerPickupController && _playerPickupController.HeldObject is CameraPickup camera)
            camera.ApplyPrintPose(armsAnimator, _playerPickupController.RightArmCamObjectContainer);
        ApplyMonitorPose();
        ApplyMutantReaction();
    }

    private float _monitorRaise;

    private void ApplyMonitorPose()
    {
        if (!_playerPickupController || _playerPickupController.HeldObject is not HeartRateScanner monitor)
        {
            _monitorRaise = 0f;
            return;
        }

        _monitorRaise = Mathf.MoveTowards(_monitorRaise, monitor.IsBeingUsed ? 1f : 0f, Time.deltaTime / .25f);
        if (_monitorRaise <= 0f || !armsAnimator || !armsAnimator.isActiveAndEnabled || !armsAnimator.isHuman) return;

        var hand = _playerPickupController.RightArmCamObjectContainer;
        int index = hand.ItemIndex(monitor.ItemData);
        if (index < 0 || hand.ItemsHeld[index] is not HeartRateScanner slot || !slot.Screen) return;
        var camera = Camera.main;
        if (!camera) return;

        Transform upper = armsAnimator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        Transform elbow = armsAnimator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        Transform wrist = armsAnimator.GetBoneTransform(HumanBodyBones.RightHand);
        if (!upper || !elbow || !wrist) return;

        // Square the screen to the camera around the wrist so the fingers stay on the grip.
        // Account for that rotation when placing the display below the crosshair.
        const float screenHeight = .32f;
        float weight = Mathf.SmoothStep(0f, 1f, _monitorRaise);
        Transform screen = slot.Screen;
        Quaternion correction = camera.transform.rotation * Quaternion.Inverse(screen.rotation);
        Quaternion grip = Quaternion.Slerp(wrist.rotation, correction * wrist.rotation, weight);
        float depth = Vector3.Dot(screen.position - camera.transform.position, camera.transform.forward);
        Vector3 center = camera.ViewportToWorldPoint(new Vector3(.5f, screenHeight, depth));
        Vector3 targetWrist = center - correction * (screen.position - wrist.position);
        SolveTwoBoneIK(upper, elbow, wrist, targetWrist, elbow.position, weight);
        wrist.rotation = grip;
        // The pickup's ParentConstraint already ran before this final arm correction.
        monitor.transform.SetPositionAndRotation(slot.transform.position, slot.transform.rotation);
    }

    // The Mixamo left hand points along local Y, with the fingers curling toward local Z.
    internal void PinchPaper(Animator rig, Vector3 contact, Quaternion paper, float pinch, float weight)
    {
        if (!rig || !rig.isActiveAndEnabled || !rig.isHuman) return;
        Transform upper = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform elbow = rig.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        Transform wrist = rig.GetBoneTransform(HumanBodyBones.LeftHand);
        Transform index = rig.GetBoneTransform(HumanBodyBones.LeftIndexProximal);
        Transform thumb = rig.GetBoneTransform(HumanBodyBones.LeftThumbProximal);
        if (!upper || !elbow || !wrist || !index || !thumb) return;

        Vector3 reach = paper * new Vector3(-.77f, -.64f, .12f).normalized;
        Vector3 palm = Vector3.Cross(paper * Vector3.back, reach);
        Quaternion rotation = Quaternion.LookRotation(palm, reach);
        float handLength = Vector3.Distance(wrist.position, index.position);
        Vector3 target = contact - rotation * (new Vector3(.16f, .88f, .35f) * handLength);
        Vector3 hint = upper.position + transform.TransformDirection(new Vector3(-1, -1, -.35f));
        SolveTwoBoneIK(upper, elbow, wrist, target, hint, weight);
        wrist.rotation = Quaternion.Slerp(wrist.rotation, rotation, weight);

        // Oppose the index and thumb while the remaining fingers stay curled.
        float spread = 1 - pinch;
        Aim(HumanBodyBones.LeftThumbProximal, new Vector3(.35f + spread, .83f, .46f));
        Aim(HumanBodyBones.LeftThumbIntermediate, new Vector3(.03f, .86f, .5f));
        Aim(HumanBodyBones.LeftThumbDistal, new Vector3(-.32f, .91f, .3f));
        Aim(HumanBodyBones.LeftIndexProximal, new Vector3(-.15f - spread * .45f, .5f + spread, .86f));
        Aim(HumanBodyBones.LeftIndexIntermediate, new Vector3(-.25f, -.52f + spread, .82f));
        Aim(HumanBodyBones.LeftIndexDistal, new Vector3(-.3f, -.87f, -.4f));

        void Aim(HumanBodyBones bone, Vector3 direction)
        {
            Transform joint = rig.GetBoneTransform(bone);
            if (!joint || joint.childCount == 0) return;
            Vector3 axis = joint.GetChild(0).position - joint.position;
            var delta = Quaternion.FromToRotation(axis, rotation * direction);
            joint.rotation = Quaternion.Slerp(Quaternion.identity, delta, weight) * joint.rotation;
        }
    }

    private void ApplyLadderPose(Animator rig, bool firstPerson)
    {
        if (!rig || !rig.isActiveAndEnabled || !rig.isHuman) return;
        Vector3 origin = _playerMovementController.LadderOrigin;
        float height = transform.position.y - origin.y;
        float top = _playerMovementController.LadderHeight;
        float rung = _playerMovementController.LadderSpacing;
        if (top <= 0 || rung <= 0) return;
        Vector3 RungAt(float y) => origin + Vector3.up * y + transform.forward * _playerMovementController.LadderRun(y);
        float distance = Vector3.Dot(RungAt(height) - transform.position, transform.forward);
        float weight = Mathf.Clamp01(1f - Mathf.Abs(distance - _playerMovementController.LadderClearance(height)) * 2.5f);
        if (weight <= 0) return;

        float deck = Mathf.InverseLerp(top - rung, top + .085f, height);
        float legWeight = weight * (1f - Mathf.SmoothStep(0, 1, deck));
        if (!firstPerson && _hipsBone && _spineBone)
        {
            // Make room for the raised knee while keeping the shoulders over the grips.
            _hipsBone.position -= transform.forward * (.13f * legWeight);
            _spineBone.rotation = Quaternion.AngleAxis(10f * legWeight, transform.right) * _spineBone.rotation;
        }

        void Reach(bool right, bool hand)
        {
            float side = right ? 1 : -1;
            var upper = rig.GetBoneTransform(hand
                ? (right ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm)
                : (right ? HumanBodyBones.RightUpperLeg : HumanBodyBones.LeftUpperLeg));
            var joint = rig.GetBoneTransform(hand
                ? (right ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm)
                : (right ? HumanBodyBones.RightLowerLeg : HumanBodyBones.LeftLowerLeg));
            var tip = rig.GetBoneTransform(hand
                ? (right ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand)
                : (right ? HumanBodyBones.RightFoot : HumanBodyBones.LeftFoot));
            if (!upper || !joint || !tip) return;

            // The opposite hand leads the boot slightly. Derive both from height
            // so a pause or reversal keeps the supporting foot on its rung.
            float start = (right == hand ? 0 : 1) * rung;
            float cycle = (height - start - (hand ? .055f : .175f)) / (2 * rung);
            float step = Mathf.Floor(cycle);
            float lift = Mathf.Clamp01((cycle - step - .5f) * 2);
            float y = start + (step + Mathf.SmoothStep(0, 1, lift)) * 2 * rung;
            if (hand)
            {
                y = Mathf.Min(y + Mathf.Round(2.88f / rung) * rung, top + 1.08f);
                float rail = Mathf.InverseLerp(top, top + rung, y);
                Vector3 grip = RungAt(y) + transform.right * side * Mathf.Lerp(.18f, .347f, rail);
                Vector3 hint = upper.position + transform.right * side * .46f - Vector3.up * .48f;
                GripRung(rig, upper, joint, tip, grip, hint, right, lift, rail, weight);
                return;
            }

            // The hips sit behind the ladder. Plant one rung higher so the trailing
            // leg can reach without straightening and sliding off its support.
            float support = Mathf.Min(y + 2 * rung, top);
            float swing = Mathf.Sin(Mathf.PI * lift);
            swing *= swing;
            // The ankle sits 9 cm above the sole, the bar radius is about 2 cm.
            Vector3 ankle = RungAt(support) + Vector3.up * .11f
                + transform.right * (side * .15f) - transform.forward * (.23f + .17f * swing);
            Vector3 knee = upper.position + transform.forward * .55f + transform.right * (side * .06f);
            var level = transform.rotation * (right ? _rightBootRest : _leftBootRest);
            var rotation = Quaternion.AngleAxis(-12f * swing, transform.right) * level;
            var animated = tip.rotation;
            SolveTwoBoneIK(upper, joint, tip, ankle, knee, legWeight);
            tip.rotation = Quaternion.Slerp(animated, rotation, legWeight);
        }
        Reach(false, true);
        Reach(true, true);
        if (!firstPerson) { Reach(true, false); Reach(false, false); }
    }

    // Construct the palm frame from the actual knuckles. The view arms and body
    // use different bind rotations, but both must wrap the same world-space bar.
    private void GripRung(Animator rig, Transform shoulder, Transform elbow, Transform wrist,
        Vector3 grip, Vector3 hint, bool right, float lift, float rail, float weight)
    {
        int first = (int)(right ? HumanBodyBones.RightThumbProximal : HumanBodyBones.LeftThumbProximal);
        Transform Bone(int digit, int joint = 0) => rig.GetBoneTransform((HumanBodyBones)(first + digit * 3 + joint));
        var index = Bone(1);
        var little = Bone(4);
        if (!index || !little) return;

        float side = right ? 1 : -1;
        float open = Mathf.Sin(lift * Mathf.PI);
        Vector3 across = (little.position - index.position) * side;
        Vector3 palm = (index.position + little.position) * .5f - wrist.position;
        Quaternion bind = Quaternion.LookRotation(palm, Vector3.Cross(palm, across));
        Vector3 forward = transform.forward;
        Vector3 up = Vector3.up;
        // At the deck the hands turn out to grasp the uprights instead.
        Quaternion roll = Quaternion.AngleAxis(-90 * side * rail, forward);
        Vector3 normal = roll * up;
        Vector3 aim = (forward + normal * (.55f + .55f * open)).normalized;
        Quaternion align = Quaternion.LookRotation(aim, normal) * Quaternion.Inverse(bind);
        Vector3 knuckles = grip + normal * (.042f + .03f * open) - forward * (.032f + .17f * open);
        Vector3 target = knuckles - align * palm;
        var rotation = align * wrist.rotation;
        SolveTwoBoneIK(shoulder, elbow, wrist, target, hint, weight);
        wrist.rotation = Quaternion.Slerp(wrist.rotation, rotation, weight);

        // Close over the far side, then underneath. Extend only during the swing.
        for (int digit = 0; digit < 5; digit++)
        {
            for (int j = 0; j < 3; j++)
            {
                Transform bone = Bone(digit, j);
                if (!bone || bone.childCount == 0) continue;
                Vector3 axis = bone.GetChild(0).position - bone.position;
                float bend = digit == 0 ? 62 - j * 48 : 3 + j * 69;
                float angle = Mathf.Lerp(bend, digit == 0 ? 44 : -14 + j * 14, open) * Mathf.Deg2Rad;
                Vector3 direction = forward * Mathf.Cos(angle) - normal * Mathf.Sin(angle);
                if (digit == 0) direction -= roll * transform.right * side * .52f;
                var delta = Quaternion.FromToRotation(axis, direction);
                bone.rotation = Quaternion.Slerp(Quaternion.identity, delta, weight) * bone.rotation;
            }
        }
    }

    // Cosmetic only. Keep movement and camera control throughout the sting.
    private void SwatBees(Animator rig, float age)
    {
        if (rig == null || !rig.isActiveAndEnabled || !rig.isHuman) return;
        float weight = Mathf.Clamp01(Mathf.Min(age, FullMutantAttack.StingDuration - age) * 7f);
        Swat(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, -1f);
        Swat(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, 1f);

        void Swat(HumanBodyBones arm, HumanBodyBones elbow, HumanBodyBones hand, float side)
        {
            var upper = rig.GetBoneTransform(arm);
            if (upper == null) return;
            float sweep = Mathf.Sin(age * 19f) * side;
            Vector3 outward = transform.right * side;
            Vector3 target = upper.position + transform.forward * 0.34f + outward * (0.21f * sweep - 0.04f)
                + Vector3.up * (0.25f + 0.14f * Mathf.Cos(age * 19f) * side);
            SolveTwoBoneIK(upper, rig.GetBoneTransform(elbow), rig.GetBoneTransform(hand), target,
                upper.position + outward * 0.35f - Vector3.up * 0.2f, weight);
        }
    }

    private void StruggleInGrip(float t)
    {
        float w = Mathf.Clamp01((t - FullMutantAttack.LiftCatch) * 10f) *
                  Mathf.Clamp01((FullMutantAttack.LiftRelease - t) * 9f);
        float hit = Mathf.Max(0f, 1 - Mathf.Abs(t - FullMutantAttack.LiftStrike) * 6f);
        if (_spineBone) _spineBone.rotation = Quaternion.AngleAxis(w * (13 * Mathf.Sin(14*t) - 24 * hit),transform.right) *
            Quaternion.AngleAxis(w * 12 * Mathf.Sin(9*t),transform.forward) * _spineBone.rotation;
        if (_headBone) _headBone.rotation = Quaternion.AngleAxis(w * (22 * Mathf.Sin(17*t) + 24 * hit),Vector3.up) * _headBone.rotation;
        if (bodyAnimator && bodyAnimator.isHuman)
        {
            Kick(HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg,0);
            Kick(HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg,3.6f);
            Flail(bodyAnimator);
        }
        if (IsOwner && armsAnimator && armsAnimator.isHuman) Flail(armsAnimator);

        void Kick(HumanBodyBones thigh, HumanBodyBones knee, float offset)
        {
            var upper = bodyAnimator.GetBoneTransform(thigh);
            var lower = bodyAnimator.GetBoneTransform(knee);
            float push = .5f + .5f * Mathf.Sin(21*t + offset);
            upper.rotation = Quaternion.AngleAxis(-w*(12+50*push),transform.right)*upper.rotation;
            lower.rotation = Quaternion.AngleAxis(w*(15+58*push),transform.right)*lower.rotation;
        }
        void Flail(Animator rig)
        {
            var upper = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            var mid = rig.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            var tip = rig.GetBoneTransform(HumanBodyBones.LeftHand);
            if (!upper || !mid || !tip) return;
            SolveTwoBoneIK(upper,mid,tip,upper.position + transform.forward*.42f +
                Vector3.up*(.22f+.22f*Mathf.Sin(t*16)) - transform.right*(.23f+.18f*Mathf.Cos(t*10)),
                upper.position-transform.right-Vector3.up*.35f,w);
        }
    }

    private void ApplyMutantReaction()
    {
        if (MutantEnemy.TryGetLift(this, out float liftAge, out _))
        {
            StruggleInGrip(liftAge);
            return;
        }
        if (!MutantEnemy.TryGetBite(this, out float elapsed, out var toward))
        {
            if (MutantEnemy.TryGetSting(this, out float age))
            {
                SwatBees(bodyAnimator, age);
                if (IsOwner) SwatBees(armsAnimator, age);
            }
            return;
        }

        float brace = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(24f, 29f, elapsed * 30f));
        float recoil = Mathf.Clamp01(1f - Mathf.Abs(elapsed - FullMutantAttack.BiteTime) * 5f);
        float shove = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(44f, 51f, elapsed * 30f));
        Vector3 right = Vector3.Cross(Vector3.up, toward).normalized;
        if (_spineBone != null)
            _spineBone.rotation = Quaternion.AngleAxis(-10f * brace - 13f * recoil + 16f * shove, right)
                * _spineBone.rotation;
        if (_headBone != null)
            _headBone.rotation = Quaternion.AngleAxis(18f * brace, toward)
                * Quaternion.AngleAxis(-18f * recoil, right) * _headBone.rotation;

        BraceHands(bodyAnimator);
        if (IsOwner) BraceHands(armsAnimator);

        void BraceHands(Animator rig)
        {
            if (rig == null || !rig.isActiveAndEnabled || !rig.isHuman) return;
            var left = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            var rightArm = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
            if (left == null || rightArm == null) return;
            var centre = (left.position + rightArm.position) * 0.5f +
                toward * (0.32f - 0.06f * recoil + 0.26f * shove);
            Brace(left, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, -1f);
            Brace(rightArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, 1f);

            void Brace(Transform upper, HumanBodyBones lower, HumanBodyBones hand, float side)
            {
                SolveTwoBoneIK(upper, rig.GetBoneTransform(lower), rig.GetBoneTransform(hand),
                    centre + right * (side * 0.16f), upper.position + right * (side * 0.3f) - Vector3.up * 0.4f, brace);
            }
        }
    }

    /// <summary>
    /// Zeroes all body arm animator layer weights (1, 2, 4) so the base locomotion layer
    /// takes full control. Called at the start of an emote sequence.
    /// Normal gameplay systems (item pickup, arm masks) restore the weights naturally
    /// when the player next interacts with an object.
    /// </summary>
    public void ClearArmLayerWeights()
    {
        if (!IsOwner) return;
        targetLayer1Weight = 0f;
        targetLayer2Weight = 0f;
        targetLayer4Weight = 0f;
    }

    /// <summary>
    /// Sets the upper-body emote layer (layer 3) target weight. Owner only.
    /// </summary>
    public void SetLayer3Weight(float weight)
    {
        if (!IsOwner) return;
        targetLayer3Weight = weight;
    }

    /// <summary>
    /// Returns the current target weight for layer 3 (not the lerped value).
    /// </summary>
    public float GetLayer3TargetWeight() => targetLayer3Weight;

    /// <summary>
    /// Sets the Jump animator bool to true for <see cref="jumpAnimDuration"/> seconds, then resets it.
    /// Networked via <see cref="SetAnimBool"/> so all clients see the jump animation.
    /// </summary>
    /// <summary>
    /// True while the jump animation bool is actively held on. Used by
    /// <see cref="PlayerMovementController"/> to keep <c>IsGrounded</c> false
    /// for the duration of the jump anim so the grounded state doesn't flicker
    /// the moment the player leaves the ground.
    /// </summary>
    public bool IsJumpAnimPlaying { get; private set; }

    public void TriggerJumpAnim()
    {
        StartCoroutine(JumpAnimCoroutine());
    }

    private IEnumerator JumpAnimCoroutine()
    {
        IsJumpAnimPlaying = true;
        SetAnimBool("Jump", true);
        yield return new WaitForSeconds(jumpAnimDuration);
        SetAnimBool("Jump", false);
        IsJumpAnimPlaying = false;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Snapshot health before subscribing so the initial sync callback never
        // falsely triggers the hit animation on late-joining clients.
        if (_playerHealth != null)
        {
            _previousHealth = _playerHealth.Health;
            _playerHealth.OnHealthChanged += OnPlayerHealthChanged;
        }

        // Proxy clients mirror the owner's rig weight by reacting to the netRightArmRigActive flag.
        // The owner drives its own weight directly inside the coroutine/DOTween, so it is excluded.
        if (!IsOwner)
            netRightArmRigActive.OnValueChanged += OnProxyRightArmRigActiveChanged;

        // All clients (including the owner) react to guidebook open state changes so the
        // body-space guidebook mesh can be shown or hidden correctly on every machine.
        netGuidebookOpen.OnValueChanged += OnNetGuidebookOpenChanged;
        netGuidebookPage.OnValueChanged += OnNetGuidebookPageChanged;

        // Subscribe to the local player spoke event so talking animations fire on dialogue choices.
        DialogueChoiceSystem.OnLocalPlayerSpoke += OnLocalPlayerSpoke;

        // Cache bones used for procedural vertical-look rotation on both owner and proxies.
        _headBone          = bodyAnimator.GetBoneTransform(HumanBodyBones.Head);
        _hipsBone          = bodyAnimator.GetBoneTransform(HumanBodyBones.Hips);
        _neckBone          = bodyAnimator.GetBoneTransform(HumanBodyBones.Neck);
        _spineBone         = bodyAnimator.GetBoneTransform(HumanBodyBones.Spine);
        _rightUpperArmBone = bodyAnimator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        _leftUpperArmBone  = bodyAnimator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        _rightForeArmBone  = bodyAnimator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        _rightHandBone     = bodyAnimator.GetBoneTransform(HumanBodyBones.RightHand);
        _leftForeArmBone   = bodyAnimator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        _leftHandBone      = bodyAnimator.GetBoneTransform(HumanBodyBones.LeftHand);

        // Measure the arm reach after one frame so the Animator has evaluated
        // and bone positions are valid in world space.
        StartCoroutine(MeasureArmReachCR());

        if (bodyRig != null)
            _bodyRigBaseWeight = bodyRig.weight;

        if (IsLocalPlayer == false)
        {
            armsOnBody.layer = LayerMask.NameToLayer("Default");

            foreach (Transform child in armsOnBody.transform)
            {
                armsOnBody.layer = LayerMask.NameToLayer("Default");
            }

            // Body rig IK is only meaningful on the local player. Disable it on all
            // other players so their body constraints don't fight the animator.
            SetBodyRigBaseWeight(0f);
        }
        else
        {
            armsOnBody.GetComponent<SkinnedMeshRenderer>().shadowCastingMode = ShadowCastingMode.ShadowsOnly;

            // Hide the head bone so it doesn't clip into the local player's camera view.
            if (_headBone != null)
            {
                _headBone.localScale = Vector3.zero;
            }
            else
            {
                Debug.LogWarning("[PlayerAnimationController] Head bone not found on bodyAnimator. Ensure the avatar is configured as Humanoid.", this);
            }
        }
    }

    public override void OnNetworkDespawn()
    {
        _wheelObserver.Clear();
        base.OnNetworkDespawn();

        if (_playerHealth != null)
            _playerHealth.OnHealthChanged -= OnPlayerHealthChanged;

        if (!IsOwner)
            netRightArmRigActive.OnValueChanged -= OnProxyRightArmRigActiveChanged;

        netGuidebookOpen.OnValueChanged -= OnNetGuidebookOpenChanged;
        netGuidebookPage.OnValueChanged -= OnNetGuidebookPageChanged;

        DialogueChoiceSystem.OnLocalPlayerSpoke -= OnLocalPlayerSpoke;
    }

    /// <summary>
    /// Called on proxy clients when the owner toggles the right-arm IK rig.
    /// Smoothly fades the local <see cref="rightArmRig"/> weight in or out so the
    /// IK constraint activates without needing a coroutine to run on every client.
    /// </summary>
    private void OnProxyRightArmRigActiveChanged(bool previous, bool current)
    {
        const float ProxyRigSmoothTime = 0.2f;
        SetRightArmRigWeightSmooth(current ? 1f : 0f, ProxyRigSmoothTime);
    }

    /// <summary>
    /// Called on all clients when <see cref="netGuidebookOpen"/> changes.
    /// Fires <see cref="OnGuidebookOpenChanged"/> so subscribers (e.g. <see cref="GuidebookController"/>)
    /// can toggle the body-space guidebook mesh without coupling into this class directly.
    /// </summary>
    private void OnNetGuidebookOpenChanged(bool previous, bool current)
    {
        OnGuidebookOpenChanged?.Invoke(current);
    }

    private void OnNetGuidebookPageChanged(int previous, int current)
    {
        OnGuidebookPageChanged?.Invoke(current);
    }

    /// <summary>
    /// Waits one frame so the Animator has evaluated and bone world positions are valid,
    /// then measures the right arm reach (upper arm + forearm lengths) used by the IK lean system.
    /// </summary>
    private IEnumerator MeasureArmReachCR()
    {
        yield return null;

        if (_rightUpperArmBone != null && _rightForeArmBone != null && _rightHandBone != null)
        {
            float upperLen = Vector3.Distance(_rightUpperArmBone.position, _rightForeArmBone.position);
            float foreLen  = Vector3.Distance(_rightForeArmBone.position, _rightHandBone.position);
            // Use 90% of total reach so the lean starts slightly before full extension.
            _rightArmReach = (upperLen + foreLen) * 0.90f;
        }
    }

    private static readonly int FallState = Animator.StringToHash("Base Layer.Fall");
    private bool _wasInLongFall;

    private static void EnterFall(Animator animator)
    {
        if (!animator || !animator.isActiveAndEnabled ||
            animator.GetCurrentAnimatorStateInfo(0).fullPathHash == FallState ||
            animator.GetNextAnimatorStateInfo(0).fullPathHash == FallState) return;
        animator.CrossFadeInFixedTime(FallState, .09f, 0);
    }

    private void UpdateAnimations()
    {
        // The animator normally enters Fall from Jump or Running. A stationary
        // drop (including a floor disappearing) has neither transition.
        bool falling = _playerMovementController && _playerMovementController.IsInLongFall;
        if (falling && !_wasInLongFall)
        {
            EnterFall(bodyAnimator);
            if (IsLocalPlayer) EnterFall(armsAnimator);
        }
        _wasInLongFall = falling;

        if(IsLocalPlayer == false)
        {
            headLookAtTransform.position = headLookAtPos.Value;
            chestLookAtTransform.position = chestLookAtPos.Value;

            // Apply movement and running state from the owner to this proxy's animators.
            bodyAnimator.SetFloat("MoveX", netMoveX.Value);
            bodyAnimator.SetFloat("MoveZ", netMoveZ.Value);
            armsAnimator.SetFloat("MoveX", netMoveX.Value);
            armsAnimator.SetFloat("MoveZ", netMoveZ.Value);
            bodyAnimator.SetBool("IsRunning", netIsRunning.Value);
            armsAnimator.SetBool("IsRunning", netIsRunning.Value);
            armsAnimator.SetFloat(RunAnimSpeedHash, armsRunAnimSpeed);
            bodyAnimator.SetBool("Grounded", netGrounded.Value);
            armsAnimator.SetBool("Grounded", netGrounded.Value);
            bodyAnimator.SetBool(InWaterHash, netInWater.Value);
            armsAnimator.SetBool(InWaterHash, netInWater.Value);
            bodyAnimator.SetBool(IsSwimmingHash, netIsSwimming.Value);
            armsAnimator.SetBool(IsSwimmingHash, netIsSwimming.Value);
            bodyAnimator.SetBool(SwimBackwardHash, netSwimBackward.Value);
            armsAnimator.SetBool(SwimBackwardHash, netSwimBackward.Value);
            // Swim Backward is an upright, reclined pose like treading water, so it gets the tread
            // treatment (no horizontal-swim body release / back offset / camera pitch); arms use swimBackArms* offsets.
            bool proxyForwardSwim = netIsSwimming.Value && !netSwimBackward.Value;
            ApplyFirstPersonArmsOffset(netInWater.Value, netIsSwimming.Value, netSwimBackward.Value);
            float proxyBodyKeep = UpdateSwimBodyRelease(netInWater.Value && proxyForwardSwim);

            // Apply layer weights from the owner (body layers fade out while swimming).
            bodyAnimator.SetLayerWeight(1, netLayer1Weight.Value * proxyBodyKeep);
            armsAnimator.SetLayerWeight(1, netLayer1Weight.Value);
            bodyAnimator.SetLayerWeight(2, netLayer2Weight.Value * proxyBodyKeep);
            armsAnimator.SetLayerWeight(2, netLayer2Weight.Value);
            bodyAnimator.SetLayerWeight(3, netLayer3Weight.Value * proxyBodyKeep);
            armsAnimator.SetLayerWeight(3, netLayer3Weight.Value);
            bodyAnimator.SetLayerWeight(4, netLayer4Weight.Value * proxyBodyKeep);
            armsAnimator.SetLayerWeight(4, netLayer4Weight.Value);
            return;
        }

        headLookAtPos.Value = _headLookAtOverride ?? headLookAtTransform.position;
        chestLookAtPos.Value = chestLookAtTransform.position;

        // Sync the local camera pitch so proxy clients can drive bone rotation.
        netPitch.Value = _playerMovementController.CameraPitch;

        // Smoothly lerp between current and target values
        currentMoveX = Mathf.Lerp(currentMoveX, _playerMovementController.MoveXRaw, Time.deltaTime * moveAnimSmoothSpeed);
        currentMoveZ = Mathf.Lerp(currentMoveZ, _playerMovementController.MoveZRaw, Time.deltaTime * moveAnimSmoothSpeed);

        // Held Shift must not keep the run pose while control is locked (end screen, cutscenes).
        bool isRunning = _playerMovementController.CanControl
            && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));

        netMoveX.Value = currentMoveX;
        netMoveZ.Value = currentMoveZ;
        netIsRunning.Value = isRunning;

        bodyAnimator.SetBool("IsRunning", isRunning);
        armsAnimator.SetBool("IsRunning", isRunning);
        armsAnimator.SetFloat(RunAnimSpeedHash, armsRunAnimSpeed);

        bool grounded = _playerMovementController.GroundedForAnimation;
        netGrounded.Value = grounded;
        bodyAnimator.SetBool("Grounded", grounded);
        armsAnimator.SetBool("Grounded", grounded);

        // Water: Tread Water when idle, Swim when moving, Swim Backward when moving backward (body + first-person arms).
        bool inWater = _playerMovementController.IsUnderwater;
        bool isSwimming = _playerMovementController.IsSwimmingActive;
        bool swimBackward = _playerMovementController.IsSwimmingBackward;
        netInWater.Value = inWater;
        netIsSwimming.Value = isSwimming;
        netSwimBackward.Value = swimBackward;
        bodyAnimator.SetBool(InWaterHash, inWater);
        armsAnimator.SetBool(InWaterHash, inWater);
        bodyAnimator.SetBool(IsSwimmingHash, isSwimming);
        armsAnimator.SetBool(IsSwimmingHash, isSwimming);
        bodyAnimator.SetBool(SwimBackwardHash, swimBackward);
        armsAnimator.SetBool(SwimBackwardHash, swimBackward);
        // Swim Backward is reclined and upright like treading water: keep the horizontal-swim body pose
        // (release, back offset, camera pitch) off. The arms get their own chest-anchored swimBackArms* offsets.
        bool forwardSwim = isSwimming && !swimBackward;
        ApplyFirstPersonArmsOffset(inWater, isSwimming, swimBackward);
        float bodyKeep = UpdateSwimBodyRelease(inWater && forwardSwim);
        
        // Set the smoothed values to the animator
        bodyAnimator.SetFloat("MoveX", currentMoveX);
        bodyAnimator.SetFloat("MoveZ", currentMoveZ);
        armsAnimator.SetFloat("MoveX", currentMoveX);
        armsAnimator.SetFloat("MoveZ", currentMoveZ);
        
        // Smoothly lerp layer weights
        currentLayer1Weight = Mathf.Lerp(currentLayer1Weight, targetLayer1Weight, Time.deltaTime * animLerpSpeed);
        currentLayer2Weight = Mathf.Lerp(currentLayer2Weight, targetLayer2Weight, Time.deltaTime * animLerpSpeed);
        currentLayer3Weight = Mathf.Lerp(currentLayer3Weight, targetLayer3Weight, Time.deltaTime * animLerpSpeed);
        currentLayer4Weight = Mathf.Lerp(currentLayer4Weight, targetLayer4Weight, Time.deltaTime * animLerpSpeed);

        netLayer1Weight.Value = currentLayer1Weight;
        netLayer2Weight.Value = currentLayer2Weight;
        netLayer3Weight.Value = currentLayer3Weight;
        netLayer4Weight.Value = currentLayer4Weight;

        // Network values stay unscaled; each client applies its own swim release to the body.
        bodyAnimator.SetLayerWeight(1, currentLayer1Weight * bodyKeep);
        armsAnimator.SetLayerWeight(1, currentLayer1Weight);
        bodyAnimator.SetLayerWeight(2, currentLayer2Weight * bodyKeep);
        armsAnimator.SetLayerWeight(2, currentLayer2Weight);
        bodyAnimator.SetLayerWeight(3, currentLayer3Weight * bodyKeep);
        armsAnimator.SetLayerWeight(3, currentLayer3Weight);
        bodyAnimator.SetLayerWeight(4, currentLayer4Weight * bodyKeep);
        armsAnimator.SetLayerWeight(4, currentLayer4Weight);
    }

    /// <summary>
    /// Blends the swim body release toward 1 while swimming (0 otherwise), applies it to the Body Rig
    /// look-at constraints, and returns the multiplier (1 - release) for the body's masked override layers.
    /// </summary>
    private float UpdateSwimBodyRelease(bool swimming)
    {
        float target = releaseBodyWhileSwimming && swimming ? 1f : 0f;
        float k = 1f - Mathf.Exp(-swimBodyReleaseBlendSpeed * Time.deltaTime);
        _swimBodyRelease = Mathf.Lerp(_swimBodyRelease, target, k);
        if (target == 0f && _swimBodyRelease < 0.001f) _swimBodyRelease = 0f;
        else if (target == 1f && _swimBodyRelease > 0.999f) _swimBodyRelease = 1f;

        ApplyBodyRigWeight();
        return 1f - _swimBodyRelease;
    }

    /// <summary>Sets the Body Rig's normal (non-swimming) weight; the swim release is applied on top.</summary>
    private void SetBodyRigBaseWeight(float weight)
    {
        _bodyRigBaseWeight = weight;
        ApplyBodyRigWeight();
    }

    private void ApplyBodyRigWeight()
    {
        if (bodyRig != null)
            bodyRig.weight = _bodyRigBaseWeight * (1f - _swimBodyRelease);
    }

    /// <summary>
    /// Poses the whole swimming body (via the hips, which carry the full skeleton): first shifts it backwards by
    /// <see cref="swimBodyBackOffset"/> (the swim clip is centred on its centre of mass, which puts the shoulders
    /// ~0.4 m ahead of the camera), then pitches it with the camera around the camera point so the body points
    /// where the player looks and always trails behind the view. Owner and proxies both use the synced pitch.
    /// Runs every LateUpdate after the Animator, so nothing accumulates.
    /// </summary>
    private void ApplySwimBodyPose()
    {
        if (_hipsBone == null || _swimBodyRelease <= 0f)
        {
            _proxySwimPoseInitialised = false;
            return;
        }

        Transform body = bodyAnimator.transform;
        if (!Mathf.Approximately(swimBodyBackOffset, 0f))
            _hipsBone.position -= body.forward * (swimBodyBackOffset * _swimBodyRelease);

        if (swimBodyPitchFollow <= 0f) return;

        Transform view = armsViewReference != null ? armsViewReference : transform.Find("CinemachineCamera");
        Vector3 pivotLocal = view != null
            ? transform.InverseTransformPoint(view.position)
            : transform.InverseTransformPoint(_headBone != null ? _headBone.position : _hipsBone.position);
        float rawPitch = netPitch.Value;

        if (!IsOwner)
        {
            // Pitch and the camera's local offset are network-synced at tick rate; smooth them so the pivoted
            // body doesn't step. Pivot is kept in player-root space so it still rides the root's interpolation.
            if (!_proxySwimPoseInitialised)
            {
                _proxySwimPitch = rawPitch;
                _proxySwimPivotLocal = pivotLocal;
                _proxySwimPoseInitialised = true;
            }
            float s = 1f - Mathf.Exp(-proxySwimPoseSmoothing * Time.deltaTime);
            _proxySwimPitch = Mathf.LerpAngle(_proxySwimPitch, rawPitch, s);
            _proxySwimPivotLocal = Vector3.Lerp(_proxySwimPivotLocal, pivotLocal, s);
            rawPitch = _proxySwimPitch;
            pivotLocal = _proxySwimPivotLocal;
        }

        // Camera pitch: positive = looking down. A positive angle around the body's right axis tips the body nose-down.
        float pitch = Mathf.Clamp(rawPitch * swimBodyPitchFollow, -swimBodyPitchMax, swimBodyPitchMax) * _swimBodyRelease;
        if (Mathf.Abs(pitch) < 0.01f) return;

        Vector3 pivot = transform.TransformPoint(pivotLocal);
        Quaternion q = Quaternion.AngleAxis(pitch, body.right);
        _hipsBone.SetPositionAndRotation(pivot + q * (_hipsBone.position - pivot), q * _hipsBone.rotation);
    }

    private Shovel _digShovel;
    private float _digContact;

    // Layer a short push and scoop over the existing shovel strike, starting at blade contact.
    public void ScoopSoil(Shovel shovel)
    {
        _digShovel = shovel;
        _digContact = Time.time;
    }

    /// <summary>
    /// Re-poses the first-person arms rig while in water so the swim / tread clips (authored for a
    /// full body) read correctly from the camera: swimming rotates the rig around the eye (default
    /// 90° up), treading pushes it back so the shoulders leave the view. Weights blend smoothly and the
    /// authored local pose is restored exactly once both weights reach zero.
    /// </summary>
    private void ApplyFirstPersonArmsOffset(bool inWater, bool swimming, bool swimBackward)
    {
        if (armsAnimator == null) return;
        Transform arms = armsAnimator.transform;
        Transform parent = arms.parent;
        if (parent == null) return;

        if (!_armsBaseCaptured)
        {
            _armsBaseLocalPos = arms.localPosition;
            _armsBaseLocalRot = arms.localRotation;
            _armsBaseCaptured = true;
        }

        float k = 1f - Mathf.Exp(-armsWaterOffsetBlendSpeed * Time.deltaTime);
        _swimArmsWeight = Mathf.Lerp(_swimArmsWeight, inWater && swimming && !swimBackward ? 1f : 0f, k);
        _swimBackArmsWeight = Mathf.Lerp(_swimBackArmsWeight, inWater && swimming && swimBackward ? 1f : 0f, k);
        _treadArmsWeight = Mathf.Lerp(_treadArmsWeight, inWater && !swimming ? 1f : 0f, k);

        Transform view = armsViewReference;
        if (view == null)
        {
            // Arms_Socket / Player_Arms are rotated 180 degrees from the camera, so resolve the camera itself.
            armsViewReference = transform.Find("CinemachineCamera");
            view = armsViewReference != null ? armsViewReference : parent;
        }

        if (_armsChestBone == null)
        {
            _armsChestBone = armsAnimator.GetBoneTransform(HumanBodyBones.UpperChest);
            if (_armsChestBone == null) _armsChestBone = armsAnimator.GetBoneTransform(HumanBodyBones.Chest);
        }

        const float Epsilon = 0.001f;
        if (_digShovel && (inWater || !_digShovel.IsHeld || Time.time - _digContact >= .42f))
            _digShovel = null;
        // Offset the rig as a unit so the second grip stays attached.
        bool holdingAxe = IsOwner && !inWater && DiegeticViewController.Current == null
            && _playerPickupController && _playerPickupController.HeldObject is AxePickable;
        bool swing = holdingAxe && IsArmsInTaggedState(MeleeSwingTag);
        if (swing && !_axeSwinging) _axeSwingStart = Time.time;
        _axeSwinging = swing;
        if (!holdingAxe) _axeSwingStart = float.NegativeInfinity;
        _axeWeight = holdingAxe ? Mathf.MoveTowards(_axeWeight, 1f, Time.deltaTime * 5f) : 0f;
        float sip = IsOwner && !inWater && _playerPickupController &&
                    _playerPickupController.HeldObject is CoffeeMug mug ? mug.SipPhase : 0f;
        if (!_digShovel && sip == 0f && _axeWeight == 0f && _swimArmsWeight < Epsilon && _swimBackArmsWeight < Epsilon && _treadArmsWeight < Epsilon)
        {
            _swimArmsWeight = _swimBackArmsWeight = _treadArmsWeight = 0f;
            if (_armsWaterOffsetApplied)
            {
                arms.localPosition = _armsBaseLocalPos;
                arms.localRotation = _armsBaseLocalRot;
                _armsWaterOffsetApplied = false;
            }
            else if (_armsChestBone != null)
            {
                // Remember where the chest sits in first person (bones are from last frame's evaluation).
                _armsRestChestV = view.InverseTransformPoint(_armsChestBone.position);
                _armsRestChestCaptured = true;
            }
            return;
        }

        // Authored arms pose expressed in view space.
        Vector3 basePosV = view.InverseTransformPoint(parent.TransformPoint(_armsBaseLocalPos));
        Quaternion baseRotV = Quaternion.Inverse(view.rotation) * (parent.rotation * _armsBaseLocalRot);

        Quaternion offsetRot =
            Quaternion.Slerp(Quaternion.identity, Quaternion.Euler(swimArmsRotationOffset), _swimArmsWeight) *
            Quaternion.Slerp(Quaternion.identity, Quaternion.Euler(swimBackArmsRotationOffset), _swimBackArmsWeight) *
            Quaternion.Slerp(Quaternion.identity, Quaternion.Euler(treadArmsRotationOffset), _treadArmsWeight);
        Vector3 offsetPos = treadArmsPositionOffset * _treadArmsWeight;
        if (_axeWeight > 0f)
        {
            float age = Time.time - _axeSwingStart;
            // Brace high on the right, cut across at the .39 s hit, then recover.
            float rise = Mathf.SmoothStep(0, 1, age / .21f);
            float chop = Mathf.SmoothStep(0, 1, (age - .21f) / .21f);
            float recover = Mathf.SmoothStep(0, 1, (age - .44f) / .29f);
            float high = rise - chop;
            float low = chop - recover;
            float rest = 1f - high - low;
            offsetPos += _axeWeight * (new Vector3(.26f, -.105f, .025f) * rest +
                new Vector3(.24f, .075f, 0) * high + new Vector3(.065f, -.09f, .055f) * low);
            offsetRot *= Quaternion.Euler(_axeWeight * new Vector3(9 * rest - 8 * high + 10 * low,
                22 * rest + 18 * high + 3 * low, -5 * rest - 9 * high + 6 * low));
        }
        if (sip > 0f)
        {
            // A short cup needs a closer lift and a shallower tilt than a bottle.
            float lift = Mathf.SmoothStep(0, 1, sip / .32f) - Mathf.SmoothStep(0, 1, (sip - .62f) / .38f);
            float tip = Mathf.Sin(Mathf.PI * Mathf.Clamp01((sip - .32f) / .32f));
            offsetPos += new Vector3(-.025f, -.023f, -.107f) * lift;
            offsetRot *= Quaternion.Euler(12f * lift - 5f * tip, 0, -4f * lift);
        }
        // Forward swim and Swim Backward both anchor the rig's chest to its normal first-person spot.
        float anchorWeight = _swimArmsWeight + _swimBackArmsWeight;
        Vector3 swimPosOffset = swimArmsPositionOffset * _swimArmsWeight + swimBackArmsPositionOffset * _swimBackArmsWeight;
        bool anchorChest = anchorSwimArmsToChest && _armsChestBone != null && _armsRestChestCaptured;
        if (!anchorChest) offsetPos += swimPosOffset;

        if (_digShovel)
        {
            float age = Time.time - _digContact;
            float press = Mathf.Sin(Mathf.PI * Mathf.Clamp01(age / .16f));
            float scoop = Mathf.Sin(Mathf.PI * Mathf.Clamp01((age - .09f) / .33f));
            offsetPos += new Vector3(.067f * scoop, .07f * scoop - .046f * press, .115f * press - .072f * scoop);
            offsetRot *= Quaternion.Euler(4 * press - 6 * scoop, 0, -8 * scoop);
        }

        // Rotate around the view origin (eye), then translate in view space.
        arms.SetPositionAndRotation(
            view.TransformPoint(offsetRot * basePosV + offsetPos),
            view.rotation * (offsetRot * baseRotV));

        if (anchorChest && anchorWeight > Epsilon)
        {
            // Pull the rotated rig back so its chest lands on the normal first-person chest spot (+ offset),
            // instead of being swung far ahead/above by the eye-pivot rotation. The chest's position inside
            // the rig is last frame's pose (a child of the rig, so it already follows the new rotation above).
            Vector3 targetChestWorld = view.TransformPoint(_armsRestChestV + swimPosOffset / anchorWeight);
            arms.position += (targetChestWorld - _armsChestBone.position) * anchorWeight;
        }

        _armsWaterOffsetApplied = true;
    }

    /// <summary>
    /// Applies a procedural pitch rotation to head, neck, and spine bones on proxy clients,
    /// and — when an arm is actively holding something — swings that upper arm bone up/down
    /// to match the observed player's vertical look direction.
    /// Must be called in LateUpdate so it runs after the Animator and Animation Rigging have evaluated.
    /// </summary>
    private void ApplyProxyPitchBones()
    {
        float pitch = Mathf.Clamp(netPitch.Value, -pitchClampUp, pitchClampDown);

        // --- Elbow hint snapshot (BEFORE any bone manipulation) ---
        // Snapshot the IK-solved elbow world position before lean or pitch rotate any bones.
        // After all modifications the arm is re-solved analytically using this hint so the
        // elbow plane is preserved. Because the leaned shoulder is closer to the target the
        // solver produces a natural bend instead of the stiff full extension from the old
        // save/restore approach.
        bool rightIKActive = netRightArmRigActive.Value || rightArmRig.weight > 0.01f;
        bool leftIKActive  = netLeftArmRigActive.Value  || leftArmRig.weight  > 0.01f;

        Vector3 rightElbowHint = Vector3.zero;
        Vector3 leftElbowHint  = Vector3.zero;

        if (rightIKActive && _rightForeArmBone != null)
            rightElbowHint = _rightForeArmBone.position;

        if (leftIKActive && _leftForeArmBone != null)
            leftElbowHint = GetLeftElbowHint(_leftUpperArmBone, _leftForeArmBone, leftArmRig);

        // --- IK Reach Lean ---
        // When the right arm IK rig is active and the target is beyond comfortable arm reach,
        // lean the spine toward the IK target to sell the stretch. Runs after the arm rotation
        // snapshot so the lean does not pollute the saved IK-solved rotation.
        if (_rightArmReach > 0f && _rightUpperArmBone != null && _spineBone != null && rightArmRigIKTarget != null)
        {
            float targetIKLeanAngle = 0f;

            if (rightArmRig.weight > 0.01f && _swimBodyRelease < 0.5f)
            {
                float dist    = Vector3.Distance(_rightUpperArmBone.position, rightArmRigIKTarget.position);
                float deficit = Mathf.Max(0f, dist - _rightArmReach);
                targetIKLeanAngle = Mathf.Clamp(deficit * ikLeanResponseScale, 0f, ikLeanMaxAngle);
            }

            _currentIKLeanAngle = Mathf.Lerp(_currentIKLeanAngle, targetIKLeanAngle, ikLeanSpeed * Time.deltaTime);

            if (_currentIKLeanAngle > 0.01f)
            {
                Vector3 toTarget = (rightArmRigIKTarget.position - _spineBone.position).normalized;
                Vector3 leanAxis = Vector3.Cross(Vector3.up, toTarget).normalized;
                if (leanAxis.sqrMagnitude > 0.001f)
                    _spineBone.rotation = Quaternion.AngleAxis(_currentIKLeanAngle, leanAxis) * _spineBone.rotation;
            }
        }

        // --- Pitch and lean ---

        // While swimming the whole body already pitches with the camera (ApplySwimBodyPose), so the
        // per-bone look pitch fades out by how much of the pitch the body follows to avoid double-tilting.
        float lookPitchKeep = 1f - _swimBodyRelease * swimBodyPitchFollow;

        if (_headBone != null)
            _headBone.localRotation *= Quaternion.Euler(pitch * headPitchWeight * lookPitchKeep, 0f, 0f);

        if (_neckBone != null)
            _neckBone.localRotation *= Quaternion.Euler(pitch * neckPitchWeight * lookPitchKeep, 0f, 0f);

        // Spine tilts fade out while swimming so the swim clip owns the torso.
        float spineKeep = 1f - _swimBodyRelease;

        if (_spineBone != null)
            _spineBone.localRotation *= Quaternion.Euler(pitch * spinePitchWeight * spineKeep, 0f, 0f);

        float leanFactor = Mathf.Lerp(_currentLeanFactor, netLeanFactor.Value, leanLerpSpeed * Time.deltaTime);
        _currentLeanFactor = leanFactor;

        if (leanFactor > 0.001f)
        {
            float dir = netLeanDirection.Value;

            if (_spineBone != null)
                _spineBone.localRotation *= Quaternion.Euler(dir * leanFactor * leanSpineMax * spineKeep, 0f, 0f);

            if (_neckBone != null)
                _neckBone.localRotation *= Quaternion.Euler(dir * leanFactor * leanNeckMax * spineKeep, 0f, 0f);
        }

        // --- Re-solve arm IK from new shoulder positions after all bone modifications ---
        // Analytical 2-bone solve from the leaned shoulder. The shorter shoulder-to-target
        // distance (body leaned forward) causes the solver to produce a naturally bent elbow.
        // Only runs when spine bones were actually modified so non-lean frames stay identical
        // to the Animation Rigging solver's result.
        float leanAndIKAngle = _currentLeanFactor + _currentIKLeanAngle;

        if (rightIKActive && leanAndIKAngle > 0.001f
            && _rightUpperArmBone != null && _rightForeArmBone != null
            && _rightHandBone != null && rightArmRigIKTarget != null)
        {
            SolveTwoBoneIK(_rightUpperArmBone, _rightForeArmBone, _rightHandBone,
                           rightArmRigIKTarget.position, rightElbowHint, rightArmRig.weight);
        }

        if (leftIKActive && _currentLeanFactor > 0.001f
            && _leftUpperArmBone != null && _leftForeArmBone != null
            && _leftHandBone != null && leftArmRigIKTarget != null)
        {
            SolveTwoBoneIK(_leftUpperArmBone, _leftForeArmBone, _leftHandBone,
                           leftArmRigIKTarget.position, leftElbowHint, leftArmRig.weight);
        }

        // Swing the upper arm bones up/down when the owner's camera arm has something equipped.
        // Skip while IK is active — the world-transform restore above already locked the arm.
        bool armsReleasedForSwim = _swimBodyRelease > 0.5f;
        bool rightArmHolding = !armsReleasedForSwim && (netLayer1Weight.Value > 0.01f || netLayer2Weight.Value > 0.01f);
        bool leftArmHolding  = !armsReleasedForSwim && (netLayer4Weight.Value > 0.01f || netLayer2Weight.Value > 0.01f);

        // Per-item override: large held items (e.g. the supply box, flagged via
        // PickableItemData.clampArmPitchWhenHeld) use their own tighter pitch range so observers
        // don't see the item swing down into / up through the holder's body. The held world
        // object follows the body arm socket via SyncWorldObjectToBody() at the end of this
        // method, so it inherits the clamped arm pose automatically. First-person (owner) arms
        // are intentionally unaffected.
        float clampUp   = armPitchClampUp;
        float clampDown = armPitchClampDown;
        PickableObject proxyHeld = _playerPickupController != null ? _playerPickupController.ProxyHeldObject : null;
        PickableItemData proxyItemData = proxyHeld != null ? proxyHeld.ItemData : null;
        if (proxyItemData != null && proxyItemData.clampArmPitchWhenHeld)
        {
            clampUp   = proxyItemData.armPitchClampUp;
            clampDown = proxyItemData.armPitchClampDown;
        }

        float armPitch = Mathf.Clamp(netPitch.Value, -clampUp, clampDown);

        if (rightArmHolding && _rightUpperArmBone != null && !netRightArmRigActive.Value && rightArmRig.weight < 0.01f)
        {
            _rightUpperArmBone.rotation =
                Quaternion.AngleAxis(armPitch * armHoldPitchWeight, transform.right)
                * _rightUpperArmBone.rotation;
        }

        if (leftArmHolding && _leftUpperArmBone != null && !netLeftArmRigActive.Value && leftArmRig.weight < 0.01f)
        {
            _leftUpperArmBone.rotation =
                Quaternion.AngleAxis(armPitch * armHoldPitchWeight, transform.right)
                * _leftUpperArmBone.rotation;
        }

        // Two-handed held items (e.g. shotgun): LeftArmIKTarget sits on the body copy of the
        // item under the right hand, which the pitch/lean/arm-swing above has just moved. The
        // rig solved against Update()'s stale copy, so re-solve the left hand onto the final
        // grip pose every frame (not only while leaning) so it doesn't trail the gun.
        if (leftIKActive && LeftArmIKTarget != null
            && _leftUpperArmBone != null && _leftForeArmBone != null && _leftHandBone != null)
        {
            SolveTwoBoneIK(_leftUpperArmBone, _leftForeArmBone, _leftHandBone,
                           LeftArmIKTarget.position, leftElbowHint, leftArmRig.weight);
            _leftHandBone.rotation = Quaternion.Slerp(
                _leftHandBone.rotation, LeftArmIKTarget.rotation, leftArmRig.weight);
        }

        // Snap the held world object to the body arm target now that all bone manipulation
        // is complete. This is the authoritative sync — LateUpdate in PlayerPickupController
        // also calls this as a fallback, but execution order means it may run before bones
        // are pitched. Calling it here guarantees the correct final position.
        _playerPickupController?.SyncWorldObjectToBody();
    }

    /// <summary>
    /// Called by PlayerMovementController each frame with a normalized [0, 1] value
    /// representing how far the camera has drifted from its base position.
    /// The lean is applied to spine and neck bones in LateUpdate on the local player only.
    /// </summary>
    public void SetLocalBodyLeanFactor(float factor)
    {
        if (LockBodyLeanFactor) return;

        _targetLeanFactor = Mathf.Clamp01(factor);
        // Direction is derived live from camera pitch in the camera-offset driven path.
        _leanDirection = _playerMovementController.CameraPitch >= 0f ? 1f : -1f;

        if (IsOwner)
        {
            netLeanFactor.Value    = _targetLeanFactor;
            netLeanDirection.Value = _leanDirection;
        }
    }

    /// <summary>
    /// Directly sets the body lean factor to a target value, bypassing the camera-offset
    /// calculation. Use this when the camera is moved externally (e.g. scripted interactions)
    /// and you want to drive the lean manually.
    /// Pass direction as +1 (lean forward) or -1 (lean back).
    /// </summary>
    public void SetBodyLeanDirect(float factor, float direction = 1f)
    {
        _targetLeanFactor = Mathf.Clamp01(factor);
        _leanDirection    = Mathf.Sign(direction != 0f ? direction : 1f);

        if (IsOwner)
        {
            netLeanFactor.Value    = _targetLeanFactor;
            netLeanDirection.Value = _leanDirection;
        }
    }

    /// <summary>
    /// Procedurally tilts the spine and neck bones toward the camera offset direction
    /// on the local player so the character appears to lean when looking far away.
    /// Must run in LateUpdate after the Animator has evaluated.
    /// </summary>
    private void ApplyLocalBodyLean()
    {
        if (SuppressLocalBodyLean) return;

        _currentLeanFactor = Mathf.Lerp(_currentLeanFactor, _targetLeanFactor, leanLerpSpeed * Time.deltaTime);

        if (_currentLeanFactor < 0.001f) return;

        if (_spineBone != null)
        {
            _spineBone.localRotation *= Quaternion.Euler(
                _leanDirection * _currentLeanFactor * leanSpineMax * (1f - _swimBodyRelease), 0f, 0f);
        }

        if (_neckBone != null)
        {
            _neckBone.localRotation *= Quaternion.Euler(_leanDirection * _currentLeanFactor * leanNeckMax, 0f, 0f);
        }
    }

    /// <summary>
    /// Enters a cosmetics preview mode on the local player.
    /// Restores the head bone to full scale (it is zeroed in first-person) and switches the
    /// body arms mesh to normal shadow casting so both are visible from an external camera.
    /// Mirrors the visual restore done by <see cref="RagdollController"/> on death.
    /// Only meaningful on the local player — no-op on remote proxies.
    /// </summary>
    public void EnterThirdPersonPreview()
    {
        if (!IsLocalPlayer) return;

        if (_headBone != null)
            _headBone.localScale = Vector3.one;

        if (armsOnBody != null && armsOnBody.TryGetComponent<SkinnedMeshRenderer>(out var smr))
            smr.shadowCastingMode = ShadowCastingMode.On;

        // Snap body lean to zero so the spine/neck stand neutral in the face-camera view.
        // _currentLeanFactor drives ApplyLocalBodyLean each LateUpdate; zeroing it immediately
        // prevents the residual forward tilt from looking down before entering.
        _targetLeanFactor = 0f;
        _currentLeanFactor = 0f;
        if (IsOwner)
            netLeanFactor.Value = 0f;
    }

    /// <summary>
    /// Exits cosmetics preview mode and restores normal first-person visual state.
    /// Zeroes the head bone scale so it does not clip into the FP camera, and reverts
    /// the body arms mesh to shadow-only rendering.
    /// Only meaningful on the local player — no-op on remote proxies.
    /// </summary>
    public void ExitThirdPersonPreview()
    {
        if (!IsLocalPlayer) return;

        if (_headBone != null)
            _headBone.localScale = Vector3.zero;

        if (armsOnBody != null && armsOnBody.TryGetComponent<SkinnedMeshRenderer>(out var smr))
            smr.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
    }

    /// <summary>
    /// Tells the animation controller whether the player is crouching. The controller then
    /// smoothly tilts the spine forward and counter-rotates the neck to keep the head readable,
    /// producing an upper-body lean without the awkward upward spine curve.
    /// </summary>
    public void SetCrouchLean(bool crouching)
    {
        _crouchLeanTarget = crouching ? 1f : 0f;
    }

    /// <summary>
    /// Smoothly applies a forward spine tilt and a partial neck counter-rotation while
    /// the player is crouching. Called in LateUpdate after the Animator has evaluated.
    /// </summary>
    private void ApplyCrouchLean()
    {
        _currentCrouchLean = Mathf.Lerp(_currentCrouchLean, _crouchLeanTarget, crouchLeanLerpSpeed * Time.deltaTime);

        if (_currentCrouchLean < 0.001f) return;

        float spineAngle = _currentCrouchLean * crouchSpineLean * (1f - _swimBodyRelease);

        if (_spineBone != null)
        {
            _spineBone.localRotation *= Quaternion.Euler(spineAngle, 0f, 0f);
        }

        // Counter-rotate the neck to prevent the head from dipping too far down.
        if (_neckBone != null)
        {
            _neckBone.localRotation *= Quaternion.Euler(-spineAngle * crouchNeckCounterFraction, 0f, 0f);
        }
    }

    /// <summary>
    /// Analytically solves a 2-bone IK chain (root → mid → tip) to place the tip at
    /// <paramref name="targetPos"/>. <paramref name="hintPos"/> is a world-space point that
    /// biases the elbow/knee into the desired bending plane (typically the pre-lean elbow
    /// position). <paramref name="weight"/> blends between the original pose (0) and the
    /// IK solution (1), matching the active rig weight for smooth fade-in/out.
    /// </summary>
    private Vector3 GetLeftElbowHint(Transform upperArm, Transform foreArm, Rig frame)
    {
        // The arm rigs have no hint transforms, so the animated elbow sets the bend plane. When
        // the grip pulls the arm near straight, that elbow can sit above the shoulder-hand line
        // and the arm bends upward. A fixed pole in the rig frame keeps it pointing down/out.
        if (!useStableLeftElbowPole || upperArm == null || frame == null
            || leftElbowPoleDirection.sqrMagnitude < 0.0001f)
            return foreArm.position;

        return upperArm.position + frame.transform.rotation * leftElbowPoleDirection.normalized;
    }

    internal static void SolveTwoBoneIK(
        Transform root, Transform mid, Transform tip,
        Vector3 targetPos, Vector3 hintPos, float weight)
    {
        if (weight < 0.001f) return;

        Vector3 a = root.position;  // shoulder / upper-arm root
        Vector3 b = mid.position;   // elbow
        Vector3 c = tip.position;   // hand

        float la = Vector3.Distance(a, b);                                            // upper arm length
        float lb = Vector3.Distance(b, c);                                            // forearm length
        float lt = Mathf.Clamp(Vector3.Distance(a, targetPos), 0.0001f, la + lb - 0.001f);

        // Law of cosines: angle at the shoulder between (shoulder→elbow) and (shoulder→target)
        float cosA = Mathf.Clamp((la * la + lt * lt - lb * lb) / (2f * la * lt), -1f, 1f);
        float angA  = Mathf.Acos(cosA) * Mathf.Rad2Deg;

        // Direction from shoulder to target
        Vector3 toTarget = (targetPos - a).normalized;

        // Pole direction: project hint vector onto the plane perpendicular to toTarget so
        // the hint only influences the bending plane, not the reach direction.
        Vector3 poleDir = Vector3.ProjectOnPlane(hintPos - a, toTarget);
        if (poleDir.sqrMagnitude < 0.001f)
            poleDir = Vector3.ProjectOnPlane(b - a, toTarget);   // fallback: current elbow dir
        if (poleDir.sqrMagnitude < 0.001f)
            poleDir = Vector3.ProjectOnPlane(Vector3.up, toTarget);
        poleDir.Normalize();

        // Bend axis is perpendicular to both the reach direction and the pole direction.
        Vector3 bendAxis = Vector3.Cross(toTarget, poleDir);
        if (bendAxis.sqrMagnitude < 0.001f) return;  // degenerate: skip rather than corrupt pose
        bendAxis.Normalize();

        // IK-computed direction from shoulder to elbow: rotate toTarget by angA around bendAxis.
        Vector3 ikElbowDir  = Quaternion.AngleAxis(angA, bendAxis) * toTarget;
        Vector3 curElbowDir = (b - a).normalized;

        // --- Rotate upper arm ---
        Quaternion rootDelta = Quaternion.FromToRotation(curElbowDir, ikElbowDir);
        root.rotation = Quaternion.Slerp(root.rotation, rootDelta * root.rotation, weight);

        // After rotating root, mid and tip have moved (they are children in the bone chain).
        // Rotate mid (forearm) so the hand reaches the target from the new elbow position.
        Vector3 newB = mid.position;
        Vector3 newC = tip.position;

        Vector3 curForearmDir = (newC - newB).normalized;
        Vector3 tgtForearmDir = (targetPos - newB).normalized;

        if (curForearmDir.sqrMagnitude > 0.001f && tgtForearmDir.sqrMagnitude > 0.001f)
        {
            Quaternion midDelta = Quaternion.FromToRotation(curForearmDir, tgtForearmDir);
            mid.rotation = Quaternion.Slerp(mid.rotation, midDelta * mid.rotation, weight);
        }
    }

    /// <summary>
    /// Toggles spectator-mode visuals on this proxy player for the local dead client.
    /// When active, hides the head bone (prevents camera clipping) and makes the body
    /// mesh shadow-only, mirroring the local player first-person setup so the spectator
    /// sees the scene from the correct perspective.
    /// Must only be called locally on proxy clients — never sends RPCs.
    /// </summary>
    public void SetSpectatorMode(bool active)
    {
        if (_headBone != null)
        {
            _headBone.localScale = active ? Vector3.zero : Vector3.one;
        }

        if (armsOnBody != null)
        {
            SkinnedMeshRenderer bodyRenderer = armsOnBody.GetComponent<SkinnedMeshRenderer>();
            if (bodyRenderer != null)
            {
                bodyRenderer.shadowCastingMode = active
                    ? ShadowCastingMode.ShadowsOnly
                    : ShadowCastingMode.On;
            }
        }

        // Restore the body rig while spectating so IK constraints resolve correctly
        // from the spectator's first-person perspective. Reset to 0 when done.
        SetBodyRigBaseWeight(active ? 1f : 0f);

        if (active)
            SyncArmsAnimatorForSpectate();
    }

    /// <summary>
    /// The first-person arms animator lives under this proxy's CinemachineCamera, which stays
    /// inactive on observers until spectating activates it. Every one-shot SetAnimBool RPC
    /// (held-item pickupAnimBool, IsCrouched, ...) received while it was inactive is lost, and
    /// Unity resets Animator parameters to defaults on activation — so the spectator saw the
    /// held item without its hold pose. Rebuild the arms state from the always-active body
    /// animator, then re-derive the held item's hold bool from replicated pickup state so
    /// late joiners (who never received the original RPC) are covered too.
    /// Must be called after the camera rig has been activated (see SpectateManager).
    /// </summary>
    private void SyncArmsAnimatorForSpectate()
    {
        if (armsAnimator == null || !armsAnimator.isActiveAndEnabled) return;

        if (bodyAnimator != null && bodyAnimator.isActiveAndEnabled)
        {
            foreach (AnimatorControllerParameter p in bodyAnimator.parameters)
            {
                if (p.type != AnimatorControllerParameterType.Bool) continue;
                if (HasBoolParameter(armsAnimator, p.nameHash))
                    armsAnimator.SetBool(p.nameHash, bodyAnimator.GetBool(p.nameHash));
            }
        }

        PickableItemData itemData = _playerPickupController != null && _playerPickupController.ProxyHeldObject != null
            ? _playerPickupController.ProxyHeldObject.ItemData
            : null;
        if (itemData == null || string.IsNullOrEmpty(itemData.pickupAnimBool)) return;

        int hash = Animator.StringToHash(itemData.pickupAnimBool);
        if (HasBoolParameter(armsAnimator, hash))
            armsAnimator.SetBool(hash, true);
        if (bodyAnimator != null && HasBoolParameter(bodyAnimator, hash))
            bodyAnimator.SetBool(hash, true);
    }

    private static bool HasBoolParameter(Animator animator, int nameHash)
    {
        foreach (AnimatorControllerParameter p in animator.parameters)
        {
            if (p.nameHash == nameHash && p.type == AnimatorControllerParameterType.Bool)
                return true;
        }
        return false;
    }

    public void EnableRightArmMask()    {
        Debug.Log("Enable Right Arm Mask");
        targetLayer1Weight = 1f;
        targetLayer2Weight = 0f;
    }
    
    public void DisableRightArmMask()
    {
        targetLayer1Weight = 0f;
        targetLayer2Weight = 0f;
    }

    public void EnableHoldObjectTwoArmsMask()
    {
        Debug.Log("Disable Right Arm Mask");

        targetLayer1Weight = 0f;
        targetLayer2Weight = 1f;
    }

    
    /// <summary>
    /// Fires on all clients whenever <see cref="PlayerHealth.OnHealthChanged"/> is invoked.
    /// Triggers the Hit animation whenever health decreases without reaching zero
    /// (death is handled by a separate animation state).
    /// </summary>
    private void OnPlayerHealthChanged()
    {
        float currentHealth = _playerHealth.Health;

        // Radiation poisoning ticks every frame and is not a physical hit — never play the Hit reaction for it.
        bool isRadiationTick = _playerHealth.LastHealthEffectKey == GoodCopBadCop.Effects.EffectKeys.RadiationTickDamage;

        if (currentHealth < _previousHealth && currentHealth > 0f && !isRadiationTick)
        {
            bodyAnimator.SetTrigger("Hit");
            armsAnimator.SetTrigger("Hit");
        }

        _previousHealth = currentHealth;
    }

    public void OpenDoor()
    {
        SetAnimTrigger("OpenDoor");
    }

    /// <summary>
    /// Plays or clears the bear-trap-stuck state on the local player's animators.
    /// When <paramref name="stuck"/> is true, movement floats are snapped to zero
    /// immediately so the locomotion blend tree cuts out without any lerp tail,
    /// and the "BearTrapStuck" bool is set on all clients via the networked RPC chain.
    /// Safe to call only on the owning client.
    /// </summary>
    public void SetBearTrapStuck(bool stuck)
    {
        if (stuck)
        {
            currentMoveX = 0f;
            currentMoveZ = 0f;
            bodyAnimator.SetFloat("MoveX", 0f);
            bodyAnimator.SetFloat("MoveZ", 0f);
            armsAnimator.SetFloat("MoveX", 0f);
            armsAnimator.SetFloat("MoveZ", 0f);
        }

        SetAnimBool("BearTrapStuck", stuck);
    }

    private AnimatorCullingMode _armsCullingBeforeForce;
    private AnimatorCullingMode _bodyCullingBeforeForce;
    private bool _alwaysAnimateForced;

    /// <summary>
    /// Local-only. Forces both animators to keep updating even when their renderers are out
    /// of view (e.g. a close-up camera that only sees the held item), so hand-driven items
    /// don't freeze mid-transition. Pass false to restore the previous culling modes.
    /// </summary>
    public void SetForceAlwaysAnimate(bool force)
    {
        if (force == _alwaysAnimateForced) return;
        _alwaysAnimateForced = force;

        if (force)
        {
            if (armsAnimator != null)
            {
                _armsCullingBeforeForce = armsAnimator.cullingMode;
                armsAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
            if (bodyAnimator != null)
            {
                _bodyCullingBeforeForce = bodyAnimator.cullingMode;
                bodyAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
            return;
        }

        if (armsAnimator != null) armsAnimator.cullingMode = _armsCullingBeforeForce;
        if (bodyAnimator != null) bodyAnimator.cullingMode = _bodyCullingBeforeForce;
    }

    public void SetAnimBool(string animString, bool value)
    {
        if (!IsOwner) return;

        // Apply locally and immediately so the owner sees no round-trip delay.
        bodyAnimator.SetBool(animString, value);
        armsAnimator.SetBool(animString, value);

        SetAnimBoolServerRpc(animString, value);
    }

    /// <summary>
    /// Sets an animator bool directly on the local animators without ownership checks or RPC.
    /// Use this when the calling coroutine already runs on every client (e.g. stamp sequence).
    /// </summary>
    public void SetAnimBoolLocal(string animString, bool value)
    {
        bodyAnimator.SetBool(animString, value);
        armsAnimator.SetBool(animString, value);
    }

    [ServerRpc]
    private void SetAnimBoolServerRpc(string animString, bool value)
    {
        SetAnimBoolClientRpc(animString, value);
    }

    [ClientRpc]
    private void SetAnimBoolClientRpc(string animString, bool value)
    {
        bodyAnimator.SetBool(animString, value);
        armsAnimator.SetBool(animString, value);
    }

    public void SetAnimTrigger(string animString)
    {
        if (!IsOwner) return;

        // Apply locally and immediately so the owner sees no round-trip delay;
        // the ClientRpc skips the owner so the trigger isn't fired twice.
        bodyAnimator.SetTrigger(animString);
        armsAnimator.SetTrigger(animString);

        SetAnimTriggerServerRpc(animString);
    }

    /// <summary>
    /// True when the first-person arms animator can be queried for state (present, active,
    /// with a controller). Callers that lock gameplay to animation should fall back to plain
    /// timers when this is false, so an inactive animator never soft-locks the action.
    /// </summary>
    public bool CanQueryArmsState =>
        armsAnimator != null && armsAnimator.isActiveAndEnabled && armsAnimator.runtimeAnimatorController != null;

    /// <summary>
    /// Local read. True while the first-person arms animator is in a state tagged with
    /// <paramref name="tagHash"/> on any layer — including blending into it and blending back
    /// out of it. Used to lock owner-side actions to their animation (e.g. melee swings tagged
    /// "MeleeSwing" in Player.controller). Returns false when <see cref="CanQueryArmsState"/> is false.
    /// </summary>
    public bool IsArmsInTaggedState(int tagHash)
    {
        if (!CanQueryArmsState) return false;

        for (int layer = 0; layer < armsAnimator.layerCount; layer++)
        {
            if (armsAnimator.GetCurrentAnimatorStateInfo(layer).tagHash == tagHash)
                return true;

            if (armsAnimator.IsInTransition(layer) && armsAnimator.GetNextAnimatorStateInfo(layer).tagHash == tagHash)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Clears a pending animator trigger on all clients (e.g. an emote trigger that was
    /// interrupted before the state machine consumed it). Owner-only.
    /// </summary>
    public void ResetAnimTrigger(string animString)
    {
        if (!IsOwner) return;

        bodyAnimator.ResetTrigger(animString);
        armsAnimator.ResetTrigger(animString);

        ResetAnimTriggerServerRpc(animString);
    }

    [ServerRpc]
    private void ResetAnimTriggerServerRpc(string animString)
    {
        ResetAnimTriggerClientRpc(animString);
    }

    [ClientRpc]
    private void ResetAnimTriggerClientRpc(string animString)
    {
        if (IsOwner) return;

        bodyAnimator.ResetTrigger(animString);
        armsAnimator.ResetTrigger(animString);
    }

    /// <summary>
    /// Syncs the guidebook open state across all clients so body-space guidebook meshes
    /// can be shown or hidden on proxy clients who observe this player.
    /// Must be called by the owner; no-op on proxy clients.
    /// </summary>
    public void SetGuidebookOpen(bool isOpen)
    {
        if (!IsOwner) return;
        netGuidebookOpen.Value = isOpen;
    }

    /// <summary>
    /// Syncs the owner's guidebook page (left-stack sheet count) so observers flip the
    /// body-space guidebook to match. Must be called by the owner; no-op on proxy clients.
    /// </summary>
    public void SetGuidebookPage(int leftCount)
    {
        if (!IsOwner || netGuidebookPage.Value == leftCount) return;
        netGuidebookPage.Value = leftCount;
    }

    [ServerRpc]
    private void SetAnimTriggerServerRpc(string animString)
    {
        SetAnimTriggerClientRpc(animString);
    }

    [ClientRpc]
    private void SetAnimTriggerClientRpc(string animString)
    {
        // Owner already applied it locally in SetAnimTrigger.
        if (IsOwner) return;

        bodyAnimator.SetTrigger(animString);
        armsAnimator.SetTrigger(animString);
    }

    public void SetRightArmRigWeightSmooth(float smoothWeight, float smoothTime)
    {
        DOTween.Kill(rightArmRig);
        DOTween.To(() => rightArmRig.weight, x => rightArmRig.weight = x, smoothWeight, smoothTime).SetTarget(rightArmRig);

        if (IsOwner)
        {
            netRightArmRigActive.Value = smoothWeight > 0f;

            // Camera arm rig is only relevant for the local/owner player — skip it on proxy clients
            // so its evaluation does not override the body arm rig's bone results on observers.
            if (camRightArmRig != null)
            {
                DOTween.Kill(camRightArmRig);
                DOTween.To(() => camRightArmRig.weight, x => camRightArmRig.weight = x, smoothWeight, smoothTime).SetTarget(camRightArmRig);
            }
        }
    }
    
    public void SetLeftArmRigWeightSmooth(float smoothWeight, float smoothTime)
    {
        DOTween.Kill(leftArmRig);
        DOTween.To(() => leftArmRig.weight, x => leftArmRig.weight = x, smoothWeight, smoothTime).SetTarget(leftArmRig);

        if (IsOwner)
        {
            netLeftArmRigActive.Value = smoothWeight > 0f;

            // Camera arm rig is only relevant for the local/owner player — skip it on proxy clients.
            if (camLeftArmRig != null)
            {
                DOTween.Kill(camLeftArmRig);
                DOTween.To(() => camLeftArmRig.weight, x => camLeftArmRig.weight = x, smoothWeight, smoothTime).SetTarget(camLeftArmRig);
            }
        }
    }

    public void SetAnimFloat(string animString, float value)
    {
        bodyAnimator.SetFloat(animString, value);
        armsAnimator.SetFloat(animString, value);
    }

    public void SetAimRigWeightSmooth(float smoothWeight, float smoothTime)
    {
        DOTween.Kill(shoulderRig);
        DOTween.To(() => shoulderRig.weight, x => shoulderRig.weight = x, smoothWeight, smoothTime).SetTarget(shoulderRig);
    }

    public void TurnRightArmRigOnAndOff(float smoothOnDuration, float onDuration, bool driveCamera = true)
    {
        if (rightRigOnOffCoroutine != null)
        {
            StopCoroutine(rightRigOnOffCoroutine);
        }
        
        rightRigOnOffCoroutine = StartCoroutine(TurnRightArmRigOnAndOffCR(smoothOnDuration, onDuration, driveCamera));
    }

    IEnumerator TurnRightArmRigOnAndOffCR(float smoothOnDuration, float onDuration, bool driveCamera)
    {
        // Kill any in-flight DOTween targeting rightArmRig (e.g. from SetRightArmRigWeightSmooth)
        // so it cannot fight the coroutine's manual lerp below.
        DOTween.Kill(rightArmRig);

        if (IsOwner) netRightArmRigActive.Value = true;

        float elapsed = 0;
        // Phase 1: Lerp Up to 1
        while (elapsed < smoothOnDuration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / smoothOnDuration;
            RightArmRig.weight = Mathf.Lerp(0, 1, t);
            // Camera arm rig is only meaningful on the local owner — proxy clients must not
            // evaluate it during the stamp so it doesn't override the body arm rig's bones.
            if (IsOwner && driveCamera) CamRightArmRig.weight = Mathf.Lerp(0, 1, t);
            yield return null;
        }

        RightArmRig.weight = 1;
        yield return new WaitForSeconds(onDuration);

        // Phase 2: Lerp Down to 0 (Faster)
        elapsed = 0f;
        while (elapsed < smoothOnDuration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / smoothOnDuration;
            RightArmRig.weight = Mathf.Lerp(1, 0, t);
            if (IsOwner && driveCamera) CamRightArmRig.weight = Mathf.Lerp(1, 0, t);
            yield return null;
        }
        
        RightArmRig.weight = 0;
        if (IsOwner) netRightArmRigActive.Value = false;
    }

    public void TurnLeftRigOnAndOff(float smoothOnDuration, float onDuration)
    {
        if (leftRigOnOffCoroutine != null)
        {
            StopCoroutine(leftRigOnOffCoroutine);
        }
        
        leftRigOnOffCoroutine = StartCoroutine(TurnLeftArmRigOnAndOffCR(smoothOnDuration, onDuration));
    }
    
    IEnumerator TurnLeftArmRigOnAndOffCR(float smoothOnDuration, float onDuration)
    {
        // Kill any in-flight DOTween targeting leftArmRig so it cannot fight the coroutine.
        DOTween.Kill(leftArmRig);

        if (IsOwner) netLeftArmRigActive.Value = true;

        float elapsed = 0;
        // Phase 1: Lerp Up to 1
        while (elapsed < smoothOnDuration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / smoothOnDuration;
            LeftArmRig.weight = Mathf.Lerp(0, 1, t);
            // Camera arm rig is only meaningful on the local owner — proxy clients must not
            // evaluate it during interactions so it doesn't override the body arm rig's bones.
            if (IsOwner) CamLeftArmRig.weight = Mathf.Lerp(0, 1, t);
            yield return null;
        }

        LeftArmRig.weight = 1;
        yield return new WaitForSeconds(onDuration);

        // Phase 2: Lerp Down to 0 (Faster)
        elapsed = 0f;
        while (elapsed < smoothOnDuration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / smoothOnDuration;
            LeftArmRig.weight = Mathf.Lerp(1, 0, t);
            if (IsOwner) CamLeftArmRig.weight = Mathf.Lerp(1, 0, t);
            yield return null;
        }
        
        LeftArmRig.weight = 0;
        if (IsOwner) netLeftArmRigActive.Value = false;
    }

    public void EnableLeftArmMask()
    {
        targetLayer4Weight = 1;
    }

    public void DisableLeftArmMask()
    {
        targetLayer4Weight = 0;
    }

    #region Talking Animations

    private static readonly string[] TalkTriggers = { "Talk1", "Talk2", "Talk3" };

    /// <summary>
    /// Fires a random talking animation trigger on both body and arms animators.
    /// Called automatically when the local player selects a dialogue choice.
    /// </summary>
    public void TriggerTalkAnimation()
    {
        string trigger = TalkTriggers[Random.Range(0, TalkTriggers.Length)];
        bodyAnimator.SetTrigger(trigger);
        armsAnimator.SetTrigger(trigger);
    }

    private void OnLocalPlayerSpoke()
    {
        if (!IsLocalPlayer) return;
        TriggerTalkAnimation();
    }

    #endregion
}
