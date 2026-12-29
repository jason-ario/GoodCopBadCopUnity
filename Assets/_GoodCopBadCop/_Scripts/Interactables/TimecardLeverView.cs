using UnityEngine;

/// <summary>One press reaches for the clock, punches the card and returns to gameplay.</summary>
public sealed class TimecardLeverView : DiegeticViewController
{
    [SerializeField] private Transform _crank;
    private readonly DoorWheelGrip _arms = new();
    private TimecardMachine _machine;
    private DiegeticOccupancy _occupancy;
    private bool _started;
    private float _openedAt;

    protected override bool HidePlayerArms => false;
    protected override bool SuppressCameraMovement => true;
    protected override bool HideHeldItems => true;
    protected override string ActionPromptText => null;
    internal Vector3 Hub => _crank.position - transform.right * .18f - transform.forward * .18f;
    internal float Pull => Mathf.InverseLerp(30f, -45f, Mathf.DeltaAngle(0f, _crank.localEulerAngles.x));

    private void Awake()
    {
        _machine = GetComponent<TimecardMachine>();
        _occupancy = GetComponent<DiegeticOccupancy>();
    }

    protected override void OnOpened()
    {
        _started = false;
        _openedAt = Time.unscaledTime;
        _arms.Begin(Player.transform.Find("CinemachineCamera/Arms_Socket"));
    }

    protected override void OnClosed()
    {
        _arms.End();
        _occupancy.Release();
    }

    protected override void OnUpdate()
    {
        // Allow the claim and the server start time to arrive before moving the arm.
        float elapsed = _machine.Elapsed;
        if (elapsed >= 0f) _started = true;
        if (elapsed >= 1.24f || (elapsed < 0f && (_started || Time.unscaledTime - _openedAt > 3f)))
            Close();
    }

    internal void PoseArms(Animator rig)
    {
        if (!_arms.AlignArms(rig, ViewCamera.transform)) return;
        // Keep the unused arm below the shot even when the equipped idle raises it.
        Transform upper = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform lower = rig.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        Transform hand = rig.GetBoneTransform(HumanBodyBones.LeftHand);
        if (upper && lower && hand)
            PlayerAnimationController.SolveTwoBoneIK(upper, lower, hand,
                upper.position - transform.up * .68f + transform.forward * .1f,
                upper.position - transform.right * .24f - transform.forward * .3f, 1f);
        PoseHands(rig);
    }

    internal void PoseHands(Animator rig, bool observer = false)
    {
        Vector3 side = transform.right, up = transform.up, forward = transform.forward;
        float elapsed = _machine.Elapsed;
        float Phase(float start, float end) =>
            Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, end, elapsed));

        // Raise the open hand on the near side of the ball before rolling over it.
        // Leave time for the thumb to lock before the crank moves at .50s.
        float lift = Phase(.035f, .34f) * (1f - Phase(1.01f, 1.23f));
        float reach = Phase(.13f, .435f) * (1f - Phase(.96f, 1.19f));
        float close = Phase(.30f, .49f) * (1f - Phase(.88f, 1.055f));
        float fan = Phase(.07f, .24f) * (1f - Phase(1.04f, 1.2f));
        // Follow the actual knob through the authored downstroke and spring return.
        Vector3 knob = _crank.position + _crank.right * .143f - _crank.forward * .347f;
        Vector3 normal = (side + _crank.up * .78f).normalized;
        Vector3 approach = Quaternion.AngleAxis(-22f * (1f - reach), up) * forward;
        Vector3 palmUp = Vector3.Slerp((side + up * .4f).normalized, normal, reach);
        Vector3 grip = knob - up * (.85f * (1f - lift))
            + (side * .055f - forward * .24f) * (1f - reach)
            + palmUp * (.012f + .055f * lift * (1f - reach));
        DoorWheelGrip.PoseGrip(rig, true, grip, approach, palmUp, side, up, 1f - close, knob, fan);
        // The lowered first-person wrist is out of shot, but visible on the full body.
        // Unwind it after clearing the knob, before the interaction hands back to idle.
        if (observer)
        {
            float rest = 1f - Phase(.035f, .27f) * (1f - Phase(1.015f, 1.205f));
            if (rest > 0f) DoorWheelObserver.RelaxArm(rig, true, side, forward, Pull, rest);
        }
    }
}
