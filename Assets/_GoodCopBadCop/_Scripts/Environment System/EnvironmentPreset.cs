using System;
using UnityEngine;
using VolumetricFogAndMist2;

namespace GoodCopBadCop.EnvironmentSystem
{
    public enum AirborneWeather { None, Snow, Ash }

    [CreateAssetMenu(fileName = "EnvironmentPreset", menuName = "GoodCopBadCop/Environment Preset")]
    public class EnvironmentPreset : ScriptableObject
    {
        public Color fogColor;
        public VolumetricFogProfile volumetricFogProfile;
        public Material Skybox;
        public float fogDensity;
        public AirborneWeather airborneWeather;
        [Range(1f, 3f)] public float snowfallMultiplier = 1f;

        [System.Serializable]
        public struct AmbientLighting
        {
            public Color skyColor;
            public Color equatorColor;
            public Color groundColor;
        }

        public AmbientLighting ambientLighting;

        [Tooltip("Low-lying ground fog look for this preset (GroundFogVolume). Defaults to matching the visible environment fog.")]
        public GroundFogPresetSettings groundFog = new GroundFogPresetSettings();

        /// <summary>
        /// Editor only: raised when a preset is edited in the Inspector during Play Mode so
        /// <see cref="EnvironmentRenderAdapter"/> can re-apply it live.
        /// </summary>
        public static event Action<EnvironmentPreset> EditedInPlayMode;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (Application.isPlaying)
                EditedInPlayMode?.Invoke(this);
        }
#endif
    }

}
