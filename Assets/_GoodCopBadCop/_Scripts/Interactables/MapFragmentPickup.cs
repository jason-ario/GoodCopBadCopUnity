using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.Bunker
{
    [RequireComponent(typeof(NetworkObject), typeof(BoxCollider), typeof(MeshRenderer))]
    public sealed class MapFragmentPickup : Interactable
    {
        [SerializeField] private BunkerMap map;
        protected override string DefaultInteractVerb => Loc.N("Take");

        protected override void Awake()
        {
            base.Awake();
            interactText = Loc.N("Map fragment");
        }

        // Keep the in-scene NetworkObject active so late joiners can register it.
        internal void SetAvailable(bool available)
        {
            if (!available) Highlight(false);
            GetComponent<MeshRenderer>().enabled = available;
            GetComponent<BoxCollider>().enabled = available;
        }

        public override void Interact(PlayerInteractionController player)
        {
            base.Interact(player);
            if (IsSpawned)
                CollectRpc();
            else if (NetworkManager.Singleton == null)
                map.Collect(this);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void CollectRpc(RpcParams rpcParams = default)
        {
            if (!NetworkManager.ConnectedClients.TryGetValue(rpcParams.Receive.SenderClientId, out var sender))
                return;

            var player = sender.PlayerObject;
            if (player != null && (player.transform.position - transform.position).sqrMagnitude <= 25f)
                map.Collect(this);
        }
    }
}
