using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.CockroachSwarm
{
    // The project defines a global inspector ReadOnlyAttribute that would otherwise shadow the job-safety one.
    using ReadOnlyAttribute = Unity.Collections.ReadOnlyAttribute;

    /// <summary>Simulation state of one roach.</summary>
    public struct RoachState
    {
        public float3 Position;
        public float3 Velocity;
        public float3 Forward;
        public float3 Up;
        public float Phase;
        public float SpeedMul;
        public float SizeMul;
        public float OrbitAngle;
        public float Seed;
        /// <summary>&lt; 0 alive, otherwise seconds since death.</summary>
        public float DeathTime;
        /// <summary>&lt; 0 waiting to emerge, 0..1 growing in, &gt;= 1 fully out.</summary>
        public float Emerge;
        public uint ObjectiveBit; // Zero for ordinary ambient swarms.
        public byte Burnt;
        public byte Settled;
        public byte Remove;
        public byte Pad;

        public bool IsAlive => DeathTime < 0f;
    }

    /// <summary>Per-instance GPU data. Layout must match RoachInstance in CockroachInstanced.shader.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RoachInstanceData
    {
        public float4 PositionScale; // xyz world position, w uniform scale (0 = hidden)
        public float4 ForwardPhase;  // xyz forward, w gait phase (radians)
        public float4 UpDeath;       // xyz up, w death 0..1
        public float4 Misc;          // x burnt, y tint, z seed, w twitch decay 0..1

        public const int Stride = 64;
    }

    public enum RoachKillKind : byte
    {
        Bullet = 0,
        Melee = 1,
        Stomp = 2,
        Fire = 3,
        Stride = 4,
        Impact = 5,
    }

    /// <summary>A weapon or foot contact capsule (segment + radius). Sent over the network.</summary>
    public struct RoachKillShape : INetworkSerializeByMemcpy
    {
        public Vector3 A;
        public Vector3 B;
        public float Radius;
        public byte Kind;

        public RoachKillShape(Vector3 a, Vector3 b, float radius, RoachKillKind kind)
        {
            A = a;
            B = b;
            Radius = radius;
            Kind = (byte)kind;
        }
    }

    public struct RoachSimParams
    {
        public float3 Nest;
        public float DeltaTime;
        public float Time;
        public float MoveSpeed;
        public float Acceleration;
        public float TurnRate;
        public float AggroRangeSq;
        public float DespawnDistanceSq;
        public float ChaseSpread;
        public float SurroundRadius;
        public float SeparationRadius;
        public float SeparationStrength;
        public float WiggleRadians;
        public float WiggleFrequency;
        public float RoachLength;
        public float StrideLengthPerMetre;
        public float MaxGaitRadPerSec;
        public float EmergeRate;
        public float CorpseDuration;
        public float BiteRadius;
        public float GroundProbeHeight;
        public float GroundProbeDistance;
    }

    internal static class RoachGrid
    {
        public static int Hash(int2 cell) => (cell.x * 73856093) ^ (cell.y * 19349663);
        public static int2 Cell(float3 p, float cellSize) => (int2)math.floor(p.xz / cellSize);
    }

    [BurstCompile]
    public struct BuildRoachGridJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<RoachState> Roaches;
        public float CellSize;
        public NativeParallelMultiHashMap<int, int>.ParallelWriter Grid;

        public void Execute(int index)
        {
            RoachState r = Roaches[index];
            if (!r.IsAlive || r.Emerge < 0f) return;
            Grid.Add(RoachGrid.Hash(RoachGrid.Cell(r.Position, CellSize)), index);
        }
    }

    [BurstCompile]
    public struct SteerRoachesJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<RoachState> Current;
        [WriteOnly] public NativeArray<RoachState> Next;
        [ReadOnly] public NativeParallelMultiHashMap<int, int> Grid;
        /// <summary>xyz player position, w = 1 when a valid living target.</summary>
        [ReadOnly] public NativeArray<float4> Targets;
        public RoachSimParams P;

        public void Execute(int i)
        {
            RoachState s = Current[i];
            float dt = P.DeltaTime;

            if (!s.IsAlive)
            {
                s.DeathTime += dt;
                s.Velocity = float3.zero;
                if (s.DeathTime > P.CorpseDuration) s.Remove = 1;
                Next[i] = s;
                return;
            }

            if (s.Emerge < 1f)
            {
                s.Emerge += dt * P.EmergeRate;
                if (s.Emerge < 0f)
                {
                    Next[i] = s;
                    return;
                }
            }

            // Nearest living target.
            float bestSq = float.MaxValue;
            float3 target = float3.zero;
            bool anyTarget = false;
            for (int t = 0; t < Targets.Length; t++)
            {
                float4 tg = Targets[t];
                if (tg.w < 0.5f) continue;
                // A quest swarm stays near its nest, even when everyone leaves the farm.
                if (s.ObjectiveBit != 0 && math.distancesq(tg.xz, P.Nest.xz) > 18f * 18f) continue;
                anyTarget = true;
                float3 d = tg.xyz - s.Position;
                float dsq = d.x * d.x + d.z * d.z;
                if (dsq < bestSq)
                {
                    bestSq = dsq;
                    target = tg.xyz;
                }
            }

            if (s.ObjectiveBit == 0 && anyTarget && bestSq > P.DespawnDistanceSq)
            {
                s.Remove = 1;
                Next[i] = s;
                return;
            }

            bool returning = s.ObjectiveBit != 0 && !anyTarget;
            if (returning)
            {
                target = P.Nest;
                bestSq = math.distancesq(s.Position.xz, target.xz);
            }
            float speed;
            float3 desired;
            if (returning || (anyTarget && bestSq < P.AggroRangeSq))
            {
                float dist = math.sqrt(bestSq);
                // Far away: fan out laterally so the swarm reads as a wide carpet. Close: surround.
                // Close slot: uniform over a disc (sqrt) so density stays even however many roaches arrive.
                float radius = P.SurroundRadius;
                float closeRing = radius * math.sqrt(0.02f + 0.98f * math.frac(s.Seed * 7.31f));
                if (s.ObjectiveBit != 0 && !returning)
                {
                    // Stagger each rush. Pull back beyond the bite radius between contacts.
                    float cycle = math.frac(P.Time * .43f + s.Seed * 13.1f);
                    float rush = math.smoothstep(.1f, .34f, cycle) * (1f - math.smoothstep(.54f, .90f, cycle));
                    closeRing = math.lerp(1.55f + .65f * s.Seed, P.BiteRadius * .48f, rush);
                }
                float ring = dist > 4f
                    ? math.max(closeRing, math.min(dist * 0.3f, P.ChaseSpread))
                    : closeRing;
                float3 orbit = target + new float3(math.cos(s.OrbitAngle), 0f, math.sin(s.OrbitAngle)) * ring;
                float3 to = orbit - s.Position;
                to.y = 0f;
                float toLen = math.length(to);
                desired = toLen > 1e-4f ? to / toLen : float3.zero;
                speed = P.MoveSpeed * s.SpeedMul;
                if (dist < 4f) speed *= math.saturate(toLen * 2.5f) * 0.8f + 0.2f;
                // Slowly drift the orbit slot so close roaches keep crawling around the player.
                s.OrbitAngle += dt * (0.6f + math.frac(s.Seed * 3.7f)) * (math.frac(s.Seed * 11.3f) > 0.5f ? 1f : -1f);
            }
            else
            {
                float a = s.Seed * 6.2831f + P.Time * 0.25f * (0.5f + math.frac(s.Seed * 5.1f));
                desired = new float3(math.cos(a), 0f, math.sin(a));
                speed = P.MoveSpeed * 0.25f * s.SpeedMul;
            }

            // Erratic zig-zag.
            float wig = math.sin(P.Time * P.WiggleFrequency * (0.7f + s.SpeedMul * 0.6f) + s.Seed * 50f) * P.WiggleRadians;
            float cw = math.cos(wig), sw = math.sin(wig);
            desired = new float3(desired.x * cw - desired.z * sw, 0f, desired.x * sw + desired.z * cw);

            // Separation from neighbours via spatial hash.
            float3 push = float3.zero;
            float cellSize = P.SeparationRadius;
            int2 c = RoachGrid.Cell(s.Position, cellSize);
            int checks = 0;
            for (int ox = -1; ox <= 1; ox++)
            for (int oz = -1; oz <= 1; oz++)
            {
                if (Grid.TryGetFirstValue(RoachGrid.Hash(c + new int2(ox, oz)), out int j, out var it))
                {
                    do
                    {
                        if (j == i) continue;
                        if (++checks > 16) break;
                        float3 d = s.Position - Current[j].Position;
                        d.y = 0f;
                        float dsq = math.lengthsq(d);
                        if (dsq < P.SeparationRadius * P.SeparationRadius && dsq > 1e-8f)
                        {
                            float dl = math.sqrt(dsq);
                            push += d / dl * (1f - dl / P.SeparationRadius);
                        }
                    } while (Grid.TryGetNextValue(out j, ref it));
                }
            }

            float3 desiredVel = desired * speed + push * P.SeparationStrength;
            s.Velocity += (desiredVel - s.Velocity) * math.saturate(P.Acceleration * dt);
            s.Velocity.y = 0f;
            s.Position += s.Velocity * dt;

            float v = math.length(s.Velocity);
            if (v > 0.05f)
            {
                float3 dir = s.Velocity / v;
                s.Forward = math.normalizesafe(math.lerp(s.Forward, dir, math.saturate(P.TurnRate * dt)), dir);
            }

            float roachLen = P.RoachLength * s.SizeMul;
            float stride = math.max(1e-3f, P.StrideLengthPerMetre * roachLen);
            float gaitRate = math.min(v / stride * 6.2831f, P.MaxGaitRadPerSec);
            s.Phase = math.fmod(s.Phase + gaitRate * dt, 6.2831853f * 64f);

            Next[i] = s;
        }
    }

    [BurstCompile]
    public struct BuildGroundRaysJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<RoachState> Roaches;
        [WriteOnly] public NativeArray<RaycastCommand> Commands;
        public QueryParameters Query;
        public PhysicsScene Scene;
        public float ProbeHeight;
        public float ProbeDistance;

        public void Execute(int i)
        {
            RoachState r = Roaches[i];
            // Authored nests already sit on the floor. A sky probe would put indoor waves on the roof.
            bool local = r.Settled != 0 || r.ObjectiveBit != 0;
            float h = local ? ProbeHeight : 40f;
            float d = local ? ProbeDistance : 80f;
            Commands[i] = new RaycastCommand(Scene, (Vector3)(r.Position + new float3(0f, h, 0f)), Vector3.down, Query, d);
        }
    }

    [BurstCompile]
    public struct ApplyGroundAndWriteInstancesJob : IJobParallelFor
    {
        public NativeArray<RoachState> Roaches;
        [ReadOnly] public NativeArray<RaycastHit> Hits;
        [WriteOnly] public NativeArray<RoachInstanceData> Instances;
        public RoachSimParams P;

        public void Execute(int i)
        {
            RoachState s = Roaches[i];
            RaycastHit hit = Hits[i];
            float3 n = hit.normal;
            bool hasHit = math.lengthsq(n) > 0.5f;

            if (hasHit)
            {
                s.Position.y = hit.point.y;
                s.Settled = 1;
            }
            else
            {
                n = new float3(0f, 1f, 0f);
            }

            if (s.IsAlive)
                s.Up = math.normalizesafe(math.lerp(s.Up, n, math.saturate(P.DeltaTime * 14f)), n);
            else
                s.Up = n; // keep the crushed shell and stain flush with the surface

            Roaches[i] = s;

            float scale = P.RoachLength * s.SizeMul;
            if (s.Emerge < 0f || s.Settled == 0) scale = 0f;
            else if (s.Emerge < 1f) scale *= math.smoothstep(0f, 1f, s.Emerge);

            float death = 0f, decay = 0f;
            if (!s.IsAlive)
            {
                death = math.saturate(s.DeathTime * 18f);
                decay = math.saturate(s.DeathTime / 2.5f);
                float sink = math.saturate((P.CorpseDuration - s.DeathTime) / 0.6f);
                scale *= sink;
            }

            Instances[i] = new RoachInstanceData
            {
                PositionScale = new float4(s.Position + n * (0.002f), scale),
                ForwardPhase = new float4(s.Forward, s.Phase),
                UpDeath = new float4(s.Up, death),
                Misc = new float4(s.Burnt, math.frac(s.Seed * 13.7f), math.frac(s.Seed * 3.3f), decay),
            };
        }
    }

    [BurstCompile]
    public struct ApplyKillShapesJob : IJob
    {
        public NativeArray<RoachState> Roaches;
        [ReadOnly] public NativeArray<RoachKillShape> Shapes;
        /// <summary>[0] = kill count, written as float bits; position of first kill in [1..3].</summary>
        public NativeArray<float> Result;
        public float RoachLength;
        public bool RemoteClient;

        public void Execute()
        {
            int killed = 0;
            for (int k = 0; k < Shapes.Length; k++)
            {
                RoachKillShape sh = Shapes[k];
                var kind = (RoachKillKind)sh.Kind;
                float3 a = sh.A, ab = (float3)sh.B - a;
                float len2 = math.lengthsq(ab);
                int nearest = -1;
                float best = float.MaxValue;
                for (int i = 0; i < Roaches.Length; i++)
                {
                    RoachState r = Roaches[i];
                    if (!r.IsAlive || r.Emerge < .3f || r.Settled == 0) continue;
                    bool crop = r.ObjectiveBit != 0;
                    // Only a direct contact counts on the farm. A bullet also reports an
                    // impact splash and walking reports strides, both for ambient swarms.
                    if (crop && (RemoteClient || kind == RoachKillKind.Impact || kind == RoachKillKind.Stride)) continue;

                    float size = RoachLength * r.SizeMul;
                    float3 center = r.Position + r.Up * (size * .1f);
                    float t = len2 > 1e-8f ? math.saturate(math.dot(center - a, ab) / len2) : 0f;
                    float distanceSq = math.lengthsq(center - (a + ab * t));
                    float radius = crop && kind == RoachKillKind.Stomp ? math.min(sh.Radius, .26f) : sh.Radius;
                    if (distanceSq > math.square(radius + size * .4f)) continue;
                    if (!crop || kind == RoachKillKind.Fire)
                    {
                        Crush(i, kind, ref killed);
                        continue;
                    }
                    // One target per pellet, swing or landing, even in a dense cluster.
                    float score = kind == RoachKillKind.Bullet ? t : distanceSq;
                    if (score < best) { best = score; nearest = i; }
                }
                if (nearest >= 0) Crush(nearest, kind, ref killed);
            }
            Result[0] = killed;
        }

        private void Crush(int index, RoachKillKind kind, ref int killed)
        {
            var r = Roaches[index];
            r.DeathTime = 0f;
            r.Velocity = float3.zero;
            r.Burnt = (byte)(kind == RoachKillKind.Fire ? 1 : 0);
            Roaches[index] = r;
            if (killed++ != 0) return;
            Result[1] = r.Position.x;
            Result[2] = r.Position.y;
            Result[3] = r.Position.z;
        }
    }
}
