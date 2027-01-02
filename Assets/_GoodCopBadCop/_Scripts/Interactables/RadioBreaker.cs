using DG.Tweening;
using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // Local station hardware. The shared radio phase is authoritative for all officers.
    public sealed class RadioBreaker : Interactable
    {
        public Transform Handle;
        public Renderer Indicator;
        public AudioClip Clunk;
        private Tween _throw;

        public override bool IsInteractable => ShiftManager.Instance && !DiegeticViewController.IsAnyViewActive &&
            ShiftManager.Instance.Broadcast.Phase == RadioPhase.Breaker;

        public override string GetInteractVerb(PlayerInteractionController player) => Loc.N("Restore station power");

        public override void Interact(PlayerInteractionController player)
        {
            if (IsInteractable) ShiftManager.Instance.RestoreStudioPowerRpc();
        }

        public void Show(RadioState before, RadioState after, PatchBay bay)
        {
            bool powered = after.Phase is RadioPhase.Patching or RadioPhase.Tuning or RadioPhase.Tower
                or RadioPhase.ReturnToStudio or RadioPhase.Operator or RadioPhase.Visited || after.Investigated;
            Indicator.sharedMaterial = powered ? bay.Live : bay.Fault;
            var end = new Vector3(powered ? 83.468f : 0, 0, 0);
            _throw?.Kill();
            if (before.Phase == RadioPhase.Breaker && powered)
            {
                _throw = Handle.DOLocalRotate(end, .32f).SetEase(Ease.OutBack).SetLink(gameObject);
                AudioSource.PlayClipAtPoint(Clunk, transform.position);
            }
            else Handle.localRotation = Quaternion.Euler(end);
        }
    }
}
