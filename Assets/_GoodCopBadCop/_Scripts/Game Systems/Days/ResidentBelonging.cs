using UnityEngine;

// The bench save owns the three decisions. Unfinished belongings return to their
// original positions when the resident is re-queued, never to a saved inventory.
public class ResidentBelonging : PickableObject
{
    public InspectionBench bench;
    public int category;
    public override bool IsPersistedInSave => false;
    public override bool ShowInteractHint => true;
    public override string GetInteractVerb(PlayerInteractionController player) =>
        Loc.TranslateSource("Pick up") + " " + Loc.TranslateSource(bench.categories[category]);

    protected override bool CanBeGrabbedByServer(ulong requestingClientId) =>
        bench.CanSort(this) && !InFlight;

    public bool InFlight { get; set; }
    private float _looseTime;

    // The tray is also the return target. Neither the initial drop-off
    // nor a tutorial reset counts as a decision by the officer.
    public bool WasPickedUp { get; private set; }

    protected override void OnHeldStateChanged(bool isHeld)
    {
        if (IsServer && isHeld) WasPickedUp = true;
    }

    public void ResetPosition(Vector3 position)
    {
        _looseTime = 0;
        InFlight = false;
        WasPickedUp = false;
        ForceReleaseToWorldServer(position, Quaternion.identity);
    }

    // Store each scene pickup at its authored location between residents.
    private Vector3 _storage;
    protected override void Awake()
    {
        base.Awake();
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
