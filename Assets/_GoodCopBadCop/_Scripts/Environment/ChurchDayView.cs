using System;
using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    [RequireComponent(typeof(NetworkObject))]
    public sealed class ChurchDayView : NetworkBehaviour
    {
        [Tooltip("One-based campaign days with a service. Leave empty for an abandoned church every day.")]
        [SerializeField] private int[] ceremonyDays = Array.Empty<int>();
        [Tooltip("Dress participating women when the service starts.")]
        [SerializeField] private bool useCeremonyAttire = true;
        [SerializeField] private GameObject[] abandonedOnly;
        [SerializeField] private GameObject ceremony;
        [SerializeField] private Renderer church;
        [SerializeField] private Material[] restoredMaterials;

        // The server fills places in prefab order. Replicate IDs so late joiners can
        // adopt the same actors even when their spawn messages arrive after this object.
        private NetworkList<ulong> participants;
        private ChurchServicePlace[] places;
        private Material[] originalMaterials;
        private int posed;

        private void Awake()
        {
            participants = new NetworkList<ulong>();
            places = ceremony.GetComponentsInChildren<ChurchServicePlace>(true);
            originalMaterials = church.sharedMaterials;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            participants.OnListChanged += OnRosterChanged;
            ShowService(participants.Count > 0);
            if (!IsServer) return;
            CampaignManager.OnDayChanged += ApplyDay;
            Refresh();
        }

        public override void OnNetworkDespawn()
        {
            CampaignManager.OnDayChanged -= ApplyDay;
            participants.OnListChanged -= OnRosterChanged;
            if (IsServer && !NetworkManager.ShutdownInProgress)
                ClearService();
            ShowService(false);
            base.OnNetworkDespawn();
        }

        private void OnRosterChanged(NetworkListEvent<ulong> change)
        {
            if (change.Type == NetworkListEvent<ulong>.EventType.Clear)
                posed = 0;
            ShowService(participants.Count > 0);
        }

        private void ShowService(bool active)
        {
            if (!active) posed = 0;
            if (ceremony.activeSelf == active) return;
            foreach (var item in abandonedOnly)
                item.SetActive(!active);
            church.sharedMaterials = active ? restoredMaterials : originalMaterials;
            ceremony.SetActive(active);
        }

        private void Update()
        {
            if (!IsSpawned || posed >= participants.Count) return;
            var spawned = NetworkManager.SpawnManager.SpawnedObjects;
            while (posed < participants.Count)
            {
                if (!spawned.TryGetValue(participants[posed], out var actor)) return;
                var person = actor.GetComponent<SuspectCharacter>();
                places[posed].Pose(person);
                if (useCeremonyAttire) CeremonyWardrobe.Dress(person);
                posed++;
            }
        }

        public bool HasService(int day) => day > 0 && Array.IndexOf(ceremonyDays, day) >= 0;

        private void ApplyDay(int day)
        {
            if (HasService(day)) BeginService();
            else ClearService();
        }

        [ContextMenu("Preview ceremony in Play Mode (host)")]
        private void BeginService()
        {
            if (!IsSpawned || !IsServer || participants.Count != 0) return;
            // The nave is off the NavMesh. Disable navigation before the engine
            // registers the prefab's agent, which happens before SuspectCharacter.Awake.
            var staging = new GameObject("Church spawn staging");
            staging.SetActive(false);
            try
            {
                foreach (var place in places)
                {
                    var marker = place.transform;
                    var person = Instantiate(place.Prefab, marker.position, marker.rotation, staging.transform);
                    if (person.TryGetComponent<UnityEngine.AI.NavMeshAgent>(out var agent))
                        agent.enabled = false;
                    person.transform.SetParent(null, true);
                    SuspectController.Instance?.InjectLegacyDependencies(person.gameObject);
                    person.NetworkObject.Spawn(true);
                    participants.Add(person.NetworkObjectId);
                    person.InitializeForChurchService();
                }
            }
            finally
            {
                Destroy(staging);
            }
        }

        private void ClearService()
        {
            var spawned = NetworkManager.SpawnManager.SpawnedObjects;
            foreach (ulong id in participants)
                if (spawned.TryGetValue(id, out var actor) && actor.IsSpawned)
                    actor.Despawn(true);
            if (participants.Count > 0) participants.Clear();
        }

        [ContextMenu("Use campaign day in Play Mode (host)")]
        private void Refresh()
        {
            if (IsSpawned && IsServer)
                ApplyDay(CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 0);
        }
    }
}
