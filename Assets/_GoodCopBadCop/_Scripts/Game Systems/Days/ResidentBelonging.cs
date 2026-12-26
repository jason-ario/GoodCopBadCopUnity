using UnityEngine;
using Unity.Netcode;

// The bench save owns the three decisions. Unfinished belongings return to their
// original positions when the resident is re-queued, never to a saved inventory.
public class ResidentBelonging : PickableObject
{
    public InspectionBench bench;
    public int category;
    // Never stow a reusable inspection prop. Only the released pickup can enter inventory.
    public override bool CanBeStowedByPlayer => false;
    public override bool CanBePlacedByPlayer => false;
    public override bool IsPersistedInSave => false;
    public override bool ShowInteractHint => true;
    public override string GetInteractVerb(PlayerInteractionController player) =>
        Loc.TranslateSource("Pick up") + " " + Loc.TranslateSource(bench.categories[category]) +
        " (" + Loc.TranslateSource(InspectionOrder.Label(InspectionOrder.Category((PersonalEffect)category))) + ")";

    protected override bool CanBeGrabbedByServer(ulong requestingClientId) =>
        bench.CanSort(this) && !InFlight;

    private const float StealSeconds = .85f;
    private float _stealAt;
    private int _sequence;

    public override string GetHeldUseVerb() =>
        bench.CanSort(this) && !bench.Tray.Guided ? Loc.N("Steal (hold)") : null;

    public override void OnStartUse()
    {
        if (isUsing || !bench.CanSort(this) || bench.Tray.Guided) return;
        base.OnStartUse();
        _sequence = bench.Tray.Sequence;
        _stealAt = Time.time + StealSeconds;
    }

    private void LateUpdate()
    {
        if (!isUsing) return;
        if (!playerPickupController || playerPickupController.HeldObject != this ||
            !playerPickupController.CanPickUpAndPlace || !bench.CanSort(this) ||
            _sequence != bench.Tray.Sequence)
        {
            OnStopUse();
            return;
        }
        if (Time.time < _stealAt) return;
        OnStopUse();
        StealRpc(_sequence);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void StealRpc(int sequence, RpcParams rpc = default)
    {
        bench.Steal(this, sequence, rpc.Receive.SenderClientId);
    }

    // The host must still own the decision for this visit, even when an old
    // interaction arrives after the same scene prop has been reused.
    internal bool HeldForDecision(InspectionBench station, int sequence, ulong sender) =>
        IsServer && bench == station && station.Tray.Sequence == sequence && station.CanSort(this) &&
        !InFlight && IsHeld && HolderClientId == sender && OwnerClientId == sender;

    public bool InFlight { get; set; }
    private float _looseTime;

    // The tray is also the return target. Neither the initial drop-off
    // nor a tutorial reset counts as a decision by the officer.
    public bool WasPickedUp { get; private set; }

    protected override void OnHeldStateChanged(bool isHeld)
    {
        if (IsServer && isHeld) WasPickedUp = true;
    }

    // Face labels and the lens toward the officer without changing the authored grip.
    public Quaternion TrayRotation => Quaternion.Euler(0f, (PersonalEffect)category switch
    {
        PersonalEffect.Wallet => -12f,
        PersonalEffect.Wristwatch => 24f,
        PersonalEffect.FamilyPhoto => 9f,
        PersonalEffect.HouseKeys => -18f,
        PersonalEffect.HumanFinger => 57f,
        PersonalEffect.PocketKnife => 38f,
        PersonalEffect.Camera => 155f,
        PersonalEffect.Cigarettes => 180f,
        PersonalEffect.Pencil => 58f,
        PersonalEffect.Battery => -28f,
        PersonalEffect.PistolAmmo => 18f,
        _ => 0f
    }, 0f);

    public void ResetPosition(Vector3 position)
    {
        _looseTime = 0;
        InFlight = false;
        WasPickedUp = false;
        ReleaseAt(position, TrayRotation);
    }

    internal void ReleaseAt(Vector3 position, Quaternion rotation)
    {
        ForceReleaseToWorldServer(position, rotation);
        // Flush the interpolator when leaving a hand or moving between tray and storage.
        var sync = GetComponent<Unity.Netcode.Components.NetworkTransform>();
        if (sync && sync.CanCommitToTransform)
            sync.Teleport(position, rotation, transform.localScale);
    }

    // Store each scene pickup at its authored location between residents.
    private Vector3 _storage;
    protected override void Awake()
    {
        // Scene inspection props share the standard pickup profile, including its hover fade.
        var effect = GetComponent<HighlightPlus.HighlightEffect>();
        if (!effect.profile)
            effect.ProfileLoad(Resources.Load<HighlightPlus.HighlightProfile>("Highlight/Highlighted"));
        base.Awake();
        // PickableObject explicitly switches physics for drops, carries and scripted
        // releases. NGO must not turn gravity back on for a stored prop or a handoff.
        if (TryGetComponent<Unity.Netcode.Components.NetworkRigidbody>(out var body))
            body.AutoUpdateKinematicState = false;
        _storage = transform.position;
    }

    public void ReturnToStorage()
    {
        ResetPosition(_storage);
        LockInteractableNetworked();
    }

    // A missed throw over the fence must never strand a required item.
    private void FixedUpdate()
    {
        if (!IsSpawned || !IsServer || !bench || !bench.CanSort(this) || IsHeld || InFlight)
        {
            _looseTime = 0;
            return;
        }
        var home = bench.Home(this);
        if ((transform.position - home).sqrMagnitude < .04f)
            _looseTime = 0;
        else if (transform.position.y < -2 || (_looseTime += Time.fixedDeltaTime) > 15f)
            ResetPosition(home);
    }
}
