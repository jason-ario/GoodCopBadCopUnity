using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Environment-driven look for the ground fog. Colors are blended from the material's own
/// colors toward litColor/groundColor by colorBlend; the multipliers scale the material values.
/// </summary>
public struct GroundFogLook
{
    public bool visible;
    public Color litColor;
    public Color groundColor;
    public float colorBlend;
    /// <summary>Target for the shader's _Unlit (0 = lit, 1 = flat color). Blended from the material value by colorBlend.</summary>
    public float unlit;
    public float densityMultiplier;
    public float heightMultiplier;
    /// <summary>Multiplier on the material's _NoiseScale. Applied at the start of a transition (not blended, which would make the noise swim).</summary>
    public float tilingMultiplier;
    public float lightingMultiplier;

    public static GroundFogLook MaterialDefault => new GroundFogLook
    {
        tilingMultiplier = 1f,
        visible = true,
        litColor = Color.white,
        groundColor = Color.white,
        colorBlend = 0f,
        unlit = 0f,
        densityMultiplier = 1f,
        heightMultiplier = 1f,
        lightingMultiplier = 1f,
    };
}

/// <summary>
/// Put on the ground fog volume (the renderer using GoodCopBadCop/GroundFog). Receives the
/// environment preset's ground fog look via <see cref="SetEnvironmentLook"/> and smoothly blends
/// the material values through a MaterialPropertyBlock (the shared material asset is never modified).
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Renderer))]
public class GroundFogVolume : MonoBehaviour
{
    [Tooltip("Seconds to blend to a new environment look. 0 = hard cut.")]
    [SerializeField, Min(0f)] private float transitionSeconds = 2f;

    [Header("Terrain Fit")]
    [Tooltip("Stretch the volume vertically at runtime so it spans every Terrain / GroundFogSurface height under its " +
             "footprint (plus the fog layer). The fog only exists inside the box, so without this, ground below the " +
             "authored bottom gets no fog and ground near the top gets its fog sliced flat. The authored box is " +
             "always kept as the minimum extent, and its bottom stays the fallback floor off-terrain.")]
    [SerializeField] private bool fitToTerrainHeight = true;

    [Tooltip("Extra metres added above and below the fitted range.")]
    [SerializeField, Min(0f)] private float verticalPadding = 0.5f;

    [Tooltip("Max heightmap samples per axis when scanning terrain for the height range (sub-sampled above this).")]
    [SerializeField, Range(64, 2048)] private int maxTerrainSamplesPerAxis = 1024;

    private static readonly int FogColorId = Shader.PropertyToID("_FogColor");
    private static readonly int ShadowColorId = Shader.PropertyToID("_ShadowColor");
    private static readonly int DensityId = Shader.PropertyToID("_Density");
    private static readonly int FogHeightId = Shader.PropertyToID("_FogHeight");
    private static readonly int LightInfluenceId = Shader.PropertyToID("_LightInfluence");
    private static readonly int AmbientInfluenceId = Shader.PropertyToID("_AmbientInfluence");
    private static readonly int SelfLightId = Shader.PropertyToID("_SelfLight");
    private static readonly int UnlitId = Shader.PropertyToID("_Unlit");
    private static readonly int NoiseScaleId = Shader.PropertyToID("_NoiseScale");
    private static readonly int TopBillowId = Shader.PropertyToID("_TopBillow");
    private static readonly int WakeLiftId = Shader.PropertyToID("_WakeLift");
    private static readonly int GroundFloorYId = Shader.PropertyToID("_GroundFloorY");

    private static readonly List<GroundFogVolume> s_active = new List<GroundFogVolume>();
    private static GroundFogLook s_look = GroundFogLook.MaterialDefault;
    private static bool s_hasLook;

