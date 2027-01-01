using System.Collections.Generic;
using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    /// <summary>
    /// Compound water shape built from child <see cref="WaterVolumeBox"/> pieces:
    /// a point is inside when it is in any Water box and in no Void box.
    /// Put this on the water group root; assign it to <see cref="UnderwaterZone"/> and
    /// RadiationHotspot so they use the compound shape instead of a single collider.
    /// Pieces are re-collected automatically when they are enabled/disabled or changed.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WaterVolume : MonoBehaviour
    {
        private readonly List<WaterVolumeBox> _water = new List<WaterVolumeBox>();
        private readonly List<WaterVolumeBox> _voids = new List<WaterVolumeBox>();
        private bool _dirty = true;

        private void Start()
        {
            var mist = Resources.Load<WaterMist>("Water mist");
            if (!mist) return;
            foreach (var surface in GetComponentsInChildren<MeshRenderer>())
            {
                if (!surface.sharedMaterial || surface.sharedMaterial.shader.name != "GoodCopBadCop/ToxicSludgeWater")
                    continue;
                Instantiate(mist, transform).Bind(this, surface);
            }
        }

        public void MarkDirty() => _dirty = true;

        private void EnsureCollected()
        {
            if (!_dirty) return;
            _dirty = false;
            _water.Clear();
            _voids.Clear();
            foreach (WaterVolumeBox box in GetComponentsInChildren<WaterVolumeBox>(false))
            {
                if (!box.isActiveAndEnabled) continue;
                (box.Mode == WaterVolumeBox.BoxMode.Water ? _water : _voids).Add(box);
            }
        }

        /// <summary>True when the world point is inside the compound water volume.</summary>
        public bool Contains(Vector3 worldPoint) => TryGetWaterBox(worldPoint, out _);

        /// <summary>
        /// Returns the Water box containing the point, or false if the point is outside every Water box
        /// or inside any Void box.
        /// </summary>
        public bool TryGetWaterBox(Vector3 worldPoint, out WaterVolumeBox waterBox)
        {
            EnsureCollected();
            waterBox = null;

            for (int i = 0; i < _voids.Count; i++)
            {
                if (_voids[i] != null && _voids[i].Contains(worldPoint)) return false;
            }

            for (int i = 0; i < _water.Count; i++)
            {
                if (_water[i] != null && _water[i].Contains(worldPoint))
                {
                    waterBox = _water[i];
                    return true;
                }
            }
            return false;
        }

        /// <summary>Surface height for a splash at this point (top of the containing Water box).</summary>
        public float GetSurfaceY(Vector3 worldPoint, float fallback)
        {
            if (TryGetWaterBox(worldPoint, out WaterVolumeBox box)) return box.TopY;

            // Just left the water: use the highest Water box under/over this XZ column.
            EnsureCollected();
            float best = float.NegativeInfinity;
            for (int i = 0; i < _water.Count; i++)
            {
                WaterVolumeBox w = _water[i];
                if (w == null) continue;
                Vector3 p = w.transform.InverseTransformPoint(worldPoint);
                if (Mathf.Abs(p.x) <= 0.5f && Mathf.Abs(p.z) <= 0.5f)
                    best = Mathf.Max(best, w.TopY);
            }
            return float.IsNegativeInfinity(best) ? fallback : best;
        }

        private void OnTransformChildrenChanged() => _dirty = true;
    }
}
