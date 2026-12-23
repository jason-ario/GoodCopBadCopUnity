using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Placed on the generic mail bin ("Mail Bin - Confiscate"). Detects a
/// <see cref="MailPackageItem"/> being physically dropped inside via a trigger collider and
/// forwards the sort attempt to the server. Also supports an interact-based deposit, mirroring
/// <see cref="DumpsterInteractable"/>: the player can walk up to the bin and interact (LMB or E)
/// while holding a package to toss it in along a scripted arc, instead of relying on the player's
/// own physics throw.
///
/// There is no generic "Mail Bin - Delivery": deliverable packages must instead be dropped into
/// the addressee's own cubby — see <see cref="MailCubbySlot"/> on the "Mail Cubbies" prefab.
///
/// Setup:
///   - NetworkObject + HighlightEffect on this GameObject (required by <see cref="Interactable"/>).
///   - Assign <see cref="_binType"/> to match this bin's label (Confiscate).
///   - Assign <see cref="_triggerZone"/> to a Collider (isTrigger = true) covering the bin's
///     opening. If left unassigned, this component falls back to the first Collider found on
///     this GameObject — make sure that collider is marked as a trigger, or add a dedicated
///     child trigger volume so the bin's solid mesh collider is left untouched.
///   - IMPORTANT: Unity only delivers OnTriggerEnter to components on the SAME GameObject as the
///     trigger Collider — it never bubbles up to a parent. If <see cref="_triggerZone"/> lives on
///     a child GameObject (e.g. a dedicated "Trigger Zone" object) rather than this GameObject
///     itself, add a <see cref="MailSortBinTriggerRelay"/> component to that child so trigger
///     events still reach this <see cref="MailSortBin"/>.
///   - Add the Mail Package's PickableItemData asset (e.g. "Small Package.asset") to
///     <see cref="Interactable.itemsThatCanInteractWith"/> so <see cref="InteractWithItem"/> is
///     actually routed to this bin while the player holds a package.
///   - For the raycast reticle/highlight to pick up this bin, add an <see cref="InteractableCollider"/>
///     to the bin's solid (non-trigger) mesh collider, pointing back at this component — see
///     <see cref="DumpsterInteractable"/>'s prefab for reference.
/// </summary>
public class MailSortBin : Interactable
{
    [Tooltip("Which sorting outcome this bin represents.")]
    [SerializeField] private MailSortBinType _binType;

    [Tooltip("Trigger collider covering the bin's opening. Falls back to GetComponent<Collider>() if unassigned.")]
    [SerializeField] private Collider _triggerZone;

    [Header("Interact Toss")]
    [Tooltip("Point inside the bin's opening the package arcs toward before landing. Auto-resolved " +
             "from _triggerZone's bounds center if left empty, falling back to this bin's own position.")]
    [SerializeField] private Transform _depositTarget;

    [Tooltip("Duration in seconds of the toss arc from the player's hand into the bin.")]
    [SerializeField] private float _throwArcDuration = 0.5f;

    [Tooltip("Extra height added at the arc's midpoint, on top of the straight line between start and end.")]
    [SerializeField] private float _throwArcHeight = 1.5f;

    [Tooltip("Animator trigger played on the player (body + arms) when tossing a package into this bin. " +
             "Leave empty to skip the throw animation.")]
    [SerializeField] private string _throwAnimTrigger = "";

    [Tooltip("Only assigned on the checkpoint return tray and confiscation bin.")]
    public InspectionBench inspection;

    [Tooltip("Optional rear hinge on the ground-level inspection bin. Local +Z points toward the lip.")]
    [SerializeField] private Transform _lidHinge;

    // Only the deadline crosses the network. Overlapping tosses extend the same
    // opening, and a joining observer can see that the bin is still in use.
    private readonly NetworkVariable<double> _holdOpenUntil = new();
    private float _lidTravel;
    private float _rebound;
    private const float OpenSeconds = .29f;
    private const float CloseSeconds = .34f;
    private const float ReboundSeconds = .14f;

