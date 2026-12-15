using System;
using System.Collections.Generic;
using System.Reflection;
using GoodCopBadCop.RoomSystem;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace GoodCopBadCop.Editor
{
    /// <summary>
    /// A simple checkpoint booth built inside the Anomaly Lab's preview scene, so booth-wide supernatural
    /// anomalies (flickering lights, insect swarm, bleeding walls, cold room) can be previewed in Edit Mode.
    ///
    /// The suspect stands at the origin facing +Z. The booth interior is on the +Z side (where the lab camera
    /// sits), behind a window wall between the suspect and the lab desk, like the real booth counter.
    /// The walls are one-sided quads facing inwards, so the camera can orbit outside and look straight through.
    ///
    /// It also stands in for the game's <see cref="IRoomService"/>: <see cref="InjectInto"/> hands it to the
    /// suspect's anomalies, so they drive this booth's controllers instead of looking for the open scene's.
    /// </summary>
    internal sealed class AnomalyLabBooth : IRoomService
    {
        public const float BaseRoomTemperature = 22f;

        /// <summary>Head height the base booth dimensions are designed for. <see cref="Scale"/> = suspect head height / this.</summary>
        public const float ReferenceHeadHeight = 1.6f;

        // Far enough out that the suspect's shoes (toes at z ~0.3) stay behind the wall. Not scaled: feet don't move.
        private const float WindowWallZ = 0.42f;

        // Base dimensions for a ReferenceHeadHeight suspect; everything below is multiplied by Scale.
        private const float BaseDepth = 3.0f;
        private const float BaseHalfWidth = 1.5f;
        private const float BaseCeiling = 2.6f;
        private const float BaseWindowBottom = 0.95f;
        private const float BaseWindowTop = 2.15f;
        private const float BaseWindowHalfWidth = 0.7f;

        /// <summary>Booth size multiplier, so the window frames the suspect (the game's characters are ~1.5x human scale).</summary>
        public float Scale { get; private set; } = 1f;

        private float BackWallZ => WindowWallZ + BaseDepth * Scale;
        private float HalfWidth => BaseHalfWidth * Scale;
        private float CeilingY => BaseCeiling * Scale;
        private float WindowBottom => BaseWindowBottom * Scale;
        private float WindowTop => BaseWindowTop * Scale;
        private float WindowHalfWidth => BaseWindowHalfWidth * Scale;

        private const string BloodDecalMaterialPath = "Assets/_GoodCopBadCop/_Materials/Blood Drip Decal.mat";
        private const string CockroachPrefabPath = "Assets/_GoodCopBadCop/_Models/cock/Cockroach.prefab";

        private static readonly FieldInfo SuspectArrivedField =
            typeof(SuspectController).GetField("OnSuspectArrived", BindingFlags.Static | BindingFlags.NonPublic);

        private readonly Dictionary<object, float> temperatureOffsets = new();
        private readonly HashSet<object> flickerSources = new();
        private readonly HashSet<object> swarmSources = new();
        private readonly HashSet<object> bloodSources = new();
        private readonly List<Material> materials = new();
        private readonly List<(Light light, Material material, Color emission, float baseIntensity)> fixtures = new();

        private GameObject root;
        private GameObject geometry;
        private GameObject lightsRoot;
        private BoothFlickeringLightsController lightsController;
        private CockroachSpawner spawner;
        private BoothBloodDripController blood;
        private MethodInfo bloodUpdate;
        private bool bloodTickFailed;
        private bool visible = true;

        public bool IsBuilt => root != null;
        public float TemperatureOffset { get; private set; }
        public float RoomTemperature => BaseRoomTemperature + TemperatureOffset;

        /// <summary>Short description of what the booth is currently doing, for the lab's overlay.</summary>
        public string ActivitySummary
        {
            get
            {
                var parts = new List<string>();
                if (flickerSources.Count > 0) parts.Add("lights flickering");
                if (swarmSources.Count > 0) parts.Add("insect swarm");
                if (bloodSources.Count > 0 || (blood != null && blood.IsDripping)) parts.Add("bleeding walls");
                return string.Join(", ", parts);
            }
        }

        // ------------------------------------------------------------------ Build / teardown

        /// <summary>
        /// Builds the booth at <paramref name="scale"/>, or rebuilds it when the scale changed noticeably
        /// (a suspect of a different size). Call while no booth effect is running (e.g. right after a spawn).
        /// </summary>
        public void Build(PreviewRenderUtility preview, float scale = 1f)
        {
            if (preview == null)
                return;

            if (root != null)
            {
                if (Mathf.Abs(scale - Scale) <= Scale * 0.05f)
                    return;
                Dispose();
            }

            Scale = scale;

            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (lit == null)
                return;

            root = new GameObject("[Anomaly Lab] Booth");
            preview.AddSingleGO(root);

            geometry = CreateChild("Geometry", root.transform);
            lightsRoot = CreateChild("Lights", root.transform);

            Material wall = CreateLit(lit, new Color(0.40f, 0.44f, 0.38f), 0.15f);
            Material ceiling = CreateLit(lit, new Color(0.58f, 0.58f, 0.55f), 0.1f);
            Material floor = CreateLit(lit, new Color(0.22f, 0.2f, 0.18f), 0.3f);
            Material frame = CreateLit(lit, new Color(0.2f, 0.21f, 0.2f), 0.4f);

            BuildRoom(wall, ceiling, floor, frame);
            Light[] lights = BuildLights(lit);

            lightsController = root.AddComponent<BoothFlickeringLightsController>();
            Configure(lightsController, so =>
            {
                SerializedProperty array = so.FindProperty("boothLights");
                array.arraySize = lights.Length;
                for (int i = 0; i < lights.Length; i++)
                    array.GetArrayElementAtIndex(i).objectReferenceValue = lights[i];
                // Shorter gaps than in game so a burst shows up quickly in the lab.
                so.FindProperty("minInterval").floatValue = 2f;
                so.FindProperty("maxInterval").floatValue = 6f;
            });

            BuildSwarm();
            BuildBlood(lit);
            SetVisible(visible, force: true);
        }

        public void Dispose()
        {
            ResetEffects();

            if (root != null)
                Object.DestroyImmediate(root);
            root = null;
            geometry = null;
            lightsRoot = null;
            lightsController = null;
            spawner = null;
            blood = null;
            fixtures.Clear();

            foreach (Material material in materials)
            {
                if (material != null)
                    Object.DestroyImmediate(material);
            }
            materials.Clear();
        }

        /// <summary>Stops every booth effect immediately and forgets all sources (e.g. when the suspect is despawned).</summary>
        public void ResetEffects()
        {
            temperatureOffsets.Clear();
            TemperatureOffset = 0f;
            flickerSources.Clear();
            swarmSources.Clear();
            bloodSources.Clear();

            if (lightsController != null) lightsController.StopFlickering();
            if (spawner != null) spawner.StopSwarm();
            if (blood != null) blood.ClearImmediately();
        }

        /// <summary>Shows or hides the booth. Effects keep running while hidden and reappear when shown.</summary>
        public void SetVisible(bool show, bool force = false)
        {
            if (!force && show == visible)
                return;

            visible = show;
            if (geometry != null) geometry.SetActive(show);
            if (lightsRoot != null) lightsRoot.SetActive(show);
            if (spawner != null) spawner.gameObject.SetActive(show);
            if (blood != null) blood.gameObject.SetActive(show);
        }

        /// <summary>Advances time-based booth controllers. Call inside the lab's AnomalyRoutines ticking block.</summary>
        public void Tick()
        {
            if (blood == null || bloodUpdate == null || bloodTickFailed)
                return;

            try
            {
                bloodUpdate.Invoke(blood, null);
            }
            catch (TargetInvocationException exception)
            {
                bloodTickFailed = true;
                Debug.LogWarning($"[Anomaly Lab] Booth blood drip stopped updating: {exception.InnerException?.Message ?? exception.Message}");
            }
        }

        /// <summary>Keeps each light fixture's glow in step with its (possibly flickering) light.</summary>
        public void SyncFixtures()
        {
            foreach ((Light light, Material material, Color emission, float baseIntensity) in fixtures)
            {
                if (light == null || material == null)
                    continue;

                float ratio = baseIntensity > 0f ? Mathf.Clamp01(light.intensity / baseIntensity) : 0f;
                material.SetColor("_EmissionColor", emission * ratio);
            }
        }

        // ------------------------------------------------------------------ Anomaly wiring

        /// <summary>Points every <see cref="IRoomService"/> field on the given anomalies at this booth.</summary>
        public void InjectInto(IEnumerable<Anomaly> anomalies)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (Anomaly anomaly in anomalies)
            {
                if (anomaly == null)
                    continue;

                for (Type type = anomaly.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                {
                    foreach (FieldInfo field in type.GetFields(flags))
                    {
                        if (field.FieldType == typeof(IRoomService))
                            field.SetValue(anomaly, this);
                    }
                }
            }
        }

        /// <summary>True if the anomaly drives the room (has an <see cref="IRoomService"/> field).</summary>
        public static bool UsesRoom(Anomaly anomaly)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type type = anomaly.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(flags))
                {
                    if (field.FieldType == typeof(IRoomService))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Raises <see cref="SuspectController.OnSuspectArrived"/> as if the suspect just reached the window, which is
        /// what arrival-triggered anomalies (insect swarm, bleeding walls) wait for. Nothing else is listening in Edit Mode.
        /// </summary>
        public static void FireSuspectArrived()
        {
            if (SuspectArrivedField?.GetValue(null) is not Action<int> handlers)
                return;

            // One handler at a time: a stale one (e.g. from a destroyed preview suspect) must not block the rest.
            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<int>)handler).Invoke(0);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[Anomaly Lab] OnSuspectArrived handler {handler.Method.DeclaringType?.Name}.{handler.Method.Name} threw: {exception.Message}");
                }
            }
        }

        // ------------------------------------------------------------------ IRoomService

        public void SetTemperatureOffset(object source, float offset)
        {
            if (source == null)
                return;

            temperatureOffsets[source] = offset;
            RecalculateTemperature();
        }

        public void ResetTemperatureOffset(object source)
        {
            if (source != null && temperatureOffsets.Remove(source))
                RecalculateTemperature();
        }

        public void StartFlickeringLights(object source)
        {
            if (source != null && flickerSources.Add(source) && flickerSources.Count == 1 && lightsController != null)
                lightsController.StartFlickering();
        }

        public void StopFlickeringLights(object source)
        {
            if (source != null && flickerSources.Remove(source) && flickerSources.Count == 0 && lightsController != null)
                lightsController.StopFlickering();
        }

        public void StartInsectSwarm(object source)
        {
            if (source != null && swarmSources.Add(source) && swarmSources.Count == 1 && spawner != null)
                spawner.StartSwarm();
        }

        public void StopInsectSwarm(object source)
        {
            if (source != null && swarmSources.Remove(source) && swarmSources.Count == 0 && spawner != null)
                spawner.StopSwarm();
        }

        public void StartBloodDrip(object source, int seed)
        {
            if (source != null && bloodSources.Add(source) && bloodSources.Count == 1 && blood != null)
                blood.StartDripping(seed);
        }

        public void StopBloodDrip(object source)
        {
            if (source != null && bloodSources.Remove(source) && bloodSources.Count == 0 && blood != null)
                blood.StopDripping();
        }

        private void RecalculateTemperature()
        {
            float total = 0f;
            foreach (float offset in temperatureOffsets.Values)
                total += offset;
            TemperatureOffset = total;
        }

        // ------------------------------------------------------------------ Construction helpers

        private void BuildRoom(Material wall, Material ceiling, Material floor, Material frame)
        {
            Transform parent = geometry.transform;
            float depth = BackWallZ - WindowWallZ;
            float midZ = (WindowWallZ + BackWallZ) * 0.5f;
            float sideWidth = HalfWidth - WindowHalfWidth;
            float windowHeight = WindowTop - WindowBottom;

            // Window wall (faces the booth interior, +Z), split around the window opening.
            CreatePanel("Window Wall Lower", parent, new Vector3(0f, WindowBottom * 0.5f, WindowWallZ), Vector3.forward, new Vector2(HalfWidth * 2f, WindowBottom), wall);
            CreatePanel("Window Wall Upper", parent, new Vector3(0f, (WindowTop + CeilingY) * 0.5f, WindowWallZ), Vector3.forward, new Vector2(HalfWidth * 2f, CeilingY - WindowTop), wall);
            CreatePanel("Window Wall Left", parent, new Vector3(-(HalfWidth + WindowHalfWidth) * 0.5f, (WindowBottom + WindowTop) * 0.5f, WindowWallZ), Vector3.forward, new Vector2(sideWidth, windowHeight), wall);
            CreatePanel("Window Wall Right", parent, new Vector3((HalfWidth + WindowHalfWidth) * 0.5f, (WindowBottom + WindowTop) * 0.5f, WindowWallZ), Vector3.forward, new Vector2(sideWidth, windowHeight), wall);

            // Thin frame around the window opening.
            float t = 0.04f * Scale;
            CreateBox("Window Frame Top", parent, new Vector3(0f, WindowTop + t * 0.5f, WindowWallZ), new Vector3(WindowHalfWidth * 2f + t * 2f, t, t), frame);
            CreateBox("Window Frame Bottom", parent, new Vector3(0f, WindowBottom - t * 0.5f, WindowWallZ), new Vector3(WindowHalfWidth * 2f + t * 2f, t, t), frame);
            CreateBox("Window Frame Left", parent, new Vector3(-WindowHalfWidth - t * 0.5f, (WindowBottom + WindowTop) * 0.5f, WindowWallZ), new Vector3(t, windowHeight, t), frame);
            CreateBox("Window Frame Right", parent, new Vector3(WindowHalfWidth + t * 0.5f, (WindowBottom + WindowTop) * 0.5f, WindowWallZ), new Vector3(t, windowHeight, t), frame);

            CreatePanel("Left Wall", parent, new Vector3(-HalfWidth, CeilingY * 0.5f, midZ), Vector3.right, new Vector2(depth, CeilingY), wall);
            CreatePanel("Right Wall", parent, new Vector3(HalfWidth, CeilingY * 0.5f, midZ), Vector3.left, new Vector2(depth, CeilingY), wall);
            CreatePanel("Back Wall", parent, new Vector3(0f, CeilingY * 0.5f, BackWallZ), Vector3.back, new Vector2(HalfWidth * 2f, CeilingY), wall);
            CreatePanel("Ceiling", parent, new Vector3(0f, CeilingY, midZ), Vector3.down, new Vector2(HalfWidth * 2f, depth), ceiling);
            CreatePanel("Floor", parent, new Vector3(0f, 0.002f, midZ), Vector3.up, new Vector2(HalfWidth * 2f, depth), floor);
        }

        private Light[] BuildLights(Shader lit)
        {
            float s = Scale;
            var positions = new[] { new Vector3(0f, CeilingY, WindowWallZ + 0.9f * s), new Vector3(0f, CeilingY, WindowWallZ + 2.2f * s) };
            var lights = new Light[positions.Length];
            var emission = new Color(2.2f, 2.0f, 1.7f);

            for (int i = 0; i < positions.Length; i++)
            {
                GameObject lightObject = CreateChild($"Ceiling Light {i + 1}", lightsRoot.transform);
                lightObject.transform.position = positions[i] + Vector3.down * 0.2f * s;
                Light light = lightObject.AddComponent<Light>();
                light.type = LightType.Point;
                light.range = 4.5f * s;
                light.intensity = 2.2f * s;
                light.color = new Color(1f, 0.93f, 0.8f);
                light.shadows = LightShadows.None;
                lights[i] = light;

                Material fixtureMaterial = CreateLit(lit, new Color(0.95f, 0.93f, 0.88f), 0.2f);
                fixtureMaterial.EnableKeyword("_EMISSION");
                fixtureMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                fixtureMaterial.SetColor("_EmissionColor", emission);
                CreateBox($"Light Fixture {i + 1}", geometry.transform, positions[i] + Vector3.down * 0.03f * s, new Vector3(0.18f, 0.05f, 1.0f) * s, fixtureMaterial);
                fixtures.Add((light, fixtureMaterial, emission, light.intensity));
            }

            return lights;
        }

        private void BuildSwarm()
        {
            GameObject swarmObject = CreateChild("Insect Swarm", root.transform);
            GameObject center = CreateChild("Spawn Area Center", swarmObject.transform);
            center.transform.position = new Vector3(0f, 0.01f, (WindowWallZ + BackWallZ) * 0.5f);

            spawner = swarmObject.AddComponent<CockroachSpawner>();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CockroachPrefabPath);
            Configure(spawner, so =>
            {
                so.FindProperty("_cockroachPrefab").objectReferenceValue = prefab;
                so.FindProperty("_spawnAreaCenter").objectReferenceValue = center.transform;
                so.FindProperty("_spawnAreaHalfExtents").vector2Value = new Vector2(HalfWidth - 0.3f, (BackWallZ - WindowWallZ) * 0.5f - 0.3f);
            });
        }

        private void BuildBlood(Shader lit)
        {
            GameObject bloodObject = CreateChild("Blood Drip", root.transform);
            blood = bloodObject.AddComponent<BoothBloodDripController>();
            bloodUpdate = typeof(BoothBloodDripController).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);

            // Bleed origins along the ceiling joint, forward axis into the wall. The window-wall spots sit
            // beside the opening so a patch never hangs across the window.
            float s = Scale;
            float y = CeilingY - 0.015f;
            (Vector3 position, Vector3 intoWall)[] spots =
            {
                (new Vector3(-HalfWidth, y, WindowWallZ + 1.0f * s), Vector3.left),
                (new Vector3(-HalfWidth, y, WindowWallZ + 2.3f * s), Vector3.left),
                (new Vector3(HalfWidth, y, WindowWallZ + 1.3f * s), Vector3.right),
                (new Vector3(HalfWidth, y, WindowWallZ + 2.5f * s), Vector3.right),
                (new Vector3(-0.55f * s, y, BackWallZ), Vector3.forward),
                (new Vector3(0.6f * s, y, BackWallZ), Vector3.forward),
                (new Vector3(-1.1f * s, y, WindowWallZ), Vector3.back),
                (new Vector3(1.1f * s, y, WindowWallZ), Vector3.back),
            };

            var spotTransforms = new Transform[spots.Length];
            for (int i = 0; i < spots.Length; i++)
            {
                GameObject spot = CreateChild($"Drip Spot {i + 1}", bloodObject.transform);
                spot.transform.SetPositionAndRotation(spots[i].position, Quaternion.LookRotation(spots[i].intoWall, Vector3.up));
                spotTransforms[i] = spot.transform;
            }

            // Low smoothness: the in-game decal only affects base colour, and a glossy quad right under the
            // ceiling light washes the blood out to pink.
            Material meshMaterial = CreateTransparentLit(lit, 0.3f);
            var decalMaterial = AssetDatabase.LoadAssetAtPath<Material>(BloodDecalMaterialPath);
            Configure(blood, so =>
            {
                so.FindProperty("renderMode").enumValueIndex = (int)BoothBloodDripController.DripRenderMode.Mesh;
                so.FindProperty("meshMaterial").objectReferenceValue = meshMaterial;
                so.FindProperty("decalMaterial").objectReferenceValue = decalMaterial;
                so.FindProperty("patchWidthRange").vector2Value = new Vector2(0.4f, 0.75f) * s;
                so.FindProperty("patchLengthRange").vector2Value = new Vector2(1.0f, 1.8f) * s;

                SerializedProperty array = so.FindProperty("dripSpots");
                array.arraySize = spotTransforms.Length;
                for (int i = 0; i < spotTransforms.Length; i++)
                    array.GetArrayElementAtIndex(i).objectReferenceValue = spotTransforms[i];
            });
        }

        private static void Configure(Object target, Action<SerializedObject> edit)
        {
            using var so = new SerializedObject(target);
            edit(so);
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static GameObject CreateChild(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go;
        }

        /// <summary>One-sided quad whose visible face points along <paramref name="facing"/>.</summary>
        private static void CreatePanel(string name, Transform parent, Vector3 center, Vector3 facing, Vector2 size, Material material)
        {
            GameObject panel = CreateChild(name, parent);
            Vector3 up = Mathf.Abs(Vector3.Dot(facing, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up;
            // The built-in quad is visible from its -Z side.
            panel.transform.SetPositionAndRotation(center, Quaternion.LookRotation(-facing, up));
            panel.transform.localScale = new Vector3(size.x, size.y, 1f);
            panel.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            var renderer = panel.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static void CreateBox(string name, Transform parent, Vector3 center, Vector3 size, Material material)
        {
            GameObject box = CreateChild(name, parent);
            box.transform.position = center;
            box.transform.localScale = size;
            box.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var renderer = box.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        private Material CreateLit(Shader lit, Color color, float smoothness)
        {
            var material = new Material(lit) { hideFlags = HideFlags.HideAndDontSave, color = color };
            if (material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", smoothness);
            materials.Add(material);
            return material;
        }

        /// <summary>Alpha-blended URP Lit, so the blood quads still react to the (flickering) booth lights.</summary>
        private Material CreateTransparentLit(Shader lit, float smoothness)
        {
            Material material = CreateLit(lit, Color.white, smoothness);
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = (int)RenderQueue.Transparent;
            return material;
        }
    }
}
