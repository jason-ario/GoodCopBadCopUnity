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

    private static readonly int FogColorId = Shader.PropertyToID("_FogColor");
    private static readonly int ShadowColorId = Shader.PropertyToID("_ShadowColor");
    private static readonly int DensityId = Shader.PropertyToID("_Density");
    private static readonly int FogHeightId = Shader.PropertyToID("_FogHeight");
    private static readonly int LightInfluenceId = Shader.PropertyToID("_LightInfluence");
    private static readonly int AmbientInfluenceId = Shader.PropertyToID("_AmbientInfluence");
    private static readonly int SelfLightId = Shader.PropertyToID("_SelfLight");
    private static readonly int UnlitId = Shader.PropertyToID("_Unlit");
    private static readonly int NoiseScaleId = Shader.PropertyToID("_NoiseScale");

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

    private void Awake()
    {
        _renderer = GetComponent<Renderer>();
        _block = new MaterialPropertyBlock();
        CaptureMaterialBase();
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
        _renderer.SetPropertyBlock(_block);
    }
}
