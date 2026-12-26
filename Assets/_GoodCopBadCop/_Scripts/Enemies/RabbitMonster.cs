using FIMSpace.FProceduralAnimation;
using FIMSpace.FLook;
using GoodCopBadCop.Effects;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace GoodCopBadCop.Enemies
{
    // Author the pose before Look Animator (-10) and Legs Animator (-7).
    [DefaultExecutionOrder(-15)]
    [RequireComponent(typeof(NetworkObject), typeof(NetworkTransform), typeof(RabbitPose))]
    [RequireComponent(typeof(CapsuleCollider), typeof(LegsAnimator), typeof(FLookAnimator))]
    public sealed class RabbitMonster : WildernessMonster
    {
        public enum Move : byte { Idle, Bound, Slash, Leap, Hurt, Dead, Backhand }

        [SerializeField] private float sight = 22f;
        [SerializeField] private float health = 100f;
        [SerializeField] private float slashDamage = 18f;
        [SerializeField] private float leapDamage = 30f;
        private readonly NetworkVariable<Move> motion = new();
        private readonly NetworkVariable<double> started = new();
        // Match MutantEnemy. Zero is no target, network object zero is valid.
        private readonly NetworkVariable<ulong> lookTargetId = new();
        private FLookAnimator look;
        private Transform head;
        private ulong resolvedId;
        private double turnAt, pursueAt;
        private RabbitPose pose;
        private LegsAnimator legs;
        private CapsuleCollider body;
        private SkinnedMeshRenderer skin;
        private PlayerHealth target;
        private Vector3 origin, landing, home;
        public float TerritoryRadius { get; set; } = 35f;
        private double searchAt, leapAt, attackAt;
        private int solids;
        private bool struck, leftNext;
        public float HealthMultiplier { get; set; } = 1f;
        private float hp;

        public override void OnNetworkSpawn()
        {
            GoodCopBadCop.Effects.ActorRimRenderer.Register(this);
            body = GetComponent<CapsuleCollider>();
            pose = GetComponent<RabbitPose>();
            legs = GetComponent<LegsAnimator>();
            look = GetComponent<FLookAnimator>();
            skin = GetComponentInChildren<SkinnedMeshRenderer>();
            solids = Physics.DefaultRaycastLayers & ~LayerMask.GetMask("Player", "Body", "Arms", "Water");
            home = transform.position;
            hp = health * HealthMultiplier;
            if (IsServer)
            {
                target = null;
                lookTargetId.Value = 0;
                turnAt = pursueAt = searchAt = 0;
                Begin(Move.Idle);
            }
        }

        public override void OnNetworkDespawn()
        {
            head = null;
            resolvedId = 0;
            if (look)
            {
                look.SetLookTarget(null);
                look.LookAnimatorAmount = 0;
            }
        }

        private void UpdateGaze(Move move, float age)
        {
            ulong id = lookTargetId.Value;
            // Retry if a late joiner receives the rabbit before the player rig.
            if (id != resolvedId || (id != 0 && !head))
            {
                resolvedId = id;
                head = null;
                if (id != 0 && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id - 1, out var obj)
                    && obj.TryGetComponent<PlayerInstance>(out var player))
                {
                    head = player.PlayerAnimationController?.GetBoneTransform(HumanBodyBones.Head);
                    if (!head) head = player.CameraTransform;
                }
                look.SetLookTarget(head);
            }

            // Commit to the original strike line. Preserve the authored claw
            // sweep and recoil instead of pulling the spine after a dodging player.
            bool follow = head && (move == Move.Idle || move == Move.Bound ||
                (move == Move.Leap && (age < .35f || age > 1.55f)) ||
                ((move == Move.Slash || move == Move.Backhand) && age > .94f));
            look.LookAnimatorAmount = move == Move.Dead ? 0 :
                Mathf.MoveTowards(look.LookAnimatorAmount, follow ? 1 : 0, Time.deltaTime * 7);
        }

        private void Begin(Move next)
        {
            motion.Value = next;
            started.Value = NetworkManager.ServerTime.Time;
            origin = transform.position;
            struck = false;
        }

        public override void TakeDamage(float amount)
        {
            if (!IsSpawned || !IsServer || hp <= 0 || !(amount > 0)) return;
            hp -= amount;
            if (hp > 0 && motion.Value == Move.Hurt) return;
            if (Ground(transform.position, out var floor)) transform.position = floor;
            Begin(hp <= 0 ? Move.Dead : Move.Hurt);
            if (hp <= 0) ReportKill();
        }

        private bool Ground(Vector3 point, out Vector3 floor)
        {
            // Start inside our capsule so the down ray ignores it.
            bool found = Physics.Raycast(point + Vector3.up * 1.1f, Vector3.down, out var hit,
                3f, solids, QueryTriggerInteraction.Ignore);
            floor = hit.point;
            return found && hit.normal.y > .72f;
        }

        private bool Visible(PlayerHealth player)
        {
            if (!player || !player.IsSpawned || player.IsDead || !player.isActiveAndEnabled) return false;
            if (player.TryGetComponent<PlayerInstance>(out var owner) && owner.IsProtectedFromHarm) return false;
            Vector3 p = player.transform.position;
            return (p - transform.position).sqrMagnitude <= sight * sight &&
                (p - home).sqrMagnitude < TerritoryRadius * TerritoryRadius &&
                !Physics.Linecast(transform.position + Vector3.up * 2.6f, p + Vector3.up,
                    solids, QueryTriggerInteraction.Ignore);
        }

        private void Search()
        {
            target = null;
            float best = float.PositiveInfinity;
            foreach (var client in NetworkManager.ConnectedClientsList)
            {
                var obj = client.PlayerObject;
                if (!obj || !obj.TryGetComponent(out PlayerHealth player)) continue;
                Vector3 offset = obj.transform.position - transform.position;
                if (offset.sqrMagnitude >= best || !Visible(player)) continue;
                target = player;
                best = offset.sqrMagnitude;
            }
        }

        public static bool InReach(Vector3 delta, Vector3 forward, bool leap)
        {
            if (Mathf.Abs(delta.y) > 1.15f) return false;
            delta.y = 0;
            return delta.magnitude <= (leap ? 2.55f : 2.3f) &&
                   Vector3.Dot(forward, delta.normalized) >= .45f;
        }

        public static float Flight(float age, bool leap) =>
            Mathf.Clamp01(leap ? (age - .48f) / .56f : (age - .1f) / .36f);

        private static Vector3 Arc(Vector3 from, Vector3 to, float t, bool leap) =>
            Vector3.Lerp(from, to, t) + Vector3.up * ((leap ? 1.48f : .48f) * 4 * t * (1 - t));

        private bool Blocked(Vector3 from, Vector3 to)
        {
            Vector3 step = to - from;
            return Physics.CapsuleCast(from + Vector3.up * (body.radius + .1f),
                from + Vector3.up * (body.height - body.radius), body.radius - .07f, step.normalized, out _, step.magnitude, solids, QueryTriggerInteraction.Ignore);
        }

        private bool Plan(Vector3 direction, float distance, bool leap)
        {
            Vector3 from = transform.position;
            if (!Ground(from + direction * distance, out landing) ||
                Mathf.Abs(landing.y - from.y) > distance * .55f) return false;
            Vector3 last = from;
            for (int i = 1; i <= 8; i++)
            {
                Vector3 next = Arc(from, landing, i / 8f, leap);
                if (Blocked(last, next)) return false;
                last = next;
            }
            return true;
        }

        private void Update()
        {
            if (!IsSpawned) return;
            double now = NetworkManager.ServerTime.Time;
            float age = Mathf.Max(0, (float)(now - started.Value));
            UpdateFeet(motion.Value, age);
            UpdateGaze(motion.Value, age);
            body.enabled = motion.Value != Move.Dead;
            // Keep the in-scene network identity for late joiners. Everyone
            // hides the corpse at the same server time, including new clients.
            skin.enabled = body.enabled || age < 5f;
            if (!IsServer) return;

            Move move = motion.Value;
            bool leap = move == Move.Leap;
            if (move == Move.Dead) return;
            if (leap || move == Move.Bound)
            {
                float t = Flight(age, leap);
                Vector3 next = Arc(origin, landing, t, leap);
                if (next != transform.position && Blocked(transform.position, next))
                {
                    if (Ground(transform.position, out var ground)) transform.position = ground;
                    Begin(Move.Hurt);
                    return;
                }
                transform.position = next;
            }
            if (leap || move == Move.Slash || move == Move.Backhand)
            {
                if (!struck && age >= (leap ? 1.04f : .41f))
                {
                    struck = true;
                    if (Visible(target) && InReach(target.transform.position - transform.position, transform.forward, leap))
                        target.TakeDamage(leap ? leapDamage : slashDamage, EffectKeys.MutantMeleeDamage, transform.position);
                }
                if (age >= (leap ? 1.86f : 1.18f)) Begin(Move.Idle);
                return;
            }
            if (move != Move.Idle)
            {
                if (age >= (move == Move.Hurt ? .68f : .6f)) Begin(Move.Idle);
                return;
            }
            if (now >= searchAt)
            {
                searchAt = now + .12;
                Search();
                if (target && lookTargetId.Value == 0)
                {
                    // Head first, then shoulders, then the initial bound.
                    turnAt = now + .85;
                    pursueAt = now + 1.4;
                }
                lookTargetId.Value = target ? target.NetworkObjectId + 1 : 0;
            }
            if (target && now < turnAt) return;
            Vector3 offset = (target ? target.transform.position : home) - transform.position;
            offset.y = 0;
            float distance = offset.magnitude;
            if (distance < .01f || (!target && distance < .7f)) return;
            Vector3 direction = offset.normalized;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction), 210f * Time.deltaTime);
            if (Vector3.Dot(transform.forward, direction) < .98f || (target && now < pursueAt)) return;
            if (target && distance <= 2.08f)
            {
                if (now >= attackAt)
                {
                    Begin(leftNext ? Move.Backhand : Move.Slash);
                    leftNext = !leftNext;
                    attackAt = now + 1.55;
                }
                return;
            }
            if (target && distance >= 3.4f && distance <= 8f && now >= leapAt && now >= attackAt &&
                Plan(direction, distance - 1.85f, true))
            {
                Begin(Move.Leap);
                leapAt = now + 5;
                attackAt = now + 2.1;
                return;
            }
            float step = Mathf.Min(2.35f, distance - (target ? 1.68f : 0));
            if (Plan(direction, step, false) || Plan(Quaternion.Euler(0, 45, 0) * direction, step, false) ||
                Plan(Quaternion.Euler(0, -45, 0) * direction, step, false))
                Begin(Move.Bound);
        }

        // Legs Animator reads its blend in Update and solves in LateUpdate.
        // Release the planted feet before leaving the ground, including on clients.
        private void UpdateFeet(Move move, float age)
        {
            bool leap = move == Move.Leap;
            bool jumping = leap || move == Move.Bound;
            float flight = Flight(age, leap);
            bool airborne = jumping && flight > 0 && flight < 1;
            legs.User_SetIsGrounded(!airborne && move != Move.Dead);
            float release = jumping ? Mathf.InverseLerp(leap ? .38f : .04f, leap ? .48f : .1f, age) : 0;
            float plant = jumping ? Mathf.InverseLerp(leap ? 1.04f : .46f, leap ? 1.14f : .55f, age) : 0;
            legs.LegsAnimatorBlend = move == Move.Dead ? 0 : 1 - release + plant;

            // Let the striking side turn on its toes. The other foot takes the weight.
            float pivot = RabbitPose.HeelPivot(age);
            SetFootWeight(legs.Legs[0], move == Move.Backhand ? pivot : 0);
            SetFootWeight(legs.Legs[1], move == Move.Slash ? pivot : 0);
        }

        private void SetFootWeight(LegsAnimator.Leg leg, float pivot)
        {
            // Keep the terrain probe alive even at full toe pivot.
            float weight = 1 - .96f * pivot;
            if (leg.LegBlendWeight == weight) return;
            leg.LegBlendWeight = weight;
            if (legs.LegsInitialized) leg.IK_UpdateParamsBase();
        }

        private void LateUpdate()
        {
            if (!IsSpawned || !skin.enabled) return;
            double now = NetworkManager.ServerTime.Time;
            pose.Sample(motion.Value, Mathf.Max(0, (float)(now - started.Value)), head != null, (float)now);
        }
    }
}
