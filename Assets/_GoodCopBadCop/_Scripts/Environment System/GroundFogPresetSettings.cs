using System;
using UnityEngine;
using VolumetricFogAndMist2;

namespace GoodCopBadCop.EnvironmentSystem
{
    public enum GroundFogColorSource
    {
        /// <summary>Use the preset's Volumetric Fog 2 profile color (albedo × brightness).</summary>
        MatchVolumetricFog,
        /// <summary>Use the preset's RenderSettings fog color.</summary>
        MatchSceneFog,
        /// <summary>Use customLitColor / customGroundColor.</summary>
        Custom,
        /// <summary>Keep the colors authored on the GroundFog material.</summary>
        KeepMaterial,
    }

    /// <summary>Per-preset ground fog look, applied by <see cref="EnvironmentRenderAdapter"/>.</summary>
    [Serializable]
    public class GroundFogPresetSettings
    {
        [Tooltip("Show the ground fog for this preset.")]
        public bool enabled = true;

        [Tooltip("Where the ground fog color comes from.")]
        public GroundFogColorSource colorSource = GroundFogColorSource.MatchVolumetricFog;

        [Tooltip("How far to move from the material's colors toward the source color (0 = material colors, 1 = fully matched).")]
        [Range(0f, 1f)] public float colorMatchStrength = 1f;

        [Tooltip("Multiplier on the matched color. Raise if the matched fog reads too dark.")]
        [Range(0f, 3f)] public float colorBrightness = 1f;

        [Tooltip("Ground (bottom) color = top color × this value, for the Match modes.")]
        [Range(0f, 1f)] public float groundShade = 0.6f;

        [ColorUsage(false)] public Color customLitColor = new Color(0.82f, 0.86f, 0.9f, 1f);
        [ColorUsage(false)] public Color customGroundColor = new Color(0.45f, 0.5f, 0.58f, 1f);

        [Tooltip("Multiplier on the material's Density.")]
        [Range(0f, 5f)] public float densityMultiplier = 1f;

        [Tooltip("Multiplier on the material's Fog Height. Keep the fog volume box tall enough for values above 1.")]
        [Range(0.25f, 2f)] public float heightMultiplier = 1f;

        [Tooltip("Multiplier on main light, ambient and self illumination (lower for night presets).")]
        [Range(0f, 3f)] public float lightingMultiplier = 1f;

        public GroundFogLook Resolve(EnvironmentPreset preset)
        {
            Color top;
            float blend = colorMatchStrength;

            switch (colorSource)
            {
                case GroundFogColorSource.MatchVolumetricFog:
                    top = VolumetricFogColor(preset.volumetricFogProfile, preset.fogColor) * colorBrightness;
                    break;
                case GroundFogColorSource.MatchSceneFog:
                    top = preset.fogColor * colorBrightness;
                    break;
                case GroundFogColorSource.Custom:
                    top = customLitColor;
                    break;
                default:
                    top = Color.white;
                    blend = 0f;
                    break;
            }

            top.a = 1f;
            Color ground = colorSource == GroundFogColorSource.Custom ? customGroundColor : top * groundShade;
            ground.a = 1f;

            return new GroundFogLook
            {
                visible = enabled,
                litColor = top,
                groundColor = ground,
                colorBlend = blend,
                densityMultiplier = densityMultiplier,
                heightMultiplier = heightMultiplier,
                lightingMultiplier = lightingMultiplier,
            };
        }

        private static Color VolumetricFogColor(VolumetricFogProfile profile, Color fallback)
        {
            if (profile == null)
                return fallback;

            // Distant-fog-only profiles have no volume density; their visible color is the distant fog color.
            Color c = profile.density <= 0f && profile.distantFog ? profile.distantFogColor : profile.albedo;
            return c * profile.brightness;
        }
    }
}
