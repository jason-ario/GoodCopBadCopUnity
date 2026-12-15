using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace GoodCopBadCop.Editor
{
    /// <summary>
    /// Anomaly Lab settings panel: edit an anomaly's serialized settings on the preview copy (live), then save them
    /// as an override on this character's prefab or as the default on the root suspect prefab every variant inherits.
    ///
    /// Prefab layers: the default is the root of the character prefab's variant chain (the root Suspect prefab);
    /// the character prefab is the variant the SuspectData points at. Characters that are not variants have no
    /// separate default, so only "Save to Character" applies.
    /// </summary>
    public sealed partial class AnomalyLabWindow
    {
        private static readonly Color UnsavedColor = new(1f, 0.62f, 0.2f);
        private static readonly Color OverrideColor = new(0.35f, 0.65f, 1f);
        private const float SettingsLabelWidth = 140f;

        // Index of each preview anomaly among the prefab's anomalies (recorded right after Instantiate, before any
        // Awake re-parents things, so it matches the asset's GetComponentsInChildren order).
        private readonly Dictionary<Anomaly, int> anomalyAssetIndex = new();
        private readonly HashSet<Anomaly> expandedSettings = new();
        private readonly Dictionary<Anomaly, SerializedObject> previewObjects = new();
        private readonly Dictionary<Anomaly, SerializedObject> characterObjects = new();
        private readonly Dictionary<Anomaly, SerializedObject> defaultObjects = new();

        private void RecordAnomalyAssetIndices()
        {
            anomalyAssetIndex.Clear();
            if (instance == null)
                return;

            Anomaly[] all = instance.GetComponentsInChildren<Anomaly>(true);
            for (int i = 0; i < all.Length; i++)
                anomalyAssetIndex[all[i]] = i;
        }

        private void ClearSettingsCaches()
        {
            anomalyAssetIndex.Clear();
            expandedSettings.Clear();
            DisposeAll(previewObjects);
            InvalidateAssetObjects();
        }

        /// <summary>Prefab assets were rewritten: drop cached SerializedObjects on them.</summary>
        private void InvalidateAssetObjects()
        {
            DisposeAll(characterObjects);
            DisposeAll(defaultObjects);
        }

        private static void DisposeAll(Dictionary<Anomaly, SerializedObject> objects)
        {
            foreach (SerializedObject so in objects.Values)
                so?.Dispose();
            objects.Clear();
        }

        // ------------------------------------------------------------------ Prefab lookup

        private Anomaly GetCharacterAsset(Anomaly anomaly)
        {
            if (current?.Prefab == null || anomaly == null || !anomalyAssetIndex.TryGetValue(anomaly, out int index))
                return null;

            Anomaly[] all = current.Prefab.GetComponentsInChildren<Anomaly>(true);
            return index < all.Length && all[index] != null && all[index].GetType() == anomaly.GetType() ? all[index] : null;
        }

        /// <summary>Root of the character prefab's variant chain (the root Suspect prefab), or null if it is not a variant.</summary>
        private GameObject GetDefaultPrefabRoot()
        {
            GameObject character = current?.Prefab != null ? current.Prefab.gameObject : null;
            GameObject root = character;
            while (root != null && PrefabUtility.GetPrefabAssetType(root) == PrefabAssetType.Variant)
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(root);
                if (source == null || source == root)
                    break;
                root = source;
            }

            return root == character ? null : root;
        }

        /// <summary>The same anomaly component on the default prefab, or null if the character added it itself.</summary>
        private static Anomaly GetDefaultAsset(Anomaly characterAsset, GameObject defaultRoot)
        {
            if (characterAsset == null || defaultRoot == null)
                return null;

            string defaultPath = AssetDatabase.GetAssetPath(defaultRoot);
            Component component = characterAsset;
            for (int guard = 0; guard < 16 && component != null; guard++)
            {
                Component source = PrefabUtility.GetCorrespondingObjectFromSource(component);
                if (source == null || source == component)
                    return null;
                if (AssetDatabase.GetAssetPath(source) == defaultPath)
                    return source as Anomaly;
                component = source;
            }

            return null;
        }

        private static SerializedObject GetCached(Dictionary<Anomaly, SerializedObject> cache, Anomaly key, UnityEngine.Object target)
        {
            if (target == null)
                return null;

            if (cache.TryGetValue(key, out SerializedObject so) && so != null && so.targetObject == target)
                return so;

            so?.Dispose();
            so = new SerializedObject(target);
            cache[key] = so;
            return so;
        }

        // ------------------------------------------------------------------ GUI

        private void DrawSettingsToggle(Anomaly anomaly)
        {
            bool open = expandedSettings.Contains(anomaly);
            var content = new GUIContent(EditorGUIUtility.IconContent("SettingsIcon").image, "Edit this anomaly's settings");
            bool next = GUILayout.Toggle(open, content, EditorStyles.iconButton, GUILayout.Width(18f));
            if (next == open)
                return;

            if (next)
                expandedSettings.Add(anomaly);
            else
                expandedSettings.Remove(anomaly);
        }

        private void DrawAnomalySettings(Anomaly anomaly)
        {
            Anomaly characterAsset = GetCharacterAsset(anomaly);
            GameObject defaultRoot = GetDefaultPrefabRoot();
            Anomaly defaultAsset = GetDefaultAsset(characterAsset, defaultRoot);

            SerializedObject preview = GetCached(previewObjects, anomaly, anomaly);
            SerializedObject character = GetCached(characterObjects, anomaly, characterAsset);
            SerializedObject defaults = GetCached(defaultObjects, anomaly, defaultAsset);
            preview.Update();
            character?.Update();
            defaults?.Update();

            var unsaved = new List<string>();
            var overrides = new List<string>();

            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = SettingsLabelWidth;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (character == null)
                    EditorGUILayout.HelpBox("Couldn't match this anomaly to the character prefab; edits only affect the preview.", MessageType.Warning);

                EditorGUI.BeginChangeCheck();
                SerializedProperty property = preview.GetIterator();
                bool enterChildren = true;
                while (property.NextVisible(enterChildren))
                {
                    enterChildren = false;
                    if (property.propertyPath == "m_Script")
                        continue;

                    SerializedProperty saved = character?.FindProperty(property.propertyPath);
                    // Fields pointing at objects inside the character can't be copied from the preview copy.
                    bool locked = HasSceneReference(property);
                    bool isUnsaved = !locked && saved != null && !SerializedProperty.DataEquals(property, saved);
                    bool isOverride = !locked && defaults != null && saved != null && saved.prefabOverride;
                    if (isUnsaved) unsaved.Add(property.propertyPath);
                    if (isOverride) overrides.Add(property.propertyPath);

                    Rect rect = EditorGUILayout.GetControlRect(true, EditorGUI.GetPropertyHeight(property, true));
                    if (isUnsaved || isOverride)
                        EditorGUI.DrawRect(new Rect(rect.x - 4f, rect.y, 2f, rect.height), isUnsaved ? UnsavedColor : OverrideColor);

                    using (new EditorGUI.DisabledScope(locked))
                        EditorGUI.PropertyField(rect, property, true);
                }

                if (EditorGUI.EndChangeCheck())
                    preview.ApplyModifiedPropertiesWithoutUndo();

                EditorGUIUtility.labelWidth = previousLabelWidth;
                DrawSettingsLegend(defaults != null);
                DrawSettingsButtons(anomaly, characterAsset, defaultRoot, defaultAsset, unsaved, overrides);
            }

            EditorGUIUtility.labelWidth = previousLabelWidth;
        }

        private static void DrawSettingsLegend(bool hasDefault)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawLegendSwatch(UnsavedColor, "Unsaved", "Changed in the preview, not saved to any prefab yet.");
                if (hasDefault)
                    DrawLegendSwatch(OverrideColor, "Character override", "This character's prefab overrides the default (root Suspect prefab).");
                GUILayout.FlexibleSpace();
            }

            EditorGUILayout.LabelField("Most settings take effect on Replay.", EditorStyles.centeredGreyMiniLabel);
        }

        private static void DrawLegendSwatch(Color color, string label, string tooltip)
        {
            Rect swatch = GUILayoutUtility.GetRect(8f, 8f, GUILayout.Width(8f), GUILayout.Height(14f));
            EditorGUI.DrawRect(new Rect(swatch.x, swatch.y + 4f, 8f, 8f), color);
            GUILayout.Label(new GUIContent(label, tooltip), EditorStyles.miniLabel);
        }

        private void DrawSettingsButtons(Anomaly anomaly, Anomaly characterAsset, GameObject defaultRoot, Anomaly defaultAsset,
            List<string> unsaved, List<string> overrides)
        {
            string characterPath = characterAsset != null ? AssetDatabase.GetAssetPath(characterAsset) : string.Empty;
            string defaultPath = defaultRoot != null ? AssetDatabase.GetAssetPath(defaultRoot) : string.Empty;

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(characterAsset == null || unsaved.Count == 0))
                {
                    string tip = defaultAsset != null
                        ? $"Save the changed settings as overrides on this character only.\n{characterPath}"
                        : $"Save the changed settings to this character's prefab.\n{characterPath}";
                    if (GUILayout.Button(new GUIContent("Save to Character", tip), EditorStyles.miniButtonLeft))
                        SaveToCharacter(anomaly, unsaved);
                }

                using (new EditorGUI.DisabledScope(defaultAsset == null || unsaved.Count == 0))
                {
                    string tip = defaultAsset != null
                        ? $"Save the changed settings as the default for every character that doesn't override them.\n{defaultPath}"
                        : defaultRoot == null
                            ? "This character's prefab isn't a variant, so it has no separate default."
                            : "This anomaly was added on the character's prefab, so the default prefab doesn't have it.";
                    if (GUILayout.Button(new GUIContent("Save as Default", tip), EditorStyles.miniButtonRight))
                        SaveAsDefault(anomaly, unsaved);
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(unsaved.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent("Discard", "Restore the preview to the character prefab's saved values."), EditorStyles.miniButtonLeft))
                        PullFromCharacter(anomaly, unsaved);
                }

                using (new EditorGUI.DisabledScope(overrides.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent($"Clear Overrides ({overrides.Count})", "Remove this character's overrides on this anomaly so it uses the default values."), EditorStyles.miniButtonRight))
                        ClearCharacterOverrides(anomaly, overrides);
                }
            }
        }

        // ------------------------------------------------------------------ Saving

        private void SaveToCharacter(Anomaly anomaly, List<string> paths)
        {
            Anomaly characterAsset = GetCharacterAsset(anomaly);
            if (characterAsset == null || paths.Count == 0)
                return;

            SerializedObject preview = GetCached(previewObjects, anomaly, anomaly);
            SerializedObject defaults = GetCached(defaultObjects, anomaly, GetDefaultAsset(characterAsset, GetDefaultPrefabRoot()));
            preview.Update();
            defaults?.Update();

            // A value equal to the default is saved by removing the override, so the character keeps inheriting.
            var copy = new List<string>();
            var revert = new List<string>();
            foreach (string path in paths)
            {
                SerializedProperty defaultProperty = defaults?.FindProperty(path);
                if (defaultProperty != null && SerializedProperty.DataEquals(preview.FindProperty(path), defaultProperty))
                    revert.Add(path);
                else
                    copy.Add(path);
            }

            bool ok = EditPrefabComponent(current.Prefab.gameObject, characterAsset, so =>
            {
                CopyProperties(preview, so, copy);
                RevertOverrides(so, revert);
            });

            InvalidateAssetObjects();
            status = ok ? $"Saved {paths.Count} {Pretty(anomaly)} setting(s) to {current.FileName}." : $"Couldn't save {Pretty(anomaly)} to {current.FileName}.";
        }

        private void SaveAsDefault(Anomaly anomaly, List<string> paths)
        {
            Anomaly characterAsset = GetCharacterAsset(anomaly);
            GameObject defaultRoot = GetDefaultPrefabRoot();
            Anomaly defaultAsset = GetDefaultAsset(characterAsset, defaultRoot);
            if (defaultAsset == null || paths.Count == 0)
                return;

            if (!EditorUtility.DisplayDialog("Save as Default",
                    $"Write {paths.Count} {Pretty(anomaly)} setting(s) to '{defaultRoot.name}'?\n\n" +
                    "Every character that doesn't override these settings will use the new values. " +
                    $"{current.FileName}'s own overrides on them are cleared so it uses the default too; other characters' overrides are kept.",
                    "Save as Default", "Cancel"))
                return;

            SerializedObject preview = GetCached(previewObjects, anomaly, anomaly);
            preview.Update();

            bool ok = EditPrefabComponent(defaultRoot, defaultAsset, so => CopyProperties(preview, so, paths));

            // The base prefab was rewritten (and the variant reimported): look the character component up again.
            InvalidateAssetObjects();
            characterAsset = GetCharacterAsset(anomaly);
            if (ok && characterAsset != null)
            {
                SerializedObject character = new SerializedObject(characterAsset);
                var revert = paths.FindAll(p => character.FindProperty(p) is { prefabOverride: true });
                character.Dispose();

                if (revert.Count > 0)
                    ok = EditPrefabComponent(current.Prefab.gameObject, characterAsset, so => RevertOverrides(so, revert));
                InvalidateAssetObjects();
            }

            status = ok ? $"Saved {paths.Count} {Pretty(anomaly)} setting(s) as the default on {defaultRoot.name}." : $"Couldn't save {Pretty(anomaly)} defaults.";
        }

        private void ClearCharacterOverrides(Anomaly anomaly, List<string> paths)
        {
            Anomaly characterAsset = GetCharacterAsset(anomaly);
            if (characterAsset == null || paths.Count == 0)
                return;

            if (!EditorUtility.DisplayDialog("Clear Overrides",
                    $"Remove {paths.Count} {Pretty(anomaly)} override(s) from {current.FileName}? It will use the default values instead.",
                    "Clear", "Cancel"))
                return;

            bool ok = EditPrefabComponent(current.Prefab.gameObject, characterAsset, so => RevertOverrides(so, paths));
            InvalidateAssetObjects();
            PullFromCharacter(anomaly, paths);
            status = ok ? $"Cleared {paths.Count} {Pretty(anomaly)} override(s) on {current.FileName}." : $"Couldn't clear overrides on {current.FileName}.";
        }

        /// <summary>Copies the character prefab's saved values back onto the preview copy.</summary>
        private void PullFromCharacter(Anomaly anomaly, List<string> paths)
        {
            SerializedObject character = GetCached(characterObjects, anomaly, GetCharacterAsset(anomaly));
            if (character == null)
                return;

            character.Update();
            SerializedObject preview = GetCached(previewObjects, anomaly, anomaly);
            preview.Update();
            CopyProperties(character, preview, paths);
        }

        private static void CopyProperties(SerializedObject from, SerializedObject to, List<string> paths)
        {
            foreach (string path in paths)
            {
                SerializedProperty source = from.FindProperty(path);
                if (source != null)
                    to.CopyFromSerializedProperty(source);
            }

            to.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void RevertOverrides(SerializedObject so, List<string> paths)
        {
            foreach (string path in paths)
            {
                SerializedProperty property = so.FindProperty(path);
                if (property != null && property.prefabOverride)
                    PrefabUtility.RevertPropertyOverride(property, InteractionMode.AutomatedAction);
            }
        }

        /// <summary>
        /// Opens the prefab's contents, edits the component matching <paramref name="target"/> (same type and order),
        /// and saves the prefab. Editing a variant's contents records the changes as overrides on that variant.
        /// </summary>
        private static bool EditPrefabComponent(GameObject prefabRoot, Component target, Action<SerializedObject> edit)
        {
            if (prefabRoot == null || target == null)
                return false;

            string path = AssetDatabase.GetAssetPath(prefabRoot);
            Type type = target.GetType();
            int index = Array.IndexOf(prefabRoot.GetComponentsInChildren(type, true), target);
            if (string.IsNullOrEmpty(path) || index < 0)
                return false;

            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                Component[] all = contents.GetComponentsInChildren(type, true);
                if (index >= all.Length)
                    return false;

                using (var so = new SerializedObject(all[index]))
                    edit(so);

                PrefabUtility.SaveAsPrefabAsset(contents, path, out bool success);
                return success;
            }
            catch (Exception exception)
            {
                Debug.LogError($"[Anomaly Lab] Saving {type.Name} to '{path}' failed: {exception.Message}");
                return false;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        /// <summary>True if the property (or anything inside it) references a non-asset object, i.e. part of the preview copy.</summary>
        private static bool HasSceneReference(SerializedProperty property)
        {
            SerializedProperty it = property.Copy();
            SerializedProperty end = property.GetEndProperty(true);
            do
            {
                if (it.propertyType == SerializedPropertyType.ObjectReference)
                {
                    UnityEngine.Object value = it.objectReferenceValue;
                    if (value != null && !EditorUtility.IsPersistent(value))
                        return true;
                }
            }
            while (it.Next(true) && !SerializedProperty.EqualContents(it, end));

            return false;
        }
    }
}
