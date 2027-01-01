using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    [RequireComponent(typeof(ParticleSystem))]
    public sealed class WaterMist : MonoBehaviour
    {
        private WaterVolume _volume;
        private MeshRenderer _surface;
        private ParticleSystem _steam;
        private float _next;
        private int _row;
        private readonly System.Random _random = new(417);

        public void Bind(WaterVolume volume, MeshRenderer surface)
        {
            _volume = volume;
            _surface = surface;
            _properties = new MaterialPropertyBlock();
            _steam = GetComponent<ParticleSystem>();
            var billboards = GetComponent<ParticleSystemRenderer>();
            billboards.renderMode = ParticleSystemRenderMode.Billboard;
            billboards.alignment = ParticleSystemRenderSpace.View;
            billboards.maxParticleSize = 1.6f;
            _steam.Play();
        }

        private float Roll() => (float)_random.NextDouble();

        private void Update()
        {
            if (!_surface || !_volume || Time.time < _next) return;
            _next = Time.time + .2f;
            var cameraView = Camera.main;
            if (!cameraView) return;
            var bounds = _surface.bounds;
            if (!Mathf.Approximately(_surfaceY, bounds.center.y))
            {
                _surfaceY = bounds.center.y;
                _properties.SetFloat("_SurfaceY", _surfaceY);
                GetComponent<ParticleSystemRenderer>().SetPropertyBlock(_properties);
            }
            var viewer = cameraView.transform.position;
            if (!_surface.enabled || !_surface.gameObject.activeInHierarchy || viewer.y < bounds.center.y)
            {
                if (_steam.particleCount > 0) _steam.Clear();
                return;
            }

            // Visit one strip per tick. Each patch renews about once every five seconds.
            const float spacing = 4f;
            int originX = Mathf.RoundToInt(viewer.x / spacing);
            int originZ = Mathf.RoundToInt(viewer.z / spacing);
            int row = _row++ % 25 - 12;
            var terrain = Terrain.activeTerrain;
            for (int x = -12; x <= 12; x++)
            {
                if (x * x + row * row > 144) continue;
                var p = new Vector3((originX + x + Roll() - .5f) * spacing, bounds.center.y,
                    (originZ + row + Roll() - .5f) * spacing);
                // The visible water plane can sit above the immersion trigger.
                if (!bounds.Contains(p)) continue;
                var probe = new Vector3(p.x, _volume.GetSurfaceY(p, p.y) - .03f, p.z);
                if (!_volume.Contains(probe)) continue;
                if (terrain && terrain.SampleHeight(p) + terrain.transform.position.y > p.y - .12f) continue;

                bool plume = Roll() < .32f;
                float width = plume ? 2.2f + Roll() * 1.9f : 5f + Roll() * 4f;
                _steam.Emit(new ParticleSystem.EmitParams
                {
                    position = p + Vector3.up * .45f,
                    velocity = new Vector3(.16f + .23f * Roll(), plume ? .294f : .09f, .13f * Roll()),
                    startSize3D = new Vector3(width * 1.53f, plume ? 6.655f : 4.275f, 1),
                    startLifetime = 6f + Roll() * 3f,
                    startColor = new Color(.81f, .87f, .78f, plume ? .29f : .22f)
                }, 1);
            }
        }
        private float _surfaceY = float.NaN;
        private MaterialPropertyBlock _properties;
    }
}
