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

    public void SetInspectionVisible(bool visible)
    {
        // Keep the scene NetworkObject alive for day transitions and late joiners.
        foreach (Transform child in transform) child.gameObject.SetActive(visible);
        _triggerZone.enabled = visible;
    }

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
            if (IsServer && other.attachedRigidbody &&
                other.attachedRigidbody.TryGetComponent(out ResidentBelonging property) && !property.InFlight)
                inspection.Deposit(property, this);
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

        if (inspection)
        {
            if (!packageNetworkObject.TryGetComponent(out ResidentBelonging property) ||
                !inspection.CanSort(property) || property.InFlight || property.IsHeld) return;
            endPosition = GetDepositWorldPosition();
            if (Vector3.Distance(property.transform.position, endPosition) > 5f)
            {
                property.ResetPosition(inspection.Home(property));
                return;
            }
            property.InFlight = true;
            property.LockInteractableNetworked();
            ThrowPackageArcClientRpc(packageRef, startPosition, endPosition);
            StartCoroutine(FinishInspectionToss(property, inspection.Tray.Sequence, startPosition, endPosition));
            return;
        }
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

        if (inspection && IsServer) return; // The server awaits its own arc before scoring.
        StartCoroutine(AnimateThrowArc(packageNetworkObject.transform, startPosition, endPosition));
    }

    private IEnumerator FinishInspectionToss(ResidentBelonging property, int sequence, Vector3 start, Vector3 end)
    {
        yield return AnimateThrowArc(property.transform, start, end);
        if (!property || !property.InFlight || inspection.Tray.Sequence != sequence) yield break;
        property.InFlight = false;
        property.UnlockInteractableNetworked();
        inspection.Deposit(property, this);
    }

    private IEnumerator AnimateThrowArc(Transform packageTransform, Vector3 startPosition, Vector3 endPosition)
    {
        var piece = inspection ? packageTransform.GetComponent<ResidentBelonging>() : null;
        int sequence = inspection ? inspection.Tray.Sequence : 0;
        float elapsed = 0f;
        while (elapsed < _throwArcDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / _throwArcDuration);

            Vector3 point = Vector3.Lerp(startPosition, endPosition, t);
            point.y += _throwArcHeight * Mathf.Sin(t * Mathf.PI);

            if (packageTransform == null || (inspection &&
                (sequence != inspection.Tray.Sequence || !inspection.CanSort(piece)))) yield break;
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

