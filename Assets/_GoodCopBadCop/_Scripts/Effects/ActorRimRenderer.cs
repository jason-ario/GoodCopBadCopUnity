using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using VContainer.Unity;
using Object = UnityEngine.Object;

namespace GoodCopBadCop.Effects
{
    // Character Shader handles its own masks. Draw the same light on other opaque
    // body materials without changing shared shaders, material instances or layers.
    // The scene lifetime scope owns disposal and clears the active reference.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public sealed class ActorRimRenderer : ScriptableRenderPass, IInitializable, IDisposable
    {
        private static ActorRimRenderer current;
        private readonly List<SkinnedMeshRenderer> bodies = new();
        private readonly List<Material> slots = new();
        private Material rim;
        private Shader characterShader;
        private Shader sketchShader;

        public void Initialize()
        {
            if (Application.isBatchMode) return;
            var shader = Resources.Load<Shader>("Shaders/ActorRim");
            if (!shader) return;
            rim = CoreUtils.CreateEngineMaterial(shader);
            characterShader = Shader.Find("Toony Colors Pro 2/User/Character Shader");
            sketchShader = Shader.Find("Toony Colors Pro 2/User/Sketch Shader");
            renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
            current = this;
            // Includes the scene's timeline soldiers and unspawned humanoid extras.
            foreach (var skin in Object.FindObjectsByType<SkinnedMeshRenderer>(
                         FindObjectsInactive.Include))
            {
                var animator = skin.GetComponentInParent<Animator>(true);
                if ((animator && animator.isHuman) || skin.GetComponentInParent<MutantEnemy>(true) ||
                    skin.GetComponentInParent<SuspectCharacter>(true) ||
                    skin.GetComponentInParent<Enemies.WildernessMonster>(true))
                    Add(skin, animator);
            }
            RenderPipelineManager.beginCameraRendering += Enqueue;
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= Enqueue;
            if (current == this) current = null;
            CoreUtils.Destroy(rim);
            bodies.Clear();
        }

        public static void Register(Component actor)
        {
            if (current == null || !actor) return;
            foreach (var skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                current.Add(skin, skin.GetComponentInParent<Animator>(true));
        }

        private void Add(SkinnedMeshRenderer skin, Animator animator)
        {
            if (!skin.sharedMesh || bodies.Contains(skin)) return;
            if (animator && animator.isHuman)
            {
                // Held equipment has its own bones or hangs from a hand.
                var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                if (!skin.rootBone || !hips || !skin.rootBone.IsChildOf(hips) ||
                    skin.transform.IsChildOf(hips)) return;
            }
            bodies.Add(skin);
        }

        private void Enqueue(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType != CameraType.Game || !camera.CompareTag("MainCamera") ||
                !camera.TryGetComponent(out UniversalAdditionalCameraData data)) return;
            data.scriptableRenderer?.EnqueuePass(this);
        }

        private sealed class Draws
        {
            public readonly List<(SkinnedMeshRenderer skin, int index, int pass)> Parts = new();
            public Material Rim;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            int mask = frameData.Get<UniversalCameraData>().camera.cullingMask;
            using var builder = graph.AddRasterRenderPass<Draws>("Actor rim light", out var draws);
            draws.Parts.Clear();
            draws.Rim = rim;
            for (int i = bodies.Count - 1; i >= 0; --i)
            {
                var skin = bodies[i];
                if (!skin) { bodies.RemoveAt(i); continue; }
                if (!skin.enabled || !skin.isVisible || skin.forceRenderingOff ||
                    !skin.gameObject.activeInHierarchy || !skin.sharedMesh ||
                    (mask & (1 << skin.gameObject.layer)) == 0 ||
                    skin.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue;
                skin.GetSharedMaterials(slots);
                int count = Mathf.Min(slots.Count, skin.sharedMesh.subMeshCount);
                for (int j = 0; j < count; j++)
                {
                    var mat = slots[j];
                    if (!mat || mat.renderQueue > (int)RenderQueue.GeometryLast ||
                        mat.shader == characterShader) continue;
                    draws.Parts.Add((skin, j, mat.shader == sketchShader ? 1 : 0));
                }
            }
            builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
            builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderFunc(static (Draws data, RasterGraphContext ctx) =>
            {
                foreach (var part in data.Parts)
                    ctx.cmd.DrawRenderer(part.skin, data.Rim, part.index, part.pass);
            });
        }
    }
}
