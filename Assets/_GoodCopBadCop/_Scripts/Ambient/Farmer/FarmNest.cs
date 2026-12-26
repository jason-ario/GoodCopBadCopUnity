using DG.Tweening;
using UnityEngine;

namespace GoodCopBadCop.Ambient
{
    // The farmer replicates the dig. Like the valves, the scenery itself stays local.
    public sealed class FarmNest : Interactable
    {
        public GameObject excavated;
        public Transform[] clods;
        public AudioClip digging;
        bool _ready;
        Vector3[] _landing;

        protected override bool UseOverlayPulseForHold => true;
        protected override bool WhiteHoverOutline => true;
        public override bool IsInteractable => _ready && base.IsInteractable;
        public override bool AcceptsHeldItems => true;
        public override bool CanInteractWithItem(PickableObject item) => IsInteractable && item is Shovel;
        public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) => Loc.N("Dig out nest");

        public override void InteractWithItem(PlayerInteractionController player, PickableObject item)
        {
            if (CanInteractWithItem(item)) item.OnStartUse();
        }

        public void Show(bool active, bool dug, bool ready, bool impact)
        {
            if (_landing == null)
                _landing = System.Array.ConvertAll(clods, clod => clod.localPosition);
            _ready = active && !dug && ready;
            if (!_ready && gameObject.activeSelf)
            {
                SetForceHighlight(false, HighlightHold.PickupAffordance);
                Highlight(false);
            }
            gameObject.SetActive(active && !dug);
            excavated.SetActive(active && dug);
            if (_ready) SetForceHighlight(true, HighlightHold.PickupAffordance);
            if (!impact || !active) return;
            SFXController.Instance?.PlayAtPosition(digging, transform.position, .72f, .86f, 14f);
            // The shovel breaks the cap apart. Animate only fresh impacts, never restored pits.
            for (int i = 0; i < clods.Length; i++)
            {
                var clod = clods[i];
                clod.DOKill();
                clod.localPosition = Vector3.up * .22f + _landing[i] * .18f;
                clod.DOLocalJump(_landing[i], .18f + i * .045f, 1, .32f + .034f * i)
                    .SetEase(Ease.Linear).SetLink(excavated);
            }
        }
    }
}
