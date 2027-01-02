using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Base class for all mutation anomalies (e.g. blue veins, tumors, tentacles).
/// Attach to a suspect to mark them as carrying a mutation anomaly.
/// </summary>
public class PhysicalAnomaly : Anomaly
{
    // A variant can inherit the component without inheriting a compatible face or skeleton.
    public virtual bool IsConfigured => true;

    protected static bool HasMask(Renderer target, string property)
    {
        if (!target) return false;
        foreach (var material in target.sharedMaterials)
            if (HasMask(material, property)) return true;
        return false;
    }

    private static bool HasMask(Material material, string property)
        => material && material.HasProperty(property) && material.GetTexture(property);

    public static IEnumerable<Material> MaskedSlots(Material[] slots, string property)
    {
        foreach (var material in slots)
            if (HasMask(material, property)) yield return material;
    }

    // A single mesh can use different materials for the body and the face.
    // Use instances for keywords so changing one suspect never changes another.
    protected static Material[] MaskedInstances(string property, params Renderer[] targets)
    {
        var result = new List<Material>();
        foreach (var target in targets)
        {
            if (!HasMask(target, property)) continue;
            result.AddRange(MaskedSlots(target.materials, property));
        }
        return result.ToArray();
    }

    protected static bool HasAttachments(GameObject[] parts, Transform[] bones)
    {
        if (parts == null || parts.Length == 0 || bones == null || parts.Length != bones.Length)
            return false;
        for (int i = 0; i < parts.Length; i++)
            if (!parts[i] || !bones[i]) return false;
        return true;
    }
}
