using DG.Tweening;
using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // Local sliding panel. The scene ShiftManager replicates the lock independently of the key.
    public sealed class RadioGate : Interactable
    {
        public const string LockId = "DistrictRadio.Perimeter";
        public GameObject Padlock;
        public AudioClip UnlockSound;
        public float Travel;
        private Vector3 _closed;
        private bool _open;

        protected override void Awake()
        {
            base.Awake();
            _closed = transform.localPosition;
        }

        public override bool IsInteractable => !_open;
        public override bool AcceptsHeldItems => !_open;
        public override string GetInteractVerb(PlayerInteractionController player) => Loc.N("Locked");
        public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) =>
            Loc.N("Unlock station gate");

        public override bool CanInteractWithItem(PickableObject item) =>
            !_open && item is KeyController key && key.LockId == LockId;

        public override void InteractWithItem(PlayerInteractionController player, PickableObject item)
        {
            if (CanInteractWithItem(item))
                ShiftManager.Instance?.UnlockRadioGateServerRpc(item.NetworkObject);
        }

        public void Apply(bool open, bool animate)
        {
            if (_open == open) return;
            _open = open;
            Padlock.SetActive(!open);
            transform.DOKill();
            var target = _closed + (open ? Vector3.right * Travel : Vector3.zero);
            if (!animate || !open)
            {
                transform.localPosition = target;
                return;
            }
            if (UnlockSound != null) AudioSource.PlayClipAtPoint(UnlockSound, transform.position);
            transform.DOLocalMove(target, 1.7f).SetEase(Ease.InOutSine).SetLink(gameObject);
        }
    }
}
