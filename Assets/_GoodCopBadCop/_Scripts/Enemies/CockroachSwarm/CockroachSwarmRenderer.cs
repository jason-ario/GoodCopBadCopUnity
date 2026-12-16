using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoodCopBadCop.CockroachSwarm
{
    /// <summary>
    /// Draws the whole swarm with one procedural instanced draw (Graphics.RenderMeshPrimitives).
    /// Instance data lives in a structured GraphicsBuffer read by CockroachInstanced.shader.
    /// </summary>
    public sealed class CockroachSwarmRenderer : IDisposable
    {
        private static readonly int InstancesId = Shader.PropertyToID("_RoachInstances");

        private readonly Mesh _mesh;
        private readonly bool _ownsMesh;
        private readonly Material _material;
        private readonly MaterialPropertyBlock _props = new();
        private readonly bool _castShadows;
        private GraphicsBuffer _buffer;

        public CockroachSwarmRenderer(CockroachSwarmConfig config)
        {
            _material = config.material;
            _castShadows = config.castShadows;
            if (config.meshOverride != null)
            {
                _mesh = config.meshOverride;
            }
            else
            {
                _mesh = CockroachMeshBuilder.Build();
                _ownsMesh = true;
            }
        }

        public bool IsValid => _material != null && _mesh != null && SystemInfo.supportsComputeShaders;

        public void Render(NativeArray<RoachInstanceData> instances, int count, Bounds worldBounds)
        {
            if (!IsValid || count <= 0) return;

            EnsureCapacity(count);
            _buffer.SetData(instances, 0, 0, count);
            _props.SetBuffer(InstancesId, _buffer);

            var rp = new RenderParams(_material)
            {
                worldBounds = worldBounds,
                matProps = _props,
                shadowCastingMode = _castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                receiveShadows = true,
                lightProbeUsage = LightProbeUsage.Off,
                layer = 0,
            };
            Graphics.RenderMeshPrimitives(rp, _mesh, 0, count);
        }

        private void EnsureCapacity(int count)
        {
            if (_buffer != null && _buffer.count >= count) return;
            _buffer?.Release();
            int capacity = Mathf.NextPowerOfTwo(Mathf.Max(count, 256));
            _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, RoachInstanceData.Stride);
        }

        public void Dispose()
        {
            _buffer?.Release();
            _buffer = null;
            if (_ownsMesh && _mesh != null) UnityEngine.Object.Destroy(_mesh);
        }
    }
}
