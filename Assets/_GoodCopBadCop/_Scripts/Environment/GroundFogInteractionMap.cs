using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Drives the GPU-side data the <c>GoodCopBadCop/GroundFog</c> shader reads. One per scene, client-side visual only.
///
/// 1. Interaction map (follows the camera): RG = push velocity (m/s, world XZ), B = carved amount.
///    Self-advected, decays and refills each frame; every <see cref="GroundFogInteractor"/> is stamped in.
///    Globals: <c>_GroundFogInteractionTex</c>, <c>_GroundFogInteractionParams</c>.
/// 2. Ground height map (larger area, re-composited only when the camera moves far enough):
///    world-space ground Y copied from every active Terrain's GPU heightmap, so the fog hugs uneven terrain.
///    Globals: <c>_GroundFogHeightTex</c>, <c>_GroundFogHeightParams</c>.
///
/// Fog voids come from Volumetric Fog 2's FogVoidManager globals; nothing to do here.
/// </summary>
public class GroundFogInteractionMap : MonoBehaviour
{
    private const int MaxInteractors = 16;
    private const float NoGroundHeight = -60000f;
    private const float TerrainMaxHeightNorm = 32766f / 65535f;

    private static readonly int InteractionTexId = Shader.PropertyToID("_GroundFogInteractionTex");
    private static readonly int InteractionParamsId = Shader.PropertyToID("_GroundFogInteractionParams");
    private static readonly int HeightTexId = Shader.PropertyToID("_GroundFogHeightTex");
    private static readonly int HeightParamsId = Shader.PropertyToID("_GroundFogHeightParams");
    private static readonly int PrevTexId = Shader.PropertyToID("_PrevTex");
    private static readonly int CenterId = Shader.PropertyToID("_MapCenter");
    private static readonly int SimParamsId = Shader.PropertyToID("_SimParams");
    private static readonly int SimParams2Id = Shader.PropertyToID("_SimParams2");
    private static readonly int InteractorCountId = Shader.PropertyToID("_InteractorCount");
    private static readonly int InteractorsId = Shader.PropertyToID("_Interactors");
    private static readonly int InteractorVelId = Shader.PropertyToID("_InteractorVel");
    private static readonly int TerrainHeightmapId = Shader.PropertyToID("_TerrainHeightmap");
    private static readonly int TerrainParamsId = Shader.PropertyToID("_TerrainParams");
    private static readonly int TerrainParams2Id = Shader.PropertyToID("_TerrainParams2");
    private static readonly int HeightMapCenterId = Shader.PropertyToID("_HeightMapCenter");

    [Header("Map")]
    [Tooltip("Simulation shader (GoodCopBadCop/Hidden/GroundFogInteraction).")]
    [SerializeField] private Shader simulationShader;

    [Tooltip("Follow target. Falls back to Camera.main, then the first registered interactor.")]
    [SerializeField] private Transform followTarget;

    [Tooltip("World size (m) of the square interaction area simulated around the target.")]
    [SerializeField] private float worldSize = 40f;

    [SerializeField] private int resolution = 256;

    [Header("Simulation")]
    [Tooltip("How quickly push velocity dies out (per second).")]
    [SerializeField] private float velocityDecay = 1.6f;

    [Tooltip("How quickly carved fog fills back in (per second).")]
    [SerializeField] private float refillRate = 0.35f;

    [Tooltip("How strongly the field swirls along its own velocity.")]
    [SerializeField] private float advection = 1f;

    [Tooltip("How strongly fog is shoved outward from the interactor (vs along its motion).")]
    [SerializeField] private float outwardPush = 0.7f;

    [Tooltip("Max stored velocity magnitude (m/s).")]
    [SerializeField] private float maxVelocity = 8f;

    [Header("Terrain Following")]
    [Tooltip("Make the fog hug active Terrains instead of the fog box's bottom face.")]
    [SerializeField] private bool followTerrain = true;

    [Tooltip("World size (m) of the ground height area around the target. Beyond it the fog falls back to the box bottom.")]
    [SerializeField] private float heightWorldSize = 160f;

    [SerializeField] private int heightResolution = 512;

    [Tooltip("Re-composite the height map when the target moves this fraction of the height area.")]
    [Range(0.05f, 0.5f)]
    [SerializeField] private float heightRecenterFraction = 0.125f;

    [Tooltip("Also re-composite every N seconds (picks up terrain edits). 0 = only on recenter.")]
    [SerializeField] private float heightRefreshInterval = 0f;

    [Header("Debug")]
    [Tooltip("Draws the interaction map (red/green = push, blue = carved) and interactor count in the top-left corner.")]
    [SerializeField] private bool showDebug = false;

