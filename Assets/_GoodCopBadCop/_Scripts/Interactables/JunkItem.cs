using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A junk item spawned by TakeOutTrashTask. Collected by a player who is holding a non-full
/// TrashBag — either by pressing E (Interact, the primary prompt) or by left-clicking while holding
/// the bag (InteractWithItem). Despawns on collection and fills the bag by one unit.
///
/// Prefab requirements:
///   - NetworkObject (or a parent NetworkObject when used on a SuspectCharacter)
///   - HighlightEffect  (required by Interactable)
///   - Collider on the Interactable layer
///   - Trash Bag PickableItemData assigned to itemsThatCanInteractWith in the Inspector
/// Standalone junk prefabs must be registered as Network Prefabs in the NetworkManager.
/// When added to a SuspectCharacter, it starts non-collectible — SuspectCharacter.EnableJunkPickup()
/// marks it collectible (via IsCollectible) on death. This component's own Unity 'enabled' flag is
/// never toggled; see IsCollectible for why.
/// </summary>
public class JunkItem : Interactable
{
    /// <summary>Default interaction label shown when targeting a junk item.</summary>
    public const string DefaultInteractText = "Collect Junk";

    /// <summary>
    /// Fired on the server each time a JunkItem is successfully collected and despawned.
    /// Subscribe server-side to track how many items remain in the scene.
    ///
    /// Carries the collected item so listeners can tell WHICH item it was — <see cref="TakeOutTrashTask"/>
    /// needs the identity to distinguish a pickup that belongs to its counted total from an
    /// out-of-region bonus pickup (a corpse or gore chunk from beyond the checkpoint fence), which
    /// is credited at deposit time instead of being required.
    /// </summary>
    public static event Action<JunkItem> OnAnyJunkItemCollected;

    /// <summary>
    /// Optional server-side callback fired when this specific item is collected.
    /// When assigned, allows owning systems (e.g. CleanBoothMessTask) to track
    /// their own spawned junk independently of the global static event.
    /// Set this immediately after spawning on the server.
    /// </summary>
    [System.NonSerialized] public System.Action OnCollected;

    /// <summary>
    /// Server-authoritative "is this currently collectible" flag. Replaces toggling this
    /// component's own Unity 'enabled' flag: doing so at runtime (enabling a JunkItem added to
    /// a SuspectCharacter once the suspect dies) made this NetworkBehaviour's inclusion in
    /// Netcode's scene-object synchronization stream diverge between the server (enabled) and
    /// any client that joins afterward (freshly-loaded, still disabled), corrupting that
    /// client's sync buffer and crashing it. Being a NetworkVariable, its current value is
    /// delivered correctly to every client — including late joiners — via ordinary replication.
    /// </summary>
    public readonly NetworkVariable<bool> IsCollectible = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // Cleanup-zone membership is owned by TakeOutTrashTask; it never disables pickup affordances.

    /// <summary>
    /// Server-authoritative task-ownership flag. A junk item can always be baggable when
    /// <see cref="CanBeCollected"/> is true, but it only receives the persistent objective
    /// highlight and compass marker while an active task requires it.
    /// </summary>
    public readonly NetworkVariable<bool> IsTaskRequired = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Server-authoritative tutorial call-out glow, driven by
    /// <see cref="TakeOutTrashTask.HighlightAllItemsForTutorial"/>.
    ///
    /// A NetworkVariable for the same reason as <see cref="IsCollectible"/>: this used to be pushed
    /// as a one-shot ClientRpc carrying a list of item references, which reaches only the clients
    /// connected at that instant. A player who joined mid-tutorial saw none of the call-out glow and
    /// had no way to find the junk the objective was asking for. Replication also fixes the
    /// narrower ordering bug in the old approach — junk spawned *after* the broadcast never lit up,
    /// because nothing re-sent it.
    /// </summary>
    public readonly NetworkVariable<bool> TutorialHighlight = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Server-only. Turns the tutorial call-out glow on or off for every peer.</summary>
    public void SetTutorialHighlight(bool highlight)
    {
        if (!IsServer) return;
        TutorialHighlight.Value = highlight;
    }

    /// <summary>
    /// Server-only. Marks whether a currently collectible item is required by an active task.
    /// This controls only objective presentation, never bag pickup availability.
    /// </summary>
    public void SetTaskRequired(bool required)
    {
        if (!IsServer) return;
        IsTaskRequired.Value = required;
    }