    /// <summary>The look most recently pushed by the environment system.</summary>
    public static GroundFogLook CurrentLook => s_look;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        s_active.Clear();
        s_look = GroundFogLook.MaterialDefault;
        s_hasLook = false;
    }

    /// <summary>Applies a new environment look to every active ground fog volume.</summary>
    public static void SetEnvironmentLook(GroundFogLook look, bool instant = false)
    {
        // The first look of a session snaps in so the scene doesn't fade from the material defaults.
        instant |= !s_hasLook;
        s_hasLook = true;
        s_look = look;
        for (int i = 0; i < s_active.Count; i++)
            s_active[i].BeginTransition(instant);
    }

    private struct State
    {
        public Color lit, ground;
        public float density, height, light, ambient, self, unlit, noiseScale;

        // noiseScale is intentionally not interpolated: scaling world-space noise over time makes it swim.
        public static State Lerp(in State a, in State b, float t) => new State
        {
            noiseScale = b.noiseScale,
            lit = Color.Lerp(a.lit, b.lit, t),
            ground = Color.Lerp(a.ground, b.ground, t),
            density = Mathf.Lerp(a.density, b.density, t),
            height = Mathf.Lerp(a.height, b.height, t),
            light = Mathf.Lerp(a.light, b.light, t),
            ambient = Mathf.Lerp(a.ambient, b.ambient, t),
            self = Mathf.Lerp(a.self, b.self, t),
            unlit = Mathf.Lerp(a.unlit, b.unlit, t),
        };
    }

    private Renderer _renderer;
    private MaterialPropertyBlock _block;
    private State _base, _from, _to, _current;
    private float _t = 1f;
    private bool _initialized;

    // Authored box (world space), captured before any runtime fitting.
    private float _authoredBottomY, _authoredTopY;
    private Vector2 _footprintMin, _footprintMax;
    private bool _hasAuthoredBox;
    private bool _hasGroundRange;
    private float _groundMinY, _groundMaxY;
    private int _lastTerrainCount = -1;
    private int _lastSurfaceVersion = -1;
    private float _lastFittedHeight = -1f;

    private void Awake()
    {
        _renderer = GetComponent<Renderer>();
        _block = new MaterialPropertyBlock();
        CaptureAuthoredBox();
        CaptureMaterialBase();
    }

    private void CaptureAuthoredBox()
    {
        // The volume is an unrotated (on X/Z) unit cube; the renderer bounds are its world box.
        Bounds b = _renderer.bounds;
        _authoredBottomY = b.min.y;
        _authoredTopY = b.max.y;
        _footprintMin = new Vector2(b.min.x, b.min.z);
        _footprintMax = new Vector2(b.max.x, b.max.z);
        _hasAuthoredBox = true;
    }

    private void OnEnable()
    {
        if (!s_active.Contains(this))
            s_active.Add(this);
        BeginTransition(!_initialized);
        _initialized = true;
    }

    private void OnDisable()
    {
        s_active.Remove(this);
    }

    private void CaptureMaterialBase()
    {
        if (TryReadMaterial(out State state))
        {
            _base = state;
            _current = _base;
        }
    }

    private bool TryReadMaterial(out State state)
    {
        state = default;
        Material mat = _renderer != null ? _renderer.sharedMaterial : null;
        if (mat == null) return false;

        state = new State
        {
            lit = mat.GetColor(FogColorId),
            ground = mat.GetColor(ShadowColorId),
            density = mat.GetFloat(DensityId),
            height = mat.GetFloat(FogHeightId),
            light = mat.GetFloat(LightInfluenceId),
            ambient = mat.GetFloat(AmbientInfluenceId),
            self = mat.GetFloat(SelfLightId),
            unlit = mat.HasFloat(UnlitId) ? mat.GetFloat(UnlitId) : 0f,
            noiseScale = mat.GetFloat(NoiseScaleId),
        };
        return true;
    }

#if UNITY_EDITOR
    private float _nextMaterialPoll;

    // Live-tweak support: when GroundFog.mat is edited in Play Mode, rebase on the new values
    // and re-apply the current environment look immediately.
    private void PollMaterialEdits()
    {
        if (Time.unscaledTime < _nextMaterialPoll) return;
        _nextMaterialPoll = Time.unscaledTime + 0.2f;

        if (!TryReadMaterial(out State state) || state.Equals(_base)) return;

        _base = state;
        BeginTransition(true);
    }
