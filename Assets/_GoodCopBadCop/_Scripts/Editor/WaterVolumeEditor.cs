using GoodCopBadCop.EnvironmentSystem;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Inspector for <see cref="WaterVolume"/>: adds a button that spawns a Void <see cref="WaterVolumeBox"/>
/// straddling the water surface, at the Scene view's focus point when it lies over a Water box.
/// </summary>
[CustomEditor(typeof(WaterVolume))]
public sealed class WaterVolumeEditor : Editor
{
    private const string SizePrefKey = "GCBC.WaterVolume.VoidSize";
    private static readonly Vector3 DefaultVoidSize = new Vector3(20f, 10f, 20f);

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var volume = (WaterVolume)target;
        WaterVolumeBox[] boxes = volume.GetComponentsInChildren<WaterVolumeBox>(true);
        int waterCount = 0, voidCount = 0;
        foreach (WaterVolumeBox b in boxes)
        {
            if (b.Mode == WaterVolumeBox.BoxMode.Water) waterCount++;
            else voidCount++;
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField($"Water boxes: {waterCount}    Voids: {voidCount}", EditorStyles.miniLabel);
        if (voidCount > WaterVolumeBox.MaxShaderVoids)
            EditorGUILayout.HelpBox($"Only {WaterVolumeBox.MaxShaderVoids} voids can cut the water surface at once.", MessageType.Warning);

        Vector3 size = GetVoidSize();
        EditorGUI.BeginChangeCheck();
        size = EditorGUILayout.Vector3Field("New Void Size (m)", size);
        if (EditorGUI.EndChangeCheck())
            SetVoidSize(size);

        using (new EditorGUI.DisabledScope(waterCount == 0))
        {
            if (GUILayout.Button("Add Void", GUILayout.Height(26)))
                SpawnVoid(volume, size, voidCount + 1);
        }
        if (waterCount == 0)
            EditorGUILayout.HelpBox("Add a Water box first; voids are placed on its surface.", MessageType.Info);
    }

    private static void SpawnVoid(WaterVolume volume, Vector3 worldSize, int number)
    {
        Vector3 position = GetSpawnPosition(volume);

        var go = new GameObject($"Void {number}");
        go.SetActive(false); // register as a Void (not Water) when it first enables
        Undo.RegisterCreatedObjectUndo(go, "Add Water Void");
        Transform t = go.transform;
        t.SetParent(volume.transform, false);
        t.position = position;
        t.rotation = volume.transform.rotation;

        Vector3 parentScale = volume.transform.lossyScale;
        t.localScale = new Vector3(
            worldSize.x / SafeScale(parentScale.x),
            worldSize.y / SafeScale(parentScale.y),
            worldSize.z / SafeScale(parentScale.z));

        WaterVolumeBox box = go.AddComponent<WaterVolumeBox>();
        var so = new SerializedObject(box);
        so.FindProperty("mode").enumValueIndex = (int)WaterVolumeBox.BoxMode.Void;
        so.ApplyModifiedPropertiesWithoutUndo();

        go.SetActive(true);
        volume.MarkDirty();

        Selection.activeGameObject = go;
        EditorGUIUtility.PingObject(go);
    }

    /// <summary>
    /// Scene view pivot projected onto the surface of the Water box below/above it; otherwise the top
    /// centre of the first Water box.
    /// </summary>
    private static Vector3 GetSpawnPosition(WaterVolume volume)
    {
        WaterVolumeBox first = null;
        SceneView view = SceneView.lastActiveSceneView;
        Vector3? pivot = view != null ? view.pivot : (Vector3?)null;

        foreach (WaterVolumeBox b in volume.GetComponentsInChildren<WaterVolumeBox>(true))
        {
            if (b.Mode != WaterVolumeBox.BoxMode.Water) continue;
            if (first == null) first = b;
            if (pivot == null) continue;

            Vector3 local = b.transform.InverseTransformPoint(pivot.Value);
            if (Mathf.Abs(local.x) <= 0.5f && Mathf.Abs(local.z) <= 0.5f)
                return new Vector3(pivot.Value.x, b.TopY, pivot.Value.z);
        }

        return first != null ? first.transform.TransformPoint(new Vector3(0f, 0.5f, 0f)) : volume.transform.position;
    }

    private static float SafeScale(float s) => Mathf.Abs(s) < 1e-5f ? 1f : s;

    private static Vector3 GetVoidSize()
    {
        string raw = EditorPrefs.GetString(SizePrefKey, string.Empty);
        string[] parts = raw.Split(',');
        if (parts.Length == 3 &&
            float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) &&
            float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y) &&
            float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
            return new Vector3(x, y, z);
        return DefaultVoidSize;
    }

    private static void SetVoidSize(Vector3 size)
    {
        size = Vector3.Max(size, new Vector3(0.1f, 0.1f, 0.1f));
        EditorPrefs.SetString(SizePrefKey, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0},{1},{2}", size.x, size.y, size.z));
    }
}
