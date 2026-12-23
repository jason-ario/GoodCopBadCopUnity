using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace GoodCopBadCop.EnvironmentSystem
{
    // A cosmetic apparition. Each client builds the same shell without a network spawn.
    public sealed class ForestSeraph : MonoBehaviour
    {
        [SerializeField, Min(0)] private float hoverHeight = 1.44f;
        [SerializeField, Range(0, 1)] private float warpStrength = 0.66f;
        [SerializeField, Range(1, 12)] private float warpRadius = 3.8f;

        private Transform shell;
        private LensPass lensPass;
        private Mesh lobes;
        private Material stone, lens;

        private void Start()
        {
            stone = new Material(Resources.Load<Shader>("Shaders/SeraphShell"));
            lens = new Material(Resources.Load<Shader>("Shaders/SeraphLens"));
            lobes = new ShellBuilder().Build();
            shell = CreateShell();
            lensPass = new LensPass(lens);
            Update();
        }

        private void OnEnable() => RenderPipelineManager.beginCameraRendering += DrawLens;
        private void OnDisable() => RenderPipelineManager.beginCameraRendering -= DrawLens;

        private Transform CreateShell()
        {
            var child = new GameObject("Folded crowns");
            child.layer = gameObject.layer;
            child.transform.SetParent(transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = lobes;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = stone;
            return child.transform;
        }

        private void Update()
        {
            float t = Time.timeSinceLevelLoad;
            float breath = Mathf.Sin(1.6f * t);
            shell.localPosition = new Vector3(0.16f * Mathf.Sin(t * 0.9f),
                hoverHeight + 0.105f * breath, 0.13f * Mathf.Cos(t * 0.67f));
            shell.localRotation = Quaternion.Euler(21 * t + 13 * breath, 34 * t, 28 * Mathf.Sin(t * 0.72f));
        }

        private void DrawLens(ScriptableRenderContext context, Camera camera)
        {
            if (!shell || warpStrength <= 0 || camera.orthographic ||
                (camera.cullingMask & (1 << gameObject.layer)) == 0 ||
                (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView))
                return;

            Vector3 center = camera.WorldToViewportPoint(shell.position);
            if (center.z <= 0.9f || center.z >= Mathf.Min(58f, camera.farClipPlane)) return;

            var projection = camera.projectionMatrix;
            float rx = Mathf.Abs(projection.m00) * warpRadius / (2 * center.z);
            float ry = Mathf.Abs(projection.m11) * warpRadius / (2 * center.z);
            if (center.x < -rx || center.x > 1 + rx || center.y < -ry || center.y > 1 + ry)
                return;

            if (!camera.TryGetComponent<UniversalAdditionalCameraData>(out var data) ||
                data.renderType != CameraRenderType.Base || data.scriptableRenderer == null)
                return;

            lens.SetVector("_LensRect", new Vector4(center.x, center.y, rx, ry));
            lens.SetFloat("_LensDepth", center.z);
            lens.SetFloat("_Bend", warpStrength);
            data.scriptableRenderer.EnqueuePass(lensPass);
        }

        // The opaque texture predates Volumetric Fog 2. Refract the composited image instead.
        private sealed class LensPass : ScriptableRenderPass
        {
            private readonly Material material;

            public LensPass(Material material)
            {
                this.material = material;
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents + 1;
                requiresIntermediateTexture = true;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (resources.isActiveTargetBackBuffer || !resources.cameraDepthTexture.IsValid()) return;

                var source = resources.activeColorTexture;
                var desc = graph.GetTextureDesc(source);
                desc.name = "_SeraphRefraction";
                desc.clearBuffer = false;
                var destination = graph.CreateTexture(desc);
                var blit = new RenderGraphUtils.BlitMaterialParameters(source, destination, material, 0);
                using (var builder = graph.AddBlitPass(blit, "Forest Seraph Refraction", returnBuilder: true))
                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                resources.cameraColor = destination;
            }
        }

#if UNITY_EDITOR
        private static Mesh preview;

        private void OnDrawGizmos()
        {
            if (Application.IsPlaying(gameObject)) return;
            if (!preview)
            {
                preview = new ShellBuilder().Build();
                preview.hideFlags = HideFlags.HideAndDontSave;
            }

            var previousMatrix = Gizmos.matrix;
            var previousColor = Gizmos.color;
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.73f, 0.67f, 0.52f);
            Gizmos.DrawMesh(preview, Vector3.up * hoverHeight);
            Gizmos.matrix = previousMatrix;
            Gizmos.color = previousColor;
        }

        private void OnDrawGizmosSelected()
        {
            var previousColor = Gizmos.color;
            Gizmos.color = new Color(0.5f, 0.87f, 1, 0.5f);
            Gizmos.DrawWireSphere(transform.TransformPoint(Vector3.up * hoverHeight), warpRadius);
            Gizmos.color = previousColor;
        }
#endif

        private void OnDestroy()
        {
            Destroy(lobes);
            Destroy(stone);
            Destroy(lens);
        }

        private sealed class ShellBuilder
        {
            private readonly List<Vector3> points = new(70000);
            private readonly List<Color32> colors = new(70000);
            private readonly List<int> faces = new(360000);

            // Cross-section from the dark throat, over the rolled lip and back to the root.
            private static readonly Vector2[] Profile =
            {
                new(0, 0.12f), new(0.10f, 0.29f), new(0.19f, 0.52f),
                new(0.34f, 0.76f), new(0.46f, 0.90f), new(0.55f, 0.94f),
                new(0.63f, 0.88f), new(0.66f, 0.77f), new(0.58f, 0.71f),
                new(0.68f, 0.63f), new(0.72f, 0.55f), new(0.61f, 0.46f),
                new(0.56f, 0.31f), new(0.45f, 0), new(0, -0.18f)
            };

            public Mesh Build()
            {
                for (int i = 0; i < 6; i++)
                {
                    var axis = i < 4 ? Quaternion.Euler(0, 90 * i, 0) : Quaternion.Euler(i == 4 ? 90 : -90, 0, 0);
                    Crown(Vector3.zero, axis, 0.84f, i * 1.47f, 2);
                }
                var mesh = new Mesh { name = "Seraph | fluted limestone" };
                mesh.SetVertices(points);
                mesh.SetColors(colors);
                mesh.SetTriangles(faces, 0);
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 3);
                mesh.UploadMeshData(true);
                return mesh;
            }

            private void Crown(Vector3 origin, Quaternion frame, float size, float phase, int level)
            {
                int ribs = level == 2 ? 24 : level == 1 ? 9 : 4;
                int count = ribs * (level == 2 ? 5 : 3);
                for (int row = 0; row < Profile.Length; row += level == 0 ? 2 : 1)
                {
                    Vector2 p = Profile[row];
                    for (int j = 0; j < count; j++)
                    {
                        float a = 2 * Mathf.PI * j / count;
                        float flute = Mathf.Cos(ribs * a);
                        float lobe = Mathf.Sin(4 * a + phase + p.y);
                        float twist = a + 0.32f * p.y + phase;
                        var radial = new Vector3(Mathf.Cos(twist), Mathf.Sin(twist), 0);
                        float radius = p.x * (1 + 0.09f * flute + 0.12f * lobe);
                        float height = p.y + p.x * (0.13f * lobe + 0.055f * flute);
                        points.Add(origin + frame * (radial * radius + Vector3.forward * height) * size);

                        var tint = Color.Lerp(new Color(0.105f, 0.17f, 0.16f),
                            new Color(0.76f, 0.66f, 0.46f), 0.54f + 0.26f * lobe + 0.18f * flute);
                        colors.Add(tint * Mathf.SmoothStep(0.025f, 1, p.y) * (0.81f + 0.19f * flute));
                        if (row == 0) continue;
                        int b = points.Count - 1;
                        int c = j + 1 == count ? b + 1 - count : b + 1;
                        faces.Add(b - count); faces.Add(b); faces.Add(c);
                        faces.Add(b - count); faces.Add(c); faces.Add(c - count);
                    }
                }

                if (level == 0) return;
                int buds = level == 2 ? 12 : 3;
                for (int i = 0; i < buds; i++)
                {
                    float angle = 360f * i / buds + phase * Mathf.Rad2Deg;
                    var orientation = frame * Quaternion.Euler(0, 0, angle);
                    var basePoint = origin + orientation * new Vector3(0.55f, 0, 0.69f) * size;
                    Crown(basePoint, orientation * Quaternion.Euler(0, 34, 0),
                        size * (i % 3 == 0 ? 0.31f : 0.2f), phase + i, level - 1);
                }
            }
        }
    }
}
