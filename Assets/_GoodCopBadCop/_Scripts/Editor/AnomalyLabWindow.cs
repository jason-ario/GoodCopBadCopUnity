using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using GoodCopBadCop.SuspectBehaviorAnimation;
using GoodCopBadCop.SuspectPaperwork;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace GoodCopBadCop.Editor
{
    /// <summary>
    /// Edit Mode anomaly previewer. Spawns a suspect into an isolated preview scene rendered inside the window, so the
    /// open scene is never touched and Play Mode is not needed. The window drives its own clock: it steps anomaly
    /// coroutines (through <see cref="AnomalyRoutines"/>), Animators, the behaviour-animation PlayableGraph, particle
    /// systems and anomaly Update/LateUpdate methods.
    /// </summary>
    public sealed partial class AnomalyLabWindow : EditorWindow
    {
        private sealed class SuspectEntry
        {
            public string AssetPath;
            public string DisplayName;
            public string FileName;
            public global::SuspectCharacter Prefab;
            public global::SuspectData Data;
            public int AnomalyCount;
        }

        /// <summary>A paper prefab and where it lies on the desk (desk-top XZ centre and yaw tilt).</summary>
        private readonly struct PaperSlot
        {
            public readonly string PrefabPath;
            public readonly Vector2 DeskPosition;
            public readonly float Tilt;

            public PaperSlot(string prefabPath, Vector2 deskPosition, float tilt)
            {
                PrefabPath = prefabPath;
                DeskPosition = deskPosition;
                Tilt = tilt;
            }
        }

        private const string SessionSuspectKey = "GoodCopBadCop.AnomalyLab.SuspectPath";
        private const string PrefsSoloKey = "GoodCopBadCop.AnomalyLab.Solo";
        private const string PrefsQuietKey = "GoodCopBadCop.AnomalyLab.Quiet";
        private const string PrefsPapersKey = "GoodCopBadCop.AnomalyLab.Papers";
        private const string PrefsBoothKey = "GoodCopBadCop.AnomalyLab.Booth";

        // Preview lighting: normal studio setup, and a dim "outside" fill while the booth's own lights are on.
        private static readonly Color StudioAmbient = new(0.32f, 0.33f, 0.36f);
        private static readonly Color BoothAmbient = new(0.1f, 0.1f, 0.11f);

        // Desk sits between the suspect (origin, facing +Z) and the default camera, like the booth counter.
        private const float DeskTopY = 0.78f;
        private const float DeskCenterZ = 0.55f;
        private static readonly Vector3 DeskSize = new(1.3f, 0.04f, 0.65f);

        private static readonly PaperSlot[] PaperSlots =
        {
            new("Assets/_GoodCopBadCop/_Prefabs/Interactables/Documents/Application Paper.prefab", new Vector2(-0.18f, 0.62f), -4f),
            new("Assets/_GoodCopBadCop/_Prefabs/Equipment/Pickups/ID card.prefab", new Vector2(0.27f, 0.6f), 9f),
        };
        private const float SuspectPanelWidth = 230f;
        private const float AnomalyPanelWidth = 360f;
        private const float MaxFrameDelta = 0.1f;

        private static readonly Dictionary<string, Color> CategoryColors = new()
        {
            { "Documentation", new Color(0.55f, 0.7f, 0.95f) },
            { "Vitals", new Color(0.95f, 0.55f, 0.5f) },
            { "Behavior", new Color(0.95f, 0.8f, 0.4f) },
            { "Physical", new Color(0.6f, 0.9f, 0.55f) },
            { "Supernatural", new Color(0.8f, 0.6f, 0.95f) },
            { "Internal", new Color(0.85f, 0.9f, 0.45f) },
            { "Other", new Color(0.7f, 0.7f, 0.7f) },
        };

        private static readonly FieldInfo AdapterGraphField =
            typeof(SuspectBehaviorAnimationAdapter).GetField("graph", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo AdapterAnimatorField =
            typeof(SuspectBehaviorAnimationAdapter).GetField("animator", BindingFlags.Instance | BindingFlags.NonPublic);

        // Suspects
        private readonly List<SuspectEntry> suspects = new();
        private string suspectSearch = string.Empty;
        private Vector2 suspectScroll;
        private SuspectEntry current;

        // Preview scene
        private PreviewRenderUtility preview;
        private GameObject instance;
        private Mesh floorMesh;
        private Material floorMaterial;
        private readonly List<Anomaly> anomalies = new();
        private readonly HashSet<Anomaly> activeAnomalies = new();
        private readonly Dictionary<Anomaly, string> anomalyErrors = new();
        private readonly List<SuspectBehaviorAnimationAdapter> adapters = new();
        private readonly List<Animator> animators = new();
        private readonly List<ParticleSystem> particleSystems = new();
        private readonly HashSet<ParticleSystem> simulatingParticles = new();
        private readonly List<(MonoBehaviour behaviour, MethodInfo method)> updateCalls = new();
        private readonly List<(MonoBehaviour behaviour, MethodInfo method)> lateUpdateCalls = new();
        private readonly HashSet<MonoBehaviour> failedTickers = new();
        private AnomalyController controller;
        private Vector2 anomalyScroll;
        private string anomalySearch = string.Empty;

        // Paperwork (documentation anomalies)
        private readonly List<GameObject> papers = new();
        private SuspectPaperworkModel paperworkModel;
        private SuspectPaperworkService paperworkService;
        private Mesh deskMesh;
        private Material deskMaterial;
        private bool paperworkDirty;
        private string paperworkNote = string.Empty;

        // Clock
        private double lastTickTime;
        private bool paused;
        private float speed = 1f;
        private float simTime;

        // Camera
        private Vector3 pivot = new(0f, 1f, 0f);
        private float yaw = 180f;
        private float pitch = 8f;
        private float distance = 3.2f;
        private Bounds contentBounds;

        // Options
        private bool solo = true;
        private bool quietLogs = true;
        private bool showPapers = true;
        private bool showBooth;
        private string status = "Pick a suspect to spawn it.";

        // Booth: walls, ceiling lights and room controllers for booth-wide supernatural anomalies.
        private AnomalyLabBooth booth;

        // X-ray view: the preview camera borrows the real machine's scan modes, materials and URP renderer.
        private const string XRayMachinePrefabPath = "Assets/_GoodCopBadCop/_Prefabs/X Ray Machine.prefab";
        private bool xRayView;
        private XRayCamera xRayCamera;
        private int savedCullingMask;
        private Color savedBackground;
        private bool savedPostProcessing;
        private bool savedShadows;

        // X-ray machine: a copy of the machine's monitor (screen + feed camera) standing in front of the suspect.
        private const string PrefsMachineKey = "GoodCopBadCop.AnomalyLab.XRayMachine";
        private static readonly int ScreenTextureId = Shader.PropertyToID("_MainTex");
        private bool showMachine;
        private GameObject machine;
        private XRayCamera machineXRay;
        private Camera machineCamera;
        private RenderTexture machineTexture;
        private Vector3 machinePosition;
        private float machineYaw = 180f; // monitor +Z (feed camera) looks back at the suspect, screen faces the lab camera
        private bool machinePlaced;

        [MenuItem(EditorConstants.AnomalyLabMenuPath, false, EditorConstants.RootMenuPriority + 3)]
        private static void Open()
        {
            AnomalyLabWindow window = GetWindow<AnomalyLabWindow>();
            window.titleContent = new GUIContent("Anomaly Lab");
            window.minSize = new Vector2(860f, 480f);
            window.Show();
        }

        private void OnEnable()
        {
            solo = EditorPrefs.GetBool(PrefsSoloKey, true);
            quietLogs = EditorPrefs.GetBool(PrefsQuietKey, true);
            showPapers = EditorPrefs.GetBool(PrefsPapersKey, true);
            showBooth = EditorPrefs.GetBool(PrefsBoothKey, false);
            showMachine = EditorPrefs.GetBool(PrefsMachineKey, false);
            RefreshSuspects();
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            lastTickTime = EditorApplication.timeSinceStartup;

            string lastPath = SessionState.GetString(SessionSuspectKey, string.Empty);
            if (!EditorApplication.isPlayingOrWillChangePlaymode && !string.IsNullOrEmpty(lastPath))
            {
                SuspectEntry entry = suspects.FirstOrDefault(s => s.AssetPath == lastPath);
                if (entry != null)
                    EditorApplication.delayCall += () => { if (this != null && instance == null) Spawn(entry); };
            }
        }

        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            Despawn();
            DisposePreview();
            paperworkModel?.Dispose();
            paperworkModel = null;
            paperworkService = null;
        }

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
            {
                Despawn();
                status = "Paused while in Play Mode.";
            }
            else if (change == PlayModeStateChange.EnteredEditMode && current != null)
            {
                Spawn(current);
            }
        }

        // ------------------------------------------------------------------ Suspects

        private void RefreshSuspects()
        {
            suspects.Clear();
            foreach (string guid in AssetDatabase.FindAssets("t:SuspectData", new[] { AnomalyPreviewWindow.SuspectDataSearchRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                global::SuspectData data = AssetDatabase.LoadAssetAtPath<global::SuspectData>(path);
                if (data == null || data.CharacterPrefab == null)
                    continue;

                suspects.Add(new SuspectEntry
                {
                    AssetPath = path,
                    DisplayName = AnomalyPreviewWindow.BuildSuspectDisplayName(data),
                    FileName = System.IO.Path.GetFileNameWithoutExtension(path),
                    Prefab = data.CharacterPrefab,
                    Data = data,
                    AnomalyCount = data.CharacterPrefab.GetComponentsInChildren<Anomaly>(true).Length
                });
            }

            suspects.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        }

        // ------------------------------------------------------------------ Spawn / despawn

        private void EnsurePreview()
        {
            if (preview != null)
                return;

            preview = new PreviewRenderUtility();
            Camera cam = preview.camera;
            cam.fieldOfView = 28f;
            cam.nearClipPlane = 0.03f;
            cam.farClipPlane = 60f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.16f, 0.17f, 0.19f);

            preview.lights[0].intensity = 1.25f;
            preview.lights[0].transform.rotation = Quaternion.Euler(40f, 150f, 0f);
            preview.lights[1].intensity = 0.65f;
            preview.lights[1].transform.rotation = Quaternion.Euler(20f, -30f, 0f);
            preview.ambientColor = StudioAmbient;

            floorMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (lit != null)
            {
                floorMaterial = new Material(lit) { hideFlags = HideFlags.HideAndDontSave };
                floorMaterial.color = new Color(0.3f, 0.31f, 0.33f);

                deskMaterial = new Material(lit) { hideFlags = HideFlags.HideAndDontSave };
                deskMaterial.color = new Color(0.36f, 0.25f, 0.17f);
                if (deskMaterial.HasProperty("_Smoothness"))
                    deskMaterial.SetFloat("_Smoothness", 0.25f);
            }

            deskMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        private void DisposePreview()
        {
            DisableXRay();
            DestroyMachine();

            booth?.Dispose();
            booth = null;

            if (floorMaterial != null)
                DestroyImmediate(floorMaterial);
            floorMaterial = null;

            if (deskMaterial != null)
                DestroyImmediate(deskMaterial);
            deskMaterial = null;

            preview?.Cleanup();
            preview = null;
        }

        private void Spawn(SuspectEntry entry)
        {
            if (entry == null || entry.Prefab == null)
                return;

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                status = "Exit Play Mode to use the Anomaly Lab.";
                return;
            }

            Despawn();
            EnsurePreview();
            current = entry;
            SessionState.SetString(SessionSuspectKey, entry.AssetPath);

            // Plain (unlinked) copy: anomalies re-parent tentacles/tumors/vomit onto bones in Awake,
            // which Unity refuses on a connected prefab instance.
            instance = Instantiate(entry.Prefab.gameObject);
            RecordAnomalyAssetIndices(); // before Awake re-parents anything
            preview.AddSingleGO(instance);

            instance.name = $"[Anomaly Lab] {entry.DisplayName}";
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            AnomalyRoutines.EditorBeginSimulation(instance.scene);

            CollectSimulationTargets();

            // Booth-wide anomalies talk to an IRoomService (VContainer in game). Hand them the lab booth instead,
            // so they drive its lights/swarm/blood rather than searching the open scene.
            booth ??= new AnomalyLabBooth();
            booth.InjectInto(anomalies);

            // The preview scene is never seen by a regular camera, so Unity treats skinned meshes as offscreen
            // and skips skinning/culls animator transforms. Force both on the preview instance only.
            foreach (SkinnedMeshRenderer skinned in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skinned.updateWhenOffscreen = true;
            foreach (Animator animator in animators)
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            RunQuiet(() =>
            {
                // Mirror the runtime lifecycle the preview needs: adapters first (they cache the original controller).
                foreach (SuspectBehaviorAnimationAdapter adapter in adapters)
                {
                    InvokeLifecycle(adapter, "Awake");
                    RetargetAdapterToVisibleRig(adapter);
                }

                foreach (Anomaly anomaly in anomalies)
                {
                    InvokeLifecycle(anomaly, "Awake");
                    InvokeLifecycle(anomaly, "OnEnable");
                    InvokeLifecycle(anomaly, "Start");
                }

                foreach (Anomaly anomaly in anomalies)
                    TryAnomalyCall(anomaly, a => a.InitializeDisabled());
            });

            foreach (ParticleSystem ps in particleSystems)
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            foreach (Animator animator in animators)
            {
                animator.Rebind();
                animator.Update(0f);
            }

            // Size the booth to this suspect (bones are posed now), so the window frames them.
            booth.Build(preview, GetBoothScale());

            simTime = 0f;
            lastTickTime = EditorApplication.timeSinceStartup;
            SpawnPapers();
            FrameBody();
            if (!machinePlaced)
                PlaceMachineAt(HumanBodyBones.UpperChest, false);
            status = $"Spawned {entry.DisplayName} - {anomalies.Count} anomalies.";
            Repaint();
        }

        private void CollectSimulationTargets()
        {
            anomalies.Clear();
            activeAnomalies.Clear();
            anomalyErrors.Clear();
            adapters.Clear();
            animators.Clear();
            particleSystems.Clear();
            simulatingParticles.Clear();
            updateCalls.Clear();
            lateUpdateCalls.Clear();
            failedTickers.Clear();

            anomalies.AddRange(instance.GetComponentsInChildren<Anomaly>(true)
                .OrderBy(AnomalyPreviewWindow.GetCategorySortOrder)
                .ThenBy(a => a.GetType().Name));
            adapters.AddRange(instance.GetComponentsInChildren<SuspectBehaviorAnimationAdapter>(true));
            animators.AddRange(instance.GetComponentsInChildren<Animator>(true));
            particleSystems.AddRange(instance.GetComponentsInChildren<ParticleSystem>(true));
            controller = instance.GetComponentInChildren<AnomalyController>(true);
            controller?.activeAnomalies?.Clear();

            foreach (Anomaly anomaly in anomalies)
            {
                MethodInfo update = FindMethod(anomaly.GetType(), "Update");
                if (update != null && update.GetParameters().Length == 0)
                    updateCalls.Add((anomaly, update));

                MethodInfo late = FindMethod(anomaly.GetType(), "LateUpdate");
                if (late != null && late.GetParameters().Length == 0)
                    lateUpdateCalls.Add((anomaly, late));
            }
        }

        private void Despawn()
        {
            // Stop booth effects while their routines are still registered with the simulation.
            booth?.ResetEffects();
            AnomalyRoutines.EditorEndSimulation();
            DespawnPapers();
            ClearSettingsCaches();

            if (instance != null)
                DestroyWithOwnedMaterials(instance);

            instance = null;
            controller = null;
            anomalies.Clear();
            activeAnomalies.Clear();
            anomalyErrors.Clear();
            adapters.Clear();
            animators.Clear();
            particleSystems.Clear();
            simulatingParticles.Clear();
            updateCalls.Clear();
            lateUpdateCalls.Clear();
        }

        /// <summary>Destroys a preview object plus the material instances its scripts created (renderer.material in Awake etc.).</summary>
        private static void DestroyWithOwnedMaterials(GameObject root)
        {
            var ownedMaterials = new HashSet<Material>();
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                foreach (Material material in renderer.sharedMaterials)
                {
                    if (material != null && !EditorUtility.IsPersistent(material))
                        ownedMaterials.Add(material);
                }
            }

            DestroyImmediate(root);
            foreach (Material material in ownedMaterials)
                DestroyImmediate(material);
        }

        // ------------------------------------------------------------------ Paperwork

        /// <summary>
        /// Lays the suspect's ID card and application form on the desk. Their contents come from the game's own
        /// <see cref="SuspectPaperworkService"/>, which derives every documentation anomaly from the active anomaly
        /// type names, so the papers match what the booth would hand over.
        /// </summary>
        private void SpawnPapers()
        {
            DespawnPapers();
            if (preview == null || current?.Data == null)
                return;

            RunQuiet(() =>
            {
                foreach (PaperSlot slot in PaperSlots)
                {
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(slot.PrefabPath);
                    if (prefab == null)
                        continue;

                    GameObject paper = Instantiate(prefab);
                    preview.AddSingleGO(paper);
                    paper.name = $"[Anomaly Lab] {prefab.name}";

                    // Prefab-side behaviours that would fight the static layout or draw outlines in the preview.
                    foreach (ParentConstraint constraint in paper.GetComponentsInChildren<ParentConstraint>(true))
                        constraint.constraintActive = false;
                    foreach (Behaviour behaviour in paper.GetComponentsInChildren<Behaviour>(true))
                    {
                        if (behaviour != null && behaviour.GetType().Name == "HighlightEffect")
                            behaviour.enabled = false;
                    }

                    PlaceOnDesk(paper, slot);
                    papers.Add(paper);
                }
            });

            paperworkDirty = true;
        }

        private static void PlaceOnDesk(GameObject paper, PaperSlot slot)
        {
            // Papers are authored flat with text readable from above and its top towards +Z; turning 180° makes them
            // read upright from the camera/officer side of the desk.
            paper.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(0f, 180f + slot.Tilt, 0f));

            Bounds bounds = default;
            bool has = false;
            foreach (Renderer renderer in paper.GetComponentsInChildren<Renderer>(false))
            {
                if (renderer is ParticleSystemRenderer || renderer.GetComponent<TMPro.TMP_Text>() != null)
                    continue;

                if (!has)
                {
                    bounds = renderer.bounds;
                    has = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            Vector3 target = new(slot.DeskPosition.x, DeskTopY + 0.001f, slot.DeskPosition.y);
            Vector3 offset = has ? new Vector3(bounds.center.x, bounds.min.y, bounds.center.z) : Vector3.zero;
            paper.transform.position = target - offset;
        }

        private void DespawnPapers()
        {
            foreach (GameObject paper in papers)
            {
                if (paper != null)
                    DestroyWithOwnedMaterials(paper);
            }

            papers.Clear();
            paperworkNote = string.Empty;
        }

        private void RefreshPaperwork()
        {
            paperworkDirty = false;
            if (papers.Count == 0 || current?.Data == null)
                return;

            paperworkModel ??= new SuspectPaperworkModel();
            paperworkService ??= new SuspectPaperworkService(paperworkModel);

            HashSet<string> activeTypeNames = activeAnomalies
                .Where(a => a != null)
                .Select(a => a.GetType().Name)
                .ToHashSet(StringComparer.Ordinal);

            global::SuspectCharacter suspect = instance != null ? instance.GetComponent<global::SuspectCharacter>() : null;
            Texture idPhoto = suspect != null && suspect.IDPhoto != null ? suspect.IDPhoto : current.Data.IDPhoto;
            IEnumerable<Texture> photoPool = suspects.Select(s => s.Data != null ? s.Data.IDPhoto : null).Where(p => p != null);

            SuspectPaperworkState state;
            try
            {
                state = paperworkService.BuildForPreview(current.Data, idPhoto, activeTypeNames, 1, Mathf.Max(0, suspects.IndexOf(current)), photoPool);
            }
            catch (Exception exception)
            {
                paperworkNote = $"Paperwork failed: {exception.Message}";
                return;
            }

            string error = null;
            RunQuiet(() =>
            {
                foreach (GameObject paper in papers)
                {
                    if (paper == null)
                        continue;

                    paper.SetActive(showPapers && state.DocumentsVisible);
                    if (!paper.activeSelf)
                        continue;

                    try
                    {
                        foreach (IDCard idCard in paper.GetComponentsInChildren<IDCard>(true))
                            idCard.ApplyPreviewState(state);
                        foreach (ApplicationLetter letter in paper.GetComponentsInChildren<ApplicationLetter>(true))
                            letter.ApplyPreviewState(state, current.Data);

                        // TMP regenerates meshes from editor hooks that never fire for preview scenes.
                        foreach (TMPro.TMP_Text text in paper.GetComponentsInChildren<TMPro.TMP_Text>(true))
                            text.ForceMeshUpdate();
                    }
                    catch (Exception exception)
                    {
                        error = $"{paper.name}: {exception.Message}";
                    }
                }
            });

            if (error != null)
                paperworkNote = $"Paperwork error - {error}";
            else if (!state.DocumentsVisible)
                paperworkNote = "No documents handed over (Missing Document).";
            else if (activeTypeNames.Contains(nameof(StoryMismatchAnomaly)))
                paperworkNote = "Story Mismatch shows up in dialogue, not on the papers.";
            else
                paperworkNote = string.Empty;

            Repaint();
        }

        private void FrameDesk()
        {
            pivot = new Vector3(0.04f, DeskTopY, 0.6f);
            distance = 1.3f;
            yaw = 180f;
            pitch = 62f;
        }

        /// <summary>
        /// From behind the back wall (invisible from outside): window, suspect, front and left walls and ceiling lights.
        /// The lab's narrow FOV needs the distance.
        /// </summary>
        private void FrameBooth()
        {
            float s = booth != null ? booth.Scale : 1f;
            pivot = new Vector3(0f, 1.6f * s, 0.42f + 1.0f * s);
            distance = 4.6f * s;
            yaw = 205f;
            pitch = 3f;
            Repaint();
        }

        /// <summary>Suspect head height relative to the booth's reference (the game's characters are ~1.5x human scale).</summary>
        private float GetBoothScale()
        {
            Transform head = FindBone(HumanBodyBones.Head);
            if (head == null)
                return 1f;

            return Mathf.Clamp(head.position.y / AnomalyLabBooth.ReferenceHeadHeight, 0.75f, 2.5f);
        }

        // ------------------------------------------------------------------ Anomaly control

        private void SetAnomalyActive(Anomaly anomaly, bool active)
        {
            if (anomaly == null)
                return;

            if (active)
            {
                if (solo)
                {
                    foreach (Anomaly other in activeAnomalies.ToArray())
                    {
                        if (other != anomaly)
                            ResetAnomaly(other);
                    }
                }

                anomalyErrors.Remove(anomaly);
                RunQuiet(() => TryAnomalyCall(anomaly, a => a.ActivateAnomaly()));
                activeAnomalies.Add(anomaly);
                if (controller != null && !controller.activeAnomalies.Contains(anomaly))
                    controller.activeAnomalies.Add(anomaly);
                status = $"Activated {Pretty(anomaly)}.";

                if (AnomalyLabBooth.UsesRoom(anomaly))
                {
                    // In game, swarm/bleeding start once the suspect reaches the window; the lab suspect is already there.
                    RunQuiet(AnomalyLabBooth.FireSuspectArrived);
                    if (TryReadDelayRange(anomaly, out float minDelay, out float maxDelay))
                        status += $" Starts {minDelay:0}-{maxDelay:0}s after arrival (lab time).";
                    if (!showBooth)
                        status += " Turn on Booth to see it.";
                }
            }
            else
            {
                RunQuiet(() => TryAnomalyCall(anomaly, a => a.DeactivateAnomaly()));
                activeAnomalies.Remove(anomaly);
                controller?.activeAnomalies.Remove(anomaly);
                status = $"Deactivated {Pretty(anomaly)}.";
            }

            paperworkDirty = true;
            if (paused)
                paused = false;
        }

        /// <summary>Reads an arrival-trigger delay range (minDelay/maxDelay or _minDelay/_maxDelay) off a booth anomaly.</summary>
        private static bool TryReadDelayRange(Anomaly anomaly, out float min, out float max)
        {
            min = max = 0f;
            using var so = new SerializedObject(anomaly);
            SerializedProperty minProp = so.FindProperty("minDelay") ?? so.FindProperty("_minDelay");
            SerializedProperty maxProp = so.FindProperty("maxDelay") ?? so.FindProperty("_maxDelay");
            if (minProp == null || maxProp == null || minProp.propertyType != SerializedPropertyType.Float || maxProp.propertyType != SerializedPropertyType.Float)
                return false;

            min = minProp.floatValue;
            max = maxProp.floatValue;
            return true;
        }

        /// <summary>Instant clean-off with no fade-out.</summary>
        private void ResetAnomaly(Anomaly anomaly)
        {
            RunQuiet(() =>
            {
                TryAnomalyCall(anomaly, a => a.DeactivateAnomaly());
                TryAnomalyCall(anomaly, a => a.InitializeDisabled());
            });
            activeAnomalies.Remove(anomaly);
            controller?.activeAnomalies.Remove(anomaly);
            paperworkDirty = true;
        }

        private void ReplayAnomaly(Anomaly anomaly)
        {
            ResetAnomaly(anomaly);
            SetAnomalyActive(anomaly, true);
            status = $"Replaying {Pretty(anomaly)}.";
        }

        private void ResetAll()
        {
            foreach (Anomaly anomaly in anomalies)
                ResetAnomaly(anomaly);

            foreach (ParticleSystem ps in particleSystems)
            {
                if (ps != null)
                    ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }

            simulatingParticles.Clear();
            status = "All anomalies reset.";
        }

        private void TryAnomalyCall(Anomaly anomaly, Action<Anomaly> call)
        {
            try
            {
                call(anomaly);
            }
            catch (Exception exception)
            {
                Exception inner = exception is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : exception;
                anomalyErrors[anomaly] = $"{inner.GetType().Name}: {inner.Message}";
            }
        }

        private void RunQuiet(Action action)
        {
            bool previous = Debug.unityLogger.logEnabled;
            if (quietLogs)
                Debug.unityLogger.logEnabled = false;

            try
            {
                action();
            }
            finally
            {
                Debug.unityLogger.logEnabled = previous;
            }
        }

        // ------------------------------------------------------------------ Simulation clock

        private void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            float raw = Mathf.Min((float)(now - lastTickTime), MaxFrameDelta);
            lastTickTime = now;

            if (instance != null && paperworkDirty)
                RefreshPaperwork();

            if (instance == null || paused || raw <= 0f)
                return;

            Step(raw * speed);
            Repaint();
        }

        private void Step(float dt)
        {
            simTime += dt;
            AnomalyRoutines.EditorSetTicking(true, dt);

            try
            {
                RunQuiet(() =>
                {
                    AnomalyRoutines.EditorTick(dt);
                    InvokeTickers(updateCalls);
                    booth?.Tick();
                });

                var graphDriven = new HashSet<Animator>();
                foreach (SuspectBehaviorAnimationAdapter adapter in adapters)
                {
                    if (adapter == null || AdapterGraphField == null)
                        continue;

                    var graph = (PlayableGraph)AdapterGraphField.GetValue(adapter);
                    if (!graph.IsValid())
                        continue;

                    graph.Evaluate(dt);
                    if (AdapterAnimatorField?.GetValue(adapter) is Animator target && target != null)
                        graphDriven.Add(target);
                }

                foreach (Animator animator in animators)
                {
                    if (animator == null || graphDriven.Contains(animator) || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null)
                        continue;

                    animator.Update(dt);
                }

                RunQuiet(() => InvokeTickers(lateUpdateCalls));
                StepParticles(dt);
            }
            finally
            {
                AnomalyRoutines.EditorSetTicking(false, 0f);
            }
        }

        private void InvokeTickers(List<(MonoBehaviour behaviour, MethodInfo method)> calls)
        {
            foreach ((MonoBehaviour behaviour, MethodInfo method) in calls)
            {
                if (behaviour == null || !behaviour.isActiveAndEnabled || failedTickers.Contains(behaviour))
                    continue;

                try
                {
                    method.Invoke(behaviour, null);
                }
                catch (TargetInvocationException exception)
                {
                    failedTickers.Add(behaviour);
                    if (behaviour is Anomaly anomaly)
                        anomalyErrors[anomaly] = $"{method.Name}: {exception.InnerException?.Message ?? exception.Message}";
                }
            }
        }

        private void StepParticles(float dt)
        {
            foreach (ParticleSystem ps in particleSystems)
            {
                if (ps == null)
                    continue;

                if (ps.isPlaying)
                    simulatingParticles.Add(ps);

                if (!simulatingParticles.Contains(ps))
                    continue;

                if (ps.isStopped && !ps.IsAlive(false))
                {
                    simulatingParticles.Remove(ps);
                    continue;
                }

                // Simulate leaves the system paused, so playback state is tracked in simulatingParticles.
                ps.Simulate(dt, false, false, false);
            }
        }

        // ------------------------------------------------------------------ X-ray

        /// <summary>
        /// Puts an <see cref="XRayCamera"/> on the preview camera, configured from the X Ray Machine prefab, so
        /// <see cref="XRayBodyFeature"/> draws the suspect exactly like the booth monitor (body glow, skeleton,
        /// organs, parasites). Returns false (and leaves the normal view) if the machine prefab can't be found.
        /// </summary>
        private bool EnsureXRay()
        {
            if (xRayCamera != null)
                return true;
            if (preview == null)
                return false;

            GameObject machine = AssetDatabase.LoadAssetAtPath<GameObject>(XRayMachinePrefabPath);
            XRayCamera source = machine != null ? machine.GetComponentInChildren<XRayCamera>(true) : null;
            if (source == null)
            {
                xRayView = false;
                status = $"X-ray unavailable: no XRayCamera found in {XRayMachinePrefabPath}.";
                return false;
            }

            Camera cam = preview.camera;
            UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
            savedCullingMask = cam.cullingMask;
            savedBackground = cam.backgroundColor;
            savedPostProcessing = data.renderPostProcessing;
            savedShadows = data.renderShadows;

            xRayCamera = cam.gameObject.AddComponent<XRayCamera>();
            xRayCamera.hideFlags = HideFlags.HideAndDontSave;
            xRayCamera.ConfigureForPreview(source);
            return true;
        }

        private void DisableXRay()
        {
            if (xRayCamera == null)
                return;

            DestroyImmediate(xRayCamera);
            xRayCamera = null;

            Camera cam = preview?.camera;
            if (cam == null)
                return;

            cam.cullingMask = savedCullingMask;
            cam.backgroundColor = savedBackground;
            UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
            data.SetRenderer(-1);
            data.renderPostProcessing = savedPostProcessing;
            data.renderShadows = savedShadows;
        }

        private void DrawXRayModePopup()
        {
            XRayCamera reference = machineXRay != null ? machineXRay : xRayCamera;
            if (reference == null || reference.Modes.Count == 0)
                return;

            string[] names = reference.Modes.Select(m => m.Name).ToArray();
            int mode = EditorGUILayout.Popup(reference.ModeIndex, names, EditorStyles.toolbarPopup, GUILayout.Width(100f));
            if (mode != reference.ModeIndex)
            {
                if (machineXRay != null) machineXRay.SetMode(mode);
                if (xRayCamera != null) xRayCamera.SetMode(mode);
            }
        }

        // ------------------------------------------------------------------ X-ray machine

        /// <summary>
        /// Copies the X Ray Machine prefab's monitor (screen, feed camera with its scan modes, monitor art) into the
        /// preview scene. The feed renders into a private RenderTexture shown on the copy's screen, so the scene's
        /// machine and its XRay_RT are never touched.
        /// </summary>
        private bool EnsureMachine()
        {
            if (machine != null)
                return true;
            if (preview == null)
                return false;

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(XRayMachinePrefabPath);
            XRayCamera source = prefab != null ? prefab.GetComponentInChildren<XRayCamera>(true) : null;
            if (source == null || source.transform.parent == null)
            {
                showMachine = false;
                status = $"X-ray machine unavailable: no XRayCamera found in {XRayMachinePrefabPath}.";
                return false;
            }

            Transform monitor = source.transform.parent;
            machine = Instantiate(monitor.gameObject);
            preview.AddSingleGO(machine);
            machine.name = "[Anomaly Lab] X-Ray Monitor";
            machine.transform.localScale = monitor.lossyScale;
            foreach (Collider collider in machine.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;

            machineXRay = machine.GetComponentInChildren<XRayCamera>(true);
            machineCamera = machineXRay.GetComponent<Camera>();
            machineCamera.enabled = false; // rendered by hand each repaint
            machineCamera.scene = machine.scene;

            Camera sourceCamera = source.GetComponent<Camera>();
            RenderTexture sourceTexture = sourceCamera != null ? sourceCamera.targetTexture : null;
            machineTexture = sourceTexture != null
                ? new RenderTexture(sourceTexture.descriptor)
                : new RenderTexture(640, 500, 24, RenderTextureFormat.ARGB32);
            machineTexture.name = "Anomaly Lab X-Ray Feed";
            machineTexture.hideFlags = HideFlags.HideAndDontSave;
            machineTexture.Create();

            machineXRay.ConfigureForPreview(null, machineTexture);
            Renderer screen = machineXRay.ScreenRenderer;
            if (screen != null)
            {
                var block = new MaterialPropertyBlock();
                screen.GetPropertyBlock(block);
                block.SetTexture(ScreenTextureId, machineTexture);
                screen.SetPropertyBlock(block);
            }

            if (xRayCamera != null && xRayCamera.Modes.Count > 0)
                machineXRay.SetMode(xRayCamera.ModeIndex);

            if (!machinePlaced)
                PlaceMachineAt(HumanBodyBones.Chest, false);
            return true;
        }

        private void DestroyMachine()
        {
            if (machine != null)
                DestroyImmediate(machine);
            machine = null;
            machineXRay = null;
            machineCamera = null;

            if (machineTexture != null)
            {
                machineTexture.Release();
                DestroyImmediate(machineTexture);
            }
            machineTexture = null;
        }

        /// <summary>Puts the monitor in front of a body part, facing the suspect from the lab camera's side.</summary>
        private void PlaceMachineAt(HumanBodyBones bone, bool byUser = true)
        {
            Vector3 target;
            Transform t = FindBone(bone);
            if (t != null)
            {
                target = t.position;
            }
            else
            {
                RecalculateBounds();
                target = contentBounds.center + Vector3.up * contentBounds.extents.y * 0.35f;
            }

            Quaternion rotation = Quaternion.Euler(0f, machineYaw, 0f);
            // Monitor +Z is the feed camera's forward: back off along it so roughly the torso fits the feed.
            // Rigs vary a lot in scale, so measure hips-to-head (~0.75 m on a typical adult).
            Transform hips = FindBone(HumanBodyBones.Hips);
            Transform head = FindBone(HumanBodyBones.Head);
            float rigHeight = hips != null && head != null ? Vector3.Distance(hips.position, head.position) : 0.75f;
            float standOff = Mathf.Clamp(rigHeight * 1.5f, 0.6f, 3f);
            machinePosition = target - rotation * Vector3.forward * standOff;
            if (byUser)
                machinePlaced = true;
            Repaint();
        }

        private Transform FindBone(HumanBodyBones bone)
        {
            foreach (Animator animator in animators)
            {
                if (animator == null || !animator.isHuman || !animator.isActiveAndEnabled)
                    continue;

                Transform t = animator.GetBoneTransform(bone);
                if (t == null && bone == HumanBodyBones.UpperChest)
                    t = animator.GetBoneTransform(HumanBodyBones.Chest);
                if (t == null && bone == HumanBodyBones.Chest)
                    t = animator.GetBoneTransform(HumanBodyBones.Spine);
                if (t != null)
                    return t;
            }

            return null;
        }

        /// <summary>Positions the monitor and renders its feed into the screen texture (call before the main render).</summary>
        private void RenderMachineFeed()
        {
            if (machineCamera == null || machineXRay == null)
                return;

            // The private feed texture can be released behind our back (domain reload, device reset);
            // URP throws inside RenderSingleCamera if a hand-rendered camera has no target.
            if (machineTexture == null || !machineTexture.IsCreated())
            {
                if (machineTexture == null)
                {
                    machineTexture = new RenderTexture(640, 500, 24, RenderTextureFormat.ARGB32)
                    {
                        name = "Anomaly Lab X-Ray Feed",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                }
                machineTexture.Create();
                machineXRay.ConfigureForPreview(null, machineTexture);
                Renderer screen = machineXRay.ScreenRenderer;
                if (screen != null)
                {
                    var block = new MaterialPropertyBlock();
                    screen.GetPropertyBlock(block);
                    block.SetTexture(ScreenTextureId, machineTexture);
                    screen.SetPropertyBlock(block);
                }
            }
            if (machineCamera.targetTexture != machineTexture)
                machineCamera.targetTexture = machineTexture;

            machine.transform.SetPositionAndRotation(machinePosition, Quaternion.Euler(0f, machineYaw, 0f));
            machineXRay.ScanPreviewRoot(instance);
            machineCamera.Render();
        }

        private void DrawMachineToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("X-Ray Machine", EditorStyles.miniBoldLabel, GUILayout.Width(84f));

                if (GUILayout.Button("Head", EditorStyles.toolbarButton)) PlaceMachineAt(HumanBodyBones.Head);
                if (GUILayout.Button("Neck", EditorStyles.toolbarButton)) PlaceMachineAt(HumanBodyBones.Neck);
                if (GUILayout.Button("Chest", EditorStyles.toolbarButton)) PlaceMachineAt(HumanBodyBones.UpperChest);
                if (GUILayout.Button("Hips", EditorStyles.toolbarButton)) PlaceMachineAt(HumanBodyBones.Hips);
                if (GUILayout.Button("L Arm", EditorStyles.toolbarButton)) PlaceMachineAt(HumanBodyBones.LeftLowerArm);
                if (GUILayout.Button("R Arm", EditorStyles.toolbarButton)) PlaceMachineAt(HumanBodyBones.RightLowerArm);
                if (GUILayout.Button("Legs", EditorStyles.toolbarButton)) PlaceMachineAt(HumanBodyBones.LeftLowerLeg);

                GUILayout.Space(8f);
                EditorGUI.BeginChangeCheck();
                float oldWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 12f;
                Vector3 position = machinePosition;
                position.x = EditorGUILayout.FloatField("X", position.x, EditorStyles.toolbarTextField, GUILayout.Width(52f));
                position.y = EditorGUILayout.FloatField("Y", position.y, EditorStyles.toolbarTextField, GUILayout.Width(52f));
                position.z = EditorGUILayout.FloatField("Z", position.z, EditorStyles.toolbarTextField, GUILayout.Width(52f));
                EditorGUIUtility.labelWidth = 26f;
                float yawValue = EditorGUILayout.FloatField("Yaw", machineYaw, EditorStyles.toolbarTextField, GUILayout.Width(70f));
                EditorGUIUtility.labelWidth = oldWidth;
                if (EditorGUI.EndChangeCheck())
                {
                    machinePosition = position;
                    machineYaw = Mathf.Repeat(yawValue, 360f);
                    machinePlaced = true;
                }

                GUILayout.FlexibleSpace();
                GUILayout.Label("Shift+LMB move   Shift+RMB turn   Shift+Wheel push/pull", EditorStyles.miniLabel);
            }
        }

        // ------------------------------------------------------------------ Camera

        private void RecalculateBounds()
        {
            contentBounds = new Bounds(Vector3.up, Vector3.one);
            if (instance == null)
                return;

            bool has = false;
            foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>())
            {
                if (renderer is ParticleSystemRenderer || !renderer.enabled)
                    continue;

                if (!has)
                {
                    contentBounds = renderer.bounds;
                    has = true;
                }
                else
                {
                    contentBounds.Encapsulate(renderer.bounds);
                }
            }
        }

        private void FrameBody()
        {
            RecalculateBounds();
            pivot = contentBounds.center;
            float height = Mathf.Max(contentBounds.size.y, 0.5f);
            distance = height * 0.5f / Mathf.Tan(14f * Mathf.Deg2Rad) * 1.15f;
            yaw = 180f;
            pitch = 6f;
        }

        private void FrameHead()
        {
            Transform head = null;
            foreach (Animator animator in animators)
            {
                if (animator != null && animator.isHuman)
                {
                    head = animator.GetBoneTransform(HumanBodyBones.Head);
                    if (head != null)
                        break;
                }
            }

            if (head == null)
            {
                RecalculateBounds();
                pivot = new Vector3(contentBounds.center.x, contentBounds.max.y - 0.15f, contentBounds.center.z);
            }
            else
            {
                pivot = head.position + Vector3.up * 0.06f;
            }

            distance = 0.75f;
            yaw = 180f;
            pitch = 2f;
        }

        private void HandleViewportInput(Rect rect)
        {
            Event e = Event.current;
            if (!rect.Contains(e.mousePosition) && e.type != EventType.MouseDrag)
                return;

            switch (e.type)
            {
                // Shift: move the X-ray machine instead of the camera.
                case EventType.MouseDrag when e.shift && showMachine && e.button == 0:
                {
                    Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
                    float scale = distance * 0.0018f;
                    machinePosition += rot * new Vector3(e.delta.x * scale, -e.delta.y * scale, 0f);
                    machinePlaced = true;
                    e.Use();
                    Repaint();
                    break;
                }
                case EventType.MouseDrag when e.shift && showMachine && (e.button == 1 || e.button == 2):
                {
                    // Orbit the monitor around the suspect so the feed keeps looking at them.
                    float delta = e.delta.x * 0.4f;
                    Vector3 center = new(0f, machinePosition.y, 0f);
                    machinePosition = center + Quaternion.Euler(0f, delta, 0f) * (machinePosition - center);
                    machineYaw = Mathf.Repeat(machineYaw + delta, 360f);
                    machinePlaced = true;
                    e.Use();
                    Repaint();
                    break;
                }
                case EventType.ScrollWheel when e.shift && showMachine:
                {
                    // Shift swaps the wheel axis on some platforms, so read whichever is non-zero.
                    float wheel = Mathf.Abs(e.delta.y) > Mathf.Abs(e.delta.x) ? e.delta.y : e.delta.x;
                    machinePosition += Quaternion.Euler(0f, machineYaw, 0f) * Vector3.forward * (-wheel * 0.02f);
                    machinePlaced = true;
                    e.Use();
                    Repaint();
                    break;
                }
                case EventType.MouseDrag when e.button == 0:
                    yaw += e.delta.x * 0.4f;
                    pitch = Mathf.Clamp(pitch + e.delta.y * 0.3f, -80f, 80f);
                    e.Use();
                    Repaint();
                    break;
                case EventType.MouseDrag when e.button == 1 || e.button == 2:
                {
                    Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
                    float scale = distance * 0.0018f;
                    pivot += rot * new Vector3(-e.delta.x * scale, e.delta.y * scale, 0f);
                    e.Use();
                    Repaint();
                    break;
                }
                case EventType.ScrollWheel:
                    distance = Mathf.Clamp(distance * (1f + e.delta.y * 0.05f), 0.2f, 20f);
                    e.Use();
                    Repaint();
                    break;
            }
        }

        // ------------------------------------------------------------------ GUI

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawSuspectPanel();
                DrawViewportPanel();
                DrawAnomalyPanel();
            }
        }

        private void DrawSuspectPanel()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(SuspectPanelWidth), GUILayout.ExpandHeight(true)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Suspects", EditorStyles.boldLabel);
                    if (GUILayout.Button(EditorGUIUtility.IconContent("Refresh", "|Reload suspect list"), EditorStyles.iconButton, GUILayout.Width(20f)))
                        RefreshSuspects();
                }

                suspectSearch = EditorGUILayout.TextField(suspectSearch, EditorStyles.toolbarSearchField);
                suspectScroll = EditorGUILayout.BeginScrollView(suspectScroll);
                string q = suspectSearch.Trim();
                foreach (SuspectEntry entry in suspects)
                {
                    if (q.Length > 0
                        && entry.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                        && entry.FileName.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    bool selected = current == entry;
                    var label = new GUIContent($"{entry.DisplayName}  ({entry.AnomalyCount})", entry.AssetPath);
                    GUIStyle style = selected ? SelectedRowStyle : EditorStyles.label;
                    Rect row = GUILayoutUtility.GetRect(label, style, GUILayout.Height(20f));
                    if (selected)
                        EditorGUI.DrawRect(row, new Color(0.24f, 0.37f, 0.58f, 0.6f));

                    if (GUI.Button(row, label, style))
                        Spawn(entry);

                    if (entry.FileName != entry.DisplayName && row.width > 160f)
                    {
                        var sub = new Rect(row.xMax - 90f, row.y, 88f, row.height);
                        GUI.Label(sub, entry.FileName, MiniRightStyle);
                    }
                }

                EditorGUILayout.EndScrollView();
                EditorGUILayout.Space(4f);

                using (new EditorGUI.DisabledScope(current == null))
                {
                    if (GUILayout.Button(new GUIContent("Play Mode Sandbox...", "Open the full Play Mode sandbox (documents, vitals readouts, real runtime) for this suspect.")))
                        OpenPlayModeSandbox();
                }
            }
        }

        private void DrawViewportPanel()
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                {
                    using (new EditorGUI.DisabledScope(instance == null))
                    {
                        if (GUILayout.Button(paused ? "Play" : "Pause", EditorStyles.toolbarButton, GUILayout.Width(50f)))
                            paused = !paused;

                        if (GUILayout.Button(new GUIContent("Step", "Advance one 1/30 s frame"), EditorStyles.toolbarButton, GUILayout.Width(40f)))
                        {
                            paused = true;
                            Step(1f / 30f);
                        }

                        GUILayout.Label("Speed", EditorStyles.miniLabel, GUILayout.Width(36f));
                        speed = GUILayout.HorizontalSlider(speed, 0.1f, 2f, GUILayout.Width(80f));
                        GUILayout.Label($"{speed:0.0}x", EditorStyles.miniLabel, GUILayout.Width(30f));

                        GUILayout.Space(8f);
                        if (GUILayout.Button("Body", EditorStyles.toolbarButton))
                            FrameBody();
                        if (GUILayout.Button("Head", EditorStyles.toolbarButton))
                            FrameHead();
                        if (GUILayout.Button(new GUIContent("Desk", "Look down at the ID card and application form"), EditorStyles.toolbarButton))
                            FrameDesk();

                        EditorGUI.BeginChangeCheck();
                        showPapers = GUILayout.Toggle(showPapers, new GUIContent("Papers", "Show the desk with the suspect's ID card and application form"), EditorStyles.toolbarButton);
                        if (EditorGUI.EndChangeCheck())
                        {
                            EditorPrefs.SetBool(PrefsPapersKey, showPapers);
                            paperworkDirty = true;
                        }

                        EditorGUI.BeginChangeCheck();
                        showBooth = GUILayout.Toggle(showBooth, new GUIContent("Booth", "Build booth walls and ceiling lights around the desk, for booth-wide supernatural anomalies (flickering lights, insect swarm, bleeding walls, cold room)"), EditorStyles.toolbarButton);
                        if (EditorGUI.EndChangeCheck())
                        {
                            EditorPrefs.SetBool(PrefsBoothKey, showBooth);
                            if (showBooth)
                                FrameBooth();
                        }

                        if (showBooth && GUILayout.Button(new GUIContent("Room", "Look around the booth interior"), EditorStyles.toolbarButton))
                            FrameBooth();

                        GUILayout.Space(8f);
                        EditorGUI.BeginChangeCheck();
                        showMachine = GUILayout.Toggle(showMachine, new GUIContent("X-Ray Machine", "Stand a copy of the X-ray machine's monitor in front of the suspect, showing the live feed like in the booth"), EditorStyles.toolbarButton);
                        if (EditorGUI.EndChangeCheck())
                        {
                            EditorPrefs.SetBool(PrefsMachineKey, showMachine);
                            if (showMachine)
                                showMachine = EnsureMachine();
                            else
                                DestroyMachine();
                        }

                        EditorGUI.BeginChangeCheck();
                        xRayView = GUILayout.Toggle(xRayView, new GUIContent("Full X-Ray", "Render the whole view through the X-ray (same modes and materials as the booth monitor)"), EditorStyles.toolbarButton);
                        if (EditorGUI.EndChangeCheck())
                        {
                            if (xRayView)
                                xRayView = EnsureXRay();
                            else
                                DisableXRay();
                        }

                        if (xRayView || showMachine)
                            DrawXRayModePopup();

                        GUILayout.Space(8f);
                        if (GUILayout.Button(new GUIContent("Respawn", "Rebuild the suspect from its prefab for a clean baseline"), EditorStyles.toolbarButton))
                            Spawn(current);
                    }

                    GUILayout.FlexibleSpace();
                    GUILayout.Label(instance != null ? $"t = {simTime:0.0}s   routines: {AnomalyRoutines.EditorRoutineCount}" : string.Empty, EditorStyles.miniLabel);
                }

                if (showMachine && instance != null)
                    DrawMachineToolbar();

                Rect viewport = GUILayoutUtility.GetRect(10f, 10f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                DrawViewport(viewport);

                EditorGUILayout.LabelField(status, EditorStyles.miniLabel);
            }
        }

        private void DrawViewport(Rect rect)
        {
            if (instance == null || preview == null)
            {
                EditorGUI.DrawRect(rect, new Color(0.16f, 0.17f, 0.19f));
                GUI.Label(rect, EditorApplication.isPlaying ? "Exit Play Mode to use the Anomaly Lab." : "Pick a suspect on the left.", CenteredLabelStyle);
                return;
            }

            HandleViewportInput(rect);
            if (Event.current.type != EventType.Repaint || rect.width < 2f || rect.height < 2f)
                return;

            Camera cam = preview.camera;
            Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
            cam.transform.SetPositionAndRotation(pivot + rot * new Vector3(0f, 0f, -distance), rot);

            // The preview camera may have been rebuilt (window reload) since X-ray was turned on.
            bool xRay = xRayView && EnsureXRay();
            if (xRay)
                xRayCamera.ScanPreviewRoot(instance); // per frame: picks up parts anomalies spawn (e.g. the worm)

            // The machine copy also has to survive a preview rebuild; hidden in the full X-ray view.
            bool machineVisible = showMachine && EnsureMachine();
            if (machine != null)
                machine.SetActive(machineVisible && !xRay);
            if (machineVisible && !xRay)
                RenderMachineFeed();

            // Booth: hidden in the full X-ray view. While shown, the studio lights drop to a dim outside fill
            // so the booth's own (flickering) ceiling lights read clearly.
            bool boothVisible = showBooth && !xRay && booth != null && booth.IsBuilt;
            booth?.SetVisible(boothVisible);
            booth?.SyncFixtures();
            preview.lights[0].intensity = boothVisible ? 0.35f : 1.25f;
            preview.lights[1].intensity = boothVisible ? 0.2f : 0.65f;
            preview.ambientColor = boothVisible ? BoothAmbient : StudioAmbient;

            preview.BeginPreview(rect, GUIStyle.none);
            if (!xRay && floorMesh != null && floorMaterial != null)
            {
                Matrix4x4 floor = Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(90f, 0f, 0f), new Vector3(6f, 6f, 1f));
                preview.DrawMesh(floorMesh, floor, floorMaterial, 0);
            }

            if (!xRay && showPapers && deskMesh != null && deskMaterial != null)
                DrawDesk();

            if (cam.targetTexture == null)
            {
                preview.EndPreview();
                return;
            }
            cam.Render();
            Texture texture = preview.EndPreview();
            GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, false);

            if (!xRay && showPapers && !string.IsNullOrEmpty(paperworkNote))
                GUI.Label(new Rect(rect.x + 6f, rect.y + 4f, rect.width - 12f, 18f), paperworkNote, EditorStyles.whiteMiniLabel);

            if (booth != null && (boothVisible || booth.TemperatureOffset != 0f))
            {
                string offset = booth.TemperatureOffset != 0f ? $" ({booth.TemperatureOffset:+0.#;-0.#} °C)" : string.Empty;
                string activity = booth.ActivitySummary;
                string text = $"Room {booth.RoomTemperature:0.#} °C{offset}" + (activity.Length > 0 ? $"   |   {activity}" : string.Empty);
                GUI.Label(new Rect(rect.x + 6f, rect.y + 4f, rect.width - 12f, 18f), text, RightWhiteMiniStyle);
            }

            if (xRay)
            {
                string mode = xRayCamera.CurrentMode != null ? xRayCamera.CurrentMode.Name : "default";
                GUI.Label(new Rect(rect.x + 6f, rect.y + 4f, rect.width - 12f, 18f),
                    $"X-RAY  ({mode})   bones {xRayCamera.SkeletonTargets.Count}   organs {xRayCamera.OrganTargets.Count}   parasites {xRayCamera.ParasiteTargets.Count}",
                    EditorStyles.whiteMiniLabel);
            }

            GUI.Label(new Rect(rect.x + 6f, rect.yMax - 18f, rect.width - 12f, 16f),
                "LMB orbit   RMB/MMB pan   Wheel zoom", EditorStyles.miniLabel);
        }

        private void DrawDesk()
        {
            float topY = DeskTopY - DeskSize.y * 0.5f;
            preview.DrawMesh(deskMesh, Matrix4x4.TRS(new Vector3(0f, topY, DeskCenterZ), Quaternion.identity, DeskSize), deskMaterial, 0);

            float legHeight = DeskTopY - DeskSize.y;
            var legScale = new Vector3(0.05f, legHeight, 0.05f);
            float legX = DeskSize.x * 0.5f - 0.06f;
            float legZ = DeskSize.z * 0.5f - 0.06f;
            for (int i = 0; i < 4; i++)
            {
                var position = new Vector3(i % 2 == 0 ? -legX : legX, legHeight * 0.5f, DeskCenterZ + (i < 2 ? -legZ : legZ));
                preview.DrawMesh(deskMesh, Matrix4x4.TRS(position, Quaternion.identity, legScale), deskMaterial, 0);
            }
        }

        private void DrawAnomalyPanel()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(AnomalyPanelWidth), GUILayout.ExpandHeight(true)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"Anomalies ({anomalies.Count})", EditorStyles.boldLabel, GUILayout.Width(110f));
                    GUILayout.FlexibleSpace();

                    EditorGUI.BeginChangeCheck();
                    solo = GUILayout.Toggle(solo, new GUIContent("Solo", "Reset other anomalies before activating one"), EditorStyles.miniButtonLeft, GUILayout.Width(44f));
                    quietLogs = GUILayout.Toggle(quietLogs, new GUIContent("Quiet", "Silence Debug.Log spam from anomaly calls in the preview"), EditorStyles.miniButtonRight, GUILayout.Width(44f));
                    if (EditorGUI.EndChangeCheck())
                    {
                        EditorPrefs.SetBool(PrefsSoloKey, solo);
                        EditorPrefs.SetBool(PrefsQuietKey, quietLogs);
                    }

                    using (new EditorGUI.DisabledScope(activeAnomalies.Count == 0))
                    {
                        if (GUILayout.Button("Reset all", EditorStyles.miniButton, GUILayout.Width(62f)))
                            ResetAll();
                    }
                }

                anomalySearch = EditorGUILayout.TextField(anomalySearch, EditorStyles.toolbarSearchField);

                if (instance == null)
                {
                    EditorGUILayout.HelpBox("Spawn a suspect to list its anomalies.", MessageType.None);
                    return;
                }

                anomalyScroll = EditorGUILayout.BeginScrollView(anomalyScroll);
                string currentCategory = null;
                string q = anomalySearch.Trim();
                foreach (Anomaly anomaly in anomalies)
                {
                    if (anomaly == null)
                        continue;

                    if (q.Length > 0 && anomaly.GetType().Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    string category = AnomalyPreviewWindow.GetCategoryLabel(anomaly);
                    if (category != currentCategory)
                    {
                        currentCategory = category;
                        EditorGUILayout.Space(4f);
                        Color previous = GUI.contentColor;
                        GUI.contentColor = CategoryColors.TryGetValue(category, out Color c) ? c : Color.white;
                        EditorGUILayout.LabelField(category.ToUpperInvariant(), EditorStyles.miniBoldLabel);
                        GUI.contentColor = previous;
                    }

                    DrawAnomalyRow(anomaly, category);
                }

                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawAnomalyRow(Anomaly anomaly, string category)
        {
            bool active = activeAnomalies.Contains(anomaly);
            Color previousBg = GUI.backgroundColor;
            if (active)
                GUI.backgroundColor = new Color(0.45f, 0.85f, 0.5f);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GUI.backgroundColor = previousBg;
                string tooltip = $"{anomaly.GetType().Name} on '{anomaly.gameObject.name}'";
                if (category == "Documentation")
                    tooltip += "\nPaperwork anomaly: it changes documents, not the body. Use Play Mode Sandbox to see the documents.";

                var label = new GUIContent(Pretty(anomaly), tooltip);
                if (anomalyErrors.TryGetValue(anomaly, out string error))
                    label = new GUIContent(Pretty(anomaly), EditorGUIUtility.IconContent("console.warnicon.sml").image, $"{tooltip}\n\nPreview error: {error}");

                GUILayout.Label(label, active ? EditorStyles.boldLabel : EditorStyles.label, GUILayout.MinWidth(80f), GUILayout.ExpandWidth(true));

                if (active && GUILayout.Button(new GUIContent("Replay", "Reset instantly and activate again to re-watch the transition"), EditorStyles.miniButtonLeft, GUILayout.Width(50f)))
                    ReplayAnomaly(anomaly);

                if (GUILayout.Button(active ? "Deactivate" : "Activate", active ? EditorStyles.miniButtonRight : EditorStyles.miniButton, GUILayout.Width(72f)))
                    SetAnomalyActive(anomaly, !active);

                DrawSettingsToggle(anomaly);

                if (GUILayout.Button(new GUIContent(EditorGUIUtility.IconContent("d_Search Icon").image, "Ping this component on the prefab"), EditorStyles.iconButton, GUILayout.Width(18f)))
                    PingOnPrefab(anomaly);
            }

            if (expandedSettings.Contains(anomaly))
                DrawAnomalySettings(anomaly);
        }

        // ------------------------------------------------------------------ Misc

        private void OpenPlayModeSandbox()
        {
            if (current == null)
                return;

            string path = current.AssetPath;
            Despawn();
            try
            {
                AnomalyPreviewWindow.AnomalyPreviewSpawn(path);
            }
            catch (Exception exception)
            {
                status = exception.Message;
            }
        }

        private void PingOnPrefab(Anomaly anomaly)
        {
            if (current?.Prefab == null || anomaly == null)
                return;

            Type type = anomaly.GetType();
            Component match = current.Prefab.GetComponentsInChildren(type, true)
                .FirstOrDefault(c => c.gameObject.name == anomaly.gameObject.name);
            EditorGUIUtility.PingObject(match != null ? match.gameObject : current.Prefab.gameObject);
        }

        private static string Pretty(Anomaly anomaly)
        {
            string name = anomaly.GetType().Name;
            if (name.EndsWith("Anomaly", StringComparison.Ordinal) && name.Length > 7)
                name = name.Substring(0, name.Length - 7);
            return Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        }
        /// <summary>
        /// Mirrors SuspectCharacter's runtime retargeting: point the behaviour adapter at the visible rig's
        /// Animator, since its Awake fallback can pick the hidden Mutated Version.
        /// </summary>
        private static void RetargetAdapterToVisibleRig(SuspectBehaviorAnimationAdapter adapter)
        {
            if (adapter == null || AdapterAnimatorField == null)
                return;

            var current = AdapterAnimatorField.GetValue(adapter) as Animator;
            if (current != null && current.gameObject.activeInHierarchy)
                return;

            Animator visible = adapter.GetComponentsInChildren<Animator>(false)
                .FirstOrDefault(a => a.isHuman && a.runtimeAnimatorController != null);
            if (visible != null)
                adapter.UpdateAnimatorReference(visible);
        }



        private static void InvokeLifecycle(Object target, string methodName)
        {
            if (target == null)
                return;

            MethodInfo method = FindMethod(target.GetType(), methodName);
            if (method == null || method.GetParameters().Length != 0)
                return;

            try
            {
                method.Invoke(target, null);
            }
            catch (TargetInvocationException exception)
            {
                if (target is Anomaly)
                    Debug.LogWarning($"[Anomaly Lab] {target.GetType().Name}.{methodName} threw: {exception.InnerException?.Message}");
            }
        }

        private static MethodInfo FindMethod(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = type; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
            {
                MethodInfo method = t.GetMethod(name, flags, null, Type.EmptyTypes, null);
                if (method != null)
                    return method;
            }

            return null;
        }

        private static GUIStyle selectedRowStyle;
        private static GUIStyle SelectedRowStyle => selectedRowStyle ??= new GUIStyle(EditorStyles.label) { fontStyle = FontStyle.Bold };

        private static GUIStyle miniRightStyle;
        private static GUIStyle MiniRightStyle => miniRightStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            alignment = TextAnchor.MiddleRight,
            normal = { textColor = new Color(0.55f, 0.57f, 0.6f) }
        };

        private static GUIStyle rightWhiteMiniStyle;
        private static GUIStyle RightWhiteMiniStyle => rightWhiteMiniStyle ??= new GUIStyle(EditorStyles.whiteMiniLabel)
        {
            alignment = TextAnchor.UpperRight
        };

        private static GUIStyle centeredLabelStyle;
        private static GUIStyle CenteredLabelStyle => centeredLabelStyle ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleCenter,
            normal = { textColor = new Color(0.6f, 0.62f, 0.65f) }
        };
    }
}