    private Material _simMaterial;
    private CommandBuffer _cmd;
    private MaterialPropertyBlock _terrainBlock;
    private RenderTexture _rtA;
    private RenderTexture _rtB;
    private RenderTexture _heightRT;
    private Vector3 _prevCenter;
    private bool _hasPrev;
    private Vector2 _heightCenter;
    private bool _heightValid;
    private int _lastTerrainCount = -1;
    private int _lastSurfaceVersion = -1;
    private MaterialPropertyBlock _surfaceBlock;
    private static Mesh _unitCube;
    private float _nextHeightRefresh;
    private int _debugInteractorCount;
    private readonly Vector4[] _interactors = new Vector4[MaxInteractors];
    private readonly Vector4[] _interactorVel = new Vector4[MaxInteractors];

    private void OnEnable()
    {
        if (simulationShader == null) simulationShader = Shader.Find("GoodCopBadCop/Hidden/GroundFogInteraction");
        if (simulationShader == null)
        {
            Debug.LogError("[GroundFogInteractionMap] Simulation shader missing.", this);
            enabled = false;
            return;
        }

        _simMaterial = new Material(simulationShader) { hideFlags = HideFlags.HideAndDontSave };
        _cmd = new CommandBuffer { name = "GroundFogInteraction" };
        _terrainBlock = new MaterialPropertyBlock();
        _rtA = CreateRT(resolution, RenderTextureFormat.ARGBHalf, "GroundFogInteraction", Color.clear);
        _rtB = CreateRT(resolution, RenderTextureFormat.ARGBHalf, "GroundFogInteraction", Color.clear);
        _hasPrev = false;
        _heightValid = false;
        Shader.SetGlobalTexture(InteractionTexId, _rtA);
        Shader.SetGlobalVector(HeightParamsId, Vector4.zero);
    }

    private void OnDisable()
    {
        ReleaseRT(ref _rtA);
        ReleaseRT(ref _rtB);
        ReleaseRT(ref _heightRT);
        if (_simMaterial != null) Destroy(_simMaterial);
        _cmd?.Release();
        _cmd = null;
        Shader.SetGlobalTexture(InteractionTexId, Texture2D.blackTexture);
        Shader.SetGlobalVector(InteractionParamsId, Vector4.zero);
        Shader.SetGlobalVector(HeightParamsId, Vector4.zero);
    }

    private static RenderTexture CreateRT(int size, RenderTextureFormat format, string rtName, Color clear)
    {
        var rt = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
        {
            name = rtName,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            useMipMap = false
        };
        rt.Create();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        GL.Clear(false, true, clear);
        RenderTexture.active = prev;
        return rt;
    }

    private static void ReleaseRT(ref RenderTexture rt)
    {
        if (rt == null) return;
        rt.Release();
        Destroy(rt);
        rt = null;
    }

    private void Update()
    {
        Transform target = ResolveFollowTarget();
        if (target == null) return;

        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        if (dt <= 0f) return;

        Vector3 tp = target.position;

        if (followTerrain) UpdateHeightMap(tp);
        else if (_heightValid) { _heightValid = false; Shader.SetGlobalVector(HeightParamsId, Vector4.zero); }

        SimulateInteraction(tp, dt);
    }

    // ── Interaction ──────────────────────────────────────────────────────

