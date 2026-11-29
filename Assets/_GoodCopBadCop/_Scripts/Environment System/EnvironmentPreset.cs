using UnityEngine;
using VolumetricFogAndMist2;

namespace GoodCopBadCop.EnvironmentSystem
{
    [CreateAssetMenu(fileName = "EnvironmentPreset", menuName = "GoodCopBadCop/Environment Preset")]
    public class EnvironmentPreset : ScriptableObject
    {
        public Color fogColor;
        public VolumetricFogProfile volumetricFogProfile;
        public Material Skybox;
        public float fogDensity;

        [System.Serializable]
        public struct AmbientLighting
        {
            public Color skyColor;
            public Color equatorColor;
            public Color groundColor;
        }

        public AmbientLighting ambientLighting;

        [Tooltip("Low-lying ground fog look for this preset (GroundFogVolume). Defaults to matching the volumetric fog color.")]
        public GroundFogPresetSettings groundFog = new GroundFogPresetSettings();
    }

}
