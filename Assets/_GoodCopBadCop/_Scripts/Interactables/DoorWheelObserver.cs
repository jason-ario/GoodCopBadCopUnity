using System.Collections.Generic;
using UnityEngine;

/// <summary>Poses the remote avatar only. The player root, controller and inventory stay authoritative.</summary>
internal sealed class DoorWheelObserver
{
    private DoorWheelNetworkSync _wheel;
    private Vector3 _left, _right;
    private PickableObject _hidden;
    private readonly List<Renderer> _renderers = new();

    public void Clear()
    {
        _wheel = null;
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
        Quaternion facing = Quaternion.LookRotation(-outwards, Vector3.up);
        Vector3 side = facing * Vector3.right;
        bool outside = wheel.forward.y > 0f;
        if (_wheel != sync)
        {
            _wheel = sync;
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
        Vector3 lean = hub + outwards * .52f + Vector3.up * (outside ? .32f : .09f);
        spine.rotation = Quaternion.FromToRotation(shoulders - spine.position, lean - spine.position) * spine.rotation;
        Vector3 look = (hub - head.position).normalized;
        head.rotation = Quaternion.LookRotation(look, Vector3.up);

        Leg(false, _left, leftBoot);
        Leg(true, _right, rightBoot);
        DoorWheelGrip.PoseHands(rig, wheel, sync.Hands, sync.Reach, false);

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
