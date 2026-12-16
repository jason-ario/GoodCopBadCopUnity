using System;
using System.Collections.Generic;
using System.Linq;
#if GCBC_BEZI
using Bezi;
#endif
using UnityEditor;
using UnityEngine;

namespace GoodCopBadCop.Editor
{
    /// <summary>
    /// Bezi action bridge over <see cref="AnomalyPreviewWindow"/> so external tools (the Anomaly Previewer Proof) can
    /// spawn a suspect in the sandbox and toggle its anomalies. All behaviour lives in the window; this only routes calls.
    /// </summary>
    public sealed partial class AnomalyPreviewWindow
    {
        [Serializable]
        public sealed class BridgeSuspect
        {
            public string assetPath;
            public string label;
            public string displayName;
            public string prefabName;
            public int anomalyCount;
            public bool canSpawn;
        }

        [Serializable]
        public sealed class BridgeAnomaly
        {
            public int index;
            public string type;
            public string category;
            public string objectPath;
            public bool active;
        }

        [Serializable]
        public sealed class BridgeState
        {
            public bool isPlaying;
            public bool sandboxActive;
            public bool pendingSpawn;
            public bool hasTarget;
            public string targetName;
            public string status;
            public List<BridgeAnomaly> anomalies = new();
        }

        [Serializable]
        private sealed class BridgeSuspectList
        {
            public List<BridgeSuspect> suspects = new();
        }

        private static AnomalyPreviewWindow GetBridgeWindow(bool createIfMissing)
        {
            AnomalyPreviewWindow window = Resources.FindObjectsOfTypeAll<AnomalyPreviewWindow>().FirstOrDefault();
            if (window != null || !createIfMissing)
                return window;

            window = GetWindow<AnomalyPreviewWindow>();
            window.titleContent = new GUIContent("Anomaly Preview");
            window.minSize = new Vector2(760f, 420f);
            return window;
        }

        private BridgeState BuildBridgeState()
        {
            if (targetRoot == null && EditorApplication.isPlaying && IsSandboxSceneActive())
                RecoverSandboxPreviewIfPresent();

            var state = new BridgeState
            {
                isPlaying = EditorApplication.isPlaying,
                sandboxActive = IsSandboxSceneActive(),
                pendingSpawn = SessionState.GetBool(SessionPendingPreviewKey, false),
                hasTarget = targetRoot != null,
                targetName = targetRoot != null ? targetRoot.name : string.Empty,
                status = status
            };

            for (int i = 0; i < anomalies.Count; i++)
            {
                Anomaly anomaly = anomalies[i];
                if (anomaly == null)
                    continue;

                state.anomalies.Add(new BridgeAnomaly
                {
                    index = i,
                    type = anomaly.GetType().Name,
                    category = GetCategoryLabel(anomaly),
                    objectPath = GetRelativePath(targetRoot.transform, anomaly.transform),
                    active = IsAnomalyActive(anomaly)
                });
            }

            return state;
        }

        private static string GetRelativePath(Transform root, Transform child)
        {
            if (root == null || child == null)
                return string.Empty;

            var parts = new List<string>();
            for (Transform t = child; t != null && t != root; t = t.parent)
                parts.Add(t.name);

            parts.Reverse();
            return parts.Count == 0 ? "(root)" : string.Join("/", parts);
        }

        private static string StateJson(AnomalyPreviewWindow window)
        {
            BridgeState state = window != null
                ? window.BuildBridgeState()
                : new BridgeState
                {
                    isPlaying = EditorApplication.isPlaying,
                    sandboxActive = IsSandboxSceneActive(),
                    pendingSpawn = SessionState.GetBool(SessionPendingPreviewKey, false),
                    status = "Anomaly Preview window is not open."
                };

            return JsonUtility.ToJson(state);
        }

        private Anomaly ResolveBridgeAnomaly(int index, string type)
        {
            if (targetRoot == null)
                throw new InvalidOperationException("No preview target. Spawn a suspect first.");

            if (index < 0 || index >= anomalies.Count || anomalies[index] == null)
                throw new ArgumentOutOfRangeException(nameof(index), $"Anomaly index {index} is out of range (0..{anomalies.Count - 1}).");

            Anomaly anomaly = anomalies[index];
            if (!string.IsNullOrEmpty(type) && !string.Equals(anomaly.GetType().Name, type, StringComparison.Ordinal))
                throw new InvalidOperationException($"Anomaly at index {index} is '{anomaly.GetType().Name}', expected '{type}'. Refresh state and retry.");

            return anomaly;
        }

#if GCBC_BEZI
        [BeziAction(
            "Anomaly Preview: list SuspectData assets that can be spawned in the anomaly preview sandbox. Returns JSON { suspects: [{ assetPath, label, displayName, prefabName, anomalyCount, canSpawn }] }.",
            IsReadOnly = true)]
#endif
        public static string AnomalyPreviewListSuspects()
        {
            var result = new BridgeSuspectList();
            string[] guids = AssetDatabase.FindAssets("t:SuspectData", new[] { SuspectDataSearchRoot });
            foreach (string guid in guids)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                global::SuspectData data = AssetDatabase.LoadAssetAtPath<global::SuspectData>(assetPath);
                if (data == null)
                    continue;

                global::SuspectCharacter prefab = data.CharacterPrefab;
                int count = prefab != null ? prefab.GetComponentsInChildren<Anomaly>(true).Length : 0;
                result.suspects.Add(new BridgeSuspect
                {
                    assetPath = assetPath,
                    label = BuildSuspectOptionLabel(data, assetPath, prefab, count),
                    displayName = BuildSuspectDisplayName(data),
                    prefabName = prefab != null ? prefab.name : string.Empty,
                    anomalyCount = count,
                    canSpawn = prefab != null
                });
            }

