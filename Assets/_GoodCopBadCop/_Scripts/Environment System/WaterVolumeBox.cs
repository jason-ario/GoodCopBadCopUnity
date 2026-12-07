using System.Collections.Generic;
using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    /// <summary>
    /// One box piece of a compound <see cref="WaterVolume"/>. The box is the unit cube of this transform
    /// (centre at the pivot, size = scale), so resize it by scaling the GameObject.
    /// Water boxes add swimmable volume; Void boxes subtract it and cut holes in any
    /// ToxicSludgeWater surface they cross (up to <see cref="MaxShaderVoids"/> active voids).
    /// Rotation is supported (oriented box test).
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class WaterVolumeBox : MonoBehaviour
    {
        public enum BoxMode { Water, Void }

        public const int MaxShaderVoids = 16;

        [Tooltip("Water adds volume, Void subtracts volume and cuts the water surface.")]
        [SerializeField] private BoxMode mode = BoxMode.Water;

        public BoxMode Mode => mode;

        private static readonly List<WaterVolumeBox> ActiveVoids = new List<WaterVolumeBox>();
        private static readonly Matrix4x4[] VoidMatrices = new Matrix4x4[MaxShaderVoids];
        private static readonly int VoidCountId = Shader.PropertyToID("_WaterVoidCount");
        private static readonly int VoidMatricesId = Shader.PropertyToID("_WaterVoidWorldToLocal");
        private static int _lastPushFrame = -1;

        /// <summary>True when the world point is inside this box.</summary>
        public bool Contains(Vector3 worldPoint)
        {
            Vector3 p = transform.InverseTransformPoint(worldPoint);
            return Mathf.Abs(p.x) <= 0.5f && Mathf.Abs(p.y) <= 0.5f && Mathf.Abs(p.z) <= 0.5f;
        }

        /// <summary>World height of the box's top face centre (water surface for unrotated boxes).</summary>
        public float TopY => transform.TransformPoint(new Vector3(0f, 0.5f, 0f)).y;

        private void OnEnable()
        {
            if (mode == BoxMode.Void && !ActiveVoids.Contains(this))
                ActiveVoids.Add(this);
            GetComponentInParent<WaterVolume>(true)?.MarkDirty();
            PushVoidsToShaders();
        }

        private void OnDisable()
        {
            ActiveVoids.Remove(this);
            GetComponentInParent<WaterVolume>(true)?.MarkDirty();
            PushVoidsToShaders(force: true);
        }

        private void OnValidate()
        {
            ActiveVoids.Remove(this);
            if (isActiveAndEnabled && mode == BoxMode.Void)
                ActiveVoids.Add(this);
            GetComponentInParent<WaterVolume>(true)?.MarkDirty();
            PushVoidsToShaders(force: true);
        }

        private void LateUpdate()
        {
            // Voids may be moved at runtime or in the editor; re-upload once per frame.
            if (mode == BoxMode.Void)
                PushVoidsToShaders();
        }

        private static void PushVoidsToShaders(bool force = false)
        {
            if (!force && _lastPushFrame == Time.frameCount) return;
            _lastPushFrame = Time.frameCount;

            int count = 0;
            for (int i = ActiveVoids.Count - 1; i >= 0; i--)
            {
                if (ActiveVoids[i] == null) ActiveVoids.RemoveAt(i);
            }
            for (int i = 0; i < ActiveVoids.Count && count < MaxShaderVoids; i++)
                VoidMatrices[count++] = ActiveVoids[i].transform.worldToLocalMatrix;
            for (int i = count; i < MaxShaderVoids; i++)
                VoidMatrices[i] = Matrix4x4.zero;

            Shader.SetGlobalFloat(VoidCountId, count);
            Shader.SetGlobalMatrixArray(VoidMatricesId, VoidMatrices);

            if (ActiveVoids.Count > MaxShaderVoids)
                Debug.LogWarning($"[WaterVolumeBox] {ActiveVoids.Count} active voids; only {MaxShaderVoids} cut the water surface.");
        }

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Color c = mode == BoxMode.Water ? new Color(0f, 0.5f, 1f, 1f) : new Color(1f, 0.25f, 0.1f, 1f);
            Gizmos.color = new Color(c.r, c.g, c.b, 0.6f);
            Gizmos.DrawWireCube(Vector3.zero, Vector3.one);
            Gizmos.matrix = Matrix4x4.identity;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = mode == BoxMode.Water ? new Color(0f, 0.5f, 1f, 0.15f) : new Color(1f, 0.25f, 0.1f, 0.2f);
            Gizmos.DrawCube(Vector3.zero, Vector3.one);
            Gizmos.matrix = Matrix4x4.identity;
        }
#endif
    }
}