    private void SimulateInteraction(Vector3 tp, float dt)
    {
        // Snap center to texel grid to avoid shimmering as the map scrolls.
        float texel = worldSize / resolution;
        Vector3 center = new Vector3(Mathf.Round(tp.x / texel) * texel, tp.y, Mathf.Round(tp.z / texel) * texel);
        if (!_hasPrev) { _prevCenter = center; _hasPrev = true; }

        int count = 0;
        var list = GroundFogInteractor.Active;
        for (int i = 0; i < list.Count && count < MaxInteractors; i++)
        {
            GroundFogInteractor it = list[i];
            if (it == null) continue;
            Vector3 p = it.transform.position;
            if (it.MaxHeightAboveGround > 0f && p.y - GetGroundHeight(p, tp.y) > it.MaxHeightAboveGround && !IsStandingOnSurface(p, it.MaxHeightAboveGround)) continue;
            float half = worldSize * 0.5f + it.Radius;
            if (Mathf.Abs(p.x - center.x) > half || Mathf.Abs(p.z - center.z) > half) continue;
            Vector3 v = it.Velocity;
            _interactors[count] = new Vector4(p.x, p.z, it.Radius, it.Strength);
            _interactorVel[count] = new Vector4(v.x, v.z, 0f, 0f);
            count++;
        }

        _simMaterial.SetTexture(PrevTexId, _rtA);
        _simMaterial.SetVector(CenterId, new Vector4(center.x, center.z, _prevCenter.x, _prevCenter.z));
        _simMaterial.SetVector(SimParamsId, new Vector4(worldSize, dt, velocityDecay, refillRate));
        _simMaterial.SetVector(SimParams2Id, new Vector4(advection, outwardPush, maxVelocity, 1f / resolution));
        _simMaterial.SetInt(InteractorCountId, count);
        _simMaterial.SetVectorArray(InteractorsId, _interactors);
        _simMaterial.SetVectorArray(InteractorVelId, _interactorVel);

        // Fullscreen procedural triangle; avoids Graphics.Blit's reliance on legacy camera matrices under URP.
        _cmd.Clear();
        _cmd.SetRenderTarget(_rtB);
        _cmd.DrawProcedural(Matrix4x4.identity, _simMaterial, 0, MeshTopology.Triangles, 3);
        Graphics.ExecuteCommandBuffer(_cmd);

        (_rtA, _rtB) = (_rtB, _rtA);
        _prevCenter = center;
        _debugInteractorCount = count;

        Shader.SetGlobalTexture(InteractionTexId, _rtA);
        Shader.SetGlobalVector(InteractionParamsId, new Vector4(center.x, center.z, worldSize, 1f));
    }

    /// <summary>True when a GroundFogSurface collider is within <paramref name="maxDistance"/> below <paramref name="p"/>.</summary>
    private static bool IsStandingOnSurface(Vector3 p, float maxDistance)
    {
        if (GroundFogSurface.Active.Count == 0) return false;
        if (!Physics.Raycast(p + Vector3.up * 0.25f, Vector3.down, out RaycastHit hit, maxDistance + 0.25f, ~0, QueryTriggerInteraction.Ignore))
            return false;
        return hit.collider.GetComponentInParent<GroundFogSurface>() != null;
    }

    /// <summary>World ground Y under <paramref name="p"/> from active Terrains, or <paramref name="fallback"/>.</summary>
    private static float GetGroundHeight(Vector3 p, float fallback)
    {
        Terrain[] terrains = Terrain.activeTerrains;
        for (int i = 0; i < terrains.Length; i++)
        {
            Terrain t = terrains[i];
            if (t == null || t.terrainData == null) continue;
            Vector3 tPos = t.GetPosition();
            Vector3 size = t.terrainData.size;
            if (p.x < tPos.x || p.z < tPos.z || p.x > tPos.x + size.x || p.z > tPos.z + size.z) continue;
            return tPos.y + t.SampleHeight(p);
        }
        return fallback;
    }

    // ── Terrain height ───────────────────────────────────────────────────

    private void UpdateHeightMap(Vector3 tp)
    {
        Terrain[] terrains = Terrain.activeTerrains;
        float snap = heightWorldSize * heightRecenterFraction;
        Vector2 snapped = new Vector2(Mathf.Round(tp.x / snap) * snap, Mathf.Round(tp.z / snap) * snap);

        bool refreshDue = heightRefreshInterval > 0f && Time.time >= _nextHeightRefresh;
        bool surfacesChanged = GroundFogSurface.Version != _lastSurfaceVersion;
        if (_heightValid && snapped == _heightCenter && terrains.Length == _lastTerrainCount && !refreshDue && !surfacesChanged) return;
        _lastSurfaceVersion = GroundFogSurface.Version;

        if (_heightRT == null || _heightRT.width != heightResolution)
        {
            ReleaseRT(ref _heightRT);
            _heightRT = CreateRT(heightResolution, RenderTextureFormat.RHalf, "GroundFogHeight", new Color(NoGroundHeight, 0, 0, 0));
        }

        _heightCenter = snapped;
        _lastTerrainCount = terrains.Length;
        _nextHeightRefresh = Time.time + heightRefreshInterval;

        _cmd.Clear();
        _cmd.SetRenderTarget(_heightRT);
        _cmd.ClearRenderTarget(false, true, new Color(NoGroundHeight, 0, 0, 0));

        int drawn = 0;
        float half = heightWorldSize * 0.5f;
        for (int i = 0; i < terrains.Length; i++)
        {
            Terrain t = terrains[i];
            if (t == null || t.terrainData == null) continue;
            TerrainData data = t.terrainData;
            RenderTexture hm = data.heightmapTexture;
            if (hm == null) continue;

            Vector3 tPos = t.GetPosition();
            Vector3 size = data.size;
            if (tPos.x > snapped.x + half || tPos.z > snapped.y + half ||
                tPos.x + size.x < snapped.x - half || tPos.z + size.z < snapped.y - half) continue;

            _terrainBlock.Clear();
            _terrainBlock.SetTexture(TerrainHeightmapId, hm);
            _terrainBlock.SetVector(TerrainParamsId, new Vector4(tPos.x, tPos.z, size.x, size.z));
            _terrainBlock.SetVector(TerrainParams2Id, new Vector4(tPos.y, size.y / TerrainMaxHeightNorm, data.heightmapResolution, 0f));
            _terrainBlock.SetVector(HeightMapCenterId, new Vector4(snapped.x, snapped.y, heightWorldSize, 0f));
            _cmd.DrawProcedural(Matrix4x4.identity, _simMaterial, 1, MeshTopology.Triangles, 3, 1, _terrainBlock);
            drawn++;
        }

        drawn += DrawSurfaces(snapped, half);

        Graphics.ExecuteCommandBuffer(_cmd);
        _heightValid = true;

        Shader.SetGlobalTexture(HeightTexId, _heightRT);
        Shader.SetGlobalVector(HeightParamsId, new Vector4(snapped.x, snapped.y, heightWorldSize, drawn > 0 ? 1f : 0f));
    }

