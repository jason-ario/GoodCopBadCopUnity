using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoodCopBadCop.EnvironmentSystem
{
    /// <summary>
    /// Applies a URP Volume effect when the player camera is inside this zone's BoxCollider bounds.
    /// Broadcasts <see cref="OnUnderwaterStateChanged"/> so other systems (movement, ragdoll) can react.
    /// Also applies an <see cref="AudioLowPassFilter"/> to the scene AudioListener for muffled audio.
    /// </summary>
    [RequireComponent(typeof(Volume))]
    [RequireComponent(typeof(BoxCollider))]
    public sealed class UnderwaterZone : MonoBehaviour
    {
        [Header("Visuals")]
        [Tooltip("Speed at which the Volume weight transitions when entering or exiting the zone.")]
        [SerializeField] private float transitionSpeed = 2f;

        [Tooltip("The camera to track. Falls back to Camera.main if not assigned.")]
        [SerializeField] private Camera targetCamera;

        [Tooltip("Optional compound shape (Water/Void boxes). When set it replaces this object's BoxCollider " +
                 "for the inside test, and the Volume is made global with its weight driven by this zone.")]
        [SerializeField] private WaterVolume waterVolume;

        [Header("Splash")]
        [Tooltip("Particle prefab to spawn at the water surface when the player enters or exits the zone.")]
        [SerializeField] private ParticleSystem splashEffectPrefab;
        [Tooltip("Audio clip to play at the water surface on entry and exit.")]
        [SerializeField] private AudioClip splashSoundClip;
        [Tooltip("Volume of the splash sound.")]
        [SerializeField] [Range(0f, 1f)] private float splashVolume = 1f;

        [Header("Audio")]
        [Tooltip("Normal (dry) AudioLowPassFilter cutoff in Hz. 22000 = full range.")]
        [SerializeField] private float normalCutoffHz = 22000f;
        [Tooltip("Underwater AudioLowPassFilter cutoff in Hz. Lower = more muffled.")]
        [SerializeField] private float underwaterCutoffHz = 800f;
        [Tooltip("Speed at which the audio filter cutoff transitions.")]
        [SerializeField] private float audioTransitionSpeed = 3f;

        /// <summary>Fired whenever the camera crosses into or out of the underwater zone.</summary>
        public static event Action<bool> OnUnderwaterStateChanged;

        /// <summary>
        /// Fired whenever the player's root body crosses into or out of the underwater zone.
        /// Used by movement and ragdoll systems so physics reacts to body position, not camera position.
        /// </summary>
        public static event Action<bool> OnPlayerBodyUnderwaterStateChanged;

        private static Transform _playerBodyTransform;
        private static Camera _playerCamera;

        /// <summary>
        /// Register the local player's root transform (and its own camera) so all zones track
        /// body and head position independently.
        /// Call from <c>PlayerMovementController.OnNetworkSpawn</c> for the local player only.
        /// </summary>
        public static void RegisterPlayerBody(Transform t, Camera playerCamera = null)
        {
            _playerBodyTransform = t;
            if (playerCamera != null)
                _playerCamera = playerCamera;
        }

        /// <summary>Unregister the body transform (and its camera) on despawn.</summary>
        public static void UnregisterPlayerBody(Transform t)
        {
            if (_playerBodyTransform != t) return;
            _playerBodyTransform = null;
            _playerCamera = null;
        }

        private Volume _volume;
        private BoxCollider _collider;
        private AudioLowPassFilter _lowPassFilter;
        private AudioListener _listener;
        private float _listenerSearchTimer;
        private const float ListenerSearchInterval = 0.25f;
        private bool _isUnderwater;
        private bool _isPlayerBodyUnderwater;

        private void Awake()
        {
            _volume = GetComponent<Volume>();
            _collider = GetComponent<BoxCollider>();
            // A compound shape can't be expressed by the Volume's own colliders, so the Volume goes
            // global and this zone's weight (0 outside, 1 inside) alone decides where it applies.
            _volume.isGlobal = waterVolume != null;
            _volume.weight = 0f;
        }

        private bool IsInside(Vector3 worldPoint) =>
            waterVolume != null ? waterVolume.Contains(worldPoint) : _collider.bounds.Contains(worldPoint);

        private void Start()
        {
            RefreshAudioFilterTarget();
        }

        /// <summary>
        /// Picks the camera to test against this frame. Never caches a camera that has since been
        /// deactivated: the scene-placed Player's camera is Camera.main at scene load but is disabled
        /// once the real (prefab-spawned) local player takes over, and a disabled camera is not null.
        /// Order: inspector override (if live) → registered local player camera (if live) → Camera.main.
        /// </summary>
        private Camera ResolveCamera()
        {
            if (targetCamera != null && targetCamera.isActiveAndEnabled)
                return targetCamera;

            if (_playerCamera != null && _playerCamera.isActiveAndEnabled)
                return _playerCamera;

            return Camera.main;
        }

        private void Update()
        {
            Camera cam = ResolveCamera();
            if (cam == null)
                return;

            bool inside = IsInside(cam.transform.position);

            // Transition volume weight
            float targetWeight = inside ? 1f : 0f;
            _volume.weight = Mathf.MoveTowards(_volume.weight, targetWeight, transitionSpeed * Time.deltaTime);

            // Broadcast camera state change (drives visuals + audio)
            if (inside != _isUnderwater)
            {
                _isUnderwater = inside;
                OnUnderwaterStateChanged?.Invoke(_isUnderwater);
            }

            // Broadcast body state change (drives movement + ragdoll)
            if (_playerBodyTransform != null)
            {
                bool bodyInside = IsInside(_playerBodyTransform.position);
                if (bodyInside != _isPlayerBodyUnderwater)
                {
                    _isPlayerBodyUnderwater = bodyInside;
                    OnPlayerBodyUnderwaterStateChanged?.Invoke(_isPlayerBodyUnderwater);
                    SpawnSplash(_playerBodyTransform.position);
                }
            }

            // Transition audio filter (re-targets if the live listener moved, e.g. spectate/revive)
            RefreshAudioFilterTarget();

            if (_lowPassFilter != null)
            {
                float targetCutoff = _isUnderwater ? underwaterCutoffHz : normalCutoffHz;
                float step = (normalCutoffHz - underwaterCutoffHz) * audioTransitionSpeed * Time.deltaTime;
                _lowPassFilter.cutoffFrequency = Mathf.MoveTowards(_lowPassFilter.cutoffFrequency, targetCutoff, step);
            }
        }

        private void OnDestroy()
        {
            if (_isUnderwater)
            {
                _isUnderwater = false;
                OnUnderwaterStateChanged?.Invoke(false);
            }

            if (_isPlayerBodyUnderwater)
            {
                _isPlayerBodyUnderwater = false;
                OnPlayerBodyUnderwaterStateChanged?.Invoke(false);
            }

            if (_lowPassFilter != null)
                Destroy(_lowPassFilter);
        }

        private void SpawnSplash(Vector3 bodyPosition)
        {
            float surfaceY = waterVolume != null
                ? waterVolume.GetSurfaceY(bodyPosition, _collider.bounds.max.y)
                : _collider.bounds.max.y;
            Vector3 splashPos = new Vector3(bodyPosition.x, surfaceY, bodyPosition.z);

            if (splashEffectPrefab != null)
            {
                ParticleSystem ps = Instantiate(splashEffectPrefab, splashPos, Quaternion.identity);
                float autoDestroyDelay = ps.main.duration + ps.main.startLifetime.constantMax;
                Destroy(ps.gameObject, autoDestroyDelay);
            }

            if (splashSoundClip != null)
                AudioSource.PlayClipAtPoint(splashSoundClip, splashPos, splashVolume);
        }

        /// <summary>
        /// Keeps the low-pass filter on whichever AudioListener is currently live. The live
        /// listener moves at runtime: to the spectated teammate's camera while dead
        /// (SpectateManager), back to the local player on revive, or to the dev spectator rig.
        /// Only searches again once the cached listener stops being active and enabled, and at most
        /// every <see cref="ListenerSearchInterval"/> seconds. The current cutoff is carried over
        /// so a handoff doesn't pop.
        /// </summary>
        private void RefreshAudioFilterTarget()
        {
            if (_listener != null && _listener.isActiveAndEnabled && _lowPassFilter != null)
                return;

            _listenerSearchTimer -= Time.unscaledDeltaTime;
            if (_listenerSearchTimer > 0f) return;
            _listenerSearchTimer = ListenerSearchInterval;

            AudioListener live = FindLiveAudioListener();
            if (live == null) return;

            float cutoff = _lowPassFilter != null
                ? _lowPassFilter.cutoffFrequency
                : (_isUnderwater ? underwaterCutoffHz : normalCutoffHz);

            // Leave the previous (now inactive) listener dry in case it becomes live again later.
            if (_lowPassFilter != null && _lowPassFilter.gameObject != live.gameObject)
                _lowPassFilter.cutoffFrequency = normalCutoffHz;

            _listener = live;
            _lowPassFilter = live.GetComponent<AudioLowPassFilter>();
            if (_lowPassFilter == null)
                _lowPassFilter = live.gameObject.AddComponent<AudioLowPassFilter>();

            _lowPassFilter.cutoffFrequency = cutoff;
        }

        private static AudioListener FindLiveAudioListener()
        {
            foreach (var listener in FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
            {
                if (listener.isActiveAndEnabled)
                    return listener;
            }
            return null;
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            if (waterVolume != null) return; // the WaterVolumeBox pieces draw their own gizmos
            BoxCollider col = GetComponent<BoxCollider>();
            if (col == null) return;

            Gizmos.color = new Color(0f, 0.5f, 1f, 0.2f);
            Gizmos.matrix = Matrix4x4.TRS(
                transform.TransformPoint(col.center),
                transform.rotation,
                transform.lossyScale
            );
            Gizmos.DrawCube(Vector3.zero, col.size);

            Gizmos.color = new Color(0f, 0.5f, 1f, 0.6f);
            Gizmos.DrawWireCube(Vector3.zero, col.size);
        }
#endif
    }
}
