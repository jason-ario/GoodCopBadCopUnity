using System.Collections.Generic;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

/// <summary>Mesh references and rest-pose landmarks. No donor prefab or live renderers are instantiated.</summary>
public sealed class XRayAnatomy : ScriptableObject
{
    [System.Serializable]
    public struct Part
    {
        public Mesh Mesh;
        public Bone Joint;
        public Bone End;
        public Matrix4x4 Model;
        public bool Organ;
        public Color Tint;
    }

    public Vector3[] Landmarks;
    public Part[] Parts;

    // Weak keys let despawned residents and temporary preview models fall out of the cache.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Animator, Fit> _fits = new();
    private readonly List<Animator> _rigs = new();
    private readonly List<XRayInternalPart> _authored = new();

    public void Collect(SuspectCharacter suspect, List<XRayCamera.Target> bones, List<XRayCamera.Target> organs)
    {
        var rot = suspect.GetComponentInChildren<RottingOrgansAnomaly>();
        var displacement = suspect.GetComponentInChildren<DisplacedOrgansAnomaly>();
        var layout = displacement != null && displacement.isActiveAndEnabled
            ? displacement.Arrangement : DisplacedOrgansAnomaly.Layout.Healthy;
        suspect.GetComponentsInChildren(false, _rigs);
        foreach (var rig in _rigs)
        {
            if (!rig.isHuman) continue;
            if (!_fits.TryGetValue(rig, out var fit) || fit.Avatar != rig.avatar || fit.Layout != layout)
            {
                _fits.Remove(rig);
                rig.GetComponentsInChildren(true, _authored);
                bool custom = false;
                foreach (var part in _authored)
                    if (part.Kind != XRayInternalPart.PartKind.Parasite) custom = true;
                _authored.Clear();
                fit = new Fit(rig, custom ? null : this, layout);
                _fits.Add(rig, fit);
            }
            bones.AddRange(fit.Bones);
            // Copy the current lesions into this scan, leaving the cached layout intact.
            foreach (var organ in fit.Organs)
            {
                var target = organ;
                if (rot != null && rot.isActiveAndEnabled) target.Lesion = rot.Lesion(target.Site);
                organs.Add(target);
            }
        }
        _rigs.Clear();
    }

    private sealed class Fit
    {
        public readonly Avatar Avatar;
        public readonly DisplacedOrgansAnomaly.Layout Layout;
        public readonly List<XRayCamera.Target> Bones = new();
        public readonly List<XRayCamera.Target> Organs = new();