    /// <summary>Rasterizes GroundFogSurface colliders top-down into the height map (pass 2). Returns colliders drawn.</summary>
    private int DrawSurfaces(Vector2 center, float half)
    {
        var surfaces = GroundFogSurface.Active;
        if (surfaces.Count == 0) return 0;

        _surfaceBlock ??= new MaterialPropertyBlock();
        _surfaceBlock.Clear();
        _surfaceBlock.SetVector(HeightMapCenterId, new Vector4(center.x, center.y, heightWorldSize, 0f));

        int drawn = 0;
        for (int s = 0; s < surfaces.Count; s++)
        {
            GroundFogSurface surface = surfaces[s];
            if (surface == null) continue;
            var colliders = surface.Colliders;
            for (int c = 0; c < colliders.Count; c++)
            {
                Collider col = colliders[c];
                if (col == null || !col.enabled || !col.gameObject.activeInHierarchy) continue;
                Bounds b = col.bounds;
                if (b.max.x < center.x - half || b.min.x > center.x + half || b.max.z < center.y - half || b.min.z > center.y + half) continue;

                if (col is MeshCollider mc && mc.sharedMesh != null)
                {
                    Mesh mesh = mc.sharedMesh;
                    Matrix4x4 m = mc.transform.localToWorldMatrix;
                    for (int sub = 0; sub < mesh.subMeshCount; sub++)
                        _cmd.DrawMesh(mesh, m, _simMaterial, sub, 2, _surfaceBlock);
                    drawn++;
                }
                else if (col is BoxCollider bc)
                {
                    Matrix4x4 m = bc.transform.localToWorldMatrix * Matrix4x4.TRS(bc.center, Quaternion.identity, bc.size);
                    _cmd.DrawMesh(GetUnitCube(), m, _simMaterial, 0, 2, _surfaceBlock);
                    drawn++;
                }
            }
        }
        return drawn;
    }

    private static Mesh GetUnitCube()
    {
        if (_unitCube != null) return _unitCube;
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, ((i >> 2) & 1) - 0.5f);
        int[] t =
        {
            0, 2, 1, 1, 2, 3,  4, 5, 6, 5, 7, 6,  0, 1, 4, 1, 5, 4,
            2, 6, 3, 3, 6, 7,  0, 4, 2, 2, 4, 6,  1, 3, 5, 3, 7, 5
        };
        _unitCube = new Mesh { name = "GroundFogUnitCube", vertices = v, triangles = t, hideFlags = HideFlags.HideAndDontSave };
        return _unitCube;
    }

    private Transform ResolveFollowTarget()
    {
        if (followTarget != null) return followTarget;
        Camera cam = Camera.main;
        if (cam != null) return cam.transform;
        // No MainCamera-tagged camera: fall back to the first active interactor (usually the local player).
        var list = GroundFogInteractor.Active;
        for (int i = 0; i < list.Count; i++)
            if (list[i] != null) return list[i].transform;
        return null;
    }

    private void OnGUI()
    {
        if (!showDebug || _rtA == null) return;
        GUI.DrawTexture(new Rect(10, 10, 192, 192), _rtA, ScaleMode.StretchToFill, false);
        GUI.Label(new Rect(10, 205, 500, 22),
            $"Ground fog interactors: {_debugInteractorCount} / registered {GroundFogInteractor.Active.Count}  |  terrain height: {(_heightValid ? "on" : "off")}");
    }
}
