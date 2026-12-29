using System.Collections.Generic;
using UnityEngine;

/// <summary>Poses the remote avatar only. The player root, controller and inventory stay authoritative.</summary>
internal sealed class DoorWheelObserver
{
    private Component _station;
    private Vector3 _left, _right;
    private PickableObject _hidden;
    private readonly List<Renderer> _renderers = new();

    public void Clear()
    {
        _station = null;
        if (_renderers.Count != 0 || _hidden) HideItem(null);
    }

    private void HideItem(PickableObject item)
    {
        if (ReferenceEquals(item, _hidden)) return;
        foreach (var r in _renderers)
            if (r) r.forceRenderingOff = false;
        _renderers.Clear();
        _hidden = item;
        if (!item) return;
        foreach (var r in item.GetComponentsInChildren<Renderer>(true))
        {
            if (r.forceRenderingOff) continue;
            r.forceRenderingOff = true;
            _renderers.Add(r);
        }
    }

    public void Apply(Animator rig, DoorWheelNetworkSync sync, PickableObject item,
        Quaternion leftBoot, Quaternion rightBoot)
    {
        HideItem(item);
        Transform wheel = sync.Wheel;
        Vector3 hub = wheel.position + wheel.forward * .376f;
        Vector3 outwards = Vector3.ProjectOnPlane(wheel.forward, Vector3.up).normalized;
        Stand(rig, sync, hub, outwards, wheel.forward.y > 0f, leftBoot, rightBoot);
        DoorWheelGrip.PoseHands(rig, wheel, sync.Hands, sync.Reach, false);
    }

    public void Apply(Animator rig, TimecardLeverView view, PickableObject item,
        Quaternion leftBoot, Quaternion rightBoot)
    {
        HideItem(item);
        // Step in to reach the low end of the crank without folding at the waist.
        Vector3 forward = view.transform.forward;
        Stand(rig, view, view.Hub + forward * .12f, -forward, false, leftBoot, rightBoot);
        RelaxArm(rig, false, view.transform.right, forward, view.Pull, 1f);
        view.PoseHands(rig, observer: true);
    }

