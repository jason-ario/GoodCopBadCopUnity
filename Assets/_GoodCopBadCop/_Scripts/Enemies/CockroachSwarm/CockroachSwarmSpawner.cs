using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.CockroachSwarm
{
    /// <summary>
    /// Drop-in spawn point for a cockroach swarm. Call <see cref="Spawn"/> from Timeline signals,
    /// UnityEvents or scripts, or tick <see cref="spawnOnPlayerEnter"/> and add a trigger collider.
    /// Spawns route through <see cref="CockroachSwarmManager"/>, so they replicate to every peer.
    /// </summary>
    public class CockroachSwarmSpawner : MonoBehaviour
    {
        [Min(1)] public int count = 250;
        [Min(0.5f)] public float radius = 4f;

        [Tooltip("Spawn when a player enters this object's trigger collider (server/host only).")]
        public bool spawnOnPlayerEnter;
        [Tooltip("Only trigger once per scene load.")]
        public bool triggerOnce = true;

        private bool _triggered;

        [ContextMenu("Spawn Now")]
        public void Spawn()
        {
            CockroachSwarmManager manager = CockroachSwarmManager.Instance;
            if (manager == null)
            {
                Debug.LogWarning("[CockroachSwarm] No CockroachSwarmManager in the scene.", this);
                return;
            }
            manager.SpawnSwarm(transform.position, count, radius);
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!spawnOnPlayerEnter || (triggerOnce && _triggered)) return;
            NetworkManager nm = NetworkManager.Singleton;
            if (nm != null && nm.IsListening && !nm.IsServer) return;
            if (other.GetComponentInParent<PlayerInstance>() == null) return;
            _triggered = true;
            Spawn();
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.55f, 0.3f, 0.1f, 0.8f);
            Gizmos.DrawWireSphere(transform.position, radius);
        }
    }
}
