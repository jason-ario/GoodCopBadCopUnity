// Run in Main with unity command script eval --file Tools/Unity/CheckCheckpointLighting.cs
// Check the saved base grade. Weather, injury and dialogue can vary the live stack.
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

const string root = "Assets/_GoodCopBadCop/";
var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(
    root + "_Scenes/SampleScene/Intro Post Processing.asset");
var failures = new List<string>();
if (!profile) throw new InvalidOperationException("Missing checkpoint volume profile");
var volume = UnityEngine.Object.FindObjectsByType<Volume>().FirstOrDefault(v =>
    v.gameObject.scene.name == "Main" && v.sharedProfile == profile && v.isGlobal && v.isActiveAndEnabled);
if (!volume || !Mathf.Approximately(volume.weight, 1))
    failures.Add("Main needs an active global checkpoint volume at full weight");

var player = AssetDatabase.LoadAssetAtPath<GameObject>(root + "_Prefabs/Game Systems/Player.prefab");
if (!player.GetComponentsInChildren<UniversalAdditionalCameraData>(true).Any(c =>
    c.renderType == CameraRenderType.Base && c.renderPostProcessing &&
    volume && (c.volumeLayerMask.value & (1 << volume.gameObject.layer)) != 0))
    failures.Add("Player camera cannot see checkpoint post-processing");

void Check(string name, FloatParameter setting, float value)
{
    if (!setting.overrideState || !Mathf.Approximately(setting.value, value))
        failures.Add($"{name} should override to {value}, found {setting.value} (override {setting.overrideState})");
}
if (profile.TryGet(out ColorAdjustments color) && color.active)
{
    Check("Exposure", color.postExposure, 1.22f);
    Check("Contrast", color.contrast, 30.1f);
    Check("Hue", color.hueShift, -1);
    Check("Saturation", color.saturation, 22);
}
else failures.Add("Color adjustments disabled");
if (profile.TryGet(out Bloom bloom) && bloom.active)
{
    Check("Bloom threshold", bloom.threshold, .9f);
    Check("Bloom intensity", bloom.intensity, .1f);
    Check("Bloom scatter", bloom.scatter, 1);
}
else failures.Add("Bloom disabled");
if (profile.TryGet(out Vignette vignette) && vignette.active)
{
    Check("Vignette intensity", vignette.intensity, .485f);
    Check("Vignette smoothness", vignette.smoothness, .169f);
}
else failures.Add("Vignette disabled");
if (!profile.TryGet(out ShadowsMidtonesHighlights tone) || !tone.active ||
    !tone.shadows.overrideState || tone.shadows.value != new Vector4(1,.96f,.94f,-.006f) ||
    !tone.midtones.overrideState || tone.midtones.value != new Vector4(1,.915f,.9f,.085f))
    failures.Add("Shadow or midtone balance changed");
if (failures.Count > 0) throw new InvalidOperationException(string.Join("\n", failures));
return "Checkpoint lighting verified on Main and the player prefab";
