using System.Collections.Generic;
using UnityEngine;
using VContainer;
using VolumetricFogAndMist2;

namespace GoodCopBadCop.EnvironmentSystem
{
    /// <summary>
    /// Overrides <see cref="RenderSettings.fogColor"/> (and optionally fog density) with a fixed
    /// look — e.g. black fog inside the bunker — while the tracked camera is within this
    /// zone's BoxCollider bounds, smoothly blending in on entry and back out to whatever the
    /// current day/night <see cref="EnvironmentPreset"/> reports on exit. The Volumetric Fog And
    /// Mist 2 profile is blended the same way, either toward an explicit override profile or
    /// toward a black-tinted copy of the current preset's profile (<c>darkenVolumetricFog</c>).
    ///
    /// This intentionally does not touch RenderSettings at all while fully outside the zone
    /// (blend == 0), so <see cref="EnvironmentRenderAdapter"/> remains the sole owner of the
    /// day/night fog look whenever the player isn't inside a fog zone.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public sealed class BunkerFogZone : MonoBehaviour
    {
        [Header("Bunker Fog")]
        [Tooltip("Fog color applied once fully inside this zone (e.g. black for the bunker interior).")]
        [SerializeField] private Color bunkerFogColor = Color.black;

        [Tooltip("Optional fog density override applied once fully inside. Set to a negative value to keep whatever density the current day/night preset already uses.")]
        [SerializeField] private float bunkerFogDensity = -1f;

        [Tooltip("Optional Volumetric Fog And Mist 2 profile applied to the scene's VolumetricFog once fully inside this zone (e.g. a denser/darker interior look). Leave unassigned to keep whatever volumetric profile the current day/night preset already uses.")]
        [SerializeField] private VolumetricFogProfile bunkerVolumetricFogProfile;

        [Tooltip("When no explicit volumetric profile is assigned, tint the current day/night volumetric fog to volumetricFogColor while inside " +
                 "(keeps the preset's density/shape, removes its light scattering so the fog reads as solid color).")]
        [SerializeField] private bool darkenVolumetricFog = true;

        [Tooltip("Volumetric fog color used by darkenVolumetricFog once fully inside this zone.")]
        [SerializeField, ColorUsage(false)] private Color volumetricFogColor = Color.black;

        [Tooltip("Multiplies the current preset's ambient lighting inside the unpowered zone. White leaves it unchanged.")]
        [SerializeField, ColorUsage(false)] private Color ambientTint = Color.white;

        [Tooltip("Seconds for the fog color/density to blend fully in or out when crossing the zone boundary.")]
        [SerializeField, Min(0.01f)] private float transitionSeconds = 1.5f;

        [Tooltip("Distance into the room in metres before the doorway shadow reaches full strength.")]
        [SerializeField, Min(0.1f)] private float entranceFadeDistance = 2f;

        [Tooltip("Maximum opacity of the shadow seen from outside the room.")]
        [SerializeField, Range(0f, 1f)] private float entranceOpacity = 1f;

        [Tooltip("Allow the entrance shadow through the top of an underground zone, such as a stairwell.")]
        [SerializeField] private bool entranceFromAbove;

        [Tooltip("Carry the doorway shadow across the room even where a far door or window reveals the outdoors.")]
        [SerializeField] private bool darkenThroughOpenings;

        [Tooltip("The camera to track. Falls back to Camera.main if not assigned.")]
        [SerializeField] private Camera targetCamera;

        [Header("Powered Lighting (optional)")]
        [Tooltip("Use the powered fog and a light doorway even without a switchable power source.")]
        [SerializeField] private bool alwaysLit;
        [Tooltip("When assigned, the zone blends from the dark interior look toward the powered look below as this " +
                 "source's light fixtures turn on (PowerStationPowerVisuals.LitFraction). Leave empty to always use the dark look.")]
        [SerializeField] private PowerStationPowerVisuals poweredLightsSource;

        [Tooltip("RenderSettings fog color used while the lights are on.")]
        [SerializeField, ColorUsage(false)] private Color poweredFogColor = new Color(0.62f, 0.64f, 0.66f, 1f);

        [Tooltip("RenderSettings fog density used while the lights are on. Negative keeps the day/night preset's density.")]
        [SerializeField] private float poweredFogDensity = 0.015f;

        [Tooltip("Optional explicit Volumetric Fog 2 profile used while the lights are on. Leave empty to use a light-tinted, thinned copy of the current preset's profile.")]
        [SerializeField] private VolumetricFogProfile poweredVolumetricFogProfile;

        [Tooltip("Volumetric fog albedo/gradient color used while the lights are on (when no explicit powered profile is assigned).")]
        [SerializeField, ColorUsage(false)] private Color poweredVolumetricFogColor = new Color(0.85f, 0.85f, 0.85f, 1f);

        [Tooltip("Multiplier applied to the preset's volumetric fog density while the lights are on (when no explicit powered profile is assigned).")]
        [SerializeField, Range(0f, 1f)] private float poweredVolumetricDensityMultiplier = 0.35f;

        private IEnvironmentModel _model;
        private VolumetricFog _volumetricFog;
        private BoxCollider[] _colliders;

        // Scratch instance used to blend between the preset's volumetric profile and bunkerVolumetricFogProfile
        // without mutating either asset. Created lazily the first time it's needed.
        private VolumetricFogProfile _lerpVolumetricProfile;
        private bool _isOverridingVolumetricProfile;

        // Runtime copy of the current preset's volumetric profile, tinted to volumetricFogColor.
        private VolumetricFogProfile _darkVolumetricProfile;
        private VolumetricFogProfile _darkVolumetricSource;

        // Runtime copy of the current preset's volumetric profile, light-tinted and thinned for the powered look.
        private VolumetricFogProfile _litVolumetricProfile;
        private VolumetricFogProfile _litVolumetricSource;

        // Scratch instance holding the dark ↔ powered zone target before it is blended with the preset.
        private VolumetricFogProfile _zoneTargetProfile;

        // 0 = fully outside (day/night preset owns the fog look), 1 = fully inside (bunkerFogColor).
        private float _blend;

        // 0 = dark interior look, 1 = powered (lights on) look. Follows poweredLightsSource.LitFraction.
        private float _poweredBlend;

        [Inject]
        public void Construct(IEnvironmentModel model, VolumetricFog volumetricFog)
        {
            _model = model;
            _volumetricFog = volumetricFog;
        }

        private static readonly List<BunkerFogZone> s_active = new List<BunkerFogZone>();

        /// <summary>All enabled fog zones. Other systems (e.g. <see cref="IndoorAmbienceAdapter"/>) treat these as interiors.</summary>
        public static IReadOnlyList<BunkerFogZone> Active => s_active;

        /// <summary>The trigger volumes defining this zone (every BoxCollider on this GameObject).</summary>
        public IReadOnlyList<BoxCollider> Zones => _colliders;

        /// <summary>True if <paramref name="point"/> lies inside any enabled collider of this zone.</summary>
        public bool Contains(Vector3 point)
        {
            if (_colliders == null)
                return false;

            for (int i = 0; i < _colliders.Length; i++)
            {
                BoxCollider col = _colliders[i];
                if (col != null && col.enabled &&
                    new Bounds(col.center, col.size).Contains(col.transform.InverseTransformPoint(point)))
                    return true;
            }
            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry() => s_active.Clear();

        private void Awake()
        {
            _colliders = GetComponents<BoxCollider>();
        }

        private void OnEnable()
        {
            if (!s_active.Contains(this))
                s_active.Add(this);
        }

        private void OnDisable()
        {
            s_active.Remove(this);
            if (_blend > 0f)
            {
                _blend = 0f;
                ApplyBlendedFog();
            }
        }

        private void Start()
        {
            if (targetCamera == null)
                targetCamera = Camera.main;
        }

        private void Update()
        {
            if (targetCamera == null)
            {
                targetCamera = Camera.main;
                return;
            }

            bool isInside = Contains(targetCamera.transform.position);
            // Write the exact outdoor preset on the last fade frame, then stop touching it.
            if (!isInside && _blend <= 0f)
                return;

            float target = isInside ? 1f : 0f;
            float step = Time.deltaTime / transitionSeconds;
            _blend = Mathf.MoveTowards(_blend, target, step);

            float poweredTarget = poweredLightsSource != null ? poweredLightsSource.LitFraction : 0f;
            _poweredBlend = Mathf.MoveTowards(_poweredBlend, poweredTarget, step);

            ApplyBlendedFog();
        }

        private static readonly int InteriorColor = Shader.PropertyToID("_InteriorColor");
        private static readonly int InteriorDensity = Shader.PropertyToID("_InteriorDensity");
        private static readonly int InteriorStrength = Shader.PropertyToID("_InteriorStrength");
        private static readonly int EntranceFadeDistance = Shader.PropertyToID("_EntranceFadeDistance");
        private static readonly int EntranceOpacity = Shader.PropertyToID("_EntranceOpacity");
        private static readonly int EntranceFromAbove = Shader.PropertyToID("_EntranceFromAbove");
        private static readonly int DarkenThroughOpenings = Shader.PropertyToID("_DarkenThroughOpenings");
        private MaterialPropertyBlock _interiorProperties;
        private Material _interiorMaterial;
        private Mesh _interiorBox;

        // Only the dark interior preset uses this overlay. Custom volumes such as
        // the mine's long smoke field are not enclosed rooms.
        private void LateUpdate()
        {
            if (!targetCamera || !darkenVolumetricFog || bunkerVolumetricFogProfile || _blend >= 1f)
                return;

            float lit = poweredLightsSource ? poweredLightsSource.LitFraction : 0f;
            float strength = .9f * (1f - _blend) * (1f - lit);
            if (strength <= 0f)
                return;

            foreach (var box in _colliders)
            {
                if (!box || !box.enabled || box.bounds.SqrDistance(targetCamera.transform.position) >= 28f * 28f)
                    continue;

                if (_interiorProperties == null)
                {
                    _interiorMaterial = Resources.Load<Material>("InteriorDusk");
                    _interiorBox = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
                    _interiorProperties = new MaterialPropertyBlock();
                }

                // Interior Dusk normally attenuates the preset to a doorway shadow.
                _interiorProperties.SetColor(InteriorColor, alwaysLit ? poweredFogColor : bunkerFogColor * .025f);
                _interiorProperties.SetFloat(InteriorDensity, Mathf.Max(0f, bunkerFogDensity));
                _interiorProperties.SetFloat(InteriorStrength, strength);
                _interiorProperties.SetFloat(EntranceFadeDistance, entranceFadeDistance);
                _interiorProperties.SetFloat(EntranceOpacity, entranceOpacity);
                _interiorProperties.SetFloat(EntranceFromAbove, entranceFromAbove ? 1f : 0f);
                _interiorProperties.SetFloat(DarkenThroughOpenings, darkenThroughOpenings ? 1f : 0f);
                var draw = new RenderParams(_interiorMaterial)
                {
                    camera = targetCamera,
                    matProps = _interiorProperties,
                    shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                    receiveShadows = false,
                    lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off
                };
                var matrix = box.transform.localToWorldMatrix * Matrix4x4.TRS(box.center, Quaternion.identity, box.size);
                Graphics.RenderMesh(draw, _interiorBox, 0, matrix);
            }
        }

        private void ApplyBlendedFog()
        {
            EnvironmentPreset preset = _model != null ? _model.CurrentPreset.CurrentValue : null;

            if (preset != null && alwaysLit)
            {
                var ambient = preset.ambientLighting;
                RenderSettings.ambientSkyColor = Color.Lerp(ambient.skyColor, ambientTint, _blend);
                RenderSettings.ambientEquatorColor = Color.Lerp(ambient.equatorColor, ambientTint * .75f, _blend);
                RenderSettings.ambientGroundColor = Color.Lerp(ambient.groundColor, ambientTint * .45f, _blend);
            }
            else if (preset != null && ambientTint != Color.white)
            {
                Color tint = Color.Lerp(Color.white, ambientTint, _blend * (1f - _poweredBlend));
                RenderSettings.ambientSkyColor = preset.ambientLighting.skyColor * tint;
                RenderSettings.ambientEquatorColor = preset.ambientLighting.equatorColor * tint;
                RenderSettings.ambientGroundColor = preset.ambientLighting.groundColor * tint;
            }

            Color baseColor = RenderSettings.fogColor;
            float baseDensity = RenderSettings.fogDensity;

            if (preset != null)
            {
                baseColor = preset.fogColor;
                baseDensity = preset.fogDensity;
            }

            Color zoneColor = alwaysLit ? poweredFogColor : Color.Lerp(bunkerFogColor, poweredFogColor, _poweredBlend);
            RenderSettings.fogColor = Color.Lerp(baseColor, zoneColor, _blend);

            float darkDensity = bunkerFogDensity >= 0f ? bunkerFogDensity : baseDensity;
            float litDensity = poweredFogDensity >= 0f ? poweredFogDensity : baseDensity;
            float zoneDensity = Mathf.Lerp(darkDensity, litDensity, _poweredBlend);
            if (alwaysLit || bunkerFogDensity >= 0f || _poweredBlend > 0f)
                RenderSettings.fogDensity = Mathf.Lerp(baseDensity, alwaysLit ? litDensity : zoneDensity, _blend);

            if (_blend > 0f)
                ApplyBlendedVolumetricFog(preset);
            else
                RestoreVolumetricProfile(preset);
        }

        private VolumetricFogProfile _lastBaseProfile;
        private float _lastBlend, _lastPoweredBlend;

        private void ApplyBlendedVolumetricFog(EnvironmentPreset preset)
        {
            if (_volumetricFog == null)
                return;

            VolumetricFogProfile baseProfile = preset != null ? preset.volumetricFogProfile : _volumetricFog.profile;
            if (baseProfile == null || baseProfile == _lerpVolumetricProfile)
                return;

            // Lerp and material rebuilding allocate. Only repeat them for a
            // transition, changed weather, or another system replacing our fog.
            if (_isOverridingVolumetricProfile && _volumetricFog.profile == _lerpVolumetricProfile &&
                baseProfile == _lastBaseProfile && _blend == _lastBlend && _poweredBlend == _lastPoweredBlend)
                return;

            VolumetricFogProfile targetProfile = ResolveTargetVolumetricProfile(baseProfile);
            if (targetProfile == null)
                return;

            if (_lerpVolumetricProfile == null)
                _lerpVolumetricProfile = ScriptableObject.CreateInstance<VolumetricFogProfile>();

            _lerpVolumetricProfile.Lerp(baseProfile, targetProfile, _blend);
            _lastBaseProfile = baseProfile;
            _lastBlend = _blend;
            _lastPoweredBlend = _poweredBlend;

            _volumetricFog.profile = _lerpVolumetricProfile;
            _volumetricFog.UpdateMaterialPropertiesNow();
            _isOverridingVolumetricProfile = true;
        }

        private VolumetricFogProfile ResolveTargetVolumetricProfile(VolumetricFogProfile baseProfile)
        {
            if (alwaysLit) return ResolveLitVolumetricProfile(baseProfile);
            VolumetricFogProfile dark = ResolveDarkVolumetricProfile(baseProfile);
            if (_poweredBlend <= 0f)
                return dark;

            VolumetricFogProfile lit = ResolveLitVolumetricProfile(baseProfile);
            if (_poweredBlend >= 1f)
                return lit;

            if (_zoneTargetProfile == null)
                _zoneTargetProfile = ScriptableObject.CreateInstance<VolumetricFogProfile>();

            _zoneTargetProfile.Lerp(dark != null ? dark : baseProfile, lit, _poweredBlend);
            return _zoneTargetProfile;
        }

        private VolumetricFogProfile ResolveLitVolumetricProfile(VolumetricFogProfile baseProfile)
        {
            if (poweredVolumetricFogProfile != null)
                return poweredVolumetricFogProfile;

            if (_litVolumetricProfile == null || _litVolumetricSource != baseProfile)
            {
                if (_litVolumetricProfile != null)
                    Destroy(_litVolumetricProfile);

                _litVolumetricProfile = Instantiate(baseProfile);
                _litVolumetricProfile.hideFlags = HideFlags.DontSave;

                // Light, thin fog: recolor but keep the preset's light scattering so it reacts to the interior lights.
                _litVolumetricProfile.albedo = poweredVolumetricFogColor;
                _litVolumetricProfile.distantFogColor = poweredVolumetricFogColor;
                _litVolumetricProfile.density = baseProfile.density * poweredVolumetricDensityMultiplier;
                TintGradient(_litVolumetricProfile.depthGradient, poweredVolumetricFogColor);
                TintGradient(_litVolumetricProfile.heightGradient, poweredVolumetricFogColor);

                _litVolumetricSource = baseProfile;
            }

            return _litVolumetricProfile;
        }

        private VolumetricFogProfile ResolveDarkVolumetricProfile(VolumetricFogProfile baseProfile)
        {
            if (bunkerVolumetricFogProfile != null)
                return bunkerVolumetricFogProfile;

            if (!darkenVolumetricFog)
                return null;

            // Rebuild the tinted copy whenever the day/night preset swaps its volumetric profile.
            if (_darkVolumetricProfile == null || _darkVolumetricSource != baseProfile)
            {
                if (_darkVolumetricProfile != null)
                    Destroy(_darkVolumetricProfile);

                _darkVolumetricProfile = Instantiate(baseProfile);
                _darkVolumetricProfile.hideFlags = HideFlags.DontSave;
                TintVolumetricProfile(_darkVolumetricProfile, volumetricFogColor);
                _darkVolumetricSource = baseProfile;
            }

            return _darkVolumetricProfile;
        }

        private static void TintVolumetricProfile(VolumetricFogProfile profile, Color color)
        {
            profile.albedo = color;
            profile.distantFogColor = color;

            // Strip every additive light contribution so the fog renders as the flat tint color.
            profile.ambientLightMultiplier = 0f;
            profile.specularIntensity = 0f;
            profile.specularColor = Color.black;
            profile.lightDiffusionIntensity = 0f;
            profile.distantFogDiffusionIntensity = 0f;

            TintGradient(profile.depthGradient, color);
            TintGradient(profile.heightGradient, color);
        }

        private static void TintGradient(Gradient gradient, Color color)
        {
            if (gradient == null)
                return;

            // Keep the key layout (so profile Lerp key-count limits are unchanged) and alpha; only recolor.
            GradientColorKey[] keys = gradient.colorKeys;
            for (int i = 0; i < keys.Length; i++)
                keys[i].color = color;
            gradient.SetKeys(keys, gradient.alphaKeys);
        }

        private void RestoreVolumetricProfile(EnvironmentPreset preset)
        {
            if (!_isOverridingVolumetricProfile)
                return;

            if (_volumetricFog != null && preset != null)
            {
                _volumetricFog.profile = preset.volumetricFogProfile;
                _volumetricFog.UpdateMaterialPropertiesNow();
            }

            _isOverridingVolumetricProfile = false;
        }

        private void OnDestroy()
        {
            if (_isOverridingVolumetricProfile)
                RestoreVolumetricProfile(_model != null ? _model.CurrentPreset.CurrentValue : null);

            if (_lerpVolumetricProfile != null)
                Destroy(_lerpVolumetricProfile);

            if (_darkVolumetricProfile != null)
                Destroy(_darkVolumetricProfile);

            if (_litVolumetricProfile != null)
                Destroy(_litVolumetricProfile);

            if (_zoneTargetProfile != null)
                Destroy(_zoneTargetProfile);
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            foreach (BoxCollider col in GetComponents<BoxCollider>())
            {
                Gizmos.color = new Color(0f, 0f, 0f, 0.25f);
                Gizmos.matrix = Matrix4x4.TRS(
                    transform.TransformPoint(col.center),
                    transform.rotation,
                    transform.lossyScale
                );
                Gizmos.DrawCube(Vector3.zero, col.size);

                Gizmos.color = new Color(0f, 0f, 0f, 0.85f);
                Gizmos.DrawWireCube(Vector3.zero, col.size);
            }
        }
#endif
    }
}