        public Fit(Animator rig, XRayAnatomy source, DisplacedOrgansAnomaly.Layout layout)
        {
            Avatar = rig.avatar;
            Layout = layout;
            if (source == null) return;

            // Reconstruct the avatar's neutral pose, even if the first scan catches a gesture.
            var rest = new Dictionary<string, SkeletonBone>();
            foreach (var joint in Avatar.humanDescription.skeleton) rest[joint.name] = joint;
            var frames = new Dictionary<Transform, Matrix4x4> { [rig.transform] = Matrix4x4.identity };
            Matrix4x4 Frame(Transform t)
            {
                if (frames.TryGetValue(t, out var frame)) return frame;
                bool known = rest.TryGetValue(t.name, out var joint);
                frame = Frame(t.parent) * Matrix4x4.TRS(known ? joint.position : t.localPosition,
                    known ? joint.rotation : t.localRotation, t.localScale);
                frames[t] = frame;
                return frame;
            }

            Transform Joint(Bone id) => rig.GetBoneTransform(id);
            Vector3 At(Bone id) => Frame(Joint(id)).GetColumn(3);
            Vector3 Ref(Bone id) => source.Landmarks[(int)id];
            var neck = Joint(Bone.Neck) != null ? Bone.Neck : Bone.Head;
            var hips = At(Bone.Hips);
            var up = At(neck) - hips;
            var shoulder = At(Bone.RightUpperArm) - At(Bone.LeftUpperArm);
            var forward = Vector3.Cross(shoulder, up);
            if (forward.sqrMagnitude < 1e-12f) return;
            var facing = Quaternion.LookRotation(forward, up);
            float Ratio(Bone a, Bone b) => Vector3.Distance(At(a), At(b)) /
                Mathf.Max(0.0001f, Vector3.Distance(Ref(a), Ref(b)));
            float height = Ratio(neck, Bone.Hips);
            float width = Mathf.Clamp(Ratio(Bone.LeftUpperArm, Bone.RightUpperArm), height * .72f, height * 1.45f);
            float pelvis = Mathf.Clamp(Ratio(Bone.LeftUpperLeg, Bone.RightUpperLeg), height * .73f, height * 1.36f);
            float depth = Mathf.Sqrt(width * height);
            var chest = Joint(Bone.Chest) != null ? Bone.Chest : Bone.Spine;
            Matrix4x4 Map(Vector3 origin, Vector3 reference, Quaternion rotation, Vector3 scale) =>
                Matrix4x4.TRS(origin, rotation, scale) * Matrix4x4.Translate(-reference);

            foreach (var original in source.Parts)
            {
                if (original.Mesh == null) continue;
                var part = original;
                if (part.Organ && layout != DisplacedOrgansAnomaly.Layout.Healthy)
                    DisplacedOrgansAnomaly.Reposition(layout, ref part, Ref(Bone.Hips));
                Bone id = part.Joint;
                // Some low-detail avatars have a palm but no finger chains.
                if (Joint(id) == null)
                {
                    if (id >= Bone.LeftThumbProximal && id <= Bone.RightLittleDistal)
                        id = id < Bone.RightThumbProximal ? Bone.LeftHand : Bone.RightHand;
                    else if (id == Bone.LeftToes || id == Bone.RightToes)
                        id = id == Bone.LeftToes ? Bone.LeftFoot : Bone.RightFoot;
                    else id = chest;
                }

                Matrix4x4 map;
                if (id == Bone.Hips || id == Bone.Spine || id == Bone.Chest || id == Bone.UpperChest || id == Bone.Neck)
                {
                    float breadth = id == Bone.Hips ? pelvis : width;
                    map = Map(hips, Ref(Bone.Hips), facing, new Vector3(breadth, height, depth));
                }
                else if (id == Bone.Head)
                {
                    float skull = Mathf.Clamp(Ratio(Bone.Head, Bone.Hips), height * .88f, height * 1.15f);
                    map = Map(At(id), Ref(id), facing, Vector3.one * skull);
                }
                else
                {
                    var rotation = facing;
                    float radius = depth;
                    Matrix4x4 stretch = Matrix4x4.identity;
                    if (part.End != Bone.LastBone && id == part.Joint && Joint(part.End) != null)
                    {
                        Vector3 axis = Ref(part.End) - Ref(id);
                        Vector3 actual = At(part.End) - At(id);
                        if (axis.sqrMagnitude > 1e-8f && actual.sqrMagnitude > 1e-8f)
                        {
                            float length = actual.magnitude / axis.magnitude;
                            radius = Mathf.Clamp(length, depth * .73f, depth * 1.12f);
                            rotation = Quaternion.FromToRotation(facing * axis, actual) * facing;
                            var align = Quaternion.FromToRotation(Vector3.up, axis);
                            stretch = Matrix4x4.Rotate(align) * Matrix4x4.Scale(new Vector3(1, length / radius, 1))
                                * Matrix4x4.Rotate(Quaternion.Inverse(align));
                        }
                    }
                    map = Matrix4x4.TRS(At(id), rotation, Vector3.one * radius) * stretch * Matrix4x4.Translate(-Ref(id));
                }
                var joint = Joint(id);
                var target = new XRayCamera.Target
                {
                    Joint = joint, Mesh = part.Mesh, Local = Frame(joint).inverse * map * part.Model,
                    Color = part.Tint, SubMeshCount = part.Mesh.subMeshCount
                };
                // Resolve the imported mesh names only once per rig.
                if (part.Organ)
                {
                    target.Site = part.Mesh.name switch
                    {
                        "l_lung" => RottingOrgansAnomaly.Site.LeftLung,
                        "r_lung" => RottingOrgansAnomaly.Site.RightLung,
                        "heart" => RottingOrgansAnomaly.Site.Heart,
                        "liver" => RottingOrgansAnomaly.Site.Liver,
                        "small_intestine001" => RottingOrgansAnomaly.Site.Bowel,
                        _ => RottingOrgansAnomaly.Site.None
                    };
                }
                (part.Organ ? Organs : Bones).Add(target);
            }
        }
    }
}
