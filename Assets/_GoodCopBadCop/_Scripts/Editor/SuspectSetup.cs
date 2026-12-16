using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Netcode.Components;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GoodCopBadCop.EditorTools
{
    // Author in a preview scene. Only explicit create/repair operations persist changes.
    internal static class SuspectSetup
    {
        const string Game = "Assets/_GoodCopBadCop/";
        const string NPC = Game + "_Prefabs/Characters/NPCs/";
        const string Root = NPC + "Root Prefab/Suspect.prefab";
        const string Data = Game + "_Data/Suspects/";
        const string Roster = Data + "Suspect Database/All Suspects.asset";

        static T Load<T>(string path) where T : Object =>
            AssetDatabase.LoadAssetAtPath<T>(path) ?? throw new InvalidOperationException("Missing " + path);

        static Transform Child(Transform parent, string path) =>
            parent.Find(path) ?? throw new InvalidOperationException($"Missing {parent.name}/{path}");

        static Component ComponentOf(Transform node, string type) =>
            node.GetComponents<Component>().Single(c => c && c.GetType().Name == type);

        static void SetReferences(Component component, string field, params Object[] values)
        {
            var so = new SerializedObject(component);
            var prop = so.FindProperty(field) ?? throw new InvalidOperationException(component.name + "." + field);
            if (prop.isArray)
            {
                prop.arraySize = values.Length;
                for (int i = 0; i < values.Length; i++)
                    prop.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
            }
            else prop.objectReferenceValue = values.Single();
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static ModelImporter Model(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith(Game + "_Models/", StringComparison.Ordinal)
                || path.Contains("..") || path.Contains("\\") || !path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Supply a project FBX under " + Game + "_Models/");
            return AssetImporter.GetAtPath(path) as ModelImporter ?? throw new ArgumentException("Missing FBX " + path);
        }

        sealed class Rig
        {
            public readonly Transform ModelRoot;
            public readonly Animator Animator;
            public readonly Dictionary<string, Transform> Bones = new Dictionary<string, Transform>();
            public readonly float Scale;
            public readonly SkinnedMeshRenderer Skin;

            public Rig(Transform node, string fbx, float scale, string bodyRenderer)
            {
                ModelRoot = node;
                var avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault(a => a.isValid && a.isHuman);
                if (!avatar) throw new InvalidOperationException("Import a valid Humanoid avatar first for " + fbx);
                var transforms = node.GetComponentsInChildren<Transform>(true).ToLookup(t => t.name);
                foreach (var mapping in avatar.humanDescription.human)
                {
                    var matches = transforms[mapping.boneName];
                    if (matches.Count() == 1) Bones[mapping.humanName] = matches.First();
                }
                Animator = node.GetComponent<Animator>() ?? node.gameObject.AddComponent<Animator>();
                Animator.avatar = avatar;
                Animator.runtimeAnimatorController = Load<RuntimeAnimatorController>(Game + "_Animators/NPC.controller");
                Animator.applyRootMotion = false;
                Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                PrefabUtility.RecordPrefabInstancePropertyModifications(Animator);
                node.localPosition = Vector3.zero;
                node.localRotation = Quaternion.identity;
                float height = node.InverseTransformPoint(Bone("Head").position).y;
                if (!(height > 0.001f)) throw new InvalidOperationException("Check rest pose and head height for " + fbx);
                Scale = scale > 0 ? scale : 2.3f / height;
                node.localScale = Vector3.one * Scale;
                PrefabUtility.RecordPrefabInstancePropertyModifications(node);
                Skin = string.IsNullOrEmpty(bodyRenderer)
                    ? node.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh)
                        .OrderByDescending(r => r.bones.Length).ThenByDescending(r => r.sharedMesh.vertexCount).First()
                    : Child(node, bodyRenderer).GetComponent<SkinnedMeshRenderer>();
                if (!Skin) throw new InvalidOperationException("Expected a skinned body renderer on " + bodyRenderer);
            }

            public Transform Bone(string alternatives)
            {
                foreach (var key in alternatives.Split('|'))
                    if (Bones.TryGetValue(key, out var bone)) return bone;
                throw new InvalidOperationException("Unmapped bone " + alternatives + " on " + ModelRoot.name);
            }
        }

        // Resolve reference fields from the pristine root, including nested array entries.
        static int Remap(Transform source, Transform target, Rig normal, Rig mutant)
        {
            var placeholder = Child(source, "Base Version/Creature2");
            var avatar = placeholder.GetComponent<Animator>().avatar;
            var human = avatar.humanDescription.human.ToDictionary(b => b.boneName, b => b.humanName);
            int count = 0;
            foreach (var c in source.GetComponentsInChildren<Component>(true))
            {
                if (!c || c is Transform || c.transform.IsChildOf(placeholder)) continue;
                var original = new SerializedObject(c);
                var it = original.GetIterator();
                while (it.Next(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var obj = it.objectReferenceValue;
                    var tr = obj is GameObject go ? go.transform : (obj as Component)?.transform;
                    if (!tr || !tr.IsChildOf(placeholder)) continue;
                    var path = AnimationUtility.CalculateTransformPath(c.transform, source);
                    if (path == "Mutated Version" && c.GetType().Name == "LegsAnimator") continue;
                    void Assign(Rig rig, Transform destination)
                    {
                        var mapped = tr == placeholder ? rig.ModelRoot :
                            human.TryGetValue(tr.name, out var key) ? rig.Bone(key) : rig.Skin.transform;
                        Object value = obj is GameObject ? (Object)mapped.gameObject : mapped.GetComponent(obj.GetType());
                        if (!value) throw new InvalidOperationException("Unresolved " + tr.name + "." + it.propertyPath);
                        var component = ComponentOf(destination, c.GetType().Name);
                        var so = new SerializedObject(component);
                        var prop = so.FindProperty(it.propertyPath);
                        if (prop == null && it.propertyPath.Contains(".Array."))
                        {
                            string array = it.propertyPath.Split(new[] { ".Array." }, StringSplitOptions.None)[0];
                            so.CopyFromSerializedProperty(original.FindProperty(array));
                            prop = so.FindProperty(it.propertyPath);
                        }
                        if (prop == null) throw new InvalidOperationException("Missing " + it.propertyPath);
                        prop.objectReferenceValue = value;
                        so.ApplyModifiedPropertiesWithoutUndo();
                        count++;
                    }
                    Assign(normal, path.Length == 0 ? target : Child(target, path));
                    if (path == "Base Version" && c.GetType().Name == "LegsAnimator")
                        Assign(mutant, Child(target, "Mutated Version"));
                }
            }
            if (count == 0) throw new InvalidOperationException("No placeholder references found on root");
            return count;
        }

        static void CheckAssetName(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                value.Contains("..") || value.Trim() != value || value.EndsWith("."))
                throw new ArgumentException("Invalid character or model name " + value);
        }

        static SuspectData NewData(string first, string last, string sex, SuspectSet roster)
        {
            var font = Load<TMPro.TMP_FontAsset>(Game + "_Fonts/My_handwriting SDF.asset");
            var data = ScriptableObject.CreateInstance<SuspectData>();
            data.FirstName = first;
            data.LastName = last;
            data.Sex = sex;
            data.handwritingFont = font;
            data.GivesPaperwork = data.IsResident = true;
            data.dailyInfectionProgression = new Vector2Int(8, 18);
            var random = new System.Random();
            do data.IDNumber = random.Next(1000000, 10000000).ToString();
            while (roster.suspects.Any(s => s && s.IDNumber == data.IDNumber));
            data.questionResponses = new[] { "Where are you coming from?", "Are you experiencing any symptoms?" }
                .Select(q => new SuspectData.QuestionResponseSet
                    { question = q, answer = "", mismatchAnswer = "", uncannyAnswer = "", cameraTrigger = "" }).ToArray();
            return data;
        }

        static Transform Attach(Transform parent, string fbx, string name, bool repair)
        {
            var source = Load<GameObject>(fbx);
            if (repair)
            {
                var existing = parent.Cast<Transform>().Single(t =>
                    PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject) == source);
                return existing;
            }
            var model = (GameObject)PrefabUtility.InstantiatePrefab(source, parent);
            model.name = name;
            PrefabUtility.RecordPrefabInstancePropertyModifications(model);
            return model.transform;
        }

        [CliCommand("gcbc_SuspectSetup", "Preview, import, create or repair a Good Cop Bad Cop suspect", Tags = new[] { "assets" })]
        public static object Run(string firstName, string baseFbx, string mutantFbx, string lastName = "",
            string mode = "preview", string sex = "", string bodyRenderer = "", float baseScale = 0,
            float mutantScale = 0, string variantName = "", string baseModel = "", string mutantModel = "")
        {
            return Execute(NPC, Data + "Suspect Datas/", Load<SuspectSet>(Roster), firstName, baseFbx, mutantFbx,
                lastName, mode, sex, bodyRenderer, baseScale, mutantScale, variantName, baseModel, mutantModel);
        }

        internal static object Execute(string prefabFolder, string dataFolder, SuspectSet roster,
            string firstName, string baseFbx, string mutantFbx, string lastName = "",
            string mode = "preview", string sex = "", string bodyRenderer = "", float baseScale = 0,
            float mutantScale = 0, string variantName = "", string baseModel = "", string mutantModel = "")
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("Use an idle Editor in Edit mode");
            if (!new[] { "preview", "import", "create", "repair", "previewRepair" }.Contains(mode))
                throw new ArgumentException("Unknown suspect setup mode");
            if (baseScale < 0 || mutantScale < 0 || float.IsInfinity(baseScale) || float.IsNaN(baseScale) || float.IsInfinity(mutantScale) || float.IsNaN(mutantScale))
                throw new ArgumentException("Scales must be finite and nonnegative");
            if (string.Equals(baseFbx, mutantFbx, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Supply two distinct models");
            var importers = new[] { Model(baseFbx), Model(mutantFbx) };
            if (mode == "import")
            {
                foreach (var importer in importers)
                {
                    if (importer.animationType == ModelImporterAnimationType.Human &&
                        AssetDatabase.LoadAllAssetsAtPath(importer.assetPath).OfType<Avatar>().Any(a => a.isHuman && a.isValid)) continue;
                    importer.animationType = ModelImporterAnimationType.Human;
                    importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                    importer.SaveAndReimport();
                }
                return new { mode, baseFbx, mutantFbx };
            }
            string full = (firstName + " " + lastName).Trim();
            if (string.IsNullOrEmpty(variantName)) variantName = "Suspect_" + full;
            if (string.IsNullOrEmpty(baseModel)) baseModel = full;
            if (string.IsNullOrEmpty(mutantModel)) mutantModel = full + " Mutant";
            foreach (var n in new[] { full, variantName, baseModel, mutantModel }) CheckAssetName(n);
            string prefabPath = prefabFolder + variantName + ".prefab";
            string dataPath = dataFolder + full + ".asset";
            bool repair = mode == "repair" || mode == "previewRepair";
            bool save = mode == "create" || mode == "repair";
            var source = Load<GameObject>(Root);
            if (!roster || roster.suspects == null) throw new InvalidOperationException("Missing suspect roster");
            if (repair && PrefabStageUtility.GetCurrentPrefabStage()?.assetPath == prefabPath)
                throw new InvalidOperationException("Close the open prefab stage before repair");
            if (repair && Load<SuspectData>(dataPath).CharacterPrefab &&
                Load<SuspectData>(dataPath).CharacterPrefab.gameObject != Load<GameObject>(prefabPath))
                throw new InvalidOperationException("Suspect data is already linked to a different character");
            if (mode == "create" && (File.Exists(prefabPath) || File.Exists(dataPath)))
                throw new InvalidOperationException("Destination exists. Use previewRepair on the existing pair.");
            if (repair && PrefabUtility.GetCorrespondingObjectFromSource(Load<GameObject>(prefabPath)) != source)
                throw new InvalidOperationException("Expected a variant of the root Suspect prefab");
            if (save && (EditorUtility.IsDirty(roster) || (repair && EditorUtility.IsDirty(Load<SuspectData>(dataPath)))))
                throw new InvalidOperationException("Resolve pending roster or data edits first");
            var scene = EditorSceneManager.NewPreviewScene();
            GameObject instance = null;
            SuspectData data = null;
            try
            {
                instance = repair ? PrefabUtility.LoadPrefabContents(prefabPath)
                    : (GameObject)PrefabUtility.InstantiatePrefab(source, scene);
                var root = instance.transform;
                if (!repair) instance.name = variantName;
                var b = Child(root, "Base Version");
                var m = Child(root, "Mutated Version");
                var placeholder = b.Find("Creature2");
                if (!repair && !placeholder) throw new InvalidOperationException("Root placeholder changed");
                var bt = Attach(b, baseFbx, baseModel, repair);
                var mt = Attach(m, mutantFbx, mutantModel, repair);
                var normal = new Rig(bt, baseFbx, repair && baseScale == 0 ? bt.localScale.x : baseScale, bodyRenderer);
                var mutant = new Rig(mt, mutantFbx, repair && mutantScale == 0 ? mt.localScale.x : mutantScale, "");
                int remapped = Remap(source.transform, root, normal, mutant);
                var net = mt.GetComponent<NetworkAnimator>() ?? mt.gameObject.AddComponent<NetworkAnimator>();
                net.AuthorityMode = NetworkAnimator.AuthorityModes.Server;
                SetReferences(net, "m_Animator", mutant.Animator);
                PrefabUtility.RecordPrefabInstancePropertyModifications(net);
                SetReferences(root.GetComponent<NetworkAnimator>(), "m_Animator", normal.Animator);
                SetReferences(ComponentOf(root, "MutantEnemy"), "animator", mutant.Animator);
                var anomalies = Child(root, "Anomaly Container/Mutation Anomalies");
                var bones = new[] { "Head", "UpperChest|Chest", "LeftShoulder", "Chest|Spine", "Neck|Head", "RightUpperArm", "LeftUpperArm" };
                SetReferences(ComponentOf(Child(anomalies, "Tumors"), "RandomTumorAnomaly"), "parentBones", bones.Select(normal.Bone).ToArray());
                SetReferences(ComponentOf(Child(anomalies, "Lesions"), "LesionAnomaly"), "renderers", normal.Skin);
                SetReferences(ComponentOf(Child(anomalies, "Blue Veins"), "BlueVeinsAnomaly"), "renderers", normal.Skin);
                if (placeholder) Object.DestroyImmediate(placeholder.gameObject);
                if (b.Find("Creature2") || !normal.Animator.avatar.isValid || !mutant.Animator.avatar.isValid ||
                    net.Animator != mutant.Animator || root.GetComponent<NetworkAnimator>().Animator != normal.Animator)
                    throw new InvalidOperationException("Unexpected rig or animator wiring");
                b.gameObject.SetActive(true);
                m.gameObject.SetActive(false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(b.gameObject);
                PrefabUtility.RecordPrefabInstancePropertyModifications(m.gameObject);
                data = repair ? Load<SuspectData>(dataPath) : NewData(firstName, lastName, sex, roster);
                if (save)
                {
                    if (!repair)
                    {
                        AssetDatabase.CreateAsset(data, dataPath);
                        if (!EditorUtility.IsPersistent(data)) throw new InvalidOperationException("Could not create " + dataPath);
                    }
                    SetReferences(root.GetComponent<SuspectCharacter>(), "suspectData", data);
                    var saved = PrefabUtility.SaveAsPrefabAsset(instance, prefabPath, out bool ok);
                    if (!ok || !saved || PrefabUtility.GetCorrespondingObjectFromSource(saved) != source)
                        throw new InvalidOperationException("Verify variant and data before retrying " + prefabPath);
                    data.CharacterPrefab = saved.GetComponent<SuspectCharacter>();
                    if (!data.CharacterPrefab || data.CharacterPrefab.Data != data)
                        throw new InvalidOperationException("Variant SuspectData link did not persist");
                    EditorUtility.SetDirty(data);
                    AssetDatabase.SaveAssetIfDirty(data);
                    if (!roster.suspects.Contains(data))
                    {
                        roster.suspects.Add(data);
                        EditorUtility.SetDirty(roster);
                        AssetDatabase.SaveAssetIfDirty(roster);
                    }
                }
                return new { mode, prefabPath, dataPath, remapped, baseScale = normal.Scale, mutantScale = mutant.Scale,
                    skin = AnimationUtility.CalculateTransformPath(normal.Skin.transform, bt),
                    baseBones = normal.Bones.Count, mutantBones = mutant.Bones.Count,
                    rosterEntries = roster.suspects.Count(s => s == data), saved = save };
            }
            finally
            {
                if (data && !EditorUtility.IsPersistent(data)) Object.DestroyImmediate(data);
                if (repair && instance) PrefabUtility.UnloadPrefabContents(instance);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