    public static float LidAngle(float travel, float rebound)
    {
        // Ease into the stop, accelerate on the way down, then tap the rim once.
        float swing = Mathf.SmoothStep(0f, 103f, travel);
        float bounce = Mathf.Sin(Mathf.PI * Mathf.Clamp01(rebound)) * 4f;
        return -(swing + bounce);
    }

    private void LateUpdate()
    {
        if (!_lidHinge || !IsSpawned || !_lidHinge.gameObject.activeInHierarchy) return;
        bool opening = NetworkManager.ServerTime.Time < _holdOpenUntil.Value;
        if (!opening && _lidTravel == 0f && _rebound == 0f) return;

        if (opening)
        {
            _lidTravel = Mathf.MoveTowards(_lidTravel, 1f, Time.deltaTime / OpenSeconds);
            _rebound = 0f;
        }
        else if (_lidTravel > 0f)
        {
            _lidTravel = Mathf.MoveTowards(_lidTravel, 0f, Time.deltaTime / CloseSeconds);
            if (_lidTravel == 0f) _rebound = 1f;
        }
        else _rebound = Mathf.Max(0f, _rebound - Time.deltaTime / ReboundSeconds);

        _lidHinge.localRotation = Quaternion.Euler(LidAngle(_lidTravel, _rebound), 0f, 0f);
    }

    public void SetInspectionVisible(bool visible)
    {
        // Keep the scene NetworkObject alive for day transitions and late joiners.
        foreach (Transform child in transform) child.gameObject.SetActive(visible);
        _triggerZone.enabled = visible;
        if (!visible && _lidHinge)
        {
            _lidTravel = _rebound = 0f;
            _lidHinge.localRotation = Quaternion.identity;
            if (IsServer && IsSpawned) _holdOpenUntil.Value = 0;
        }
    }

    public override bool LetsInteractionRayReachContents(PickableObject heldItem) =>
        inspection && this == inspection.returns && !heldItem;

    public override bool CanInteractWithItem(PickableObject item) => inspection
        ? item is ResidentBelonging property && inspection.CanSort(property)
        : item is not ResidentBelonging && base.CanInteractWithItem(item);

    public override bool AcceptsHeldItems => inspection || base.AcceptsHeldItems;

    public MailSortBinType BinType => _binType;

    protected override void Awake()
    {
        base.Awake();

        if (_triggerZone == null)
            _triggerZone = GetComponent<Collider>();

        if (_triggerZone == null)
            Debug.LogWarning($"[MailSortBin] '{name}' has no trigger collider assigned or attached.", this);
        else if (!_triggerZone.isTrigger)
            Debug.LogWarning($"[MailSortBin] '{name}' trigger collider is not marked isTrigger — packages will not be detected.", this);
        else if (_triggerZone.gameObject != gameObject && _triggerZone.GetComponent<MailSortBinTriggerRelay>() == null)
            Debug.LogWarning($"[MailSortBin] '{name}' trigger collider lives on a different GameObject ('{_triggerZone.name}') " +
                              "without a MailSortBinTriggerRelay component — OnTriggerEnter will never fire on this MailSortBin. " +
                              "Add a MailSortBinTriggerRelay to the trigger collider's GameObject.", this);
    }

    private void OnTriggerEnter(Collider other)
    {
        HandlePackageTriggerEnter(other);
    }

