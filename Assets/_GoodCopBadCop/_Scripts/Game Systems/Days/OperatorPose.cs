using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // Temporary humanoid pose, layered after locomotion until the first accepted hit.
    public sealed class OperatorPose : MonoBehaviour
    {
        private Animator _rig;
        private Vector3 _hips;
        private AnimatorCullingMode _original;

        private void OnEnable()
        {
            _rig = GetComponentInChildren<Animator>();
            if (_rig == null || !_rig.isHuman) { enabled = false; return; }
            _original = _rig.cullingMode;
            _rig.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            _hips = Bone(HumanBodyBones.Hips).localPosition;
        }

        private Transform Bone(HumanBodyBones id) => _rig.GetBoneTransform(id);

        private void LateUpdate()
        {
            var hips = Bone(HumanBodyBones.Hips);
            hips.position += transform.up * (.54f - Vector3.Dot(hips.position - transform.position, transform.up));
            Aim(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, Vector3.forward);
            Aim(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, Vector3.forward);
            Aim(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, Vector3.down);
            Aim(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, Vector3.down);
            Aim(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, new Vector3(-.56f,-.38f,1));
            Aim(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, new Vector3(.56f,-.38f,1));
            Aim(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, new Vector3(.85f,.08f,1));
            Aim(HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, new Vector3(-.85f,.1f,1));
        }

        private void Aim(HumanBodyBones from, HumanBodyBones to, Vector3 direction)
        {
            var bone = Bone(from);
            bone.rotation = Quaternion.FromToRotation(Bone(to).position - bone.position,
                transform.TransformDirection(direction)) * bone.rotation;
        }

        private void OnDisable()
        {
            if (_rig == null || !_rig.isHuman) return;
            Bone(HumanBodyBones.Hips).localPosition = _hips;
            _rig.cullingMode = _original;
        }
    }
}
