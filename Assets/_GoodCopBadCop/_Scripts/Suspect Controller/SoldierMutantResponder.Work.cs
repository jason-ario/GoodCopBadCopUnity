using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using Duty = GuardPurchasePoint.Duty;

[Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
public partial class SoldierMutantResponder
{
    // Only the server chooses targets. Players remain free to finish a reserved job.
    private static readonly HashSet<NetworkBehaviour> Claimed = new();
    private Duty _duty;
    private NetworkBehaviour _work;
    private GraffitiInteractable _scrubbing;
    private TrashBag _bag;
    private Mop _mop;
    private DumpsterInteractable _dumpster;
    private float _searchAt, _contactAt, _progressBy, _lastDistance;
    private NetworkBehaviour _blocked;
    private float _retryBlockedAt;
    private Vector3 _destination, _lastProgressPosition;
    private NavMeshPath _workPath;

    // The yard, the outer patrol lane and the shift gate are separate baked surfaces.
    // Walk the short gaps privately, as deployment does, without adding links for mutants.
    // Ordered from home outwards. The outer post needs two crossings to reach
    // the perimeter, while the guard stationed inside the shift gate needs none.
    private readonly List<(Vector3 From, Vector3 To, GateStartShiftController Gate)> _crossings = new(2);
    private int _region, _yardRegion, _fenceRegion;
    private bool _walkingToCrossing;
    private Vector3? _homeVia;
    private NavMeshQueryFilter _filter;

    private int WorkRegion => _duty == Duty.Fence ? _fenceRegion : _yardRegion;
    private Vector3 ReturnPoint => _region > 0 ? _crossings[_region - 1].To : _approach ?? _postPosition;
    private Vector3 WalkPoint => !_walkingToCrossing ? _destination :
        _region < WorkRegion ? _crossings[_region].From : _crossings[_region - 1].To;

    private void ConfigureWorkRoute()
    {
        _filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = _agent.areaMask };
        _crossings.Clear();
        _region = _yardRegion = _fenceRegion = 0;
        if (_spawnedByPurchasePoint.TryGetWorkPassage(out var start, out var end, out var gate, out var via))
        {
            AddCrossing(start, end, gate);
            if (via.HasValue && NavMesh.SamplePosition(via.Value, out var turn, 2f, _filter))
                _homeVia = turn.position;
        }
        _yardRegion = _crossings.Count;
        if (gate != null) return; // The post is already on the fence side.
        if (GuardPurchasePoint.TryGetShiftPassage(out var yard, out var perimeter, out var shiftGate))
            AddCrossing(yard, perimeter, shiftGate);
        _fenceRegion = _crossings.Count;
    }

    private void AddCrossing(Vector3 start, Vector3 end, GateStartShiftController gate)
    {
        if (NavMesh.SamplePosition(start, out var from, .65f, _filter) &&
            NavMesh.SamplePosition(end, out var to, .65f, _filter))
            _crossings.Add((from.position, to.position, gate));
    }

    private void StartWorkWalk()
    {
        EquipWorkTool();
        _state = State.Working;
        _walkingToCrossing = _region != WorkRegion;
        _agent.stoppingDistance = 0.12f;
        _agent.isStopped = false;
        _agent.SetDestination(WalkPoint);
        _lastDistance = float.PositiveInfinity;
        _lastProgressPosition = transform.position;
        _progressBy = Time.time + 6f;
        _contactAt = 0;
    }

    private void StartWorkCrossing()
    {
        bool outward = _state == State.Working && _region < WorkRegion;
        var crossing = _crossings[outward ? _region : _region - 1];
        _passage = crossing.Gate;
        _gateExit = outward ? crossing.To : crossing.From;
        StartCoroutine(CrossShiftGate(outward ? 1 : -1));
    }

    private void UpdateDuty()
    {
        if (_duty != _spawnedByPurchasePoint.Assignment)
        {
            StopDuty();
            if (_state == State.Working) BeginReturning();
            _duty = _spawnedByPurchasePoint.Assignment;
            _searchAt = 0;
        }

        if (_state == State.Pursuing || _state == State.Engaging)
        {
            _workPose.Value = WorkPose.Rifle;
            return;
        }
        if (_duty == Duty.Security || Time.time < _throwEnd) return;

        if (_state == State.Working)
        {
            TickWork();
            return;
        }

        if (Time.time < _searchAt) return;
        _searchAt = Time.time + 1.5f;
        if (FindWork()) StartWorkWalk();
        else _workPose.Value = WorkPose.Rifle;
    }

    private bool FindWork()
    {
        float nearest = float.PositiveInfinity;
        if (_duty == Duty.Trash)
        {
            var task = TakeOutTrashTask.Instance;
            if (_bag == null && (task == null || !task.IsActive)) return false;
            // Don't collect anything until there is a reachable place to deposit it.
            if (_dumpster == null || !_dumpster.IsSpawned || !_dumpster.isActiveAndEnabled)
            {
                foreach (var bin in FindObjectsByType<DumpsterInteractable>())
                {
                    if (!bin.IsSpawned || !bin.isActiveAndEnabled || !Reachable(bin, out _)) continue;
                    _dumpster = bin;
                    break;
                }
            }
            if (_dumpster == null || !_dumpster.IsSpawned || !_dumpster.isActiveAndEnabled) return false;
            if (task != null && task.IsActive && (_bag == null || !_bag.IsFull))
            {
                Consider<JunkItem>(task.SpawnedJunk, ref nearest);
                Consider<JunkItem>(task.ExistingJunk, ref nearest);
            }
            if (_work == null && _bag != null && _bag.JunkCount == 0)
            {
                _bag.NetworkObject.Despawn();
                _bag = null;
            }
            if (_work == null && _bag != null)
            {
                if (!Reachable(_dumpster, out _destination))
                {
                    _dumpster = null;
                    return false;
                }
                _work = _dumpster;
                return true;
            }
        }
        else if (_duty == Duty.Fence)
        {
            var task = FenceRepairTask.Instance;
            if (task == null || task.GuardTargets == null) return false;
            foreach (var fence in task.GuardTargets) Consider(fence, ref nearest);
        }
        else if (_duty == Duty.Graffiti)
        {
            var task = CleanGraffitiTask.Instance;
            if (task == null || !task.IsActive) return false;
            Consider<GraffitiInteractable>(task.GuardTargets, ref nearest);
        }
        return _work != null && Claimed.Add(_work);
    }

    private void Consider<T>(IReadOnlyList<NetworkObject> objects, ref float nearest) where T : NetworkBehaviour
    {
        foreach (var obj in objects)
        {
            if (obj != null && obj.IsSpawned && obj.TryGetComponent(out T target))
                Consider(target, ref nearest);
        }
    }

    private void Consider(NetworkBehaviour target, ref float nearest)
    {
        if (!Available(target) || Claimed.Contains(target) ||
            (target == _blocked && Time.time < _retryBlockedAt)) return;
        float distance = (target.transform.position - transform.position).sqrMagnitude;
        if (distance >= nearest || !Reachable(target, out var point)) return;
        nearest = distance;
        _work = target;
        _destination = point;
    }

    private static bool Available(NetworkBehaviour target)
    {
        if (target == null || !target.IsSpawned || !target.isActiveAndEnabled) return false;
        if (target is PerimiterFence fence) return fence.IsBroken;
        if (target is JunkItem junk)
            return junk.CanBeCollected && junk.IsTaskRequired.Value &&
                   TakeOutTrashTask.Instance != null && TakeOutTrashTask.Instance.IsActive;
        if (target is GraffitiInteractable)
            return CleanGraffitiTask.Instance != null && CleanGraffitiTask.Instance.IsActive;
        return target is DumpsterInteractable;
    }

    // Dumpster roots are offset from their visible meshes. Use the same point as player throws.
    private Vector3 WorkPosition(NetworkBehaviour target) =>
        target switch
        {
            DumpsterInteractable bin => bin.GetDepositWorldPosition(),
            PerimiterFence fence => fence.transform.position + Vector3.up * 1.6f +
                Vector3.Project(_destination - fence.transform.position, fence.transform.right),
            _ => target.transform.position
        };

    private bool Reachable(NetworkBehaviour target, out Vector3 point)
    {
        point = default;
        var source = _region == WorkRegion ? transform.position :
            _region < WorkRegion ? _crossings[WorkRegion - 1].To : _crossings[WorkRegion].From;
        var origin = target is PerimiterFence ? target.transform.position : WorkPosition(target);
        // Wall anchors run as high as 4.5 m. Approach from the painted side with
        // room for the mop, rather than walking up against the wall.
        origin.y = source.y;
        if (target is PerimiterFence)
        {
            // Approach either face from the reachable side of the perimeter.
            _workPath ??= new NavMeshPath();
            var normal = Vector3.ProjectOnPlane(target.transform.forward, Vector3.up).normalized;
            if (Vector3.Dot(source - origin, normal) < 0) normal = -normal;
            for (int i = 0; i < 10; i++)
            {
                // Aim for a post that still stands when the chain link has collapsed.
                float lateral = (i / 2) switch { 0 => 2.48f, 1 => -2.48f, 2 => 1.5f, 3 => -1.5f, _ => 0f };
                var approach = origin + target.transform.right * lateral + normal * (i % 2 == 0 ? 1.18f : -1.18f);
                if (!NavMesh.SamplePosition(approach, out var hit, .45f, _filter) ||
                    !NavMesh.CalculatePath(source, hit.position, _filter, _workPath) ||
                    _workPath.status != NavMeshPathStatus.PathComplete) continue;
                point = hit.position;
                return true;
            }
            return false;
        }
        if (target is GraffitiInteractable)
        {
            // Some wall anchors sit behind dumpsters. Try progressively longer pole reaches.
            _workPath ??= new NavMeshPath();
            for (float distance = 1.2f; distance <= 3.6f; distance += 0.45f)
            {
                var approach = origin - target.transform.forward * distance;
                if (!NavMesh.SamplePosition(approach, out var wall, 0.55f, _filter) ||
                    !NavMesh.CalculatePath(source, wall.position, _filter, _workPath) ||
                    _workPath.status != NavMeshPathStatus.PathComplete) continue;
                point = wall.position;
                return true;
            }
            return false;
        }
        float radius = target is DumpsterInteractable ? 2.5f : 1.45f;
        _workPath ??= new NavMeshPath();
        // Give large junk (especially fallen chairs) clearance even as the agent
        // decelerates. Prefer the near side, then try other reachable sides.
        if (target is JunkItem)
        {
            Vector3 towardGuard = (source - origin).normalized;
            if (towardGuard == Vector3.zero) towardGuard = -transform.forward;
            for (int i = 0; i < 8; i++)
            {
                int step = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
                var approach = origin + Quaternion.Euler(0, step * 45f, 0) * towardGuard * 1.15f;
                if (!NavMesh.SamplePosition(approach, out var pickup, 0.24f, _filter) ||
                    !NavMesh.CalculatePath(source, pickup.position, _filter, _workPath) ||
                    _workPath.status != NavMeshPathStatus.PathComplete) continue;
                point = pickup.position;
                return true;
            }
        }
        // Fallback for edges of the mesh and dumpsters placed over unwalkable ground.
        for (int i = 0; i < 9; i++)
        {
            var offset = i == 0 ? Vector3.zero :
                Quaternion.Euler(0, 45 * i, 0) * Vector3.forward * (radius * 0.8f);
            if (!NavMesh.SamplePosition(origin + offset, out var hit, i == 0 ? radius : 0.6f, _filter) ||
                (hit.position - origin).sqrMagnitude > radius * radius ||
                !NavMesh.CalculatePath(source, hit.position, _filter, _workPath) ||
                _workPath.status != NavMeshPathStatus.PathComplete) continue;
            point = hit.position;
            return true;
        }
        return false;
    }

    private void TickWork()
    {
        if (!Available(_work) || (_work is DumpsterInteractable && _bag == null))
        {
            FinishWork();
            return;
        }
        if (Time.time > _progressBy)
        {
            _blocked = _work;
            _retryBlockedAt = Time.time + 15f;
            if (_work == _dumpster) _dumpster = null;
            FinishWork();
            return;
        }
        if (_agent.pathPending) return;
        var goal = WalkPoint;
        float arrival = _agent.stoppingDistance + 0.23f;
        if ((goal - transform.position).sqrMagnitude > arrival * arrival)
        {
            // Long routes around the patrol lane can report Infinity even on a
            // complete path. Keep the reservation while the guard is moving.
            float remaining = _agent.remainingDistance;
            if (remaining < _lastDistance - 0.25f ||
                (float.IsInfinity(remaining) &&
                 (transform.position - _lastProgressPosition).sqrMagnitude > 0.25f))
            {
                _lastDistance = remaining;
                _lastProgressPosition = transform.position;
                _progressBy = Time.time + 6f;
            }
            if (_agent.velocity.sqrMagnitude > 0.01f) FaceDirection(transform.position + _agent.velocity);
            return;
        }

        if (_walkingToCrossing)
        {
            StartWorkCrossing();
            return;
        }

        var target = WorkPosition(_work);
        var delta = target - transform.position;
        float reach = _work is GraffitiInteractable ? 4.4f : _work is DumpsterInteractable ? 2.9f : 1.85f;
        float height = _work is GraffitiInteractable ? 5f : 3f;
        if (Mathf.Abs(delta.y) > height || new Vector2(delta.x, delta.z).sqrMagnitude > reach * reach)
        {
            _blocked = _work;
            _retryBlockedAt = Time.time + 15f;
            FinishWork();
            return;
        }
        _agent.isStopped = true;
        FaceDirection(target);
        if (_contactAt == 0)
        {
            _contactAt = Time.time + (_work is PerimiterFence ? .3f : .75f);
            if (_work is PerimiterFence) _workPose.Value = WorkPose.Strike;
            if (_work is DumpsterInteractable) _workPose.Value = WorkPose.Throw;
            if (_work is GraffitiInteractable) _workPose.Value = WorkPose.Raise;
        }
        if (Time.time < _contactAt) return;

        if (_work is PerimiterFence fence)
        {
            // Same contact delay and per-hit health/feedback as the player hammer.
            if (_workPose.Value == WorkPose.Strike)
            {
                fence.HitWithHammerServerRpc();
                _workPose.Value = WorkPose.Hammer;
                _contactAt = Time.time + .55f;
                _progressBy = Time.time + 6f;
                if (fence.IsRepaired) FinishWork();
            }
            else _contactAt = 0;
            return;
        }
        if (_work is GraffitiInteractable graffiti)
        {
            if (_scrubbing == null)
            {
                _scrubbing = graffiti;
                _workPose.Value = WorkPose.Scrub;
                graffiti.StartScrubServerRpc();
            }
            _progressBy = Time.time + 6f;
            return;
        }
        if (_work is JunkItem junk)
        {
            if (_bag != null) junk.CollectServer(_bag);
        }
        else if (_work is DumpsterInteractable bin)
        {
            bin.TossGuardBag(_bag);
            _workPose.Value = WorkPose.Release;
            _throwEnd = Time.time + 0.52f;
            _bag = null;
        }
        FinishWork();
    }

    private T SpawnTool<T>(Vector3 position) where T : PickableObject
    {
        if (ItemDatabase.Instance == null) return null;
        foreach (var item in ItemDatabase.Instance.allItems)
        {
            if (item == null || item.PickUpPrefab == null || !item.PickUpPrefab.TryGetComponent(out T prefab))
                continue;
            var tool = Instantiate(prefab, position, Quaternion.identity);
            if (tool is not Mop) tool.AssignRuntimeItemIdentity(item);
            tool.NetworkObject.Spawn(destroyWithScene: true);
            if (tool is Mop mop) mop.GuardTool = true;
            tool.LockInteractableNetworked();
            tool.GetComponent<PickableColliderController>().SetHeld();
            if (tool.TryGetComponent(out Rigidbody body)) body.isKinematic = true;
            return tool;
        }
        return null;
    }

    private void FinishWork()
    {
        ReleaseWork();
        BeginReturning();
        _searchAt = 0;
    }

    private void ReleaseWork()
    {
        _walkingToCrossing = false;
        if (_scrubbing != null && _scrubbing.IsSpawned && !NetworkManager.ShutdownInProgress) _scrubbing.StopScrubServerRpc();
        _scrubbing = null;
        if (_mop != null && _mop.IsSpawned && !NetworkManager.ShutdownInProgress) _mop.NetworkObject.Despawn();
        _mop = null;
        if (!ReferenceEquals(_work, null)) Claimed.Remove(_work);
        _work = null;
    }

    private void StopDuty()
    {
        ReleaseWork();
        _throwEnd = 0;
        if (IsSpawned && !NetworkManager.ShutdownInProgress) _workPose.Value = WorkPose.Rifle;
        if (_bag != null && _bag.IsSpawned && !NetworkManager.ShutdownInProgress)
        {
            if (_bag.JunkCount == 0) _bag.NetworkObject.Despawn();
            else
            {
                _bag.UnlockInteractableNetworked();
                _bag.ForceDropWithPhysicsServer(transform.position + Vector3.up, Vector3.zero);
            }
        }
        _bag = null;
    }
}