    /// <summary>
    /// Evaluates whether the given Collider belongs to a droppable <see cref="MailPackageItem"/>
    /// and, if so, forwards the sort attempt to the server. Called directly by
    /// <see cref="OnTriggerEnter"/> when <see cref="_triggerZone"/> is on this GameObject, or by
    /// <see cref="MailSortBinTriggerRelay"/> when the trigger collider lives on a child instead.
    ///
    /// Resolved instantly — no "settle in place" delay. The moment a package that belongs in this
    /// bin physically touches the trigger volume it is optimistically locked out of being picked
    /// back up (see <see cref="PickableObject.LockInteractable"/>, mirroring
    /// <see cref="MailCubbySlot.HandleItemPlaced"/>'s pattern) and the sort is requested from the
    /// server, which authoritatively confirms it via <see cref="SortMailTask.EvaluateSort"/> ->
    /// <see cref="MailPackageItem.MarkConfiscated"/>. A package that does NOT belong in this bin is
    /// left interactable and simply bounces back out (see <see cref="SortMailTask.EvaluateSort"/>'s
    /// reject branch).
    /// </summary>
    public void HandlePackageTriggerEnter(Collider other)
    {
        if (inspection)
        {
            if (!IsServer || !other.attachedRigidbody ||
                !other.attachedRigidbody.TryGetComponent(out ResidentBelonging property) ||
                property.InFlight || property.IsHeld || !property.WasPickedUp || !inspection.CanSort(property)) return;
            if (!_lidHinge)
            {
                inspection.Deposit(property, this);
                return;
            }

            // A loose throw entering the mouth needs the same clearance as a
            // prompted toss. Stop the rigidbody before handing off to the arc.
            var start = property.transform.position;
            StartInspectionToss(property, start, property.transform.rotation, GetDepositWorldPosition());
            return;
        }
        MailPackageItem package = other.GetComponentInParent<MailPackageItem>();
        if (package == null) return;
        // NOTE: see the matching comment in MailCubbySlot.OnTriggerEnter — do NOT gate on
        // package.IsHeld. Held packages have their colliders disabled, so this can only ever see
        // a package that was just dropped; IsHeld itself can still read stale/true here because
        // it's a server-authoritative NetworkVariable that hasn't round-tripped back yet.
        if (package.IsResolved) return;

        if (package.CorrectBin == _binType)
            package.LockInteractable();

        package.RequestSortServerRpc((int)_binType, -1);
    }

    // ── Interact-based deposit (holding a MailPackageItem) ────────────────────

