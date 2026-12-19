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
    private ServiceLadder _ladder;
    private float _climbHeight, _blockedTime;
    private enum LadderStep { Approach, Traverse, Climb, Leave }
    private LadderStep _ladderStep;
    private PlayerInteractionController _climber;

    public void MountLadder(ServiceLadder ladder)
    {
        if (!IsLocalPlayer || IsClimbing || !CanMove || !CanLook || !CanControl || _isSitting ||
            !_characterController.enabled || _playerHealth.IsDead) return;
        _climber = GetComponent<PlayerInteractionController>();
        if (!_climber.CanInteract || !_climber.pickupController.CanPickUpAndPlace) return;
        if (_isCrouching) SetCrouching(false);
        _ladder = ladder;
        _ladderOrigin.Value = ladder.Foot.position;
        _climbHeight = ladder.Descending ? ServiceLadder.Height : 0;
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

    private void TickLadder()
    {
        if (!_ladder || !_ladder.Foot || (transform.position - LadderOrigin).sqrMagnitude > 40 * 40 ||
            MutantEnemy.TryGetBite(this, out _, out _))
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
        const float top = ServiceLadder.Height;
        const float outside = ServiceLadder.Clearance;
        const float inside = -1.05f;
        bool onDeck = _ladderStep == LadderStep.Leave || (_ladderStep == LadderStep.Approach && descending);
        float depth = onDeck ? inside : outside;
        if (_ladderStep == LadderStep.Climb)
        {
            if (Mathf.Abs(input) < .12f) input = 0;
            int oldStep = Mathf.FloorToInt(_climbHeight / (2 * ServiceLadder.Spacing));
            _climbHeight = Mathf.Clamp(_climbHeight + input * dt * 1.88f, 0, top);
            if (oldStep != Mathf.FloorToInt(_climbHeight / (2 * ServiceLadder.Spacing)))
                _ladder.PlayStep();
        }
        var target = foot.TransformPoint(0, _climbHeight + .085f, depth);
        var before = transform.position;
        _characterController.Move(Vector3.ClampMagnitude(target - before, 3.7f * dt));
        transform.rotation = Quaternion.RotateTowards(transform.rotation,
            Quaternion.LookRotation(-foot.forward), 300 * dt);
        float pitch = onDeck ? 10 : (input < 0 || (input == 0 && descending) ? 1 : -15);
        _cameraPitch = Mathf.MoveTowards(_cameraPitch, pitch, 115 * dt);
        cameraTransform.localRotation = Quaternion.Euler(_cameraPitch, 0, 0);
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