    /// <summary>
    /// When true (default), collecting this item destroys its NetworkObject outright. Set false
    /// in the Inspector for junk that lives on a GameObject meant to be reused later (e.g. a
    /// guard corpse occupying a GuardPurchasePoint's reusable soldier slot) — collection then
    /// only flips <see cref="IsCollectible"/> back to false instead of destroying anything,
    /// leaving the owning script (via <see cref="OnCollected"/>) responsible for hiding/resetting
    /// the GameObject so it can be brought back for a future spawn.
    /// </summary>
    [Tooltip("When true (default), collecting this junk item destroys its NetworkObject. Set " +
             "false for junk on a reusable GameObject (e.g. a guard corpse) — collection just " +
             "flips IsCollectible off instead, leaving cleanup/reuse to the owning script.")]
    [SerializeField] private bool _destroyOnCollect = true;

    [Tooltip("When true (default), standalone physics junk (root Rigidbody + NetworkRigidbody — gore, " +
             "Vlad pieces, gut chunks) gets a KickablePhysicsBody at runtime on every peer: players " +
             "can kick it, and limb bones briefly ragdoll before freezing kinematic again. Ignored " +
             "for suspect bodies, mutants and other character-driven junk.")]
    [SerializeField] private bool _kickable = true;

    [Tooltip("When true, the flamethrower can burn this junk away (organic remains: gore, body parts, " +
             "guts). Burning it fully removes it exactly like bagging would and credits any cleanup " +
             "task that requires it. Suspect and mutant corpses are always burnable regardless of " +
             "this flag. Leave false for ordinary trash (tires, chairs, bags of junk).")]
    [SerializeField] private bool _burnable;

    /// <summary>
    /// Fired on the server when a JunkItem is fully burned away by fire (see
    /// <see cref="BurnAwayServer"/>). Separate from <see cref="OnAnyJunkItemCollected"/>, which
    /// means "went into a trash bag" and is balanced by a later dumpster deposit.
    /// </summary>
    public static event Action<JunkItem> OnAnyJunkItemBurned;

    /// <summary>
    /// True when fire can consume this item: explicitly flagged organic junk, or a character body
    /// (suspect / mutant corpse) whose JunkItem marks it as collectible remains.
    /// </summary>
    public bool IsBurnable => _burnable || _suspect != null || _isMutantCorpse;

    private bool _isMutantCorpse;

    /// <summary>Server-only. Marks this body as collectible junk (or clears it). Does not touch
    /// this component's Unity 'enabled' flag — see <see cref="IsCollectible"/>.</summary>
    public void SetCollectible(bool collectible)
    {
        if (!IsServer) return;
        IsCollectible.Value = collectible;
    }

    /// <summary>
    /// Cached <see cref="SuspectCharacter"/> on this GameObject, if any. Suspect bodies are the one
    /// case where this component's Unity 'enabled' flag is meaningless (it is deliberately left off
    /// and never toggled — see <see cref="IsCollectible"/>), so collectibility has to be read from
    /// <see cref="IsCollectible"/> instead. Null for ordinary trash and mutant gore/corpses.
    /// </summary>
    private SuspectCharacter _suspect;

    /// <summary>
    /// True when this is live, collectible junk rather than a dormant component or a still-living
    /// character. Zone membership is intentionally not part of this predicate: dead mutants and gore
    /// remain baggable wherever they land, while <see cref="TakeOutTrashTask"/> separately decides
    /// whether an item advances a cleanup task.
    ///
    /// This is the single pickup-affordance predicate: it drives whether the item can be targeted
    /// at all (<see cref="IsInteractable"/>). Objective presentation additionally requires the
    /// replicated <see cref="IsTaskRequired"/> flag in <see cref="JunkPickupHighlightService"/>.
    ///
    /// Collection additionally requires a non-full trash bag (see <see cref="Interact"/>); that is a
    /// property of the player, not of the junk, so it is intentionally not part of this.
    /// </summary>
    public bool CanBeCollected
    {
        get
        {
            if (!gameObject.activeInHierarchy) return false;

            if (_suspect != null) return IsCollectible.Value;

            return enabled;
        }
    }

    /// <summary>
    /// Junk is targetable exactly when it is collectible, so the reticle can never offer a pickup the
    /// item will refuse. Cleanup-zone membership affects task credit only, never this affordance.
    /// </summary>
    public override bool IsInteractable => CanBeCollected;

