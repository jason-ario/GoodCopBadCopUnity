using System;
using System.Collections.Generic;
using GoodCopBadCop.Enemies;
using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.Hunting
{
    [RequireComponent(typeof(NetworkObject))]
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
    public sealed partial class HuntingBoard : NetworkBehaviour
    {
        public static HuntingBoard Instance { get; private set; }
        public GameObject stand;
        public HuntNotice left, right;
        public Material seaPrint, rabbitPrint;
        public HuntOrder[] postings;

        // Retain paid IDs in the same snapshot as cash so a reload cannot reissue a reward.
        private readonly NetworkList<HuntProgress> _hunts = new();
        private readonly List<int> _visible = new();
        private int _page;
        public bool HasMore => _visible.Count > 2;

        private void Awake()
        {
            // Keep the NetworkBehaviours active for NGO, including on pre-unlock days.
            stand.SetActive(false);
            left.sheet.SetActive(false);
            right.sheet.SetActive(false);
            left.hitbox.enabled = right.hitbox.enabled = false;
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            if (IsServer)
            {
                CampaignManager.OnDayChanged += BeginDay;
                WildernessMonster.Killed += OnKilled;
                BeginDay(CampaignManager.Instance.CurrentDay);
            }
            _hunts.OnListChanged += Refresh;
            Render();
        }

        public override void OnNetworkDespawn()
        {
            CampaignManager.OnDayChanged -= BeginDay;
            WildernessMonster.Killed -= OnKilled;
            _hunts.OnListChanged -= Refresh;
            if (Instance == this) Instance = null;
        }

        public HuntProgress[] Capture()
        {
            var copy = new HuntProgress[_hunts.Count];
            for (int i = 0; i < copy.Length; ++i) copy[i] = _hunts[i];
            return copy;
        }

        private void BeginDay(int day) => Populate(day, Capture());

        public void Restore(HuntProgress[] saved)
        {
            if (IsServer) Populate(CampaignManager.Instance.CurrentDay, saved);
        }

        private void Populate(int day, HuntProgress[] saved)
        {
            _hunts.Clear();
            foreach (var hunt in HuntProgress.ForDay(day, postings, saved))
                _hunts.Add(hunt);
        }

        private HuntOrder Order(int id) => Array.Find(postings, order => order.Id == id);

        private void OnKilled(WildernessMonster monster)
        {
            if (monster is not WaterMonster && monster is not RabbitMonster) return;
            var target = monster is WaterMonster ? Quarry.SeaMonster : Quarry.MutantRabbit;
            bool completed = false;
            for (int i = 0; i < _hunts.Count; ++i)
            {
                var hunt = _hunts[i];
                var order = Order(hunt.Id);
                if (!hunt.RecordKill(order, target)) continue;
                _hunts[i] = hunt;
                completed |= hunt.Ready(order);
            }
            if (completed) CompletedRpc(target);
        }

        [Rpc(SendTo.Everyone)]
        private void CompletedRpc(Quarry target)
        {
            UIController.Instance?.ShowTextNotification(target == Quarry.SeaMonster
                ? Loc.N("Sea hunt complete. Claim at the board.")
                : Loc.N("Rabbit hunt complete. Claim at the board."));
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void ClaimRpc(int id, RpcParams sender = default)
        {
            var bank = GlobalHostVariables.Instance;
            if (!bank || !bank.IsSpawned ||
                !NetworkManager.ConnectedClients.TryGetValue(sender.Receive.SenderClientId, out var client)) return;

            var player = client.PlayerObject;
            if (!player || !player.TryGetComponent(out PlayerHealth health) || health.IsDead ||
                !player.TryGetComponent(out PlayerInteractionController interaction) ||
                Vector3.Distance(player.transform.position + Vector3.up, stand.transform.position)
                    > interaction.interactDistance + .75f) return;

            for (int i = 0; i < _hunts.Count; ++i)
            {
                var hunt = _hunts[i];
                if (hunt.Id != id) continue;
                int amount = hunt.Claim(Order(id));
                if (amount <= 0) return;
                _hunts[i] = hunt;
                bank.AddMoney(amount);
                PaidRpc(amount);
                return;
            }
        }

        [Rpc(SendTo.Everyone)]
        private void PaidRpc(int amount) =>
            UIController.Instance?.ShowCashPopUpNotification(amount, Loc.N("Hunting reward"));

        public void NextPage()
        {
            if (!HasMore) return;
            _page = (_page + 1) % ((_visible.Count + 1) / 2);
            Render();
        }

        private void Refresh(NetworkListEvent<HuntProgress> change) => Render();

        private void Render()
        {
            stand.SetActive(_hunts.Count > 0);
            _visible.Clear();
            for (int i = 0; i < _hunts.Count; ++i)
                if (!_hunts[i].Paid) _visible.Add(i);

            // Keep paid stamps on display when there is space. Outstanding notices take priority.
            if (_visible.Count < 2 && _hunts.Count > 0)
            {
                for (int i = _hunts.Count - 1; i >= 0 && _visible.Count < 2; --i)
                    if (_hunts[i].Paid) _visible.Add(i);
                _visible.Sort();
            }
            if (_page * 2 >= _visible.Count) _page = 0;
            Display(left, _page * 2);
            Display(right, _page * 2 + 1);
        }

        private void Display(HuntNotice notice, int slot)
        {
            bool visible = slot < _visible.Count;
            notice.hitbox.enabled = visible;
            notice.sheet.SetActive(visible);
            if (!visible) return;
            var hunt = _hunts[_visible[slot]];
            var order = Order(hunt.Id);
            notice.Render(order, hunt, order.Target == Quarry.SeaMonster ? seaPrint : rabbitPrint);
        }
    }
}
