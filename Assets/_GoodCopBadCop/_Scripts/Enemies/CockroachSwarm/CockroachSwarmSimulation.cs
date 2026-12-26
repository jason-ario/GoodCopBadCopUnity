using System;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace GoodCopBadCop.CockroachSwarm
{
    /// <summary>
    /// Owns the native roach state and schedules the Burst job chain:
    /// grid build -> steer -> ground raycasts -> ground apply + instance write.
    /// Plain C#; driven by <see cref="CockroachSwarmManager"/>. Every machine runs its own copy,
    /// seeded identically per spawn, so the swarm needs no per-roach network traffic.
    /// </summary>
    public sealed class CockroachSwarmSimulation : IDisposable
    {
        private readonly CockroachSwarmConfig _config;
        private NativeList<RoachState> _current;
        private NativeList<RoachState> _next;
        private NativeList<RoachInstanceData> _instances;
        private NativeList<RaycastCommand> _rayCommands;
        private NativeList<RaycastHit> _rayHits;
        private NativeParallelMultiHashMap<int, int> _grid;
        private NativeArray<float4> _targets;
        private NativeList<RoachKillShape> _pendingKills;
        private NativeArray<float> _killResult;
        private JobHandle _handle;
        private bool _scheduled;
        private int _instanceCount;
        private int _queryLayerMask;
        private Vector3 _nest;
        public uint Survivors { get; private set; }
        public bool RemoteClient { get; set; }

        // Stable bits survive swap-back removals. Only deaths in this group advance the shared task.
        public void SetObjectiveSwarm(Vector3 center, uint mask)
        {
            if (mask == Survivors) return;
            Complete();
            _nest = center;
            for (int i = 0; i < _current.Length; i++)
            {
                var r = _current[i];
                if (!r.IsAlive || r.ObjectiveBit == 0 || (r.ObjectiveBit & mask) != 0) continue;
                r.DeathTime = 0;
                r.Velocity = float3.zero;
                _current[i] = r;
            }
            uint add = mask & ~Survivors;
            for (uint bit = 1; add != 0 && bit != 0; bit <<= 1)
            {
                if ((add & bit) == 0) continue;
                Spawn(center, 1, .32f, unchecked(bit * 2654435761u), bit);
                add &= ~bit;
            }
            Survivors = mask;
        }

        public const int MaxTargets = 16;

        public CockroachSwarmSimulation(CockroachSwarmConfig config, int groundMask)
        {
            _config = config;
            _queryLayerMask = groundMask;
            _current = new NativeList<RoachState>(256, Allocator.Persistent);
            _next = new NativeList<RoachState>(256, Allocator.Persistent);
            _instances = new NativeList<RoachInstanceData>(256, Allocator.Persistent);
            _rayCommands = new NativeList<RaycastCommand>(256, Allocator.Persistent);
            _rayHits = new NativeList<RaycastHit>(256, Allocator.Persistent);
            _grid = new NativeParallelMultiHashMap<int, int>(256, Allocator.Persistent);
            _targets = new NativeArray<float4>(MaxTargets, Allocator.Persistent);
            _pendingKills = new NativeList<RoachKillShape>(32, Allocator.Persistent);
            _killResult = new NativeArray<float>(4, Allocator.Persistent);
        }

        /// <summary>Roaches currently simulated (alive, emerging or corpses). Valid only after <see cref="Complete"/>.</summary>
        public int Count => _current.Length;
        public NativeArray<RoachState> Roaches => _current.AsArray();
        public NativeArray<RoachInstanceData> Instances => _instances.AsArray();
        public int InstanceCount => _instanceCount;

        /// <summary>Adds a deterministic batch of roaches around <paramref name="center"/>. Call only when no job is running.</summary>
        public int Spawn(Vector3 center, int count, float radius, uint seed, uint objectiveBit = 0)
        {
            Complete();
            int room = Mathf.Max(0, _config.maxRoaches - _current.Length);
            if (objectiveBit == 0) count = Mathf.Min(count, room);
            if (count <= 0) return 0;

            var rng = new Unity.Mathematics.Random(seed == 0 ? 1u : seed);
            float emergeRate = 1f / Mathf.Max(0.01f, _config.emergeDuration);
            for (int i = 0; i < count; i++)
            {
                float2 disk = rng.NextFloat2Direction() * math.sqrt(rng.NextFloat()) * radius;
                float heading = rng.NextFloat(0f, 2f * math.PI);
                var r = new RoachState
                {
                    Position = (float3)center + new float3(disk.x, 0f, disk.y),
                    Forward = new float3(math.cos(heading), 0f, math.sin(heading)),
                    Up = new float3(0f, 1f, 0f),
                    Phase = rng.NextFloat(0f, 6.283f),
                    SpeedMul = 1f + rng.NextFloat(-_config.speedVariance, _config.speedVariance),
                    // Mission roaches must be individually readable from a standing player's view.
                    SizeMul = (objectiveBit == 0 ? 1f : 2.5f) * (1f + rng.NextFloat(-_config.sizeVariance, _config.sizeVariance) * .5f),
                    OrbitAngle = rng.NextFloat(0f, 2f * math.PI),
                    Seed = rng.NextFloat(),
                    ObjectiveBit = objectiveBit,
                    DeathTime = -1f,
                    // Negative emerge = waiting; converted from seconds of stagger to emerge units.
                    Emerge = -rng.NextFloat(0f, _config.emergeStagger) * emergeRate,
                };
                _current.Add(r);
            }
            return count;
        }

        public void Clear()
        {
            Complete();
            _current.Clear();
            Survivors = 0;
            _instanceCount = 0;
        }

        public void QueueKill(RoachKillShape shape)
        {
            _pendingKills.Add(shape);
        }

        public void SetTargets(ReadOnlySpan<Vector4> targets)
        {
            Complete();
            for (int i = 0; i < MaxTargets; i++)
                _targets[i] = i < targets.Length ? (float4)targets[i] : float4.zero;
        }

        /// <summary>Schedules this frame's simulation. Results are read after <see cref="Complete"/>.</summary>
        public void Schedule(float deltaTime, float time)
        {
            Complete();
            int n = _current.Length;
            if (n == 0)
            {
                _instanceCount = 0;
                return;
            }

            _next.ResizeUninitialized(n);
            _instances.ResizeUninitialized(n);
            _rayCommands.ResizeUninitialized(n);
            _rayHits.ResizeUninitialized(n);
            _grid.Clear();
            if (_grid.Capacity < n) _grid.Capacity = n * 2;

            RoachSimParams p = BuildParams(deltaTime, time);

            JobHandle grid = new BuildRoachGridJob
            {
                Roaches = _current.AsArray(),
                CellSize = p.SeparationRadius,
                Grid = _grid.AsParallelWriter(),
            }.Schedule(n, 128);

            JobHandle steer = new SteerRoachesJob
            {
                Current = _current.AsArray(),
                Next = _next.AsArray(),
                Grid = _grid,
                Targets = _targets,
                P = p,
            }.Schedule(n, 64, grid);

            JobHandle rays = new BuildGroundRaysJob
            {
                Roaches = _next.AsArray(),
                Commands = _rayCommands.AsArray(),
                Query = new QueryParameters(_queryLayerMask, false, QueryTriggerInteraction.Ignore, false),
                Scene = Physics.defaultPhysicsScene,
                ProbeHeight = p.GroundProbeHeight,
                ProbeDistance = p.GroundProbeDistance,
            }.Schedule(n, 128, steer);

            JobHandle cast = RaycastCommand.ScheduleBatch(_rayCommands.AsArray(), _rayHits.AsArray(), 64, 1, rays);

            _handle = new ApplyGroundAndWriteInstancesJob
            {
                Roaches = _next.AsArray(),
                Hits = _rayHits.AsArray(),
                Instances = _instances.AsArray(),
                P = p,
            }.Schedule(n, 128, cast);

            _scheduled = true;
            _instanceCount = n;
        }

        /// <summary>
        /// Completes the in-flight frame, swaps buffers, applies queued kills and removes finished roaches.
        /// Returns the number of roaches killed by queued shapes (and the first kill position).
        /// </summary>
        public int Complete(out Vector3 firstKillPosition)
        {
            firstKillPosition = default;
            if (_scheduled)
            {
                _handle.Complete();
                _scheduled = false;
                (_current, _next) = (_next, _current);
            }

            int killed = 0;
            if (_pendingKills.Length > 0 && _current.Length > 0)
            {
                new ApplyKillShapesJob
                {
                    Roaches = _current.AsArray(),
                    Shapes = _pendingKills.AsArray(),
                    Result = _killResult,
                    RoachLength = _config.roachLength,
                    RemoteClient = RemoteClient,
                }.Run();
                killed = (int)_killResult[0];
                firstKillPosition = new Vector3(_killResult[1], _killResult[2], _killResult[3]);
            }
            _pendingKills.Clear();

            if (killed > 0 && Survivors != 0)
                for (int i = 0; i < _current.Length; i++)
                    if (!_current[i].IsAlive) Survivors &= ~_current[i].ObjectiveBit;

            // Swap-back removal. Instance data already rendered this frame is unaffected.
            for (int i = _current.Length - 1; i >= 0; i--)
                if (_current[i].Remove != 0)
                    _current.RemoveAtSwapBack(i);

            return killed;
        }

        public void Complete()
        {
            if (!_scheduled) return;
            _handle.Complete();
            _scheduled = false;
            (_current, _next) = (_next, _current);
        }

        private RoachSimParams BuildParams(float dt, float time)
        {
            CockroachSwarmConfig c = _config;
            return new RoachSimParams
            {
                Nest = _nest,
                DeltaTime = Mathf.Min(dt, 0.1f),
                Time = time,
                MoveSpeed = c.moveSpeed,
                Acceleration = c.acceleration,
                TurnRate = c.turnRate,
                AggroRangeSq = c.aggroRange * c.aggroRange,
                DespawnDistanceSq = c.despawnDistance * c.despawnDistance,
                ChaseSpread = c.chaseSpread,
                SurroundRadius = Mathf.Max(0.3f, c.surroundRadius),
                SeparationRadius = Mathf.Max(0.02f, c.separationRadius),
                SeparationStrength = c.separationStrength,
                WiggleRadians = c.wiggleAngle * Mathf.Deg2Rad,
                WiggleFrequency = c.wiggleFrequency,
                RoachLength = c.roachLength,
                StrideLengthPerMetre = c.strideLengthPerMetre,
                MaxGaitRadPerSec = c.maxGaitHz * 2f * Mathf.PI,
                EmergeRate = 1f / Mathf.Max(0.01f, c.emergeDuration),
                CorpseDuration = c.corpseDuration,
                BiteRadius = c.biteRadius,
                GroundProbeHeight = c.groundProbeHeight,
                GroundProbeDistance = c.groundProbeDistance,
            };
        }

        public void Dispose()
        {
            _handle.Complete();
            _scheduled = false;
            if (_current.IsCreated) _current.Dispose();
            if (_next.IsCreated) _next.Dispose();
            if (_instances.IsCreated) _instances.Dispose();
            if (_rayCommands.IsCreated) _rayCommands.Dispose();
            if (_rayHits.IsCreated) _rayHits.Dispose();
            if (_grid.IsCreated) _grid.Dispose();
            if (_targets.IsCreated) _targets.Dispose();
            if (_pendingKills.IsCreated) _pendingKills.Dispose();
            if (_killResult.IsCreated) _killResult.Dispose();
        }
    }
}