#endif

    private State ResolveTarget(in GroundFogLook look)
    {
        float blend = Mathf.Clamp01(look.colorBlend);
        return new State
        {
            lit = Color.Lerp(_base.lit, look.litColor, blend),
            ground = Color.Lerp(_base.ground, look.groundColor, blend),
            density = look.visible ? _base.density * Mathf.Max(0f, look.densityMultiplier) : 0f,
            height = _base.height * Mathf.Max(0.05f, look.heightMultiplier),
            light = _base.light * Mathf.Max(0f, look.lightingMultiplier),
            ambient = _base.ambient * Mathf.Max(0f, look.lightingMultiplier),
            self = _base.self * Mathf.Max(0f, look.lightingMultiplier),
            unlit = Mathf.Lerp(_base.unlit, Mathf.Clamp01(look.unlit), blend),
            noiseScale = _base.noiseScale * Mathf.Max(0.01f, look.tilingMultiplier),
        };
    }

    private void BeginTransition(bool instant)
    {
        if (_renderer == null) return;

        _from = _current;
        _to = ResolveTarget(s_look);

        if (instant || transitionSeconds <= 0f)
        {
            _t = 1f;
            _current = _to;
            Apply();
        }
        else
        {
            _t = 0f;
        }
    }

    private void Update()
    {
#if UNITY_EDITOR
        PollMaterialEdits();
#endif
        if (fitToTerrainHeight) UpdateTerrainFit();

        if (_t >= 1f) return;

        _t = Mathf.Min(1f, _t + Time.deltaTime / transitionSeconds);
        float s = Mathf.SmoothStep(0f, 1f, _t);
        _current = State.Lerp(_from, _to, s);
        Apply();
    }

    private void Apply()
    {
        _renderer.enabled = _current.density > 0.0001f;

        _renderer.GetPropertyBlock(_block);
        _block.SetColor(FogColorId, _current.lit);
        _block.SetColor(ShadowColorId, _current.ground);
        _block.SetFloat(DensityId, _current.density);
        _block.SetFloat(FogHeightId, _current.height);
        _block.SetFloat(LightInfluenceId, _current.light);
        _block.SetFloat(AmbientInfluenceId, _current.ambient);
        _block.SetFloat(SelfLightId, _current.self);
        _block.SetFloat(UnlitId, _current.unlit);
        _block.SetFloat(NoiseScaleId, _current.noiseScale);
        _block.SetFloat(GroundFloorYId, _hasAuthoredBox ? _authoredBottomY : -100000f);
        _renderer.SetPropertyBlock(_block);
    }

    // ── Terrain fit ───────────────────────────────────────────────────────

    private void UpdateTerrainFit()
    {
        if (!_hasAuthoredBox) return;

        int terrainCount = Terrain.activeTerrains.Length;
        if (!_hasGroundRange || terrainCount != _lastTerrainCount || GroundFogSurface.Version != _lastSurfaceVersion)
        {
            _lastTerrainCount = terrainCount;
            _lastSurfaceVersion = GroundFogSurface.Version;
            _hasGroundRange = ComputeGroundRange(out _groundMinY, out _groundMaxY);
            _lastFittedHeight = -1f; // force a refit
        }

        // Only the fog layer thickness changes during transitions; refit when it moves noticeably.
        if (Mathf.Abs(_current.height - _lastFittedHeight) > 0.01f)
            FitVertically();
    }

    private void FitVertically()
    {
        _lastFittedHeight = _current.height;

        float bottom = _authoredBottomY;
        float top = _authoredTopY;
        if (_hasGroundRange)
        {
            // Matches the shader's fogTop: billowed layer plus the wake lift headroom.
            Material mat = _renderer.sharedMaterial;
            float billow = mat != null && mat.HasFloat(TopBillowId) ? mat.GetFloat(TopBillowId) : 0.6f;
            float wake = mat != null && mat.HasFloat(WakeLiftId) ? mat.GetFloat(WakeLiftId) : 0.06f;
            float fogTop = _current.height * (1f + billow) + wake * 8f;

            bottom = Mathf.Min(bottom, _groundMinY - verticalPadding);
            top = Mathf.Max(top, _groundMaxY + fogTop + verticalPadding);
        }

        Transform tr = transform;
        float parentScaleY = tr.parent != null ? tr.parent.lossyScale.y : 1f;
        if (Mathf.Abs(parentScaleY) < 1e-5f) return;

        Vector3 pos = tr.position;
        pos.y = (bottom + top) * 0.5f;
        tr.position = pos;

        Vector3 scale = tr.localScale;
        scale.y = (top - bottom) / parentScaleY;
        tr.localScale = scale;
    }

    /// <summary>Lowest/highest walkable ground (Terrains + GroundFogSurface tops) inside the volume footprint.</summary>
    private bool ComputeGroundRange(out float minY, out float maxY)
    {
        minY = float.MaxValue;
        maxY = float.MinValue;

        Terrain[] terrains = Terrain.activeTerrains;
        for (int i = 0; i < terrains.Length; i++)
        {
            Terrain t = terrains[i];
            if (t == null || t.terrainData == null) continue;
            TerrainData data = t.terrainData;
            Vector3 tPos = t.GetPosition();
            Vector3 size = data.size;

            float x0 = Mathf.Max(_footprintMin.x, tPos.x), x1 = Mathf.Min(_footprintMax.x, tPos.x + size.x);
            float z0 = Mathf.Max(_footprintMin.y, tPos.z), z1 = Mathf.Min(_footprintMax.y, tPos.z + size.z);
            if (x1 <= x0 || z1 <= z0) continue;

            int res = data.heightmapResolution;
            int ix0 = Mathf.Clamp(Mathf.FloorToInt((x0 - tPos.x) / size.x * (res - 1)), 0, res - 1);
            int ix1 = Mathf.Clamp(Mathf.CeilToInt((x1 - tPos.x) / size.x * (res - 1)), 0, res - 1);
            int iz0 = Mathf.Clamp(Mathf.FloorToInt((z0 - tPos.z) / size.z * (res - 1)), 0, res - 1);
            int iz1 = Mathf.Clamp(Mathf.CeilToInt((z1 - tPos.z) / size.z * (res - 1)), 0, res - 1);
            int w = ix1 - ix0 + 1, h = iz1 - iz0 + 1;

            // GetHeights is exact (no missed peaks/dips); fine as a one-off at startup or on terrain changes.
            float[,] heights = data.GetHeights(ix0, iz0, w, h);
            int stepX = Mathf.Max(1, w / maxTerrainSamplesPerAxis);
            int stepZ = Mathf.Max(1, h / maxTerrainSamplesPerAxis);
            float lo = float.MaxValue, hi = float.MinValue;
            for (int z = 0; z < h; z += stepZ)
            for (int x = 0; x < w; x += stepX)
            {
                float v = heights[z, x];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }

            minY = Mathf.Min(minY, tPos.y + lo * size.y);
            maxY = Mathf.Max(maxY, tPos.y + hi * size.y);
        }

        var surfaces = GroundFogSurface.Active;
        for (int s = 0; s < surfaces.Count; s++)
        {
            GroundFogSurface surface = surfaces[s];
            if (surface == null) continue;
            var colliders = surface.Colliders;
            for (int c = 0; c < colliders.Count; c++)
            {
                Collider col = colliders[c];
                if (col == null || !col.enabled) continue;
                Bounds b = col.bounds;
                if (b.max.x < _footprintMin.x || b.min.x > _footprintMax.x || b.max.z < _footprintMin.y || b.min.z > _footprintMax.y) continue;
                maxY = Mathf.Max(maxY, b.max.y);
                minY = Mathf.Min(minY, b.max.y);
            }
        }

        return minY <= maxY;
    }
}
