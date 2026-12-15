using UnityEngine;

/// <summary>
/// Marks a renderer as an internal part (bone, organ, or parasite) that only the X-ray machine draws.
/// Put it on the renderer's GameObject and set that object to the XRaySkeleton layer so normal
/// cameras never see it. <see cref="XRayCamera"/> collects these from nearby suspects and
/// <see cref="XRayBodyFeature"/> draws them with the current scan mode's skeleton / organ material,
/// or the camera's parasite material for <see cref="PartKind.Parasite"/> parts (visible in every mode).
/// Organs and parasites are tinted with <see cref="Color"/>.
/// Used by <see cref="XRayPlaceholderInternals"/> and internal anomalies (e.g. <see cref="SubdermalWormAnomaly"/>);
/// authored bones / organs can use it directly.
/// </summary>
[DisallowMultipleComponent]
public class XRayInternalPart : MonoBehaviour
{
    /// <summary>Append new kinds at the end — serialized as ints.</summary>
    public enum PartKind { Skeleton, Organ, Parasite }

    [SerializeField] private PartKind _kind = PartKind.Organ;

    [Tooltip("Tint in Organ mode for organs, and in every mode for parasites (ignored for skeleton parts).")]
    [SerializeField] private Color _color = Color.red;

    public PartKind Kind => _kind;
    public Color Color => _color;

    public void Configure(PartKind kind, Color color)
    {
        _kind = kind;
        _color = color;
    }
}
