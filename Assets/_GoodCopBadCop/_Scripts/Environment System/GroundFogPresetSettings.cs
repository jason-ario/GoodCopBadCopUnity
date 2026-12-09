using System;
using UnityEngine;
using VolumetricFogAndMist2;

namespace GoodCopBadCop.EnvironmentSystem
{
    // Values are serialized as ints — append new members, never reorder.
    public enum GroundFogColorSource
    {
        /// <summary>Match the visible haze: RenderSettings fog color, blended with the profile's distant fog and volume albedo by how visible each is.</summary>
        MatchEnvironmentFog = 0,
        /// <summary>Use the preset's RenderSettings fog color only.</summary>
        MatchSceneFog = 1,
        /// <summary>Use customLitColor / customGroundColor.</summary>
        Custom = 2,
        /// <summary>Keep the colors authored on the GroundFog material.</summary>
        KeepMaterial = 3,
        /// <summary>Use only the Volumetric Fog 2 profile albedo × brightness.</summary>
        MatchVolumetricAlbedo = 4,
    }

    /// <summary>Per-preset ground fog look, applied by <see cref="EnvironmentRenderAdapter"/>.</summary>
    [Serializable]
    public class GroundFogPresetSettings
    {
        [Tooltip("Show the ground fog for this preset.")]
        public bool enabled = true;

        [Tooltip("Where the ground fog color comes from. MatchEnvironmentFog follows what the haze actually looks like in game.")]
        public GroundFogColorSource colorSource = GroundFogColorSource.MatchEnvironmentFog;

        [Tooltip("How far to move from the material's colors toward the source color (0 = material colors, 1 = fully matched).")]
        [Range(0f, 1f)] public float colorMatchStrength = 1f;

        [Tooltip("Multiplier on the matched color. Raise slightly if the ground fog reads darker than the haze.")]
        [Range(0f, 3f)] public float colorBrightness = 1f;

        [Tooltip("Ground (bottom) color = top color × this value, for the Match modes. 1 = perfectly flat haze color.")]
        [Range(0f, 1f)] public float groundShade = 0.8f;

        [Tooltip("0 = fog is lit by the sun/ambient (material lighting), 1 = flat unlit color exactly like Unity distance fog.")]
        [Range(0f, 1f)] public float flatColor = 0.8f;

        [ColorUsage(false)] public Color customLitColor = new Color(0.82f, 0.86f, 0.9f, 1f);
        [ColorUsage(false)] public Color customGroundColor = new Color(0.45f, 0.5f, 0.58f, 1f);

        [Tooltip("Multiplier on the material's Density.")]
        [Range(0f, 5f)] public float densityMultiplier = 1f;

        [Tooltip("Multiplier on the material's Fog Height. Below 1 hugs the ground more tightly; above 1 needs a tall enough fog volume box.")]
        [Range(0.1f, 2f)] public float heightMultiplier = 1f;

        [Tooltip("Multiplier on the material's Noise Scale (tiling). Higher = smaller, busier wisps; lower = larger, broader banks.")]
        [Range(0.1f, 5f)] public float tilingMultiplier = 1f;

        [Tooltip("Multiplier on main light, ambient and self illumination (only matters when Flat Color < 1).")]
        [Range(0f, 3f)] public float lightingMultiplier = 1f;

        public GroundFogLook Resolve(EnvironmentPreset preset)
        {
            Color top;
            float blend = colorMatchStrength;

            switch (colorSource)
            {
                case GroundFogColorSource.MatchEnvironmentFog:
                    top = EnvironmentHazeColor(preset) * colorBrightness;
                    break;
                case GroundFogColorSource.MatchSceneFog:
                    top = preset.fogColor * colorBrightness;
                    break;
                case GroundFogColorSource.MatchVolumetricAlbedo:
                    top = preset.volumetricFogProfile != null
                        ? preset.volumetricFogProfile.albedo * preset.volumetricFogProfile.brightness * colorBrightness
                        : preset.fogColor;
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
                unlit = flatColor,
                densityMultiplier = densityMultiplier,
                heightMultiplier = heightMultiplier,
                tilingMultiplier = tilingMultiplier,
                lightingMultiplier = lightingMultiplier,
            };
        }

        /// <summary>
        /// Approximates the color of the haze the player actually sees. In this project that is mostly
        /// Unity's exp2 scene fog (RenderSettings.fogColor), tinted by VF2's distant fog where enabled and
        /// by the VF2 volume itself in proportion to its alpha (most profiles use ~0.05, i.e. nearly invisible).
        /// </summary>
        public static Color EnvironmentHazeColor(EnvironmentPreset preset)
        {
            Color haze = preset.fogColor;
            haze.a = 1f;

            VolumetricFogProfile profile = preset.volumetricFogProfile;
            if (profile == null)
                return haze;

            if (profile.distantFog)
            {
                Color distant = profile.distantFogColor;
                distant.a = 1f;
                haze = Color.Lerp(haze, distant, 0.5f);
            }

            if (profile.density > 0f)
            {
                Color volume = profile.albedo * profile.brightness;
                volume.a = 1f;
                haze = Color.Lerp(haze, volume, Mathf.Clamp01(profile.albedo.a) * 0.5f);
            }

            return haze;
        }
    }
}
