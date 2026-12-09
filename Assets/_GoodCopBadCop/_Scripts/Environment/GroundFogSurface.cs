using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Marks non-terrain walkable ground (ramps, platforms, concrete pads, roads) so the ground fog sits on top of it.
/// <see cref="GroundFogInteractionMap"/> renders the BoxColliders and MeshColliders on this object and its children
/// top-down into the fog's ground height map (highest surface wins, merged with terrain).
/// Only mark actual ground: anything marked gets fog on its top surface.
/// </summary>
public class GroundFogSurface : MonoBehaviour
{
    public static readonly List<GroundFogSurface> Active = new List<GroundFogSurface>();

    /// <summary>Bumped whenever a surface is added/removed/refreshed, so the height map re-composites.</summary>
    public static int Version { get; private set; }

    [Tooltip("Include colliders on child objects.")]
    [SerializeField] private bool includeChildren = true;

    private readonly List<Collider> _colliders = new List<Collider>();

    public IReadOnlyList<Collider> Colliders => _colliders;

    private void OnEnable()
    {
        Refresh();
        if (!Active.Contains(this)) Active.Add(this);
        Version++;
    }

    private void OnDisable()
    {
        Active.Remove(this);
        Version++;
    }

    /// <summary>Re-collects colliders and forces a height map rebuild. Call after moving or changing the surface at runtime.</summary>
    public void Refresh()
    {
        _colliders.Clear();
        if (includeChildren) GetComponentsInChildren(false, _colliders);
        else GetComponents(_colliders);
        _colliders.RemoveAll(c => c == null || c.isTrigger || !(c is BoxCollider || c is MeshCollider));
        Version++;
    }
}
