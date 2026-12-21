using DG.Tweening;
using Unity.Netcode;
using UnityEngine;

public class Envelope : PickableObject
{
    // Two five-coupon notes. The authored Envelope Open clip animates the flap and Cash.
    private const int Payout = 10;
    private const float ReachDuration = .34f;
    private const float OpenClipDuration = 1.05f;
    private const float OpenDuration = ReachDuration + OpenClipDuration;
    private const float TakeDuration = 1.26f;

    [SerializeField] private Animator _animator;
    private readonly NetworkVariable<double> _openedAt = new(-1);
    private readonly NetworkVariable<double> _takingAt = new(-1);
    private Transform _coupons;
    private Transform _flap;
    private Tween _slide;
    private bool _showingOpen;

    public override bool IsPersistedInSave => false;
    public override bool UseItemAppliesToInteractTargets => false;

    // Server-only reference to this visit, never a lookup by the current lineup slot.
    private SuspectCharacter _offeredBy;

    public void OfferAtWindow(SuspectCharacter suspect, Vector3 target)
    {
        _offeredBy = suspect;
        _slide = transform.DOMove(target, .34f).SetEase(Ease.OutCubic).SetLink(gameObject);
    }

    protected override void OnHeldStateChanged(bool isHeld)
    {
        base.OnHeldStateChanged(isHeld);
        _slide?.Kill();
        if (IsServer && !isHeld)
            _takingAt.Value = -1;
    }

    public override string GetHeldUseVerb()
    {
        if (_openedAt.Value < 0) return Loc.N("Open");
        return _takingAt.Value < 0 && NetworkManager.ServerTime.Time >= _openedAt.Value + OpenDuration
            ? Loc.N("Take coupons") : null;
    }

    public override void OnStartUse()
    {
        if (!IsSpawned || _takingAt.Value >= 0) return;
        bool take = _openedAt.Value >= 0;
        if (!take || NetworkManager.ServerTime.Time >= _openedAt.Value + OpenDuration)
            UseEnvelopeRpc(take);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void UseEnvelopeRpc(bool take, RpcParams sender = default)
    {
        if (!IsHeld || HolderClientId != sender.Receive.SenderClientId || _takingAt.Value >= 0) return;
        double now = NetworkManager.ServerTime.Time;
        if (!take)
        {
            if (_openedAt.Value < 0) _openedAt.Value = now;
            return;
        }

        if (_openedAt.Value >= 0 && now >= _openedAt.Value + OpenDuration)
            _takingAt.Value = now;
    }

    private void LateUpdate()
    {
        if (!IsSpawned || _openedAt.Value < 0) return;

        double now = NetworkManager.ServerTime.Time;
        float opening = (float)(now - _openedAt.Value) - ReachDuration;
        if (!_flap)
        {
            _flap = transform.Find("Collada visual scene group/SM_Envelope/defaultMaterial.001");
            _coupons = transform.Find("Cash/Coupons");
        }

        if (!_showingOpen && opening >= 0)
        {
            _showingOpen = true;
            _animator.SetBool("Open", true);
            _animator.Play("Base Layer.Envelope Open", 0, Mathf.Clamp01(opening / OpenClipDuration));
        }

        if (_takingAt.Value < 0)
        {
            _coupons.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            return;
        }

        float t = (float)(now - _takingAt.Value) / TakeDuration;
        // Clear the mouth before sweeping the full-size notes away to the left.
        float pull = Smooth(.28f, .63f, t);
        float pocket = Smooth(.59f, .94f, t);
        _coupons.localPosition = new Vector3(.001f * pull + .023f * pocket,
            -.008f * pull + .025f * pocket, -.002f * Smooth(.53f, .66f, t) - .004f * pocket);
        _coupons.localRotation = Quaternion.Euler(18 * pocket, 0, -6 * pull - 36 * pocket);

        if (!IsServer || t < 1) return;
        if (!IsHeld || GlobalHostVariables.Instance == null)
        {
            _takingAt.Value = -1;
            return;
        }

        GlobalHostVariables.Instance.AddMoney(Payout);
        if (_offeredBy != null && SuspectController.Instance != null &&
            SuspectController.Instance.CurrentSuspect == _offeredBy && !_offeredBy.IsVerdictClosed)
            _offeredBy.BribeCollectedThisVisit = true;
        CollectClientRpc();
        NetworkObject.Despawn();
    }

    private static float Smooth(float start, float end, float value) =>
        Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, end, value));

    // Sample the animated paper after the right-hand constraint has settled for this frame.
    internal void ApplyLeftHand(PlayerAnimationController player, Animator rig)
    {
        if (!IsSpawned || !isActiveAndEnabled || !_flap || !IsHeld) return;
        bool taking = _takingAt.Value >= 0;
        float age = (float)(NetworkManager.ServerTime.Time - (taking ? _takingAt.Value : _openedAt.Value));
        float release = taking ? Smooth(.99f, TakeDuration, age) : Smooth(.94f, 1.29f, age);
        float weight = Smooth(0, ReachDuration, age) * (1 - release);
        if (weight <= 0) return;

        Vector3 contact = taking
            ? _coupons.TransformPoint(.0052f, -.0038f, 0)
            : _flap.TransformPoint(.0006f, -.00149f, .0071f);
        // Keep the fingertips on the camera side during approach and release.
        float pinch = Smooth(.18f, ReachDuration, age) * (1 - release);
        if (!taking || age < ReachDuration)
            contact += transform.TransformDirection(new Vector3(.08f, 0, -.09f)) * (1 - pinch);
        Quaternion frame = taking ? _coupons.rotation : transform.rotation;
        player.PinchPaper(rig, contact, frame, pinch, weight);
    }

    [ClientRpc]
    private void CollectClientRpc()
    {
        if (playerPickupController != null && playerPickupController.HeldObject == this)
            playerPickupController.ReleaseHeldObjectLocallyForServerDrop();
        UIController.Instance?.ShowCashPopUpNotification(Payout, Loc.T("Coupons"));
    }
}
