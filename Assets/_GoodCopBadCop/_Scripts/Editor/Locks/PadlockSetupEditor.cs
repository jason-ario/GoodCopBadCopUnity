using System.Collections.Generic;
using System.Text.RegularExpressions;

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GoodCopBadCop.Editor.Locks
{
    /// <summary>
    /// Editor helpers that add a <see cref="LockController"/> padlock to a gate/door (any ILockable
    /// with a <c>_lockController</c> field) and create keys that match a padlock's Lock ID.
    /// The padlock is placed using the pose of an existing padlock on the same kind of target
    /// (e.g. Gate (9)'s "Lock (1)"), so new gates get the same look.
    /// </summary>
    public static class PadlockSetupUtility
    {
        public const string LockPrefabPath = "Assets/_GoodCopBadCop/_Prefabs/Lock.prefab";
        public const string KeyPrefabPath  = "Assets/_GoodCopBadCop/_Prefabs/Key.prefab";

        private const string TargetPadlockField = "_lockController";
        private const string UndoName           = "Add Padlock";

        // ── Queries ───────────────────────────────────────────────────────────

        /// <summary>The padlock assigned to (or targeting) <paramref name="target"/>, if any.</summary>
        public static LockController FindPadlock(MonoBehaviour target)
        {
            if (target == null) return null;

            var so   = new SerializedObject(target);
            var prop = so.FindProperty(TargetPadlockField);
            if (prop != null && prop.objectReferenceValue is LockController assigned)
                return assigned;

            foreach (LockController padlock in AllPadlocks())
                if (padlock.LockableTarget == target)
                    return padlock;

            return null;
        }

        private static LockController[] AllPadlocks() =>
            Object.FindObjectsByType<LockController>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        // ── Add padlock ───────────────────────────────────────────────────────

        public static LockController AddPadlock(MonoBehaviour target)
        {
            if (target == null || target is not ILockable)
            {
                Debug.LogError("[PadlockSetup] Target must implement ILockable.");
                return null;
            }

            if (EditorUtility.IsPersistent(target))
            {
                EditorUtility.DisplayDialog(UndoName, "Open the scene (or prefab) containing this door first.", "OK");
                return null;
            }

            LockController existing = FindPadlock(target);
            if (existing != null)
            {
                Debug.LogWarning($"[PadlockSetup] '{target.name}' already has padlock '{existing.name}'.", existing);
                Selection.activeGameObject = existing.gameObject;
                return existing;
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(LockPrefabPath);
            if (prefab == null)
            {
                Debug.LogError($"[PadlockSetup] Lock prefab not found at '{LockPrefabPath}'.");
                return null;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            int undoGroup = Undo.GetCurrentGroup();

            var scene  = target.gameObject.scene;
            var go     = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            Undo.RegisterCreatedObjectUndo(go, UndoName);

            Transform parent = target.transform.parent;
            if (parent != null)
                go.transform.SetParent(parent, false);
            go.transform.SetSiblingIndex(target.transform.GetSiblingIndex() + 1);
            go.name = $"Lock ({target.name})";

            PlaceLikeReference(go.transform, target);

            var padlock = go.GetComponent<LockController>();
            var lockSo  = new SerializedObject(padlock);
            SetIfNull(lockSo, "lockAnimator", go.GetComponent<Animator>());
            SetIfNull(lockSo, "audioSource",  go.GetComponent<AudioSource>());
            lockSo.FindProperty("lockableTarget").objectReferenceValue = target;
            lockSo.FindProperty("_lockId").stringValue = MakeUniqueLockId(target, padlock);
            lockSo.ApplyModifiedPropertiesWithoutUndo();

            var targetSo   = new SerializedObject(target);
            var targetProp = targetSo.FindProperty(TargetPadlockField);
            if (targetProp != null)
            {
                targetProp.objectReferenceValue = padlock;
                targetSo.ApplyModifiedProperties();
            }
            else
            {
                Debug.LogWarning($"[PadlockSetup] {target.GetType().Name} has no '{TargetPadlockField}' field; " +
                                 "the padlock still locks it via ILockable, but spawn-order safety is not wired.", target);
            }

            Undo.CollapseUndoOperations(undoGroup);
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);

            Debug.Log($"[PadlockSetup] Added padlock '{go.name}' (Lock ID '{padlock.LockId}') to '{target.name}'.", go);
            return padlock;
        }

        /// <summary>
        /// Copies the target-relative pose of an existing padlock on the same kind of target (same
        /// prefab source preferred). Falls back to the centre of the target's renderers.
        /// </summary>
        private static void PlaceLikeReference(Transform padlock, MonoBehaviour target)
        {
            LockController reference = FindReferencePadlock(target);
            Transform t = target.transform;

            if (reference == null)
            {
                var renderers = target.GetComponentsInChildren<Renderer>();
                Vector3 centre = t.position;
                if (renderers.Length > 0)
                {
                    Bounds b = renderers[0].bounds;
                    foreach (Renderer r in renderers) b.Encapsulate(r.bounds);
                    centre = b.center;
                }
                padlock.SetPositionAndRotation(centre, t.rotation);
                Debug.LogWarning($"[PadlockSetup] No reference padlock on another {target.GetType().Name}; " +
                                 "placed at the target's centre — adjust it by hand.", padlock);
                return;
            }

            Transform rt = reference.LockableTarget.transform;
            Transform rl = reference.transform;

            Vector3    pos = t.TransformPoint(rt.InverseTransformPoint(rl.position));
            Quaternion rot = t.rotation * (Quaternion.Inverse(rt.rotation) * rl.rotation);
            padlock.SetPositionAndRotation(pos, rot);

            float refMag = rt.lossyScale.magnitude;
            float factor = refMag > 0.0001f ? t.lossyScale.magnitude / refMag : 1f;

            if (rl.parent == padlock.parent)
            {
                padlock.localScale = rl.localScale * factor;
            }
            else
            {
                Vector3 desired = rl.lossyScale * factor;
                Vector3 parentScale = padlock.parent != null ? padlock.parent.lossyScale : Vector3.one;
                padlock.localScale = new Vector3(
                    desired.x / Mathf.Max(parentScale.x, 0.0001f),
                    desired.y / Mathf.Max(parentScale.y, 0.0001f),
                    desired.z / Mathf.Max(parentScale.z, 0.0001f));
            }
        }

        private static LockController FindReferencePadlock(MonoBehaviour target)
        {
            string targetSource = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(target.gameObject);
            LockController sameType = null;

            foreach (LockController padlock in AllPadlocks())
            {
                MonoBehaviour other = padlock.LockableTarget;
                if (other == null || other == target || other.GetType() != target.GetType()) continue;

                if (!string.IsNullOrEmpty(targetSource)
                    && PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(other.gameObject) == targetSource)
                    return padlock;

                sameType ??= padlock;
            }

            return sameType;
        }

        // ── Keys ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Creates a Key (from <see cref="KeyPrefabPath"/>) next to the padlock whose Lock ID matches
        /// it. Generates a Lock ID first if the padlock has none. Move the key where players find it.
        /// </summary>
        public static KeyController AddMatchingKey(LockController padlock)
        {
            if (padlock == null || EditorUtility.IsPersistent(padlock)) return null;

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(KeyPrefabPath);
            if (prefab == null)
            {
                Debug.LogError($"[PadlockSetup] Key prefab not found at '{KeyPrefabPath}'.");
                return null;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Add Matching Key");
            int undoGroup = Undo.GetCurrentGroup();

            EnsureLockId(padlock);

            var scene = padlock.gameObject.scene;
            var go    = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            Undo.RegisterCreatedObjectUndo(go, "Add Matching Key");

            if (padlock.transform.parent != null)
                go.transform.SetParent(padlock.transform.parent, true);
            go.transform.position = padlock.transform.position + Vector3.up * 0.3f;
            go.name = $"Key ({padlock.LockId})";

            var keySo = new SerializedObject(go.GetComponent<KeyController>());
            keySo.FindProperty("_lockId").stringValue = padlock.LockId;
            keySo.ApplyModifiedPropertiesWithoutUndo();

            Undo.CollapseUndoOperations(undoGroup);
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);

            Debug.Log($"[PadlockSetup] Added key '{go.name}' for padlock '{padlock.name}'. Move it to where players should find it.", go);
            return go.GetComponent<KeyController>();
        }

        /// <summary>Assigns a unique Lock ID to <paramref name="padlock"/> if it has none.</summary>
        public static void EnsureLockId(LockController padlock)
        {
            if (padlock == null || !string.IsNullOrEmpty(padlock.LockId)) return;

            var so = new SerializedObject(padlock);
            MonoBehaviour owner = padlock.LockableTarget != null ? padlock.LockableTarget : padlock;
            so.FindProperty("_lockId").stringValue = MakeUniqueLockId(owner, padlock);
            so.ApplyModifiedProperties();
            EditorSceneManager.MarkSceneDirty(padlock.gameObject.scene);
        }

        /// <summary>
        /// Builds "scene_object" (e.g. "main_gate_11"), suffixed until unique among loaded padlocks.
        /// Lock IDs are the save keys for unlocked state, so never rename one after shipping.
        /// </summary>
        public static string MakeUniqueLockId(MonoBehaviour owner, LockController exclude)
        {
            string raw = $"{owner.gameObject.scene.name}_{owner.gameObject.name}".ToLowerInvariant();
            string baseId = Regex.Replace(raw, "[^a-z0-9]+", "_").Trim('_');
            if (string.IsNullOrEmpty(baseId)) baseId = "lock";

            var used = new HashSet<string>();
            foreach (LockController padlock in AllPadlocks())
                if (padlock != exclude && !string.IsNullOrEmpty(padlock.LockId))
                    used.Add(padlock.LockId);

            string id = baseId;
            for (int i = 2; used.Contains(id); i++)
                id = $"{baseId}_{i}";
            return id;
        }

        private static void SetIfNull(SerializedObject so, string field, Object value)
        {
            var prop = so.FindProperty(field);
            if (prop != null && prop.objectReferenceValue == null)
                prop.objectReferenceValue = value;
        }
    }

    /// <summary>Shared inspector section drawn under the gate/door inspectors.</summary>
    internal static class PadlockInspectorGUI
    {
        public static void DrawLockableSection(Object[] targets)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Padlock", EditorStyles.boldLabel);

            if (targets.Length == 1 && targets[0] is MonoBehaviour single)
            {
                LockController padlock = PadlockSetupUtility.FindPadlock(single);
                if (padlock != null)
                {
                    EditorGUILayout.HelpBox(
                        $"Padlock: {padlock.name}\nLock ID: {(string.IsNullOrEmpty(padlock.LockId) ? "(none — unlock is not saved)" : padlock.LockId)}",
                        MessageType.None);

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("Select Padlock"))
                            Selection.activeGameObject = padlock.gameObject;
                        if (GUILayout.Button("Add Matching Key"))
                            PadlockSetupUtility.AddMatchingKey(padlock);
                    }
                    return;
                }
            }

            using (new EditorGUI.DisabledScope(Application.isPlaying))
            {
                if (GUILayout.Button(targets.Length > 1 ? $"Add Padlock to {targets.Length} Doors" : "Add Padlock"))
                {
                    foreach (Object t in targets)
                        if (t is MonoBehaviour mb)
                            PadlockSetupUtility.AddPadlock(mb);
                }
            }
        }
    }

    /// <summary>
    /// Base inspector: draws NGO's normal NetworkBehaviour inspector, then the padlock section.
    /// Hosting NGO's editor (instead of inheriting it) keeps its private OnEnable setup intact.
    /// </summary>
    public abstract class LockableInspectorBase : UnityEditor.Editor
    {
        private UnityEditor.Editor _networkEditor;

        protected virtual void OnDisable()
        {
            if (_networkEditor != null)
                DestroyImmediate(_networkEditor);
        }

        public override void OnInspectorGUI()
        {
            CreateCachedEditor(targets, typeof(Unity.Netcode.GameObjects.Editor.NetworkBehaviourEditor), ref _networkEditor);
            _networkEditor.OnInspectorGUI();
            DrawExtraGUI();
        }

        protected abstract void DrawExtraGUI();
    }

    [CustomEditor(typeof(GateController)), CanEditMultipleObjects]
    public class GateControllerPadlockEditor : LockableInspectorBase
    {
        protected override void DrawExtraGUI() => PadlockInspectorGUI.DrawLockableSection(targets);
    }

    [CustomEditor(typeof(DoorController)), CanEditMultipleObjects]
    public class DoorControllerPadlockEditor : LockableInspectorBase
    {
        protected override void DrawExtraGUI() => PadlockInspectorGUI.DrawLockableSection(targets);
    }

    [CustomEditor(typeof(LockController)), CanEditMultipleObjects]
    public class LockControllerEditor : LockableInspectorBase
    {
        protected override void DrawExtraGUI()
        {
            if (targets.Length != 1 || target is not LockController padlock) return;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Padlock Tools", EditorStyles.boldLabel);

            if (string.IsNullOrEmpty(padlock.LockId))
                EditorGUILayout.HelpBox("No Lock ID: the unlock is not saved and ID-matched keys can't open it.", MessageType.Warning);

            using (new EditorGUI.DisabledScope(Application.isPlaying))
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(padlock.LockId)))
                    if (GUILayout.Button("Generate Lock ID"))
                        PadlockSetupUtility.EnsureLockId(padlock);

                if (GUILayout.Button("Add Matching Key"))
                    PadlockSetupUtility.AddMatchingKey(padlock);

                using (new EditorGUI.DisabledScope(padlock.LockableTarget == null))
                    if (GUILayout.Button("Select Target"))
                        Selection.activeGameObject = padlock.LockableTarget.gameObject;
            }
        }
    }
}
