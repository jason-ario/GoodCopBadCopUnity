using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public partial class PlayerMovementController
{
    // The owner already replicates the root. Observers derive the hand/boot cycle from
    // its interpolated height, so stopping mid-rung and joining late need no animation RPC.
    private readonly NetworkVariable<Vector3> _ladderOrigin = new(writePerm: NetworkVariableWritePermission.Owner);
    public bool IsClimbing => _ladderOrigin.Value != Vector3.zero;
    public Vector3 LadderOrigin => _ladderOrigin.Value;
    // Rise, inward run, rung spacing and extra clearance below an overhanging deck.
    // Replicate once per mount so remote rigs also follow inclined ladders.
    private readonly NetworkVariable<Vector4> _ladderProfile = new(writePerm: NetworkVariableWritePermission.Owner);
    public float LadderHeight => _ladderProfile.Value.x;
    public float LadderSpacing => _ladderProfile.Value.z;
    public float LadderRun(float height) => _ladderProfile.Value.y * Mathf.Clamp01(height / LadderHeight);
    public float LadderClearance(float height) => ServiceLadder.Clearance + _ladderProfile.Value.w *
        Mathf.SmoothStep(0, 1, Mathf.InverseLerp(LadderHeight - 4, LadderHeight - 2.4f, height));

    private Vector2 _deckOffset;
    private ServiceLadder _ladder;
    private float _climbHeight, _blockedTime;
    private enum LadderStep { Approach, Traverse, Climb, Leave }
    private LadderStep _ladderStep;
    private PlayerInteractionController _climber;
    private float _ladderYaw;
    private bool _manualLadderLook;
    private Transform _ladderArms;
    private Pose _socketRest;

    public void MountLadder(ServiceLadder ladder)
    {
        if (!IsLocalPlayer || IsClimbing || !CanMove || !CanLook || !CanControl || _isSitting ||
            !_characterController.enabled || _playerHealth.IsDead) return;
        _climber = GetComponent<PlayerInteractionController>();
        if (!_climber.CanInteract || !_climber.pickupController.CanPickUpAndPlace) return;
        if (_isCrouching) SetCrouching(false);
        _fall = default;
        _ladder = ladder;
        _ladderYaw = _smoothedMouseX = _smoothedMouseY = 0;
        _manualLadderLook = false;
        _ladderArms = cameraTransform.Find("Arms_Socket");
        if (_ladderArms) _socketRest = new Pose(_ladderArms.localPosition, _ladderArms.localRotation);
        var landing = ladder.LandingGuard.GetComponent<ServiceLadder>();
        var top = ladder.Foot.InverseTransformPoint(landing.transform.position);
        _ladderProfile.Value = new Vector4(top.y, -top.z, landing.RungSpacing, landing.LipClearance);
        _deckOffset = landing.DeckOffset;
        _ladderOrigin.Value = ladder.Foot.position;
        _climbHeight = ladder.Descending ? LadderHeight : 0;
        _ladderStep = LadderStep.Approach;
        _blockedTime = 0;
        ClearMovementInput();
        _verticalVelocity = 0;
        _climber.SetCanInteract(false, "");
        _climber.pickupController.CanPickUpAndPlace = false;
        Physics.IgnoreCollision(_characterController, ladder.LandingGuard, true);
    }

    private void LeaveLadder()
    {
        if (_ladder && _ladder.LandingGuard && _characterController)
            Physics.IgnoreCollision(_characterController, _ladder.LandingGuard, false);
        // Keep the view continuous when the feet are free to turn again.
        if (_ladderArms) _ladderArms.SetLocalPositionAndRotation(_socketRest.position, _socketRest.rotation);
        _ladderArms = null;
        if (cameraTransform && !(_playerHealth && _playerHealth.IsDead))
        {
            var eye = cameraTransform.position;
            transform.Rotate(Vector3.up, _ladderYaw);
            cameraTransform.position = eye;
            targetLookEuler = new Vector3(_cameraPitch, 0, 0);
            cameraTransform.localEulerAngles = targetLookEuler;
        }
        _ladderYaw = 0;
        _ladder = null;
        if (IsSpawned && IsOwner) _ladderOrigin.Value = Vector3.zero;
        if (_climber)
        {
            _climber.pickupController.CanPickUpAndPlace = true;
            if (!_playerHealth.IsDead) _climber.SetCanInteract(true, "");
        }
        _climber = null;
        _verticalVelocity = 0;
    }

    private void JumpOffLadder()
    {
        // Push away from the rungs even when free look is pointing sideways.
        Vector3 outward = _ladder.Foot.forward;
        LeaveLadder();
        _externalVelocity = outward * 8f;
        _pendingKnockbackVerticalVelocity = jumpForce * .5f;
        _wasGrounded = RawGrounded = IsGrounded = false;
        _landSoundPlayedForCurrentFall = false;
        _playerAnimationController.TriggerJumpAnim();
        SFXController.Instance.Play(jumpSound);
        Move(jumpingFromLadder: true);
    }

    private void TickLadder()
    {
        if (!_ladder || !_ladder.Foot || (transform.position - LadderOrigin).sqrMagnitude > 40 * 40 ||
            MutantEnemy.TryGetLift(this, out _, out _) || MutantEnemy.TryGetBite(this, out _, out _))
        {
            LeaveLadder();
            return;
        }
        if (!CanControl || !CanMove || !CanLook) return;

        var foot = _ladder.Foot;
        float dt = Time.deltaTime;
        if (dt <= 0) return;
        float input = Mathf.Clamp(Input.GetAxisRaw("Vertical") + (Gamepad.current?.leftStick.y.ReadValue() ?? 0), -1, 1);
        bool descending = _ladder.Descending;
        float top = LadderHeight;
        bool onDeck = _ladderStep == LadderStep.Leave || (_ladderStep == LadderStep.Approach && descending);
        if (_ladderStep == LadderStep.Climb)
        {
            if (IsJumpDown)
            {
                JumpOffLadder();
                return;
            }
            if (Mathf.Abs(input) < .12f) input = 0;
            int oldStep = Mathf.FloorToInt(_climbHeight / (2 * LadderSpacing));
            _climbHeight = Mathf.Clamp(_climbHeight + input * dt * 1.88f, 0, top);
            int step = Mathf.FloorToInt(_climbHeight / (2 * LadderSpacing));
            if (oldStep != step) _ladder.PlayStep(step);
        }
        float depth = onDeck ? -_deckOffset.y : LadderClearance(_climbHeight);
        var target = foot.TransformPoint(onDeck ? _deckOffset.x : 0, _climbHeight + .085f,
            depth - LadderRun(_climbHeight));
        var before = transform.position;
        _characterController.Move(Vector3.ClampMagnitude(target - before, 3.7f * dt));
        transform.rotation = Quaternion.RotateTowards(transform.rotation,
            Quaternion.LookRotation(-foot.forward), 300 * dt);
        float pitch = onDeck ? 10 : (input < 0 || (input == 0 && descending) ? 1 : -15);
        var look = ReadLookDelta();
        if (look.sqrMagnitude > .0001f) _manualLadderLook = true;
        _ladderYaw = Mathf.Clamp(_ladderYaw + look.x, -115, 115);
        _cameraPitch = _manualLadderLook
            ? Mathf.Clamp(_cameraPitch - look.y, -maxLookAngle, maxLookAngle)
            : Mathf.MoveTowards(_cameraPitch, pitch, 115 * dt);
        targetLookEuler = new Vector3(_cameraPitch, _ladderYaw, 0);
        cameraTransform.localEulerAngles = targetLookEuler;

        // Lean past the near shoulder gradually. Normal look eases the eye back on dismount.
        float lean = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(10, 82, Mathf.Abs(_ladderYaw)));
        Vector3 offset = new Vector3(.405f * Mathf.Sign(_ladderYaw), .095f, -.055f) * lean;
        cameraTransform.localPosition = camStartPos + offset;

        // Keep the arm rig facing the rungs while the head turns independently.
        if (_ladderArms)
        {
            var counter = Quaternion.Inverse(cameraTransform.localRotation);
            _ladderArms.SetLocalPositionAndRotation(counter * (_socketRest.position - offset), counter * _socketRest.rotation);
        }
        if ((target - transform.position).sqrMagnitude > .015f)
        {
            _blockedTime = (transform.position - before).sqrMagnitude < .000001f ? _blockedTime + dt : 0;
            if (_blockedTime > .65f)
            {
                // Never drop an officer from the mast if a moving obstacle blocks a rung.
                if (_ladderStep == LadderStep.Approach || _climbHeight < .6f) LeaveLadder();
                else
                {
                    _climbHeight = Mathf.Clamp(transform.position.y - foot.position.y - .085f, 0, top);
                    _ladderStep = LadderStep.Climb;
                    _blockedTime = 0;
                }
            }
            return;
        }

        _blockedTime = 0;
        switch (_ladderStep)
        {
            case LadderStep.Approach:
                _ladderStep = descending ? LadderStep.Traverse : LadderStep.Climb;
                break;
            case LadderStep.Traverse:
                _ladderStep = LadderStep.Climb;
                break;
            case LadderStep.Climb:
                if (_climbHeight >= top && input > 0) _ladderStep = LadderStep.Leave;
                if (_climbHeight <= 0 && input < 0) LeaveLadder();
                break;
            case LadderStep.Leave:
                LeaveLadder();
                break;
        }
    }
}