    /// <summary>
    /// Resolves the true world-space point the toss arc should land on. Prefers
    /// <see cref="_triggerZone"/>'s bounds center (which correctly bakes in any local
    /// <c>center</c> offset plus the zone's rotation/scale), falling back to
    /// <see cref="_depositTarget"/>'s raw transform position, and finally this bin's own position
    /// if neither is available.
    /// </summary>
    private Vector3 GetDepositWorldPosition()
    {
        if (_lidHinge && _depositTarget) return _depositTarget.position;
        if (_triggerZone != null)
            return _triggerZone.bounds.center;

        return _depositTarget != null ? _depositTarget.position : transform.position;
    }

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) =>
        !inspection ? Loc.N("Sort") : this == inspection.confiscate ? Loc.N("Confiscate") : Loc.N("Return");

    /// <summary>
    /// Called by <see cref="PlayerInteractionController"/> on the local client when the player
    /// interacts with this bin while holding a <see cref="MailPackageItem"/> (its PickableItemData
    /// must be listed in <c>itemsThatCanInteractWith</c> on the prefab). Plays the player's throw
    /// animation, releases the package from their hand, and kicks off a networked toss arc into
    /// the bin's opening — the sort is only evaluated once the arc lands (see
    /// <see cref="FinishArcDeposit"/>).
    /// </summary>
    public override void InteractWithItem(PlayerInteractionController playerInteractionController, PickableObject item)
    {
        if (inspection ? !CanInteractWithItem(item) : item is not MailPackageItem { IsResolved: false }) return;

        base.InteractWithItem(playerInteractionController, item);

        PlayerAnimationController animController = playerInteractionController.pickupController.PlayerAnimationController;
        if (animController != null && !string.IsNullOrEmpty(_throwAnimTrigger))
            animController.SetAnimTrigger(_throwAnimTrigger);

        Vector3 startPosition = item.transform.position;

        if (inspection && item is ResidentBelonging property)
        {
            // Do not relinquish the network claim in separate RPCs. The host checks
            // the holder and commits the release together, before another grab can win.
            var rotation = property.transform.rotation;
            playerInteractionController.pickupController.ReleaseHeldObjectLocallyForServerDrop();
            InspectionTossRpc(property.NetworkObject, inspection.Tray.Sequence, startPosition, rotation);
            return;
        }

        // Release the package from the player's hand (skips DropServerRpc so the package is not
        // re-enabled as an interactable/NetworkTransform before the arc tween takes over).
        playerInteractionController.pickupController.ReleaseHeldObjectForThrow();

        Vector3 endPosition = GetDepositWorldPosition();

        ThrowPackageArcServerRpc(item.NetworkObject, startPosition, endPosition);
    }

    /// <summary>
    /// Server-side entry point for a package tossed into this bin via <see cref="InteractWithItem"/>.
    /// Resolves the package by NetworkObjectReference and, if it is still valid and unresolved,
    /// broadcasts the visual arc to every client and schedules the actual sort evaluation for when
    /// the arc finishes.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ThrowPackageArcServerRpc(NetworkObjectReference packageRef, Vector3 startPosition, Vector3 endPosition)
    {
        if (!packageRef.TryGet(out NetworkObject packageNetworkObject)) return;

        if (inspection) return;
        MailPackageItem package = packageNetworkObject.GetComponent<MailPackageItem>();
        if (package == null || !package.IsSpawned || package.IsResolved) return;

        ThrowPackageArcClientRpc(packageRef, startPosition, endPosition);
        StartCoroutine(FinishArcDeposit(package, endPosition));
    }

    /// <summary>
    /// Received on all clients (including the server). Plays the visual toss arc on the package's
    /// transform. NetworkTransform is already disabled on this package (left disabled by
    /// <see cref="PlayerPickupController.ReleaseHeldObjectForThrow"/>), so it is safe for every
    /// client to drive the package's position locally and in lockstep.
    /// </summary>
    [ClientRpc]
    private void ThrowPackageArcClientRpc(NetworkObjectReference packageRef, Vector3 startPosition, Vector3 endPosition)
    {
        if (!packageRef.TryGet(out NetworkObject packageNetworkObject)) return;

        StartCoroutine(AnimateThrowArc(packageNetworkObject.transform, startPosition, endPosition));
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void InspectionTossRpc(NetworkObjectReference item, int sequence, Vector3 start,
        Quaternion rotation, RpcParams rpc = default)
    {
        if (!inspection || !item.TryGet(out var obj, NetworkManager) ||
            !obj.TryGetComponent(out ResidentBelonging property) ||
            !property.HeldForDecision(inspection, sequence, rpc.Receive.SenderClientId)) return;

        var end = this == inspection.returns ? inspection.Home(property) : GetDepositWorldPosition();
        if (!(Vector3.Distance(start, end) <= 5f) || !(Quaternion.Dot(rotation, rotation) is > .99f and < 1.01f))
        {
            property.ResetPosition(inspection.Home(property));
            return;
        }
        StartInspectionToss(property, start, rotation, end);
    }

    private void StartInspectionToss(ResidentBelonging property, Vector3 start, Quaternion rotation, Vector3 end)
    {
        property.InFlight = true;
        // Re-enable server-authoritative NetworkTransform on all peers. This also
        // breaks proxy arm follow. Only the host writes the arc, including for late joins.
        property.ReleaseAt(start, rotation);
        property.LockInteractableNetworked();
        if (_lidHinge)
            _holdOpenUntil.Value = NetworkManager.ServerTime.Time + _throwArcDuration + .13f;
        StartCoroutine(FinishInspectionToss(property, inspection.Tray.Sequence, start, end));
    }

    private IEnumerator FinishInspectionToss(ResidentBelonging property, int sequence, Vector3 start, Vector3 end)
    {
        yield return AnimateThrowArc(property.transform, start, end);
        // Give observers time to render the last samples before the final pose
        // broadcast clears their interpolation buffer (especially the trip to storage).
        if (property && NetworkManager.ConnectedClients.Count > 1 &&
            property.TryGetComponent<Unity.Netcode.Components.NetworkTransform>(out var sync) && sync.Interpolate)
            yield return new WaitForSeconds(sync.PositionMaxInterpolationTime + 4f / NetworkManager.NetworkConfig.TickRate);
        if (!property || !property.InFlight || inspection.Tray.Sequence != sequence) yield break;
        property.InFlight = false;
        property.UnlockInteractableNetworked();
        inspection.Deposit(property, this);
    }

    private IEnumerator AnimateThrowArc(Transform packageTransform, Vector3 startPosition, Vector3 endPosition)
    {
        var piece = inspection ? packageTransform.GetComponent<ResidentBelonging>() : null;
        int sequence = inspection ? inspection.Tray.Sequence : 0;
        bool returning = piece && this == inspection.returns;
        Quaternion startRotation = packageTransform.rotation;
        // A loose item already over the lid only needs a little lift while it opens.
        float arcHeight = returning ? Mathf.Min(.18f, _throwArcHeight) : _throwArcHeight;
        if (_lidHinge)
        {
            float reach = Vector3.ProjectOnPlane(startPosition - endPosition, Vector3.up).magnitude;
            arcHeight = Mathf.Min(arcHeight, .05f + reach * .5f);
        }

        float elapsed = 0f;
        while (elapsed < _throwArcDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / _throwArcDuration);

            Vector3 point = Vector3.Lerp(startPosition, endPosition, _lidHinge ? t * (2f - t) : t);
            if (_lidHinge)
            {
                // Clear the near wall before dropping vertically through the opening.
                point.y = Mathf.Lerp(startPosition.y, endPosition.y, t * t);
            }
            point.y += arcHeight * Mathf.Sin(t * Mathf.PI);

            if (packageTransform == null || (inspection &&
                (sequence != inspection.Tray.Sequence || !inspection.CanSort(piece)))) yield break;
            if (returning)
            {
                // Level the item before it touches down on the tray liner.
                float turn = Mathf.SmoothStep(0f, 1f, t / .8f);
                packageTransform.rotation = Quaternion.Slerp(startRotation, piece.TrayRotation, turn);
            }
            packageTransform.position = point;

            if (t >= 1f) yield break;
            yield return null;
        }
    }

    /// <summary>
    /// Server-only: waits for the arc duration to elapse, then restores normal server-authoritative
    /// physics on the package (see <see cref="MailPackageItem.ResumePhysicsAfterScriptedThrow"/>,
    /// needed so a package rejected from the wrong bin can bounce out with a real physics impulse)
    /// before instantly evaluating the sort — the same way a directly-thrown package is evaluated
    /// by <see cref="HandlePackageTriggerEnter"/>, with no settle delay.
    /// </summary>
    private IEnumerator FinishArcDeposit(MailPackageItem package, Vector3 landPosition)
    {
        yield return new WaitForSeconds(_throwArcDuration);

        if (package == null || !package.IsSpawned || package.IsResolved) yield break;

        package.ResumePhysicsAfterScriptedThrow(landPosition);
        SortMailTask.Instance?.EvaluateSort(package, _binType);
    }
}

/// <summary>
/// Small forwarding component for a child trigger volume that is not on the same GameObject as
/// its owning <see cref="MailSortBin"/>. Unity never bubbles physics trigger callbacks up to
/// parent GameObjects, so without this relay, a <see cref="MailSortBin"/> whose
/// <c>_triggerZone</c> is assigned to a child Collider (e.g. a dedicated "Trigger Zone" object)
/// would never actually detect packages being dropped in.
///
/// Setup: add this component to the same GameObject as the trigger Collider (the child assigned
/// to <see cref="MailSortBin"/>'s <c>_triggerZone</c> field).
/// </summary>
public class MailSortBinTriggerRelay : MonoBehaviour
{
    private MailSortBin _bin;

    private void Awake()
    {
        _bin = GetComponentInParent<MailSortBin>();
        if (_bin == null)
            Debug.LogWarning($"[MailSortBinTriggerRelay] '{name}' has no MailSortBin in its parent hierarchy.", this);
    }

    private void OnTriggerEnter(Collider other)
    {
        _bin?.HandlePackageTriggerEnter(other);
    }
}

