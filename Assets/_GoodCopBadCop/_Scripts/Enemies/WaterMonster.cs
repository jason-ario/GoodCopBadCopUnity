using System.Collections.Generic;
using GoodCopBadCop.Effects;
using GoodCopBadCop.EnvironmentSystem;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace GoodCopBadCop.Enemies
{
    [RequireComponent(typeof(Animator), typeof(NetworkObject), typeof(NetworkTransform))]
    public sealed class WaterMonster : WildernessMonster
    {
        [SerializeField] private WaterVolume water;
        [SerializeField] private float detectionRange = 65f;
        [SerializeField] private float swimSpeed = 5f;
        [SerializeField] private float turnSpeed = 115f;
        [SerializeField] private float damage = 25f;
        [SerializeField] private float cooldown = 2.8f;
        [SerializeField] private float biteRadius = 1.65f;

        // At Main's scale the swim mesh reaches 4.86 m and the bite reaches
        // 5.12 m. Leave room for the 0.58 m player capsule ahead of the teeth.
        private const float MouthHeight = 6.1f;
        private const float Reach = 5.05f;
        private const float StandOff = 5.8f;
        private const float Contact = .9f;
        private const float Duration = 1.9f;
        private const float Step = 3f;
        private const int MaxNodes = 700;
        private static readonly int Speed = Animator.StringToHash("Speed");
        private static readonly int Attack = Animator.StringToHash("Base Layer.Attack");
        private readonly NetworkVariable<bool> swimming = new();
        private readonly NetworkVariable<double> strike = new(-100);
        private readonly Queue<Vector3> frontier = new();
        private readonly Dictionary<Vector3, Vector3> parents = new();
        private readonly List<Vector3> path = new();
        private Animator animator;
        private PlayerHealth target;
        private float surface;
        private float nextSearch;
        private int solids;
        private bool pending;
        [SerializeField, Min(.1f)] private float patrolSpeed = 2.2f;
        private Vector3 patrolGoal;
        private bool patrolling;
        private float nextPatrolAttempt;
        private float diveDepth;
        private float nextDive;
        private float finishDive;
        private Vector3 home;
        private readonly NetworkVariable<double> hurt = new(-100);
        private static readonly int Hurt = Animator.StringToHash("Hurt");

        [SerializeField, Min(1)] private float health = 150f;
        private float hp;
        private readonly NetworkVariable<double> killedAt = new(-1);
        private Vector3 deathPivot;
        private Quaternion deathRotation;

        // Earlier encounters retain their original stagger-only behaviour.
        public override void TakeDamage(float amount)
        {
            if (!IsSpawned || !IsServer || hp <= 0 || !(amount > 0)) return;
            double now = NetworkManager.ServerTime.Time;
            if (CampaignManager.Instance?.CurrentDay >= Hunting.HuntOrder.FirstDay)
                hp -= amount;
            if (hp > 0 && now - hurt.Value < .25) return;
            pending = false;
            swimming.Value = false;
            hurt.Value = now;
            if (hp > 0) return;

            target = null;
            deathPivot = transform.position + Vector3.up * MouthHeight;
            deathRotation = transform.rotation;
            killedAt.Value = now;
            ReportKill();
        }

        private void OnKilled(double previous, double current)
        {
            foreach (var hitbox in GetComponentsInChildren<SphereCollider>())
                hitbox.enabled = current < 0;
        }

        private void Sink()
        {
            float age = (float)(NetworkManager.ServerTime.Time - killedAt.Value);
            // Let the final hurt pose settle before rolling around the jaw, not the
            // rig origin six metres below it. NetworkTransform carries the fall.
            animator.speed = 1f - Mathf.SmoothStep(0, 1, age / .7f);
            if (!IsServer) return;
            float roll = Mathf.SmoothStep(0, 1, (age - .15f) / 1.6f);
            float fall = Mathf.Max(0, age - .35f);
            var rotation = deathRotation * Quaternion.Euler(18 * roll, 0, 83 * roll);
            var pivot = deathPivot - Vector3.up * (1.1f * fall * fall);
            transform.SetPositionAndRotation(pivot - rotation * Vector3.up * MouthHeight, rotation);
            if (age >= 3f) NetworkObject.Despawn();
        }

        private void AnimateHurt(double previous, double start)
        {
            float elapsed = (float)(NetworkManager.ServerTime.Time - start);
            if (elapsed < .8f)
                animator.CrossFadeInFixedTime(Hurt, .045f, 0, Mathf.Max(0, elapsed));
        }

        public override void OnNetworkSpawn()
        {
            GoodCopBadCop.Effects.ActorRimRenderer.Register(this);
            hp = health;
            animator = GetComponent<Animator>();
            animator.speed = 1;
            killedAt.OnValueChanged += OnKilled;
            if (killedAt.Value >= 0) OnKilled(-1, killedAt.Value);
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            solids = Physics.DefaultRaycastLayers & ~LayerMask.GetMask("Player", "Body", "Arms", "Water");
            // A runtime prefab cannot serialize a scene volume. Resolve it on every peer,
            // including late joiners whose monster may already be diving below the box.
            if (!water)
            {
                foreach (var volume in FindObjectsByType<WaterVolume>())
                {
                    Vector3 point = transform.position;
                    point.y = volume.GetSurfaceY(point, float.NegativeInfinity) - .65f;
                    if (!float.IsFinite(point.y) || !volume.Contains(point)) continue;
                    water = volume;
                    break;
                }
            }
            if (water != null)
                surface = water.GetSurfaceY(transform.position, transform.position.y + MouthHeight);
            home = Plane(transform.position);
            if (IsServer) ScheduleDive();
            strike.OnValueChanged += AnimateStrike;
            hurt.OnValueChanged += AnimateHurt;
            if (hurt.Value > strike.Value) AnimateHurt(0, hurt.Value);
            else AnimateStrike(0, strike.Value);
        }

        public override void OnNetworkDespawn()
        {
            killedAt.OnValueChanged -= OnKilled;
            strike.OnValueChanged -= AnimateStrike;
            hurt.OnValueChanged -= AnimateHurt;
            target = null;
            pending = false;
            path.Clear();
            nextSearch = 0;
            patrolling = false;
            nextPatrolAttempt = 0;
        }

        private void AnimateStrike(double previous, double start)
        {
            float elapsed = (float)(NetworkManager.ServerTime.Time - start);
            if (elapsed < Duration)
                animator.Play(Attack, 0, Mathf.Clamp01(elapsed / Duration));
        }

        private Vector3 Plane(Vector3 p)
        {
            p.y = surface - .65f;
            return p;
        }

        private bool Wet(PlayerHealth player)
        {
            if (!player || !player.IsSpawned || player.IsDead || !player.isActiveAndEnabled) return false;
            // Match UnderwaterZone: the player root is at the feet. Players
            // sink at up to 3 m/s and can walk along the bottom of this pool.
            Vector3 body = player.transform.position;
            return water.Contains(body) && water.Contains(Plane(body))
                && Vector3.Distance(Plane(transform.position), Plane(body)) <= detectionRange;
        }

        // The authored water box extends under the islands. Sweep a corridor
        // just below the surface so terrain and walls separate the pools.
        private bool Clear(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (!water.isActiveAndEnabled || !water.Contains(from) || !water.Contains(to) ||
                Physics.CheckSphere(from, .55f, solids, QueryTriggerInteraction.Ignore) ||
                length > .001f && Physics.SphereCast(from, .55f, delta.normalized, out _, length, solids, QueryTriggerInteraction.Ignore))
                return false;
            for (float d = .25f; d < length; d += .25f)
                if (!water.Contains(from + delta * (d / length))) return false;
            return true;
        }

        // Breadth-first detour around headlands. Every edge, including the
        // last hop to the player, must be traversable. Consume in reverse.
        private bool Route(Vector3 start, Vector3 goal)
        {
            path.Clear();
            if (Clear(start, goal)) return true;
            frontier.Clear();
            parents.Clear();
            frontier.Enqueue(start);
            parents.Add(start, start);
            while (frontier.Count > 0 && parents.Count < MaxNodes)
            {
                Vector3 node = frontier.Dequeue();
                if ((node - goal).sqrMagnitude <= 4 * Step * Step && Clear(node, goal))
                {
                    while (node != start)
                    {
                        path.Add(node);
                        node = parents[node];
                    }
                    return true;
                }
                for (int i = 0; i < 4; i++)
                {
                    Vector3 axis = i < 2 ? Vector3.right : Vector3.forward;
                    Vector3 next = node + axis * (i % 2 == 0 ? Step : -Step);
                    if (parents.ContainsKey(next) || !Clear(node, next)) continue;
                    parents.Add(next, node);
                    frontier.Enqueue(next);
                }
            }
            return false;
        }

        private void Acquire(Vector3 here)
        {
            target = null;
            path.Clear();
            foreach (var client in NetworkManager.ConnectedClientsList)
            {
                var obj = client.PlayerObject;
                if (!obj || !obj.TryGetComponent(out PlayerHealth candidate) || !Wet(candidate)) continue;
                Vector3 goal = Plane(candidate.transform.position);
                if (target && (goal - here).sqrMagnitude >= (Plane(target.transform.position) - here).sqrMagnitude)
                    continue;
                if (target ? Clear(here, goal) : Route(here, goal))
                {
                    if (target) path.Clear();
                    target = candidate;
                }
            }
            nextSearch = Time.time + (target ? .8f : .45f);
        }

        // A patrol leg is a clear chord of the current pool. Prefer broad
        // forward arcs, then look around and shorten the leg near shore.
        private bool PickPatrolGoal(Vector3 here)
        {
            for (int i = 0; i < 16; i++)
            {
                float yaw = i < 5 ? Random.Range(-65f, 65f) : Random.Range(-180f, 180f);
                float length = i < 10 ? Random.Range(12f, 30f) : Random.Range(3f, 10f);
                Vector3 direction = Quaternion.AngleAxis(yaw, Vector3.up) * transform.forward;
                Vector3 point = Plane(here + direction * length);
                // Avoid drifting indefinitely away from the authored encounter.
                float radius = Mathf.Max(38f, Vector3.Distance(here, home));
                if ((point - home).sqrMagnitude > radius * radius || !Clear(here, point)) continue;
                patrolGoal = point;
                return true;
            }
            nextPatrolAttempt = Time.time + .75f;
            return false;
        }

        // The swim pose extends about 3 m above the jaw reference and 6 m below.
        // Reserve space for the curled tail on exploratory dives. A strike
        // instead needs clearance for the jaw at the player's actual depth.
        private float AvailableDepth(Vector3 point, float reserve)
        {
            Vector3 top = Plane(point);
            if (!water.TryGetWaterBox(top, out var box)) return 0;
            float bottom = box.transform.TransformPoint(Vector3.down * .5f).y;
            if (Physics.SphereCast(top, .45f, Vector3.down, out var hit,
                Mathf.Max(0, top.y - bottom), solids, QueryTriggerInteraction.Ignore))
                bottom = Mathf.Max(bottom, hit.point.y);
            return Mathf.Max(0, surface - bottom - reserve);
        }

        private void ScheduleDive()
        {
            diveDepth = 0;
            nextDive = Time.time + Random.Range(7f, 14f);
        }

        private float ExploreDepth(Vector3 point)
        {
            if (Time.time < nextDive) return 0;
            float available = Mathf.Min(AvailableDepth(point, 6.6f),
                AvailableDepth(point + transform.forward * 4f, 6.6f));
            if (diveDepth <= 0)
            {
                if (available < 3.6f)
                {
                    nextDive = Time.time + 2f;
                    return 0;
                }
                diveDepth = Mathf.Min(available, Random.Range(4f, 7f));
                finishDive = Time.time + Random.Range(7f, 11f);
            }
            if (Time.time >= finishDive || available < 3.2f)
            {
                ScheduleDive();
                return 0;
            }
            return Mathf.Min(diveDepth, available);
        }

        // Keep route planning at the surface, where islands split the pool.
        // Independently sweep the submerged body so a rising seabed or a
        // submerged obstacle makes the swimmer ascend before moving through it.
        private void SwimTo(Vector3 next, float depth, float verticalSpeed, float reserve)
        {
            Vector3 start = transform.position;
            float current = surface - MouthHeight - start.y;
            float allowed = AvailableDepth(next, reserve);
            float desired = Mathf.Min(depth, allowed);
            float change = verticalSpeed * Time.deltaTime;
            float actual = Mathf.MoveTowards(current, desired, change);
            Vector3 from = Plane(start);
            Vector3 to = Plane(next);
            from.y = surface - Mathf.Max(.65f, current);
            to.y = surface - Mathf.Max(.65f, actual);
            if (actual > allowed + .01f || !Clear(from, to) || !Clear(Plane(next), to))
            {
                next = start;
                actual = Mathf.MoveTowards(current, 0, change);
                if (patrolling && diveDepth > 0) ScheduleDive();
            }
            next.y = surface - MouthHeight - actual;
            swimming.Value = (next - start).sqrMagnitude > .000001f;
            transform.position = next;
        }

        private float TargetDepth()
        {
            return Mathf.Max(0, surface - (target.transform.position.y + 1.14f));
        }

        private void Patrol(Vector3 here)
        {
            if (!patrolling || (patrolGoal - here).sqrMagnitude < 1f || !Clear(here, patrolGoal))
            {
                patrolling = Time.time >= nextPatrolAttempt && PickPatrolGoal(here);
                if (!patrolling)
                {
                    swimming.Value = false;
                    return;
                }
            }

            Vector3 delta = patrolGoal - here;
            transform.rotation = Quaternion.RotateTowards(transform.rotation,
                Quaternion.LookRotation(delta), turnSpeed * .55f * Time.deltaTime);
            float alignment = Mathf.Clamp01(Vector3.Dot(transform.forward, delta.normalized));
            float distance = Mathf.Min(delta.magnitude, patrolSpeed * alignment * Time.deltaTime);
            Vector3 next = Plane(here + transform.forward * distance);
            // A gradual turn can leave the straight corridor. Check the actual
            // step as well, turning in place if the arc would cut a corner.
            if (!Clear(here, next)) next = here;
            SwimTo(next, ExploreDepth(next), 1.7f, 6.6f);
        }

        private void Update()
        {
            if (!IsSpawned) return;
            if (killedAt.Value >= 0)
            {
                Sink();
                return;
            }
            if (!water || !water.isActiveAndEnabled)
            {
                pending = false;
                return;
            }
            if (IsServer) Hunt();
            // Locomotion thresholds: idle 0, surface stroke 1, submerged 2.
            // Derive the blend locally from the replicated transform on every peer.
            float depth = surface - (transform.position.y + MouthHeight);
            float submerged = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.7f, 3.2f, depth));
            float stroke = Mathf.Lerp(swimming.Value ? 1f : 0f, 2f, submerged);
            animator.SetFloat(Speed, stroke, .18f, Time.deltaTime);
        }

        // Back away only along a checked water segment. A player closing
        // during the windup can force a miss, never a lunge through them.
        private Vector3 KeepSpacing(Vector3 here, Vector3 delta)
        {
            float retreat = Mathf.Min(StandOff - delta.magnitude, swimSpeed * Time.deltaTime);
            if (retreat <= 0) return transform.position;
            Vector3 away = delta.sqrMagnitude > .001f ? -delta.normalized : -transform.forward;
            Vector3 next = here + away * retreat;
            return Clear(here, next) ? next : transform.position;
        }

        private void Hunt()
        {
            Vector3 here = Plane(transform.position);
            double age = NetworkManager.ServerTime.Time - strike.Value;
            if (NetworkManager.ServerTime.Time - hurt.Value < .65) return;
            // Follow a sinking swimmer early in the windup, then commit
            // to the bite so the player can dodge in any direction.
            if (age < Duration && strike.Value > hurt.Value && Wet(target))
            {
                Vector3 spacing = KeepSpacing(here, Plane(target.transform.position) - here);
                float hold = Mathf.Max(0, surface - MouthHeight - transform.position.y);
                SwimTo(spacing, age < .45f ? TargetDepth() : hold, swimSpeed, 1f);
                swimming.Value = false;
                here = Plane(transform.position);
            }
            if (pending && age >= Contact)
            {
                pending = false;
                if (Wet(target))
                {
                    Vector3 mouth = transform.position + Vector3.up * MouthHeight + transform.forward * Reach;
                    Vector3 body = target.transform.position + Vector3.up * 1.14f;
                    if (Vector3.Distance(mouth, body) <= biteRadius &&
                        Clear(here, Plane(body)) &&
                        !Physics.Linecast(transform.position + Vector3.up * MouthHeight, mouth, solids, QueryTriggerInteraction.Ignore) &&
                        !Physics.Linecast(mouth, body, solids, QueryTriggerInteraction.Ignore))
                        target.TakeDamage(damage, EffectKeys.MutantMeleeDamage, body);
                }
            }
            if (age < Duration && strike.Value > hurt.Value) return;
            if (Time.time >= nextSearch) Acquire(here);
            if (!Wet(target))
            {
                target = null;
                Patrol(here);
                return;
            }
            if (patrolling || diveDepth > 0) ScheduleDive();
            patrolling = false;
            nextPatrolAttempt = 0;

            Vector3 goal = Plane(target.transform.position);
            bool direct = Clear(here, goal);
            if (direct) path.Clear();
            while (path.Count > 0 && Vector3.Distance(here, path[^1]) < .15f) path.RemoveAt(path.Count - 1);
            if (!direct && (path.Count == 0 || !Clear(here, path[^1])))
            {
                swimming.Value = false;
                return;
            }
            Vector3 delta = (direct ? goal : path[^1]) - here;
            if (delta.sqrMagnitude > .001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation,
                    Quaternion.LookRotation(delta), turnSpeed * Time.deltaTime);
            float distance = delta.magnitude;
            float travel = Mathf.Min(swimSpeed * Time.deltaTime, Mathf.Max(0, distance - (direct ? StandOff : 0)));
            Vector3 next = direct && distance < StandOff
                ? KeepSpacing(here, delta)
                : transform.position + delta.normalized * travel;
            float depth = TargetDepth();
            SwimTo(next, depth, swimSpeed, 1f);
            Vector3 position = transform.position;
            distance = Vector3.Distance(Plane(position), goal);
            if (direct && distance >= StandOff - .05f && distance <= StandOff + .15f
                && age >= Mathf.Max(Duration, cooldown)
                && Mathf.Abs(position.y + MouthHeight - (surface - depth)) < .65f
                && Vector3.Dot(transform.forward, delta.normalized) > .99f)
            {
                swimming.Value = false;
                pending = true;
                strike.Value = NetworkManager.ServerTime.Time;
            }
        }
    }
}
