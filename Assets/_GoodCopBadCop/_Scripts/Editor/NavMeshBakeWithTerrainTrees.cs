using System.Collections.Generic;
using GoodCopBadCop.EnvironmentSystem;
using Unity.AI.Navigation;
using Unity.AI.Navigation.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Bakes every active NavMeshSurface in the loaded scenes with terrain tree trunks carved out.
///
/// <see cref="TerrainTreeColliderStreamer"/> turns off the TerrainCollider's "Enable Tree Colliders"
/// and streams proxy colliders at runtime instead. The bake then collects the terrain as a single
/// heightfield source with no trees, so a plain "Bake" button press bakes straight through every
/// trunk and agents path into trees. (Re-enabling the flag just for the bake doesn't help; the
/// collector still ignores the trees.) This tool spawns temporary proxy colliders for every tree
/// inside the surfaces' volumes, starts the bake (sources are collected synchronously inside
/// NavMeshSurface.UpdateNavMesh; only the voxel build is async), then destroys them.
/// </summary>
public static class NavMeshBakeWithTerrainTrees
{
    [MenuItem("Tools/NavMesh/Bake All Surfaces (With Terrain Trees)")]
    public static void BakeAll()
    {
        var surfaces = new List<Object>();
        Bounds bakeBounds = default;
        foreach (NavMeshSurface surface in NavMeshSurface.activeSurfaces)
        {
            if (surface == null || EditorUtility.IsPersistent(surface))
                continue;

            Bounds worldBounds = GetWorldBounds(surface);
            if (surfaces.Count == 0) bakeBounds = worldBounds;
            else bakeBounds.Encapsulate(worldBounds);
            surfaces.Add(surface);
        }

        if (surfaces.Count == 0)
        {
            Debug.LogWarning("[NavMeshBakeWithTerrainTrees] No active NavMeshSurface found in the loaded scenes.");
            return;
        }

        var tempRoots = new List<GameObject>();
        int treeColliders = 0;
        try
        {
            foreach (TerrainTreeColliderStreamer streamer in
                     Object.FindObjectsByType<TerrainTreeColliderStreamer>(FindObjectsInactive.Exclude))
            {
                GameObject root = streamer.CreateBakeColliders(bakeBounds);
                if (root == null) continue;
                tempRoots.Add(root);
                treeColliders += root.transform.childCount;
            }

            Physics.SyncTransforms();
            GameObject waterRoot = CreateWaterBlockers(bakeBounds, out int waterBlockers);
            if (waterRoot != null) tempRoots.Add(waterRoot);
            NavMeshAssetManager.instance.StartBakingSurfaces(surfaces.ToArray());
            Debug.Log($"[NavMeshBakeWithTerrainTrees] {waterBlockers} visible water area(s) marked Not Walkable.");
        }
        finally
        {
            foreach (GameObject root in tempRoots)
            {
                if (root != null) Object.DestroyImmediate(root);
            }
        }

        Debug.Log($"[NavMeshBakeWithTerrainTrees] Baking {surfaces.Count} surface(s) with {treeColliders} " +
                  "temporary tree colliders. Save the scene once baking finishes.");
    }

    /// <summary>
    /// Grows every Volume-mode NavMeshSurface in the loaded scenes so its box covers every active
    /// Terrain (plus its previous box), with headroom for buildings, then re-bakes them with
    /// tree trunks carved out. The new bake replaces the surface's existing NavMesh data asset.
    /// </summary>
    [MenuItem("Tools/NavMesh/Fit Surfaces To Whole Environment And Bake")]
    public static void FitToEnvironmentAndBake()
    {
        int fitted = FitSurfacesToEnvironment();
        if (fitted == 0)
        {
            Debug.LogWarning("[NavMeshBakeWithTerrainTrees] No Volume NavMeshSurface could be fitted (no surface or no terrain).");
            return;
        }
        BakeAll();
    }

    private const float VolumeHeadroom = 25f;
    private const float VolumeFloorMargin = 5f;
    private const float VolumeHorizontalMargin = 2f;