            result.suspects.Sort((a, b) => string.Compare(a.displayName, b.displayName, StringComparison.OrdinalIgnoreCase));
            return JsonUtility.ToJson(result);
        }

#if GCBC_BEZI
        [BeziAction(
            "Anomaly Preview: read the sandbox preview state (play mode, spawned target, and every anomaly on it with index, type, category and active flag). Returns JSON.",
            IsReadOnly = true)]
#endif
        public static string AnomalyPreviewGetState()
        {
            return StateJson(GetBridgeWindow(createIfMissing: false));
        }

#if GCBC_BEZI
        [BeziAction(
            "Anomaly Preview: spawn the suspect for a SuspectData asset path in the AnomalyPreviewSandbox scene. Opens the sandbox and enters Play Mode if needed " +
            "(Unity may prompt to save the current scene). Returns state JSON immediately; poll AnomalyPreviewGetState until hasTarget is true.")]
#endif
        public static string AnomalyPreviewSpawn(string suspectDataPath)
        {
            if (string.IsNullOrWhiteSpace(suspectDataPath))
                throw new ArgumentException("suspectDataPath is required.", nameof(suspectDataPath));

            AnomalyPreviewWindow window = GetBridgeWindow(createIfMissing: true);
            window.RefreshSuspects();
            int index = window.suspectOptions.FindIndex(option => string.Equals(option.AssetPath, suspectDataPath, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                throw new ArgumentException($"No SuspectData found at '{suspectDataPath}' under {SuspectDataSearchRoot}.", nameof(suspectDataPath));

            if (!window.suspectOptions[index].CanSpawn)
                throw new InvalidOperationException($"'{suspectDataPath}' has no CharacterPrefab assigned.");

            window.selectedSuspectIndex = index;
            window.SpawnSelectedSuspect();
            window.Repaint();
            return StateJson(window);
        }

#if GCBC_BEZI
        [BeziAction(
            "Anomaly Preview: activate or deactivate one anomaly on the spawned preview suspect. index and type come from AnomalyPreviewGetState; " +
            "type is checked to guard against a stale index. exclusive=true resets every other anomaly first. Returns updated state JSON.")]
#endif
        public static string AnomalyPreviewSetAnomaly(int index, string type, bool active, bool exclusive = false)
        {
            AnomalyPreviewWindow window = GetBridgeWindow(createIfMissing: false)
                ?? throw new InvalidOperationException("Anomaly Preview window is not open. Spawn a suspect first.");

            Anomaly anomaly = window.ResolveBridgeAnomaly(index, type);
            if (active)
                window.ActivateAnomaly(anomaly, resetFirst: exclusive);
            else
                window.DeactivateAnomaly(anomaly);

            window.Repaint();
            return StateJson(window);
        }

#if GCBC_BEZI
        [BeziAction("Anomaly Preview: deactivate every anomaly on the spawned preview suspect and restore its baseline. Returns updated state JSON.")]
#endif
        public static string AnomalyPreviewResetAll()
        {
            AnomalyPreviewWindow window = GetBridgeWindow(createIfMissing: false)
                ?? throw new InvalidOperationException("Anomaly Preview window is not open.");

            window.ResetTarget();
            window.Repaint();
            return StateJson(window);
        }

#if GCBC_BEZI
        [BeziAction("Anomaly Preview: destroy the preview suspect and documents. exitPlayMode=true also stops Play Mode. Returns updated state JSON.")]
#endif
        public static string AnomalyPreviewClear(bool exitPlayMode = false)
        {
            AnomalyPreviewWindow window = GetBridgeWindow(createIfMissing: false);
            window?.ClearPreviewInstance();
            window?.Repaint();
            SessionState.SetBool(SessionPendingPreviewKey, false);

            if (exitPlayMode && EditorApplication.isPlaying)
                EditorApplication.isPlaying = false;

            return StateJson(window);
        }
    }
}
