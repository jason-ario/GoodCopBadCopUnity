using System.Collections;
using GoodCopBadCop.Enemies;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace GoodCopBadCop.Ambient
{
    public sealed partial class FarmerEvacuation
    {
        readonly MutantEnemy[] _pests = new MutantEnemy[FarmSurvey.NestCount * FarmSurvey.RoachCount];
        bool _releasing;
        NavMeshData _floor;
        NavMeshDataInstance _floorInstance;

        IEnumerator ReleaseRoaches(int nest)
        {
            _releasing = true;
            Vector3 origin = irrigation.nests[nest].transform.position;
            // The baked terrain runs beneath the raised farmhouse hallway.
            if (!_floor && !NavMesh.SamplePosition(origin, out _, .45f, NavMesh.AllAreas))
                AddHallFloor(origin);

            for (int i = 0; i < FarmSurvey.RoachCount; ++i)
            {
                int slot = nest * FarmSurvey.RoachCount + i;
                uint bit = 1u << slot;
                if (!SurveyActive || (_survey.Value.Roaches & bit) == 0 || _pests[slot]) continue;
                Quaternion facing = Quaternion.Euler(0, i * 137.5f, 0);
                Vector3 point = origin + facing * Vector3.forward * .35f;
                if (NavMesh.SamplePosition(point, out var hit, .65f, NavMesh.AllAreas)) point = hit.position;
                var bug = _pests[slot] = Instantiate(irrigation.roach, point, facing);
                bug.GetComponent<MutantRoachPose>().IsNestPest = true;
                bug.OnRemovedFromPlay += () =>
                {
                    var state = _survey.Value;
                    if (!SurveyActive || _pests[slot] != bug || !bug.DiedPermanently || (state.Roaches & bit) == 0) return;
                    state.Roaches &= ~bit;
                    SaveSurvey(state);
                };
                bug.NetworkObject.Spawn();
                if (i + 1 < FarmSurvey.RoachCount) yield return new WaitForSeconds(.19f);
            }
            _releasing = false;
        }

        void AddHallFloor(Vector3 origin)
        {
            var settings = NavMesh.GetSettingsByID(irrigation.roach.GetComponent<NavMeshAgent>().agentTypeID);
            settings.overrideVoxelSize = true;
            settings.voxelSize = .06f;
            settings.agentRadius = .16f;
            settings.minRegionArea = 0;
            var hall = new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box,
                size = new Vector3(5.5f, .1f, 8.5f),
                transform = Matrix4x4.Translate(origin + new Vector3(0, -.06f, -2.35f))
            };
            _floor = NavMeshBuilder.BuildNavMeshData(settings,
                new System.Collections.Generic.List<NavMeshBuildSource> { hall },
                new Bounds(hall.transform.GetColumn(3), hall.size + Vector3.one * 2), Vector3.zero, Quaternion.identity);
            if (_floor) _floorInstance = NavMesh.AddNavMeshData(_floor);
        }

        public void TryStomp()
        {
            if (SurveyActive && _survey.Value.Roaches != 0) StompRpc();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        void StompRpc(RpcParams rpc = default)
        {
            if (!SurveyActive || _survey.Value.Roaches == 0 ||
                !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client) ||
                !client.PlayerObject) return;
            Vector3 feet = client.PlayerObject.transform.position;
            foreach (var bug in _pests)
                if (bug && bug.IsSpawned && !bug.IsDead && (feet - bug.transform.position).sqrMagnitude < .7f * .7f)
                    bug.TakeDamage(1f, feet);
        }

        void ClearRoaches()
        {
            _releasing = false;
            for (int i = 0; i < _pests.Length; ++i)
            {
                var bug = _pests[i];
                _pests[i] = null;
                if (bug && bug.IsSpawned && IsServer && !NetworkManager.ShutdownInProgress)
                    bug.NetworkObject.Despawn();
            }
            if (_floorInstance.valid) _floorInstance.Remove();
            if (_floor) Destroy(_floor);
        }
    }
}
