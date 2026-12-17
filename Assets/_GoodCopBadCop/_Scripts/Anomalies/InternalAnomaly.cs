using UnityEngine;

/// <summary>
/// Base class for internal physical anomalies — things happening inside the body
/// (parasites, internal growths, foreign objects). The X-ray machine is the tool for this
/// category. Maps to the "Internal" exam notebook checklist (<see cref="AnomalyCategory.Internal"/>).
/// Attach to a suspect and add it to <see cref="AnomalyController"/>'s Internal pool.
/// </summary>
public class InternalAnomaly : Anomaly
{
}

/// <summary>Scan-only shapes anchored to the active suspect rig, in torso-relative units.</summary>
public abstract class TorsoScanAnomaly : InternalAnomaly
{
    private Transform _group;
    protected abstract float Height { get; }
    protected abstract void Build();

    public override void ActivateAnomaly()
    {
        InitializeDisabled();
        var suspect = GetComponentInParent<SuspectCharacter>(true);
        var root = suspect != null ? suspect.transform : transform.root;
        foreach (var rig in root.GetComponentsInChildren<Animator>())
        {
            if (!rig.isActiveAndEnabled || !rig.isHuman) continue;
            var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
            var neck = rig.GetBoneTransform(HumanBodyBones.Neck) ?? rig.GetBoneTransform(HumanBodyBones.Head);
            if (hips == null || neck == null) continue;
            Vector3 trunk = neck.position - hips.position;
            Vector3 forward = Vector3.ProjectOnPlane(rig.transform.forward, trunk);
            if (trunk.sqrMagnitude < 0.001f || forward.sqrMagnitude < 0.001f) continue;

            var anchor = rig.GetBoneTransform(Height > 0.5f ? HumanBodyBones.Chest : HumanBodyBones.Spine);
            _group = new GameObject(GetType().Name + " (X-ray)").transform;
            _group.SetPositionAndRotation(hips.position + trunk * Height, Quaternion.LookRotation(forward, trunk));
            _group.localScale = Vector3.one * trunk.magnitude;
            _group.SetParent(anchor != null ? anchor : hips, true);
            Build();
            return;
        }
        Debug.LogWarning($"[{GetType().Name}] Missing active humanoid torso.", this);
    }

    protected void AddPart(Vector3 position, Vector3 size, float angle, Color tint)
    {
        var part = new GameObject("Scan detail");
        part.layer = Mathf.Max(0, LayerMask.NameToLayer(XRayCamera.SkeletonLayer));
        part.transform.SetParent(_group, false);
        part.transform.SetLocalPositionAndRotation(position, Quaternion.Euler(0, 0, angle));
        part.transform.localScale = size;
        part.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
        var renderer = part.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = System.Array.Empty<Material>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.allowOcclusionWhenDynamic = false;
        part.AddComponent<XRayInternalPart>().Configure(XRayInternalPart.PartKind.Parasite, tint);
    }

    public override void DeactivateAnomaly() => InitializeDisabled();

    public override void InitializeDisabled()
    {
        if (_group == null) return;
        _group.gameObject.SetActive(false);
        if (Application.isPlaying) Destroy(_group.gameObject);
        else DestroyImmediate(_group.gameObject);
        _group = null;
    }

    private void OnDisable() => InitializeDisabled();
}