    /// <summary>
    /// Trash, gore and corpses show their objective highlight as the faint pulsing overlay shared
    /// with broken fences (Resources/Highlight/ObjectivePulse.asset) rather than a pulsing outline.
    /// Hover still uses the authored outline.
    /// </summary>
    protected override bool UseOverlayPulseForHold => true;

    protected override void Awake()
    {
        base.Awake();

        _suspect = GetComponent<SuspectCharacter>();
        _isMutantCorpse = GetComponentInParent<MutantEnemy>() != null;

        // Runs on every peer at instantiate time, so the component set is identical everywhere.
        if (_kickable && _suspect == null)
            KickablePhysicsBody.TryAttach(this);

        if (string.IsNullOrEmpty(interactText))
            interactText = DefaultInteractText;
    }

    // ── Findability highlight registration ────────────────────────────────────

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Re-evaluate the glow when a body becomes (or stops being) collectible mid-run — e.g. a
        // suspect corpse on death or a reusable guard corpse being cleared after collection.
        IsCollectible.OnValueChanged += OnIsCollectibleChanged;
        IsTaskRequired.OnValueChanged += OnIsTaskRequiredChanged;
        TutorialHighlight.OnValueChanged += OnTutorialHighlightChanged;

        // Apply the current value for late joiners — an item already called out by the tutorial
        // must light up for a client that connects after the call-out was issued.
        if (TutorialHighlight.Value)
            SetForceHighlight(true, HighlightHold.Tutorial);

        JunkPickupHighlightService.Register(this);
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();

        IsCollectible.OnValueChanged -= OnIsCollectibleChanged;
        IsTaskRequired.OnValueChanged -= OnIsTaskRequiredChanged;
        TutorialHighlight.OnValueChanged -= OnTutorialHighlightChanged;

