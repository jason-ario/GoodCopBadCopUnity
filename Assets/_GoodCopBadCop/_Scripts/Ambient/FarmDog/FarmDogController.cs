using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.Ambient
{
    /// <summary>
    /// Ambient farm dog. The server (or the local game while offline) runs <see cref="FarmDogBrain"/>, moves the dog with
    /// physics probes (the farm is outside the baked NavMesh) and publishes state + look target. Every client drives the
    /// Animator from the replicated state and turns the head bone toward the watched player in LateUpdate.
    /// Position/rotation replicate through the NetworkTransform on the same object.
    /// </summary>
    [DisallowMultipleComponent]
    public class FarmDogController : NetworkBehaviour
    {
        const ulong NoTarget = ulong.MaxValue;

        [SerializeField] FarmDogBrainSettings brainSettings = new FarmDogBrainSettings();

        [Header("Wander area")]
        [Tooltip("Centre of the wander area. Empty = where the dog starts.")]
        [SerializeField] Transform homeOverride;
        [SerializeField] float wanderRadius = 10f;
        [SerializeField] float minWanderDistance = 2.5f;
        [Tooltip("Max height difference between home and a wander point (keeps it off roofs and out of ditches).")]
        [SerializeField] float maxHeightFromHome = 1.2f;

        [Header("Movement")]
        [Tooltip("Ground speed in m/s. 0 = match the walk clip: walkCycleSpeed (model units/s) x the dog's scale.")]
        [SerializeField] float walkSpeed = 0f;
        [Tooltip("Paw travel speed of Dog_Walk.anim in model units per second (stride 1.2 over 0.744 s of stance).")]
        [SerializeField] float walkCycleSpeed = 1.61f;
        [SerializeField] float turnSpeed = 110f;
        [SerializeField] float arriveDistance = 0.4f;
        [SerializeField] float bodyRadius = 0.3f;
        [SerializeField] float probeHeight = 0.5f;
        [SerializeField] float lookAhead = 0.6f;
        [SerializeField] LayerMask groundMask = 1;
        [SerializeField] LayerMask obstacleMask = 1 | (1 << 15);

        [Header("Animation")]
        [SerializeField] Animator animator;
        [SerializeField] float crossFade = 0.25f;
        [SerializeField] float turnAnimSpeed = 0.7f;

        [Header("Head look")]
        [Tooltip("Head bone. Empty = Armature/Bone/Bone.001 (sheepdog rig).")]
        [SerializeField] Transform headBone;
        [Tooltip("Look point height above the player's root (roughly eye height).")]
        [SerializeField] float lookHeight = 1.5f;
        [SerializeField] float maxLookYaw = 70f;
        [SerializeField] float maxLookPitch = 35f;
        [SerializeField] float lookBlendSpeed = 3f;
        [SerializeField] float lookFollowSpeed = 6f;

        readonly NetworkVariable<byte> _netState = new NetworkVariable<byte>(
            (byte)FarmDogState.Idle, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        readonly NetworkVariable<ulong> _netLookTarget = new NetworkVariable<ulong>(
            NoTarget, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        FarmDogBrain _brain;
        Vector3 _home;
        Vector3 _walkTarget;
        bool _blocked;
        Transform _localLookTarget;
        FarmDogState _appliedState = (FarmDogState)255;
        bool _snapAnimation = true;
        Vector3 _headForwardLocal = Vector3.forward;
        Vector3 _lookDir;
        float _lookWeight;

        public FarmDogState CurrentState => IsSpawned ? (FarmDogState)_netState.Value : (_brain?.State ?? FarmDogState.Idle);

        float WalkSpeed => walkSpeed > 0f ? walkSpeed : walkCycleSpeed * transform.lossyScale.x;

        bool HasSimAuthority
        {
            get
            {
                if (IsSpawned) return IsServer;
                var nm = NetworkManager.Singleton;
                return nm == null || !nm.IsListening;
            }
        }

        void Awake()
        {
            if (animator == null) animator = GetComponent<Animator>();
            if (headBone == null) headBone = transform.Find("Armature/Bone/Bone.001");
            if (headBone != null) _headForwardLocal = Quaternion.Inverse(headBone.rotation) * transform.forward;
            _home = homeOverride != null ? homeOverride.position : transform.position;
            int seed = unchecked((int)(_home.x * 73856093f) ^ (int)(_home.z * 19349663f) ^ Random.Range(int.MinValue, int.MaxValue));
            _brain = new FarmDogBrain(brainSettings, seed);
            _brain.WalkRequested += OnWalkRequested;
        }

        public override void OnNetworkSpawn()
        {
            _snapAnimation = true; // late joiners jump straight into the current pose
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (HasSimAuthority) Simulate(dt);
            Present();
        }

        void LateUpdate() => ApplyHeadLook(Time.deltaTime);

        // ------------------------------------------------------------------ simulation (server / offline)

        void Simulate(float dt)
        {
            Transform player = FindNearestLivingPlayer(out float dist, out ulong playerId);
            float yaw = player != null ? SignedYawTo(player.position) : 0f;
            var senses = new FarmDogSenses
            {
                PlayerDistance = player != null ? dist : float.MaxValue,
                PlayerYaw = yaw,
                Arrived = _brain.State == FarmDogState.Walking && FlatDistance(transform.position, _walkTarget) <= arriveDistance,
                Blocked = _blocked,
            };
            var state = _brain.Tick(dt, senses);

            if (state == FarmDogState.Walking) StepWalk(dt);
            else if (state == FarmDogState.Turning && player != null) TurnTowards(player.position, turnSpeed * 0.6f, dt);

            bool watching = _brain.PlayerNear && player != null;
            _localLookTarget = watching ? player : null;
            if (IsSpawned && IsServer)
            {
                if (_netState.Value != (byte)state) _netState.Value = (byte)state;
                ulong look = watching ? playerId : NoTarget;
                if (_netLookTarget.Value != look) _netLookTarget.Value = look;
            }
        }

        Transform FindNearestLivingPlayer(out float distance, out ulong id)
        {
            distance = float.MaxValue;
            id = NoTarget;
            Transform best = null;
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || !nm.IsServer) return null;
            foreach (var client in nm.ConnectedClientsList)
            {
                var po = client.PlayerObject;
                if (po == null) continue;
                var health = po.GetComponent<PlayerHealth>();
                if (health != null && health.IsDead) continue;
                float d = Vector3.Distance(po.transform.position, transform.position);
                if (d < distance) { distance = d; best = po.transform; id = po.NetworkObjectId; }
            }
            return best;
        }

        void OnWalkRequested()
        {
            _blocked = false;
            if (!TryPickWanderTarget(out _walkTarget)) _brain.CancelWalk();
        }

        bool TryPickWanderTarget(out Vector3 target)
        {
            Vector3 pos = transform.position;
            for (int i = 0; i < 12; i++)
            {
                Vector2 c = Random.insideUnitCircle * wanderRadius;
                Vector3 p = new Vector3(_home.x + c.x, _home.y, _home.z + c.y);
                if (FlatDistance(p, pos) < minWanderDistance) continue;
                if (!GroundAt(p, _home.y, maxHeightFromHome, out float y)) continue;
                p.y = y;
                if (!PathClear(pos, p)) continue;
                target = p;
                return true;
            }
            target = pos;
            return false;
        }

        bool PathClear(Vector3 from, Vector3 to)
        {
            Vector3 flat = to - from; flat.y = 0f;
            float len = flat.magnitude;
            if (len < 1e-3f) return true;
            Vector3 dir = flat / len;
            if (ObstacleAhead(from, dir, len)) return false;
            // Continuous ground (no gaps, roofs or ditches) every metre.
            float lastY = from.y;
            for (float s = 1f; s < len; s += 1f)
            {
                Vector3 q = from + dir * s;
                if (!GroundAt(q, lastY, 0.6f, out float y)) return false;
                lastY = y;
            }
            return true;
        }

        bool ObstacleAhead(Vector3 from, Vector3 dir, float distance)
        {
            Vector3 origin = from + Vector3.up * probeHeight;
            var hits = Physics.SphereCastAll(origin, bodyRadius, dir, distance, obstacleMask, QueryTriggerInteraction.Ignore);
            foreach (var h in hits)
            {
                if (h.collider.transform.IsChildOf(transform)) continue;
                if (h.distance <= 0f && h.point == Vector3.zero) continue; // started inside (ground contact at origin)
                if (h.normal.y > 0.6f) continue; // walkable slope, not a wall
                return true;
            }
            return false;
        }

        bool GroundAt(Vector3 p, float referenceY, float maxDelta, out float y)
        {
            y = referenceY;
            Vector3 origin = new Vector3(p.x, referenceY + 1.5f, p.z);
            if (!Physics.Raycast(origin, Vector3.down, out var hit, 1.5f + maxDelta + 1f, groundMask, QueryTriggerInteraction.Ignore)) return false;
            if (Mathf.Abs(hit.point.y - referenceY) > maxDelta) return false;
            y = hit.point.y;
            return true;
        }

        void StepWalk(float dt)
        {
            Vector3 to = _walkTarget - transform.position; to.y = 0f;
            if (to.sqrMagnitude < 1e-4f) return;
            TurnTowards(_walkTarget, turnSpeed, dt);
            float align = Vector3.Angle(transform.forward, to);
            float speed = WalkSpeed * Mathf.Clamp01(1f - (align - 20f) / 60f); // full speed within 20°, stops turning in place past 80°
            if (speed <= 0f) return;
            float step = speed * dt;
            if (ObstacleAhead(transform.position, transform.forward, lookAhead + step)) { _blocked = true; return; }
            Vector3 next = transform.position + transform.forward * step;
            if (!GroundAt(next, transform.position.y, 0.35f, out float y)) { _blocked = true; return; }
            next.y = y;
            transform.position = next;
        }

        void TurnTowards(Vector3 worldPoint, float degPerSec, float dt)
        {
            Vector3 to = worldPoint - transform.position; to.y = 0f;
            if (to.sqrMagnitude < 1e-4f) return;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(to.normalized, Vector3.up), degPerSec * dt);
        }

        float SignedYawTo(Vector3 worldPoint)
        {
            Vector3 to = worldPoint - transform.position; to.y = 0f;
            return to.sqrMagnitude < 1e-4f ? 0f : Vector3.SignedAngle(transform.forward, to, Vector3.up);
        }

        static float FlatDistance(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return Vector3.Distance(a, b); }

        // ------------------------------------------------------------------ presentation (every peer)

        static string AnimatorStateFor(FarmDogState s)
        {
            switch (s)
            {
                case FarmDogState.Walking:
                case FarmDogState.Turning: return "Walk";
                case FarmDogState.SittingDown: return "Sit";
                case FarmDogState.Sitting: return "SitIdle";
                case FarmDogState.Licking: return "LickPaw";
                case FarmDogState.StandingUp: return "StandUp";
                default: return "Idle";
            }
        }

        void Present()
        {
            if (animator == null || !animator.isActiveAndEnabled) return;
            var s = CurrentState;
            if (s != _appliedState || _snapAnimation)
            {
                animator.CrossFadeInFixedTime(AnimatorStateFor(s), _snapAnimation ? 0f : crossFade);
                _appliedState = s;
                _snapAnimation = false;
            }
            animator.speed = s == FarmDogState.Turning ? turnAnimSpeed : 1f;
        }

        Transform ResolveLookTarget()
        {
            if (!IsSpawned) return _localLookTarget;
            ulong id = _netLookTarget.Value;
            if (id == NoTarget || NetworkManager == null || NetworkManager.SpawnManager == null) return null;
            return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out var no) && no != null ? no.transform : null;
        }

        void ApplyHeadLook(float dt)
        {
            if (headBone == null) return;
            var s = CurrentState;
            Transform target = ResolveLookTarget();
            bool allowed = target != null && (s == FarmDogState.Idle || s == FarmDogState.Turning || s == FarmDogState.Sitting);
            _lookWeight = Mathf.MoveTowards(_lookWeight, allowed ? 1f : 0f, lookBlendSpeed * dt);

            Vector3 face = headBone.rotation * _headForwardLocal; // animated facing
            if (target != null)
            {
                Vector3 want = target.position + Vector3.up * lookHeight - headBone.position;
                // Clamp yaw/pitch in body space so the head never twists past the shoulders.
                Vector3 local = transform.InverseTransformDirection(want);
                float yaw = Mathf.Clamp(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg, -maxLookYaw, maxLookYaw);
                float pitch = Mathf.Clamp(Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg, -maxLookPitch, maxLookPitch);
                Vector3 clamped = transform.rotation * (Quaternion.Euler(-pitch, yaw, 0f) * Vector3.forward);
                _lookDir = _lookDir == Vector3.zero ? face : Vector3.Slerp(_lookDir, clamped, 1f - Mathf.Exp(-lookFollowSpeed * dt));
            }
            if (_lookWeight <= 1e-3f || _lookDir == Vector3.zero) return;
            Quaternion delta = Quaternion.FromToRotation(face, _lookDir);
            headBone.rotation = Quaternion.Slerp(Quaternion.identity, delta, Mathf.SmoothStep(0f, 1f, _lookWeight)) * headBone.rotation;
        }

        void OnDrawGizmosSelected()
        {
            Vector3 c = Application.isPlaying ? _home : (homeOverride != null ? homeOverride.position : transform.position);
            Gizmos.color = new Color(0.4f, 0.8f, 0.3f, 0.6f);
            Gizmos.DrawWireSphere(c, wanderRadius);
            Gizmos.color = new Color(1f, 0.8f, 0.2f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, brainSettings != null ? brainSettings.noticeRadius : 6f);
            if (Application.isPlaying && CurrentState == FarmDogState.Walking) { Gizmos.color = Color.cyan; Gizmos.DrawLine(transform.position, _walkTarget); }
        }
    }
}