    internal static void RelaxArm(Animator rig, bool right, Vector3 side, Vector3 forward, float pull, float weight)
    {
        var upper = rig.GetBoneTransform(right ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm);
        var elbow = rig.GetBoneTransform(right ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm);
        var hand = rig.GetBoneTransform(right ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
        var index = rig.GetBoneTransform(right ? HumanBodyBones.RightIndexProximal : HumanBodyBones.LeftIndexProximal);
        var little = rig.GetBoneTransform(right ? HumanBodyBones.RightLittleProximal : HumanBodyBones.LeftLittleProximal);
        if (!upper || !elbow || !hand || !index || !little) return;
        Vector3 inward = right ? -side : side;
        Quaternion initial = hand.rotation;

        // A soft elbow, with just enough clearance to keep the cuff off the coat.
        float length = Vector3.Distance(upper.position, elbow.position) + Vector3.Distance(elbow.position, hand.position);
        Vector3 wrist = upper.position + Vector3.down * (.965f * length)
            - inward * .145f + forward * (.105f - .045f * pull);
        Vector3 pole = upper.position - forward * .35f - inward * .15f;
        PlayerAnimationController.SolveTwoBoneIK(upper, elbow, hand, wrist, pole, weight);

        Vector3 palm = (index.position + little.position) * .5f - hand.position;
        Quaternion bind = Quaternion.LookRotation(palm, index.position - little.position);
        Quaternion relaxed = Quaternion.LookRotation(Vector3.down + forward * .16f, forward) *
            Quaternion.Inverse(bind) * hand.rotation;
        hand.rotation = Quaternion.Slerp(initial, relaxed, weight);
        // Let the fingers rest progressively more curled toward the little finger.
        int first = (int)(right ? HumanBodyBones.RightThumbProximal : HumanBodyBones.LeftThumbProximal);
        for (int digit = 0; digit < 5; digit++)
        for (int joint = 0; joint < 3; joint++)
        {
            var bone = rig.GetBoneTransform((HumanBodyBones)(first + digit * 3 + joint));
            if (!bone || bone.childCount == 0) continue;
            float curl = (digit * 3f + joint * 16f) * Mathf.Deg2Rad;
            Vector3 direction = digit == 0
                ? Vector3.down + forward * (.85f - joint * .3f) + inward * .35f
                : Vector3.down * Mathf.Cos(curl) + inward * Mathf.Sin(curl) + forward * (.18f - digit * .045f);
            Quaternion delta = Quaternion.FromToRotation(bone.GetChild(0).position - bone.position, direction);
            bone.rotation = Quaternion.Slerp(Quaternion.identity, delta, weight) * bone.rotation;
        }
    }

    private void Stand(Animator rig, Component station, Vector3 hub, Vector3 outwards,
        bool outside, Quaternion leftBoot, Quaternion rightBoot)
    {
        Quaternion facing = Quaternion.LookRotation(-outwards, Vector3.up);
        Vector3 side = facing * Vector3.right;
        if (_station != station)
        {
            _station = station;
            // Plant once, with the feet staggered along the bunker ramp.
            _left = Plant(hub + outwards * (outside ? 1.22f : .80f) - side * .30f, rig.transform.position.y);
            _right = Plant(hub + outwards * (outside ? 1.34f : .92f) + side * .30f, rig.transform.position.y);
        }

        var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        var spine = rig.GetBoneTransform(HumanBodyBones.Spine);
        var head = rig.GetBoneTransform(HumanBodyBones.Head);
        var l = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var r = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
        // Lower into a squat for the low, outside face. Inside, the player stands
        // on the ramp and reaches toward the same tilted wheel.
        float floor = (_left.y + _right.y) * .5f - .11f;
        float height = Mathf.Clamp(hub.y - floor - .16f, .72f, 1.59f);
        Vector3 pelvis = hub + outwards * (outside ? 1.02f : .82f);
        pelvis.y = floor + height;
        hips.SetPositionAndRotation(pelvis, facing * Quaternion.Inverse(rig.transform.rotation) * hips.rotation);
        Vector3 shoulders = (l.position + r.position) * .5f;
        if (station is TimecardLeverView clock)
        {
            // Follow the stroke mostly with the gaze. Keep the torso within 6–10 degrees of upright.
            float pull = clock.Pull;
            Vector3 upright = Vector3.up - outwards * (.10f + .08f * pull);
            spine.rotation = Quaternion.FromToRotation(shoulders - spine.position, upright) * spine.rotation;
            Vector3 gaze = -outwards + side * .17f - Vector3.up * (.48f + .2f * pull);
            head.rotation = Quaternion.LookRotation(gaze, Vector3.up);
        }
        else
        {
            Vector3 lean = hub + outwards * .52f + Vector3.up * (outside ? .32f : .09f);
            spine.rotation = Quaternion.FromToRotation(shoulders - spine.position, lean - spine.position) * spine.rotation;
            Vector3 look = (hub - head.position).normalized;
            head.rotation = Quaternion.LookRotation(look, Vector3.up);
        }

        Leg(false, _left, leftBoot);
        Leg(true, _right, rightBoot);

        void Leg(bool right, Vector3 ankle, Quaternion rest)
        {
            var thigh = rig.GetBoneTransform(right ? HumanBodyBones.RightUpperLeg : HumanBodyBones.LeftUpperLeg);
            var knee = rig.GetBoneTransform(right ? HumanBodyBones.RightLowerLeg : HumanBodyBones.LeftLowerLeg);
            var foot = rig.GetBoneTransform(right ? HumanBodyBones.RightFoot : HumanBodyBones.LeftFoot);
            Vector3 hint = thigh.position - outwards * .6f + side * (right ? .43f : -.43f);
            PlayerAnimationController.SolveTwoBoneIK(thigh, knee, foot, ankle, hint, 1f);
            foot.rotation = facing * rest;
        }
    }

    private static Vector3 Plant(Vector3 point, float fallback)
    {
        float ground = fallback;
        float nearest = float.PositiveInfinity;
        foreach (var hit in Physics.RaycastAll(point + Vector3.up * .3f, Vector3.down, 4f,
                     Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance >= nearest || hit.normal.y < .5f || hit.collider.GetComponentInParent<PlayerInstance>())
                continue;
            ground = hit.point.y;
            nearest = hit.distance;
        }
        point.y = ground + .11f;
        return point;
    }
}
