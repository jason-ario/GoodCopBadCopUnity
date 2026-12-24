using DG.Tweening;
using UnityEngine;

namespace GoodCopBadCop.Ambient
{
    // Local interactable like BakeryClue. The farmer owns the shared state and validates turns.
    public sealed class FarmValve : Interactable
    {
        public FarmTap tap;
        public Transform handle;
        Tween _turn;
        bool _open;
        protected override bool WhiteHoverOutline => true;
        public override bool IsInteractable => base.IsInteractable &&
            FarmerEvacuation.Instance && FarmerEvacuation.Instance.SurveyActive;
        public override string GetInteractVerb(PlayerInteractionController player) =>
            tap switch
            {
                FarmTap.Well => _open ? Loc.N("Close well valve") : Loc.N("Open well valve"),
                FarmTap.Tank => _open ? Loc.N("Close rain tank valve") : Loc.N("Open rain tank valve"),
                _ => _open ? Loc.N("Close drain") : Loc.N("Open drain")
            };

        public override void Interact(PlayerInteractionController player)
        {
            if (IsInteractable) FarmerEvacuation.Instance.TurnValveRpc(tap, _open);
        }

        public void Show(bool open, bool animate)
        {
            if (!IsInteractable) Highlight(false);
            if (animate && _open == open) return;
            _open = open;
            _turn?.Kill();
            var rotation = new Vector3(0, 0, open ? 0 : 90);
            if (animate) _turn = handle.DOLocalRotate(rotation, .33f).SetEase(Ease.OutCubic).SetLink(gameObject);
            else handle.localEulerAngles = rotation;
        }
    }
}
