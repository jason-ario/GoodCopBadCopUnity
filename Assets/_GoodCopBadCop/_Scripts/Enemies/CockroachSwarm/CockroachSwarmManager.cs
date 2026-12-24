using System;
using System.Collections.Generic;
using GoodCopBadCop.Effects;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.CockroachSwarm
{
    /// <summary>
    /// Scene entry point for the cockroach swarm (one per scene, on an in-scene NetworkObject).
    ///
    /// NETWORK MODEL
    /// - Spawns are server-authoritative: the server picks a seed and every peer runs an identical
    ///   spawn (<see cref="SpawnClientRpc"/>). Each machine then simulates the swarm locally against the
    ///   replicated player positions; there is no per-roach traffic.
    /// - Kills are client-resolved like every other weapon in the project: the attacker kills roaches
    ///   in its own simulation instantly and reports compact kill shapes (rays / capsules), which every
    ///   other peer applies to its copy. Local sims can drift slightly, so shapes - not roach ids - are sent.
    /// - Bites are resolved by each player against their own simulation and applied through the normal
    ///   <see cref="PlayerHealth.TakeDamage(float,string,Vector3)"/> server route.
    /// Late joiners do not receive roaches that were spawned before they connected.
    ///
    /// Works offline too (not spawned on the network): spawns and kills just stay local.
    /// </summary>
    public class CockroachSwarmManager : NetworkBehaviour
    {
        public static CockroachSwarmManager Instance { get; private set; }

        [SerializeField] private CockroachSwarmConfig _config;

        private CockroachSwarmSimulation _sim;
        private CockroachSwarmRenderer _renderer;
        private int _groundMask;

        private readonly List<PlayerHealth> _players = new();
        private float _nextPlayerRefresh;
        private readonly Vector4[] _targetScratch = new Vector4[CockroachSwarmSimulation.MaxTargets];

        private readonly List<RoachKillShape> _outgoingKills = new();
        private float _nextKillFlush;
        private const float KillFlushInterval = 0.1f;

        // Local player bite / stomp state
        private PlayerMovementController _localMovement;
        private CharacterController _localController;
        private PlayerInstance _localPlayerCached;
        private float _biteTimer;
        private Vector3 _lastFootPosition;
        private bool _hasLastFoot;
        private float _strideAccumulator;
        private float _airTime;
        private bool _wasGrounded = true;
        private int _footSide = 1;

        // Audio
        private AudioSource _skitterSource;
        private float _nextCrunchTime;

        /// <summary>Roaches currently simulated on this machine (alive, emerging or corpses).</summary>
        public int RoachCount => _sim?.Count ?? 0;
        public CockroachSwarmConfig Config => _config;

        public event Action<uint> ObjectiveKills;
        public void SetObjectiveSwarm(Vector3 nest, uint survivors)
        {
            if (_sim == null || _sim.Survivors == survivors) return;
            uint lost = _sim.Survivors & ~survivors;
            if (lost != 0 && IsSpawned && !IsServer)
            {
                // Remote crop kills arrive through the shared mask, not local hit prediction.
                _sim.Complete();
                foreach (var r in _sim.Roaches)
                    if (r.IsAlive && (r.ObjectiveBit & lost) != 0) { PlayCrunch(r.Position); break; }
            }
            _sim.SetObjectiveSwarm(nest, survivors);
        }

        // Lifecycle

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning("[CockroachSwarm] A second CockroachSwarmManager was found; disabling it.", this);
                enabled = false;
                return;
            }
            Instance = this;

            if (_config == null)
            {
                Debug.LogError("[CockroachSwarm] No CockroachSwarmConfig assigned.", this);
                enabled = false;
                return;
            }

            _groundMask = _config.groundMask.value != 0
                ? _config.groundMask.value
                : ~LayerMask.GetMask("Player", "Body", "Arms", "Ignore Raycast", "UI", "Suspect", "IKControls",
                    "Water", "TransparentFX", "Tree", "HiddenUI", "InWorldCam", "XRaySkeleton");

            _sim = new CockroachSwarmSimulation(_config, _groundMask);
            _renderer = new CockroachSwarmRenderer(_config);
            if (!_renderer.IsValid)
                Debug.LogWarning("[CockroachSwarm] Renderer invalid (missing material or no compute support); roaches will simulate but not draw.", this);

            if (_config.skitterLoop != null)
            {
                var go = new GameObject("Cockroach Skitter Audio");
                go.transform.SetParent(transform, false);
                _skitterSource = go.AddComponent<AudioSource>();
                _skitterSource.clip = _config.skitterLoop;
                _skitterSource.loop = true;
                _skitterSource.spatialBlend = 1f;
                _skitterSource.rolloffMode = AudioRolloffMode.Linear;
                _skitterSource.maxDistance = _config.skitterRadius * 1.5f;
                _skitterSource.volume = 0f;
                _skitterSource.playOnAwake = false;
            }
        }

        public override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            _sim?.Dispose();
            _renderer?.Dispose();
            _sim = null;
            _renderer = null;
            base.OnDestroy();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _sim?.Clear();
            _outgoingKills.Clear();
        }

        private void Update()
        {
            if (_sim == null) return;
            if (_sim.Count == 0)
            {
                FlushKills();
                UpdateSkitterAudio(0, default);
                return;
            }

            RefreshPlayers();
            int targetCount = 0;
            for (int i = 0; i < _players.Count && targetCount < _targetScratch.Length; i++)
            {
                PlayerHealth ph = _players[i];
                if (ph == null) continue;
                bool valid = !ph.IsDead;
                if (valid && ph.TryGetComponent(out PlayerInstance pi) && pi.IsProtectedFromHarm) valid = false;
                Vector3 p = ph.transform.position;
                _targetScratch[targetCount++] = new Vector4(p.x, p.y, p.z, valid ? 1f : 0f);
            }
            _sim.SetTargets(new ReadOnlySpan<Vector4>(_targetScratch, 0, targetCount));
            _sim.Schedule(Time.deltaTime, Time.time);
        }

        private void LateUpdate()
        {
            if (_sim == null) return;

            uint before = _sim.Survivors;
            _sim.RemoteClient = IsSpawned && !IsServer;
            int killed = _sim.Complete(out Vector3 killPos);
            if (before != _sim.Survivors) ObjectiveKills?.Invoke(_sim.Survivors);
            if (killed > 0) PlayCrunch(killPos);

            int count = _sim.Count;
            if (count > 0)
            {
                ProcessLocalPlayer(out int nearListener, out Vector3 nearestToListener, out Bounds bounds);
                UpdateSkitterAudio(nearListener, nearestToListener);
                _renderer.Render(_sim.Instances, Mathf.Min(_sim.InstanceCount, _sim.Instances.Length), bounds);
            }

            FlushKills();
        }

        // Public API - spawning

        /// <summary>Spawns <paramref name="count"/> roaches in a disk of <paramref name="radius"/> metres. Callable from any peer.</summary>
        public void SpawnSwarm(Vector3 center, int count, float radius = 3f)
        {
            if (_sim == null || count <= 0) return;

            if (!IsSpawned)
            {
                SpawnLocal(center, count, radius, NewSeed());
                return;
            }

            if (IsServer) SpawnClientRpc(center, count, radius, NewSeed());
            else RequestSpawnServerRpc(center, count, radius);
        }

        /// <summary>Spawns a swarm <paramref name="distance"/> metres behind the local player (debug / scripted scares).</summary>
        public void SpawnBehindLocalPlayer(int count, float distance = 14f, float radius = 4f)
        {
            PlayerInstance local = PlayerInstance.Instance;
            Transform t = local != null ? local.transform : (Camera.main != null ? Camera.main.transform : null);
            if (t == null)
            {
                Debug.LogWarning("[CockroachSwarm] No local player or camera to spawn behind.");
                return;
            }
            Vector3 back = Vector3.ProjectOnPlane(-t.forward, Vector3.up).normalized;
            if (back.sqrMagnitude < 0.01f) back = Vector3.back;
            SpawnSwarm(t.position + back * distance, count, radius);
        }

        /// <summary>Removes every roach on every peer.</summary>
        public void ClearSwarm()
        {
            if (_sim == null) return;
            if (!IsSpawned) { _sim.Clear(); return; }
            if (IsServer) ClearClientRpc();
            else RequestClearServerRpc();
        }

        // Public API - kills (call on the attacking player's machine)

        /// <summary>Hitscan bullet: kills roaches along the ray up to the first ground/world hit, plus a small splash there.</summary>
        public static void ReportBulletRay(Vector3 origin, Vector3 direction, float range)
        {
            CockroachSwarmManager m = Instance;
            if (m == null || m.RoachCount == 0) return;
            Vector3 end = origin + direction * range;
            bool impact = Physics.Raycast(origin, direction, out RaycastHit hit, range, m._groundMask, QueryTriggerInteraction.Ignore);
            if (impact) end = hit.point;
            m.Kill(new RoachKillShape(origin, end, m._config.bulletRayRadius, RoachKillKind.Bullet));
            if (impact) m.Kill(new RoachKillShape(end, end, m._config.bulletImpactRadius, RoachKillKind.Impact));
        }

        /// <summary>Bullet segment whose end point is already resolved (e.g. shotgun pellet end points).</summary>
        public static void ReportBulletSegment(Vector3 origin, Vector3 end)
        {
            CockroachSwarmManager m = Instance;
            if (m == null || m.RoachCount == 0) return;
            m.Kill(new RoachKillShape(origin, end, m._config.bulletRayRadius, RoachKillKind.Bullet));
            m.Kill(new RoachKillShape(end, end, m._config.bulletImpactRadius * 0.8f, RoachKillKind.Impact));
        }

        /// <summary>Melee swing: vertical capsule from the swing point down to the ground.</summary>
        public static void ReportMeleeSwing(Vector3 hitPoint, float hitRadius)
        {
            CockroachSwarmManager m = Instance;
            if (m == null || m.RoachCount == 0) return;
            float r = Mathf.Max(m._config.meleeRadius, hitRadius * 0.8f);
            m.Kill(new RoachKillShape(hitPoint, hitPoint + Vector3.down * m._config.meleeReachDown, r, RoachKillKind.Melee));
        }

        /// <summary>Flame stream: capsule along the stream plus a burning patch where it meets the ground.</summary>
        public static void ReportFlame(Vector3 origin, Vector3 direction, float range, float width)
        {
            CockroachSwarmManager m = Instance;
            if (m == null || m.RoachCount == 0) return;
            Vector3 end = origin + direction * range;
            m.Kill(new RoachKillShape(origin, end, width + m._config.flameExtraRadius, RoachKillKind.Fire));
            if (Physics.Raycast(origin, direction, out RaycastHit hit, range, m._groundMask, QueryTriggerInteraction.Ignore))
                m.Kill(new RoachKillShape(hit.point, hit.point, m._config.flameGroundRadius, RoachKillKind.Fire));
        }

        /// <summary>Generic kill shape (sphere when a == b). Applied locally and replicated.</summary>
        public void Kill(RoachKillShape shape)
        {
            if (_sim == null) return;
            _sim.QueueKill(shape);
            if (IsSpawned) _outgoingKills.Add(shape);
        }

        // Local player: bites, stomps, bounds

        private void ProcessLocalPlayer(out int nearListener, out Vector3 nearestToListener, out Bounds bounds)
        {
            PlayerInstance local = PlayerInstance.Instance;
            if (local != _localPlayerCached)
            {
                _localPlayerCached = local;
                _localMovement = local != null ? local.GetComponent<PlayerMovementController>() : null;
                _localController = local != null ? local.GetComponent<CharacterController>() : null;
                _hasLastFoot = false;
            }

            Vector3 feet = default;
            bool hasLocal = local != null;
            if (hasLocal)
            {
                feet = local.transform.position;
                if (_localController != null) feet.y = _localController.bounds.min.y;
            }

            Transform listener = Camera.main != null ? Camera.main.transform : (hasLocal ? local.transform : null);
            Vector3 listenerPos = listener != null ? listener.position : Vector3.zero;
            float skitterSq = _config.skitterRadius * _config.skitterRadius;
            float biteSq = _config.biteRadius * _config.biteRadius;

            NativeArray<RoachState> roaches = _sim.Roaches;
            int biting = 0;
            bool objectiveBite = false;
            nearListener = 0;
            nearestToListener = listenerPos;
            float nearestSq = float.MaxValue;
            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 max = -min;

            for (int i = 0; i < roaches.Length; i++)
            {
                RoachState r = roaches[i];
                Vector3 p = r.Position;
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                if (!r.IsAlive || r.Emerge < 1f) continue;

                if (hasLocal)
                {
                    float dx = p.x - feet.x, dz = p.z - feet.z;
                    if (dx * dx + dz * dz < biteSq && Mathf.Abs(p.y - feet.y) < 1.5f)
                    {
                        biting++;
                        objectiveBite |= r.ObjectiveBit != 0;
                    }
                }

                float lsq = (p - listenerPos).sqrMagnitude;
                if (lsq < skitterSq) nearListener++;
                if (lsq < nearestSq) { nearestSq = lsq; nearestToListener = p; }
            }

            bounds = new Bounds();
            bounds.SetMinMax(min - Vector3.one, max + Vector3.one * 1.5f);

            if (!hasLocal || local.PlayerHealth == null || local.PlayerHealth.IsDead) return;

            // Bites
            _biteTimer += Time.deltaTime;
            if (_biteTimer >= _config.biteInterval)
            {
                if (!local.IsProtectedFromHarm && (objectiveBite || biting >= _config.minRoachesToBite))
                {
                    float dps = Mathf.Min(biting * _config.damagePerRoachPerSecond, _config.maxBiteDamagePerSecond);
                    local.PlayerHealth.TakeDamage(dps * _biteTimer, EffectKeys.HazardDamage, feet + Vector3.up * 0.3f);
                }
                _biteTimer = 0f;
            }

            // Stomps: every stride while walking crushes roaches under the planted foot; landing a jump crushes a cluster.
            bool grounded = _localMovement == null || _localMovement.IsGrounded;
            if (!grounded)
            {
                _airTime += Time.deltaTime;
            }
            else
            {
                if (!_wasGrounded && _airTime >= _config.landingMinAirTime)
                    Kill(new RoachKillShape(feet + Vector3.up * 0.3f, feet + Vector3.down * 0.3f, _config.landingStompRadius, RoachKillKind.Stomp));
                _airTime = 0f;

                if (_hasLastFoot)
                {
                    Vector3 delta = feet - _lastFootPosition;
                    delta.y = 0f;
                    _strideAccumulator += delta.magnitude;
                    if (_strideAccumulator >= _config.stompStride)
                    {
                        _strideAccumulator = 0f;
                        _footSide = -_footSide;
                        Vector3 fwd = delta.sqrMagnitude > 1e-6f ? delta.normalized : local.transform.forward;
                        Vector3 right = Vector3.Cross(Vector3.up, fwd);
                        Vector3 foot = feet + right * (0.14f * _footSide) + fwd * 0.2f;
                        Kill(new RoachKillShape(foot + Vector3.up * 0.25f, foot + Vector3.down * 0.25f, _config.stompRadius, RoachKillKind.Stride));
                    }
                }
            }
            _wasGrounded = grounded;
            _lastFootPosition = feet;
            _hasLastFoot = true;
        }

        private void RefreshPlayers()
        {
            if (Time.unscaledTime < _nextPlayerRefresh) return;
            _nextPlayerRefresh = Time.unscaledTime + 1f;
            _players.Clear();
            _players.AddRange(FindObjectsByType<PlayerHealth>(FindObjectsSortMode.None));
        }

        // Audio

        private void UpdateSkitterAudio(int nearCount, Vector3 nearest)
        {
            if (_skitterSource == null) return;
            float target = _config.skitterMaxVolume * Mathf.Clamp01(nearCount / (float)Mathf.Max(1, _config.skitterFullVolumeCount));
            _skitterSource.volume = Mathf.MoveTowards(_skitterSource.volume, target, Time.deltaTime * 2f);
            if (nearCount > 0) _skitterSource.transform.position = Vector3.Lerp(_skitterSource.transform.position, nearest, Time.deltaTime * 6f);
            if (_skitterSource.volume > 0.001f && !_skitterSource.isPlaying) _skitterSource.Play();
            else if (_skitterSource.volume <= 0.001f && _skitterSource.isPlaying) _skitterSource.Stop();
        }

        private void PlayCrunch(Vector3 position)
        {
            if (_config.crunchClips == null || _config.crunchClips.Length == 0 || SFXController.Instance == null) return;
            if (Time.time < _nextCrunchTime) return;
            _nextCrunchTime = Time.time + 0.08f;
            AudioClip clip = _config.crunchClips[UnityEngine.Random.Range(0, _config.crunchClips.Length)];
            if (clip != null) SFXController.Instance.PlayAtPosition(clip, position, _config.crunchVolume, UnityEngine.Random.Range(0.85f, 1.2f));
        }

        // Networking

        private static uint NewSeed() => (uint)UnityEngine.Random.Range(1, int.MaxValue);

        private void SpawnLocal(Vector3 center, int count, float radius, uint seed)
        {
            int spawned = _sim.Spawn(center, count, radius, seed);
            Debug.Log($"[CockroachSwarm] Spawned {spawned} roaches at {center} (total {_sim.Count}).");
        }

        private void FlushKills()
        {
            if (_outgoingKills.Count == 0 || Time.unscaledTime < _nextKillFlush) return;
            _nextKillFlush = Time.unscaledTime + KillFlushInterval;

            if (!IsSpawned)
            {
                _outgoingKills.Clear();
                return;
            }

            RoachKillShape[] shapes = _outgoingKills.ToArray();
            _outgoingKills.Clear();
            if (IsServer) BroadcastKillsClientRpc(shapes, NetworkManager.Singleton.LocalClientId);
            else SubmitKillsServerRpc(shapes);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestSpawnServerRpc(Vector3 center, int count, float radius)
        {
            SpawnClientRpc(center, Mathf.Clamp(count, 0, _config.maxRoaches), Mathf.Clamp(radius, 0.5f, 30f), NewSeed());
        }

        [ClientRpc]
        private void SpawnClientRpc(Vector3 center, int count, float radius, uint seed)
        {
            SpawnLocal(center, count, radius, seed);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestClearServerRpc()
        {
            ClearClientRpc();
        }

        [ClientRpc]
        private void ClearClientRpc()
        {
            _sim?.Clear();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SubmitKillsServerRpc(RoachKillShape[] shapes, RpcParams rpcParams = default)
        {
            if (shapes == null || shapes.Length == 0 || shapes.Length > 256) return;
            foreach (RoachKillShape s in shapes) _sim?.QueueKill(s);
            BroadcastKillsClientRpc(shapes, rpcParams.Receive.SenderClientId);
        }

        [ClientRpc]
        private void BroadcastKillsClientRpc(RoachKillShape[] shapes, ulong senderClientId)
        {
            // The sender already applied them locally; the server applied relayed ones in SubmitKillsServerRpc.
            if (IsServer || senderClientId == NetworkManager.Singleton.LocalClientId) return;
            foreach (RoachKillShape s in shapes) _sim?.QueueKill(s);
        }
    }
}
