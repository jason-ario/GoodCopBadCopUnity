using System;
using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.Bunker
{
    [RequireComponent(typeof(NetworkObject))]
    public sealed class BunkerMap : NetworkBehaviour
    {
        [Serializable]
        public struct Fragment
        {
            public MapFragmentPickup pickup;
            public GameObject mountedPiece;
        }

        // Slot order is part of the save format, left to right from the top row.
        [SerializeField] private Fragment[] fragments = new Fragment[6];
        [SerializeField] private GameObject entranceMarker;

        private readonly NetworkVariable<int> collected = new();
        private int displayed;
        private static string SaveKey(int index) => $"BunkerMap.{index}";

        private void Start()
        {
            if (NetworkManager.Singleton == null)
                Display(ReadSave());
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer)
                collected.Value = ReadSave();

            Display(collected.Value);
            collected.OnValueChanged += OnCollected;
        }

        public override void OnNetworkDespawn()
        {
            collected.OnValueChanged -= OnCollected;
        }

        private int ReadSave()
        {
            int mask = 0;
            for (int i = 0; i < fragments.Length; i++)
                if (SaveDataManager.Instance?.IsWorldObjectUnlocked(SaveKey(i)) == true)
                    mask |= 1 << i;
            return mask;
        }

        internal void Collect(MapFragmentPickup pickup)
        {
            if (NetworkManager.Singleton != null && (!IsSpawned || !IsServer)) return;

            int index = Array.FindIndex(fragments, piece => piece.pickup == pickup);
            if (index < 0 || (displayed & (1 << index)) != 0) return;

            SaveDataManager.Instance?.UnlockWorldObject(SaveKey(index));
            int next = displayed | (1 << index);
            if (IsSpawned)
                collected.Value = next;
            else
                OnCollected(displayed, next);
        }

        private void OnCollected(int previous, int current)
        {
            Display(current);
            if (UIController.Instance != null)
                UIController.Instance.ShowShopNotification(entranceMarker.activeSelf
                    ? Loc.T(Loc.N("Bunker map complete. Lab entrance marked."))
                    : Loc.T(Loc.N("Map fragment added to the bunker wall.")));
        }

        private void Display(int mask)
        {
            displayed = mask;
            for (int i = 0; i < fragments.Length; i++)
            {
                bool found = (mask & (1 << i)) != 0;
                fragments[i].mountedPiece.SetActive(found);
                // Keep saved wall sections even while their world pickups are unplaced.
                if (fragments[i].pickup != null)
                    fragments[i].pickup.SetAvailable(!found);
            }
            entranceMarker.SetActive(mask == (1 << fragments.Length) - 1);
        }
    }
}
