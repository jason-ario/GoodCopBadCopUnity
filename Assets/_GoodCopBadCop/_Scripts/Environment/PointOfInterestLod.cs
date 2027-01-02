using System.Collections.Generic;
using UnityEngine;
using GogoGaga.OptimizedRopesAndCables;
using VolumetricLights;

namespace GoodCopBadCop.Rendering
{
    /// <summary>
    /// Local-only, distance-based render culling for a place of interest (booth, power station,
    /// radio station, ...). Put it on the location's root; it captures every MeshRenderer /
    /// SkinnedMeshRenderer underneath at Start and, against the local view camera
    /// (<see cref="Camera.main"/>), applies three tiers:
    ///
    ///   - Whole-location tier: past <see cref="_wholeCullDistance"/> from the location's overall
    ///     bounds (captured at Start), every managed renderer stops rendering, large silhouettes
    ///     included. Renderers whose own live bounds are still within that distance (carried
    ///     props) keep rendering.
    ///   - Detail tier: renderers smaller than <see cref="_smallPropSize"/> stop rendering past
    ///     <see cref="_detailCullDistance"/>.
    ///   - Fog tier: everything smaller than <see cref="_silhouetteSize"/> stops rendering once it
    ///     is fully hidden by the current RenderSettings fog (distance derived live from fog mode
    ///     and density, so weather presets and BunkerFogZone are respected). Large pieces stay so
    ///     silhouettes against the skybox don't pop. With fog off this tier does nothing.
    ///
    /// Mesh culling uses live bounds, including for carried props. Runtime mesh creators
    /// can call RegisterRenderer. At whole-location distance also suspend local display
    /// cameras, decorative cables, volumetrics and ambient particles. Never deactivate
    /// gameplay objects, lights, colliders or network behaviours.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PointOfInterestLod : MonoBehaviour
    {
        /// <summary>Fog transmittance below which geometry is indistinguishable from fog colour.</summary>
        private const float FogInvisibleTransmittance = 0.002f;

        /// <summary>Camera jump (m) that forces an immediate re-evaluation (respawn, spectate, cutscene cut).</summary>
        private const float TeleportDistance = 10f;

        /// <summary>Global kill switch (debug / A-B comparisons). Restores everything when false.</summary>
        public static bool GloballyEnabled { get; set; } = true;

        [Header("Whole-location tier")]
        [Tooltip("When the camera is farther than this (m) from the location's overall bounds, every managed renderer stops rendering, silhouettes included. 0 disables.")]
        [SerializeField] private float _wholeCullDistance = 120f;

        [Tooltip("The location must come this much closer (m) than Whole Cull Distance before it shows again, so it doesn't flicker at the boundary.")]
        [SerializeField] private float _wholeCullHysteresis = 5f;

        [Header("Detail tier")]
        [Tooltip("Renderers whose world-bounds diagonal (m) is below this count as small props.")]
        [SerializeField] private float _smallPropSize = 1.5f;

        [Tooltip("Small props farther than this (m, camera to bounds surface) stop rendering.")]
        [SerializeField] private float _detailCullDistance = 45f;

        [Header("Fog tier")]
        [Tooltip("Cull everything below Silhouette Size once it is completely hidden by fog.")]
        [SerializeField] private bool _useFogCulling = true;

        [Tooltip("Renderers with a bounds diagonal (m) at least this large are never fog-culled, so skyline silhouettes stay.")]
        [SerializeField] private float _silhouetteSize = 8f;

        [Tooltip("Extra metres added on top of the fog-derived fully-hidden distance.")]
        [SerializeField] private float _fogDistanceMargin = 15f;

        [Tooltip("The fog tier never culls closer than this (m), whatever the fog density.")]
        [SerializeField] private float _minFogCullDistance = 60f;

        [Tooltip("Suspend decorative effects and X-ray feeds while this location is distant.")]
        [SerializeField] private bool _cullPresentation = true;

        [Header("Exclusions")]
        [Tooltip("Renderers under these transforms are never culled (e.g. landmarks that must stay visible).")]
        [SerializeField] private Transform[] _neverCull = new Transform[0];

        [Header("Update")]
        [Tooltip("Seconds between evaluations. A camera jump larger than 10 m re-evaluates immediately.")]
        [SerializeField] private float _evaluateInterval = 0.2f;

        private readonly List<Renderer> _renderers = new List<Renderer>();
        private readonly List<bool> _culledByUs = new List<bool>();
        private readonly List<int> _mobile = new List<int>();
        private readonly List<Behaviour> _effects = new List<Behaviour>();
        private readonly List<Behaviour> _suspended = new List<Behaviour>();
        private readonly List<LineRenderer> _lines = new List<LineRenderer>();
        private readonly List<LineRenderer> _hiddenLines = new List<LineRenderer>();
        private readonly List<ParticleSystem> _ambient = new List<ParticleSystem>();
        private readonly HashSet<ParticleSystem> _paused = new HashSet<ParticleSystem>();
        private readonly HashSet<ParticleSystemRenderer> _hiddenParticles = new HashSet<ParticleSystemRenderer>();
        private bool _presentationSuspended;
        private float _nextEvaluateTime;
        private Vector3 _lastCameraPosition;
        private bool _wasGloballyEnabled = true;
        private Bounds _locationBounds;
        private bool _hasLocationBounds;

        /// <summary>True while the whole location is culled by distance (debug/profiling).</summary>
        public bool IsWholeLocationCulled { get; private set; }

        /// <summary>Number of managed renderers currently culled by this component (debug/profiling).</summary>
        public int CulledCount { get; private set; }

        /// <summary>Number of renderers managed by this component.</summary>
        public int ManagedCount => _renderers.Count;

        private void Start()
        {
            CollectRenderers();
            // Stagger locations so they don't all evaluate on the same frame.
            _nextEvaluateTime = Time.unscaledTime + Random.Range(0f, _evaluateInterval);
        }

        private void OnDisable()
        {
            RestoreAll();
        }

        private void LateUpdate()
        {
            if (!GloballyEnabled)
            {
                if (_wasGloballyEnabled)
                {
                    RestoreAll();
                    _wasGloballyEnabled = false;
                }
                return;
            }
            _wasGloballyEnabled = true;

            Camera cam = Camera.main;
            if (cam == null)
            {
                return;
            }

            Vector3 camPos = cam.transform.position;
            bool teleported = (camPos - _lastCameraPosition).sqrMagnitude > TeleportDistance * TeleportDistance;
            if (!teleported && Time.unscaledTime < _nextEvaluateTime)
            {
                return;
            }

            _nextEvaluateTime = Time.unscaledTime + _evaluateInterval;
            _lastCameraPosition = camPos;
            Evaluate(camPos);
        }

        private void CollectRenderers()
        {
            _renderers.Clear();
            _culledByUs.Clear();
            _mobile.Clear();

            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            {
                if (Excluded(r.transform)) continue;
                if (r is MeshRenderer || r is SkinnedMeshRenderer)
                {
                    // PickableObject requires a Rigidbody. Keep following carried items,
                    // actors and physics props even while the fixed scenery sleeps.
                    if (r is SkinnedMeshRenderer || r.GetComponentInParent<Rigidbody>(true))
                        _mobile.Add(_renderers.Count);
                    TrackMesh(r);
                    // Only authored meshes define the static footprint.
                    if (_hasLocationBounds) _locationBounds.Encapsulate(r.bounds);
                    else { _locationBounds = r.bounds; _hasLocationBounds = true; }
                }
            }

            foreach (var feed in GetComponentsInChildren<XRayCamera>(true))
            {
                if (Excluded(feed.transform)) continue;
                _effects.Add(feed);
                _effects.Add(feed.GetComponent<Camera>());
            }
            foreach (var rope in GetComponentsInChildren<Rope>(true))
            {
                if (Excluded(rope.transform)) continue;
                _effects.Add(rope);
                if (rope.TryGetComponent(out RopeWindEffect wind)) _effects.Add(wind);
                _lines.Add(rope.GetComponent<LineRenderer>());
            }
            foreach (var volume in GetComponentsInChildren<VolumetricLight>(true))
                if (!Excluded(volume.transform)) _effects.Add(volume);

            foreach (var ps in GetComponentsInChildren<ParticleSystem>(true))
                if (ps.main.loop && ps.main.playOnAwake && !Excluded(ps.transform))
                    _ambient.Add(ps);
        }

        private bool Excluded(Transform child)
        {
            foreach (var root in _neverCull)
                if (root && child.IsChildOf(root)) return true;
            return false;
        }

        public void RegisterRenderer(MeshRenderer mesh)
        {
            if (!mesh || Excluded(mesh.transform) || _renderers.Contains(mesh)) return;
            _mobile.Add(_renderers.Count);
            TrackMesh(mesh);
            RequestRefresh();
        }

        // Coalesce changes to previously inactive scenery into one pass before rendering.
        public void RequestRefresh() => _nextEvaluateTime = 0f;

        private void TrackMesh(Renderer mesh)
        {
            _renderers.Add(mesh);
            _culledByUs.Add(false);
        }

        private void SetPresentationSuspended(bool suspend)
        {
            if (_presentationSuspended == suspend) return;
            _presentationSuspended = suspend;
            if (suspend)
            {
                foreach (var effect in _effects)
                {
                    if (!effect || !effect.enabled) continue;
                    _suspended.Add(effect);
                    effect.enabled = false;
                }
                foreach (var line in _lines)
                {
                    if (!line || line.forceRenderingOff) continue;
                    _hiddenLines.Add(line);
                    line.forceRenderingOff = true;
                }
                return;
            }

            foreach (var effect in _suspended)
                if (effect) effect.enabled = true;
            _suspended.Clear();
            foreach (var line in _hiddenLines)
                if (line) line.forceRenderingOff = false;
            _hiddenLines.Clear();
            foreach (var renderer in _hiddenParticles)
                if (renderer) renderer.forceRenderingOff = false;
            _hiddenParticles.Clear();
            foreach (var ps in _paused)
                if (ps && ps.isPaused && ps.gameObject.activeInHierarchy) ps.Play(false);
            _paused.Clear();
        }

        private void UpdateAmbient(Vector3 cameraPosition, float distanceSquared)
        {
            // An item may leave or return to the location without a POI transition.
            foreach (var ps in _ambient)
            {
                if (!ps || !ps.gameObject.activeInHierarchy) continue;
                var renderer = ps.GetComponent<ParticleSystemRenderer>();
                if ((ps.transform.position - cameraPosition).sqrMagnitude > distanceSquared)
                {
                    if (!ps.isPlaying) continue;
                    ps.Pause(false);
                    _paused.Add(ps);
                    if (renderer && !renderer.forceRenderingOff)
                    {
                        renderer.forceRenderingOff = true;
                        _hiddenParticles.Add(renderer);
                    }
                }
                else
                {
                    if (renderer && _hiddenParticles.Remove(renderer)) renderer.forceRenderingOff = false;
                    if (_paused.Remove(ps) && ps.isPaused) ps.Play(false);
                }
            }
        }

        private bool EvaluateWholeLocation(Vector3 camPos)
        {
            if (_wholeCullDistance <= 0f || !_hasLocationBounds)
            {
                IsWholeLocationCulled = false;
                return false;
            }

            float threshold = IsWholeLocationCulled
                ? Mathf.Max(0f, _wholeCullDistance - _wholeCullHysteresis)
                : _wholeCullDistance;
            IsWholeLocationCulled = _locationBounds.SqrDistance(camPos) > threshold * threshold;
            return IsWholeLocationCulled;
        }

        private void Evaluate(Vector3 camPos)
        {
            float detailSqr = _detailCullDistance * _detailCullDistance;
            float fogDistance = GetFogCullDistance();
            bool fogTier = fogDistance > 0f;
            float fogSqr = fogDistance * fogDistance;
            float smallSqr = _smallPropSize * _smallPropSize;
            float silhouetteSqr = _silhouetteSize * _silhouetteSize;
            bool wasCulled = IsWholeLocationCulled;
            bool wholeCulled = EvaluateWholeLocation(camPos);
            float wholeSqr = _wholeCullDistance * _wholeCullDistance;

            // The first far pass hides all fixed geometry, including inactive
            // children that might be enabled by an event while we're away.
            bool mobileOnly = wasCulled && wholeCulled;
            int count = mobileOnly ? _mobile.Count : _renderers.Count;
            int culled = mobileOnly ? CulledCount : 0;
            int nextMobile = 0;
            for (int j = 0; j < count; j++)
            {
                int i = mobileOnly ? _mobile[j] : j;
                bool mobile = mobileOnly || (nextMobile < _mobile.Count && _mobile[nextMobile] == i);
                if (mobile) nextMobile++;
                Renderer r = _renderers[i];
                if (r == null)
                {
                    if (mobileOnly && _culledByUs[i]) culled--;
                    _culledByUs[i] = false;
                    continue;
                }
                if (mobileOnly && _culledByUs[i]) culled--;

                if (wholeCulled && !mobile)
                {
                    if (!_culledByUs[i]) r.forceRenderingOff = true;
                    _culledByUs[i] = true;
                    culled++;
                    continue;
                }

                if (!wholeCulled && !r.gameObject.activeInHierarchy)
                {
                    if (_culledByUs[i]) culled++;
                    continue;
                }

                Bounds b = r.bounds;
                float sizeSqr = b.size.sqrMagnitude;
                float distSqr = b.SqrDistance(camPos);

                // Whole-location cull, except props that were carried near the camera.
                bool cull = (wholeCulled && distSqr > wholeSqr)
                         || (sizeSqr < smallSqr && distSqr > detailSqr)
                         || (fogTier && sizeSqr < silhouetteSqr && distSqr > fogSqr);

                if (cull != _culledByUs[i])
                {
                    r.forceRenderingOff = cull;
                    _culledByUs[i] = cull;
                }

                if (cull) culled++;
            }

            CulledCount = culled;
            SetPresentationSuspended(wholeCulled && _cullPresentation);
            if (_presentationSuspended) UpdateAmbient(camPos, wholeSqr);
        }

        /// <summary>
        /// Distance (m) past which the current RenderSettings fog fully hides geometry, plus margin.
        /// Returns 0 (fog tier disabled) when fog culling or Unity fog is off.
        /// </summary>
        private float GetFogCullDistance()
        {
            if (!_useFogCulling || !RenderSettings.fog)
            {
                return 0f;
            }

            float hidden;
            switch (RenderSettings.fogMode)
            {
                case FogMode.Linear:
                    hidden = RenderSettings.fogEndDistance;
                    break;
                case FogMode.Exponential:
                    if (RenderSettings.fogDensity <= 0f) return 0f;
                    hidden = -Mathf.Log(FogInvisibleTransmittance) / RenderSettings.fogDensity;
                    break;
                default: // ExponentialSquared
                    if (RenderSettings.fogDensity <= 0f) return 0f;
                    hidden = Mathf.Sqrt(-Mathf.Log(FogInvisibleTransmittance)) / RenderSettings.fogDensity;
                    break;
            }

            return Mathf.Max(hidden + _fogDistanceMargin, _minFogCullDistance);
        }

        private void RestoreAll()
        {
            for (int i = 0; i < _renderers.Count; i++)
            {
                if (!_culledByUs[i]) continue;
                if (_renderers[i] != null) _renderers[i].forceRenderingOff = false;
                _culledByUs[i] = false;
            }
            SetPresentationSuspended(false);
            CulledCount = 0;
            IsWholeLocationCulled = false;
        }
    }
}
