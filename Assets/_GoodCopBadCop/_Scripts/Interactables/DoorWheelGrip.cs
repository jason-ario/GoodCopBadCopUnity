using UnityEngine;

/// <summary>The first-person rig and observers share the same hand contacts.</summary>
internal sealed class DoorWheelGrip
{
    private Transform _socket;
    private Pose _rest;
    private float _reach;
    private float _turn;
    private Hand _left, _right;

    public Vector4 Hands { get; private set; }
    public float Reach => Mathf.SmoothStep(0f, 1f, _reach);

    public void Begin(Transform socket)
    {
        _socket = socket;
        if (!socket) return;
        _rest = new Pose(socket.localPosition, socket.localRotation);
        _left = new Hand { angle = -22f };
        _right = new Hand { angle = 22f };
        _turn = _reach = 0f;
    }

    public void End()
    {
        if (_socket) _socket.SetLocalPositionAndRotation(_rest.position, _rest.rotation);
        _socket = null;
    }

    public void Turn(float degrees) => _turn += degrees;

    private struct Hand
    {
        public float angle;
        private float _start, _end, _swing, _duration;
        public bool InFlight => _swing > 0f;

        // Follow a patch of rim until the wrist reaches its comfortable limit.
        // Lift clear before swinging back. The other hand stays planted.
        public float Advance(float delta, float dt, bool canLift)
        {
            if (_swing <= 0f)
            {
                angle = Mathf.Clamp(angle + delta, -58f, 58f);
                if (Mathf.Abs(angle) < 48f || !canLift) return 0f;
                _start = angle;
                _end = -Mathf.Sign(angle) * 38f;
                _duration = Mathf.Clamp(42f * dt / Mathf.Max(.01f, Mathf.Abs(delta)), .17f, .26f);
                _swing = 1f;
            }
            _swing = Mathf.Max(0f, _swing - dt / _duration);
            angle = Mathf.SmoothStep(_end, _start, _swing);
            return Mathf.Sin(_swing * Mathf.PI);
        }
    }

    public void Pose(Animator rig, Transform view, Transform wheel, bool dragging, bool closing)
    {
        if (!_socket || !rig || !rig.isActiveAndEnabled || !rig.isHuman) return;
        float dt = Time.deltaTime;
        _reach = Mathf.MoveTowards(_reach, dragging ? 1f : 0f, dt / (dragging ? .18f : .15f));
        if (!AlignArms(rig, view)) return;
        float leftLift = _left.Advance(_turn, dt, !_right.InFlight);
        float rightLift = _right.Advance(_turn, dt, !_left.InFlight);
        _turn = 0f;
        Hands = new Vector4(_left.angle, _right.angle, leftLift, rightLift);
        PoseHands(rig, wheel, Hands, Reach, closing);
    }

    internal bool AlignArms(Animator rig, Transform view)
    {
        if (!_socket || !rig || !rig.isActiveAndEnabled || !rig.isHuman) return false;
        // Equipped idles can lower the shoulders by almost half a metre. Register the
        // animated rig to the view using its shoulders so both wrists stay in reach.
        Transform left = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform right = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
        if (!left || !right) return false;
        _socket.rotation = view.rotation * _rest.rotation;
        Vector3 anchor = view.position - view.up * .16f + view.forward * .125f;
        _socket.position += anchor - (left.position + right.position) * .5f;
        return true;
    }

    internal static void PoseHands(Animator rig, Transform wheel, Vector4 hands, float reach, bool closing)
    {
        Quaternion frame = Quaternion.LookRotation(-wheel.forward, Vector3.up);
        Place(rig, frame, wheel, false, hands.x, hands.z, reach, closing);
        Place(rig, frame, wheel, true, hands.y, hands.w, reach, closing);
    }

    private static void Place(Animator rig, Quaternion frame, Transform wheel, bool right,
        float angle, float lift, float reach, bool closing)
    {
        float side = right ? 1f : -1f;
        Vector3 forward = frame * Vector3.forward;
        Vector3 lateral = frame * Vector3.right;
        Vector3 up = frame * Vector3.up;
        Vector3 radial = Quaternion.AngleAxis(angle, forward) * (side * lateral);
        // Rim centreline measured on the Door Wheel Knob mesh, in world metres.
        Vector3 grip = wheel.position - forward * .376f + radial * .274f;
        float released = 1f - reach;
        float open = Mathf.Max(released, lift);
        Vector3 rest = wheel.position + lateral * (.36f * side) - forward * .59f
            - up * (closing ? .62f : .26f);
        grip = Vector3.Lerp(grip, rest, released) + lift * (.04f * radial - .12f * forward);

        PoseGrip(rig, right, grip, forward, radial, lateral, up, open);
    }

