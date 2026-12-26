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
    private bool _hasCrossing, _inYard, _walkingToCrossing;
    private Vector3 _postSide, _yardSide;
    private Vector3? _homeVia;
    private GateStartShiftController _workGate;
    private NavMeshQueryFilter _filter;

    private void ConfigureWorkRoute()
    {
        _filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = _agent.areaMask };
        if (!_spawnedByPurchasePoint.TryGetWorkPassage(out var start, out var end, out _workGate, out var via))
            return;
        if (!NavMesh.SamplePosition(start, out var from, 0.65f, _filter) ||
            !NavMesh.SamplePosition(end, out var to, 0.65f, _filter)) return;
        _postSide = from.position;
        _yardSide = to.position;
        if (via.HasValue && NavMesh.SamplePosition(via.Value, out var turn, 2f, _filter))
            _homeVia = turn.position;
        _hasCrossing = true;
    }

    private void StartWorkWalk()
    {
        EquipWorkTool();
        _state = State.Working;
        _walkingToCrossing = _hasCrossing && !_inYard;
        _agent.stoppingDistance = 0.12f;
        _agent.isStopped = false;
        _agent.SetDestination(_walkingToCrossing ? _postSide : _destination);
        _lastDistance = float.PositiveInfinity;
        _lastProgressPosition = transform.position;
        _progressBy = Time.time + 6f;
        _contactAt = 0;
    }

    private void StartWorkCrossing()
    {
        _passage = _workGate;
        _gateExit = _inYard ? _postSide : _yardSide;
        StartCoroutine(CrossShiftGate(workTrip: true));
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
        else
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
            if (obj == null || !obj.IsSpawned || !obj.TryGetComponent(out T target) ||
                !Available(target) || Claimed.Contains(target) ||
                (target == _blocked && Time.time < _retryBlockedAt)) continue;
            float distance = (target.transform.position - transform.position).sqrMagnitude;
            if (distance >= nearest || !Reachable(target, out var point)) continue;
            nearest = distance;
            _work = target;
            _destination = point;
        }
    }

    private static bool Available(NetworkBehaviour target)
    {
        if (target == null || !target.IsSpawned || !target.isActiveAndEnabled) return false;
        if (target is JunkItem junk)
            return junk.CanBeCollected && junk.IsTaskRequired.Value &&
                   TakeOutTrashTask.Instance != null && TakeOutTrashTask.Instance.IsActive;
        if (target is GraffitiInteractable)
            return CleanGraffitiTask.Instance != null && CleanGraffitiTask.Instance.IsActive;
        return target is DumpsterInteractable;
    }

    // Dumpster roots are offset from their visible meshes. Use the same point as player throws.
    private static Vector3 WorkPosition(NetworkBehaviour target) =>
        target is DumpsterInteractable bin ? bin.GetDepositWorldPosition() : target.transform.position;

    private bool Reachable(NetworkBehaviour target, out Vector3 point)
    {
        point = default;
        var source = _hasCrossing && !_inYard ? _yardSide : transform.position;
        var origin = WorkPosition(target);
        // Wall anchors run as high as 4.5 m. Approach from the painted side with
        // room for the mop, rather than walking up against the wall.
        origin.y = source.y;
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
        var goal = _walkingToCrossing ? _postSide : _destination;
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
            _contactAt = Time.time + 0.75f;
            if (_work is DumpsterInteractable) _workPose.Value = WorkPose.Throw;
            if (_work is GraffitiInteractable) _workPose.Value = WorkPose.Raise;
        }
        if (Time.time < _contactAt) return;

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
            if (tool is Mop mop) mop.GuardTool = true;
            else tool.AssignRuntimeItemIdentity(item);
            tool.NetworkObject.Spawn(destroyWithScene: true);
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