    /// <summary>Resizes Volume surfaces to the union of all terrains. Returns how many were changed.</summary>
    public static int FitSurfacesToEnvironment()
    {
        bool haveTerrain = false;
        Bounds env = default;
        foreach (Terrain terrain in Terrain.activeTerrains)
        {
            if (terrain == null || terrain.terrainData == null) continue;
            Vector3 origin = terrain.GetPosition();
            var tb = new Bounds(origin + terrain.terrainData.size * 0.5f, terrain.terrainData.size);
            if (!haveTerrain) env = tb; else env.Encapsulate(tb);
            haveTerrain = true;
        }
        if (!haveTerrain) return 0;

        int fitted = 0;
        foreach (NavMeshSurface surface in NavMeshSurface.activeSurfaces)
        {
            if (surface == null || EditorUtility.IsPersistent(surface) || surface.collectObjects != CollectObjects.Volume)
                continue;

            Bounds target = env;
            target.Encapsulate(GetWorldBounds(surface));
            target.min -= new Vector3(VolumeHorizontalMargin, VolumeFloorMargin, VolumeHorizontalMargin);
            target.max += new Vector3(VolumeHorizontalMargin, VolumeHeadroom, VolumeHorizontalMargin);

            // Express the world box in the surface's local frame (position + rotation; surfaces ignore scale).
            Transform t = surface.transform;
            Matrix4x4 toLocal = Matrix4x4.TRS(t.position, t.rotation, Vector3.one).inverse;
            var local = new Bounds(toLocal.MultiplyPoint3x4(target.center), Vector3.zero);
            Vector3 e = target.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                local.Encapsulate(toLocal.MultiplyPoint3x4(target.center + corner));
            }

            Undo.RecordObject(surface, "Fit NavMeshSurface To Environment");
            surface.center = local.center;
            surface.size = local.size;
            EditorUtility.SetDirty(surface);
            fitted++;

            Debug.Log($"[NavMeshBakeWithTerrainTrees] '{surface.name}' volume fitted to {target.size} m around {target.center}.", surface);
        }
        return fitted;
    }

    // ── Water ────────────────────────────────────────────────────────────────

    private const float WaterMinSurfaceSize = 2f;   // ignore bottles, drips and small decals
    private const float WaterTopMargin = 0.3f;      // catch banks right at the waterline
    private const float WaterDefaultDepth = 10f;    // used when no water volume describes the depth

    /// <summary>
    /// Creates temporary Not Walkable <see cref="NavMeshModifierVolume"/>s over every VISIBLE water area
    /// inside <paramref name="bakeBounds"/>, so the bake routes around rivers and pools instead of
    /// along their beds. A water area counts as visible when an active MeshRenderer with a water
    /// material/shader (name contains "water") at least <see cref="WaterMinSurfaceSize"/> m wide covers it.
    /// <list type="bullet">
    /// <item>Each such surface is blocked from its top down to the bottom of the water volume beneath it
    /// (or <see cref="WaterDefaultDepth"/> m), so bridges and decks above the surface stay walkable.</item>
    /// <item>Water boxes of a <see cref="WaterVolume"/> / <see cref="UnderwaterZone"/> are also blocked
    /// (as oriented boxes) when a visible water surface overlaps them. Invisible volumes are ignored.</item>
    /// </list>
    /// Returns the root to destroy after the bake starts (null if nothing was found).
    /// </summary>
    private static GameObject CreateWaterBlockers(Bounds bakeBounds, out int count)
    {
        count = 0;
        int notWalkable = NavMesh.GetAreaFromName("Not Walkable");
        if (notWalkable < 0) notWalkable = 1;

        // Visible water surfaces.
        var surfaces = new List<Bounds>();
        foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (!r.enabled || EditorUtility.IsPersistent(r)) continue;
            if (r.GetComponentInParent<ParticleSystem>() != null) continue;
            if (!HasWaterMaterial(r)) continue;

            Bounds b = r.bounds;
            if (b.size.x < WaterMinSurfaceSize || b.size.z < WaterMinSurfaceSize) continue;
            if (!Overlaps2D(b, bakeBounds)) continue;
            surfaces.Add(b);
        }

        // Water volume pieces (oriented boxes as localToWorld matrices of a unit cube).
        var volumes = new List<Matrix4x4>();
        foreach (WaterVolumeBox box in Object.FindObjectsByType<WaterVolumeBox>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (box.isActiveAndEnabled && box.Mode == WaterVolumeBox.BoxMode.Water)
                volumes.Add(box.transform.localToWorldMatrix);
        }
        foreach (UnderwaterZone zone in Object.FindObjectsByType<UnderwaterZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (!zone.isActiveAndEnabled || zone.GetComponentInChildren<WaterVolumeBox>() != null) continue;
            BoxCollider col = zone.GetComponent<BoxCollider>();
            if (col == null) continue;
            volumes.Add(zone.transform.localToWorldMatrix * Matrix4x4.TRS(col.center, Quaternion.identity, col.size));
        }

        if (surfaces.Count == 0) return null;

        var root = new GameObject("Water NavMesh Blockers (temp)") { hideFlags = HideFlags.DontSave };

        foreach (Bounds s in surfaces)
        {
            float bottom = s.max.y - WaterDefaultDepth;
            foreach (Matrix4x4 v in volumes)
            {
                Bounds vb = UnitCubeWorldBounds(v);
                if (Overlaps2D(vb, s)) bottom = Mathf.Min(bottom, vb.min.y);
            }

            float top = s.max.y + WaterTopMargin;
            var go = new GameObject("WaterSurfaceBlocker") { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(root.transform, false);
            go.transform.position = new Vector3(s.center.x, (top + bottom) * 0.5f, s.center.z);
            NavMeshModifierVolume mv = go.AddComponent<NavMeshModifierVolume>();
            mv.center = Vector3.zero;
            mv.size = new Vector3(s.size.x, top - bottom, s.size.z);
            mv.area = notWalkable;
            count++;
        }

        foreach (Matrix4x4 v in volumes)
        {
            Bounds vb = UnitCubeWorldBounds(v);
            bool visible = false;
            foreach (Bounds s in surfaces)
                if (Overlaps2D(vb, s)) { visible = true; break; }
            if (!visible) continue;

            var go = new GameObject("WaterVolumeBlocker") { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(root.transform, false);
            go.transform.SetPositionAndRotation(v.GetColumn(3), v.rotation);
            NavMeshModifierVolume mv = go.AddComponent<NavMeshModifierVolume>();
            Vector3 size = v.lossyScale;
            mv.center = new Vector3(0f, WaterTopMargin * 0.5f, 0f);
            mv.size = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y) + WaterTopMargin, Mathf.Abs(size.z));
            mv.area = notWalkable;
            count++;
        }

        return root;
    }

    private static bool HasWaterMaterial(Renderer r)
    {
        foreach (Material m in r.sharedMaterials)
        {
            if (m == null) continue;
            if (m.name.IndexOf("water", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (m.shader != null && m.shader.name.IndexOf("water", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    private static bool Overlaps2D(Bounds a, Bounds b) =>
        a.min.x <= b.max.x && a.max.x >= b.min.x && a.min.z <= b.max.z && a.max.z >= b.min.z;

    private static Bounds UnitCubeWorldBounds(Matrix4x4 m)
    {
        var b = new Bounds(m.MultiplyPoint3x4(Vector3.zero), Vector3.zero);
        for (int i = 0; i < 8; i++)
            b.Encapsulate(m.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f)));
        return b;
    }

    /// <summary>
    /// World-space bounds the surface collects from. Volume surfaces use their box; others fall back
    /// to infinite bounds so every tree is included.
    /// </summary>
    private static Bounds GetWorldBounds(NavMeshSurface surface)
    {
        if (surface.collectObjects != CollectObjects.Volume)
            return new Bounds(Vector3.zero, Vector3.one * float.MaxValue);

        Matrix4x4 m = Matrix4x4.TRS(surface.transform.position, surface.transform.rotation, Vector3.one);
        Vector3 c = surface.center;
        Vector3 e = surface.size * 0.5f;
        var bounds = new Bounds(m.MultiplyPoint3x4(c), Vector3.zero);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
            bounds.Encapsulate(m.MultiplyPoint3x4(c + corner));
        }
        return bounds;
    }
}
