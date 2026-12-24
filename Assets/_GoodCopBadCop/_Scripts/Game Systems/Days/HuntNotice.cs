using TMPro;
using UnityEngine;

namespace GoodCopBadCop.Hunting
{
    public sealed class HuntNotice : Interactable
    {
        public GameObject sheet;
        public BoxCollider hitbox;
        public MeshRenderer paper;
        public TextMeshPro objective, reward, status;
        private HuntOrder _order;
        private HuntProgress _hunt;

        public void Render(HuntOrder order, HuntProgress hunt, Material print)
        {
            _order = order;
            _hunt = hunt;
            paper.sharedMaterial = print;
            objective.text = order.Target == Quarry.SeaMonster
                ? $"ზღვის ურჩხული × {order.Goal}" : $"მუტანტი კურდღელი × {order.Goal}";
            reward.text = $"{order.Reward} კუპონი";
            status.text = hunt.Paid ? "გადახდილია" : hunt.Ready(order)
                ? "მიიღე ჯილდო" : $"{hunt.Kills} / {order.Goal}";
            status.color = hunt.Ready(order) ? new Color32(13, 91, 62, 255) : new Color32(135, 35, 22, 255);
        }

        public override bool IsInteractable => base.IsInteractable && IsSpawned && hitbox.enabled && !_hunt.Paid;
        protected override string DefaultInteractVerb => _hunt.Ready(_order)
            ? Loc.N("Claim reward") : Loc.N("Read hunt");

        public override string GetHoldInteractVerb(PlayerInteractionController player) =>
            HuntingBoard.Instance.HasMore ? Loc.N("Next hunts") : null;

        public override void InteractHold(PlayerInteractionController player) => HuntingBoard.Instance.NextPage();

        public override void Interact(PlayerInteractionController player)
        {
            if (!IsInteractable) return;
            base.Interact(player);
            if (_hunt.Ready(_order))
                HuntingBoard.Instance.ClaimRpc(_hunt.Id);
            else
                UIController.Instance?.ShowTextNotification(Loc.T("{0} ({1}/{2})  +{3} coupons",
                    _order.Objective, _hunt.Kills, _order.Goal, _order.Reward));
        }
    }
}