        JunkPickupHighlightService.Unregister(this);
    }

    private void OnTutorialHighlightChanged(bool previous, bool current)
    {
        SetForceHighlight(current, HighlightHold.Tutorial);
    }

    /// <summary>
    /// Overrides (rather than hides) <see cref="NetworkBehaviour.OnDestroy"/> so Netcode's own
    /// teardown still runs — declaring a plain private OnDestroy here would shadow the virtual base
    /// and silently skip it.
    /// </summary>
    public override void OnDestroy()
    {
        JunkPickupHighlightService.Unregister(this);
        base.OnDestroy();
    }

    /// <summary>
    /// Mutant corpses and gore chunks become collectible by having this component enabled at runtime
    /// (see <c>MutantEnemy.ApplyCorpseJunkPickupState</c>), which fires OnEnable rather than changing
    /// any NetworkVariable — so re-register here to light the body up the instant it settles instead
    /// of leaving it dark.
    /// </summary>
    private void OnEnable()
    {
        if (IsSpawned)
            JunkPickupHighlightService.Register(this);
    }

    private void OnDisable()
    {
        JunkPickupHighlightService.Unregister(this);
    }

    private void OnIsTaskRequiredChanged(bool previous, bool current)
    {
        if (!IsSpawned) return;

        JunkPickupHighlightService.Refresh(this);
    }

    private void OnIsCollectibleChanged(bool previous, bool current)
    {
        if (!IsSpawned) return;

        JunkPickupHighlightService.Refresh(this);
    }

    // ── Interaction ───────────────────────────────────────────────────────────

    /// <summary>
    /// Interact key (E / West) while holding a trash bag collects this junk — it's a world
    /// interaction. The controller routes E to <see cref="InteractWithItem"/> (default
    /// <see cref="Interactable.GetItemTargetKey"/>); this fallback covers direct Interact calls.
    /// Does nothing empty-handed or with any other item.
    /// </summary>
    public override void Interact(PlayerInteractionController player)
    {
        if (player == null) return;
        TryCollectInto(player.HeldObject as TrashBag);
    }

    /// <summary>Interact-key prompt only while the player holds a trash bag (full bags still show it, then toast).</summary>
    public override bool ShowsInteractPrompt(PlayerInteractionController player) =>
        player != null && player.HeldObject is TrashBag;

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject heldItem) => Loc.N("Collect");

    /// <summary>
    /// Interact key while holding a compatible item (TrashBag) — collects this junk item into the bag.
    /// Shows a "Trash is full" toast when the bag is full.
    /// </summary>
    public override void InteractWithItem(PlayerInteractionController player, PickableObject heldItem)
    {
        TryCollectInto(heldItem as TrashBag);
    }

    private static string BagFullMessage => "<color=red>" + Loc.T("Trash is full") + "</color>";
    private const float  BagFullNotifyCooldown = 1f;

    /// <summary>Shared across all junk items so spamming E/LMB on several items doesn't stack toasts.</summary>
    private static float _lastBagFullNotifyTime = float.NegativeInfinity;

    private void TryCollectInto(TrashBag bag)
    {
        if (bag == null) return;

        if (bag.IsFull)
        {
            NotifyBagFull();
            return;
        }

        CollectServerRpc(bag.NetworkObject);
    }

    /// <summary>Local-only feedback: "Trash is full" toast plus the negative error sound.</summary>
    private static void NotifyBagFull()
    {
        if (Time.unscaledTime - _lastBagFullNotifyTime < BagFullNotifyCooldown) return;
        _lastBagFullNotifyTime = Time.unscaledTime;

        UIController.Instance?.ShowErrorNotification(BagFullMessage);
    }

    // ── Server RPC ────────────────────────────────────────────────────────────

    /// <summary>
    /// Server-side collection: re-validates bag capacity to guard against race conditions,
    /// increments the bag's junk count, then despawns this item.
    /// RequireOwnership = false so any client can trigger collection.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void CollectServerRpc(NetworkObjectReference bagRef)
    {
        if (!bagRef.TryGet(out NetworkObject bagNetObj))
        {
            Debug.LogWarning("[JunkItem] CollectServerRpc: bag NetworkObject not found.");
            return;
        }

        TrashBag bag = bagNetObj.GetComponent<TrashBag>();

        if (bag == null)
        {
            Debug.LogWarning("[JunkItem] CollectServerRpc: NetworkObject has no TrashBag component.");
            return;
        }

        CollectServer(bag);
    }

    internal void CollectServer(TrashBag bag)
    {
        if (!IsServer || !IsSpawned || !CanBeCollected || bag == null ||
            !bag.IsSpawned || bag.IsFull || bag.IsDeposited) return;

        // Organic remains (gore, body parts, guts, corpses) add a squish on top of the pickup sound.
        bag.AddJunk(isGore: IsBurnable);

        // Despawn BEFORE firing the collection events: TakeOutTrashTask.OnJunkItemCollected
        // prunes its tracked list by checking NetworkObject.IsSpawned, so listeners must see
        // this item as already despawned, otherwise the just-collected item survives that
        // prune and is only removed on the *next* collection — permanently leaking a stale
        // "ghost" entry for the last item of any run (nothing ever prunes it again), which
        // keeps ThreatLevel (and therefore CheckpointIntegrityService's score) from ever
        // fully reaching 0/100% even once everything visible has been cleaned up.
        //
        // _destroyOnCollect is false for junk on a reusable GameObject (e.g. a guard corpse) —
        // those are left spawned and alive, just no longer collectible; OnCollected below is
        // responsible for hiding/resetting them for reuse.
        if (_destroyOnCollect)
            NetworkObject.Despawn(destroy: true);
        else
        {
            IsTaskRequired.Value = false;
            TutorialHighlight.Value = false;
            IsCollectible.Value = false;
        }

        OnCollected?.Invoke();
        OnAnyJunkItemCollected?.Invoke(this);
    }

    // ── Fire ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Server-only. Removes this item because fire completely burned it. Mirrors
    /// <see cref="CollectServerRpc"/> (despawn, or reset for reusable bodies, then
    /// <see cref="OnCollected"/> so owning systems clean up), except no bag is involved: the
    /// cleanup task is credited directly via <see cref="TakeOutTrashTask.CreditBurnedJunkItem"/>
    /// because no dumpster deposit will ever follow. Returns false if the item can't burn.
    /// </summary>
    public bool BurnAwayServer()
    {
        if (!IsServer || !IsSpawned || !IsBurnable || !CanBeCollected)
            return false;

        NetworkObject netObj = NetworkObject;

        // Credit BEFORE despawning — the task identifies the item by its live NetworkObject.
        TakeOutTrashTask.Instance?.CreditBurnedJunkItem(netObj);

        if (_destroyOnCollect)
            netObj.Despawn(destroy: true);
        else
        {
            IsTaskRequired.Value = false;
            TutorialHighlight.Value = false;
            IsCollectible.Value = false;
        }

        OnCollected?.Invoke();
        OnAnyJunkItemBurned?.Invoke(this);
        return true;
    }
}