    internal static void PoseGrip(Animator rig, bool right, Vector3 grip, Vector3 forward,
        Vector3 radial, Vector3 lateral, Vector3 up, float open, Vector3? knob = null, float fan = 0f)
    {
        float side = right ? 1f : -1f;
        Transform shoulder = rig.GetBoneTransform(right ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm);
        Transform elbow = rig.GetBoneTransform(right ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm);
        Transform wrist = rig.GetBoneTransform(right ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
        int first = (int)(right ? HumanBodyBones.RightThumbProximal : HumanBodyBones.LeftThumbProximal);
        Transform Bone(int digit, int joint = 0) => rig.GetBoneTransform((HumanBodyBones)(first + digit * 3 + joint));
        var index = Bone(1);
        var little = Bone(4);
        if (!shoulder || !elbow || !wrist || !index || !little) return;

        // Derive the palm frame from the knuckles, independent of the equipped item's pose.
        Vector3 palm = (index.position + little.position) * .5f - wrist.position;
        Vector3 across = (little.position - index.position) * side;
        Quaternion bind = Quaternion.LookRotation(palm, Vector3.Cross(palm, across));
        Vector3 tangent = Vector3.Cross(forward, radial) * side;
        // Drop the heel of the hand below the knuckles, leaving the thumb
        // on the near face of the rim and the four fingers free to hook behind it.
        Quaternion align = Quaternion.LookRotation(forward - radial * Mathf.Lerp(.035f, .36f, open)
            + tangent * Mathf.Lerp(.38f, .15f, open), radial) * Quaternion.Inverse(bind);
        Vector3 target = grip + radial * .048f - forward * .004f - align * palm;
        Quaternion rotation = align * wrist.rotation;
        Vector3 hint = shoulder.position + lateral * (.36f * side) - up * .54f;
        PlayerAnimationController.SolveTwoBoneIK(shoulder, elbow, wrist, target, hint, 1f);
        wrist.rotation = rotation;

        // Uncurl as the palm clears the rim. Let the smaller fingers close first
        // and the thumb settle last, opposing the grip on the inside edge.
        for (int digit = 0; digit < 5; digit++)
        {
            float release = Mathf.SmoothStep(0f, 1f, open * (1.7f - .13f * digit));
            for (int j = 0; j < 3; j++)
            {
                Transform bone = Bone(digit, j);
                if (!bone || bone.childCount == 0) continue;
                float bend, spread;
                if (knob.HasValue)
                {
                    // A round knob needs a wider web between thumb and index than the rim.
                    // The outer fingers wrap first, with a small delay down each finger.
                    float delay = digit == 0 ? .25f : (4 - digit) * .055f;
                    delay += j * .055f;
                    float curled = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(delay, .82f + delay * .5f, 1f - open));
                    if (digit == 0)
                    {
                        bend = Mathf.Lerp(77f - j * 8f, j == 0 ? 60f : j == 1 ? 40f : 14f, curled);
                        spread = Mathf.Lerp(.45f + .7f * fan, .31f - .23f * j, curled);
                    }
                    else
                    {
                        float relaxed = 13f + j * 19f + digit * 3f;
                        float extended = -5f + j * 8f + digit * 2.5f;
                        float wrapped = (j == 0 ? 12f : j == 1 ? 76f : 139f) + (digit - 2) * 3f;
                        bend = Mathf.Lerp(Mathf.Lerp(relaxed, extended, fan), wrapped, curled);
                        spread = (2.5f - digit) * Mathf.Lerp(.07f + .23f * fan, .018f - .038f * j, curled);
                    }
                }
                else if (digit == 0)
                {
                    bend = Mathf.Lerp(j == 0 ? 57f : j == 1 ? 37f : 10f, 68f - 14f * j, release);
                    spread = Mathf.Lerp(.35f - .22f * j, 1.35f - .14f * j, release);
                }
                else
                {
                    float closeAngle = j == 0 ? 9f : j == 1 ? 85f : 157f;
                    bend = Mathf.Lerp(closeAngle + (digit - 2f) * 2f, 4f + 13f * j + digit * 2f, release);
                    spread = (2.5f - digit) * Mathf.Lerp(.035f, .15f, release);
                }
                float curl = bend * Mathf.Deg2Rad;
                Vector3 direction = forward * Mathf.Cos(curl) - radial * Mathf.Sin(curl) + tangent * spread;
                Vector3 segment = bone.GetChild(0).position - bone.position;
                if (knob.HasValue)
                    direction = ClearKnob(bone.position - knob.Value, segment.magnitude, direction);
                bone.rotation = Quaternion.FromToRotation(segment, direction) * bone.rotation;
            }
        }
    }

    // Limit the inward angle at each joint so the next joint skims the ball.
    // The knob radius is 53 mm, with an extra 5 mm for the finger pad.
    private static Vector3 ClearKnob(Vector3 offset, float length, Vector3 direction)
    {
        const float radius = .058f;
        float distance = offset.magnitude;
        if (distance < .001f || length < .001f || distance > radius + length) return direction;
        Vector3 outward = offset / distance;
        float limit = Mathf.Clamp((radius * radius - distance * distance - length * length)
            / (2f * distance * length), -1f, 1f);
        if (Vector3.Dot(direction.normalized, outward) >= limit) return direction;
        Vector3 along = Vector3.ProjectOnPlane(direction, outward).normalized;
        return outward * limit + along * Mathf.Sqrt(1f - limit * limit);
    }
}
