using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;

public class InkStamp : Interactable, IPickupSlot
{
    [SerializeField] private PlaceObjectSlot stampPlaceObjectSlot;
    public StampContainer.StampType StampType;
    [SerializeField] private PickableObject inkStampPickup;
    private PickableObject spawnedInkStamp;

    [Header("Ink Label")]
    [SerializeField] private StampInkLabel inkLabel;

    /// <summary>
    /// Tracks the spawned stamp NetworkObject across all clients so that non-host
    /// clients can resolve <see cref="spawnedInkStamp"/> as soon as the value is set,
    /// without relying on ClientRpc ordering relative to OnNetworkSpawn.
    /// </summary>
    private NetworkVariable<NetworkObjectReference> _spawnedStampRef = new NetworkVariable<NetworkObjectReference>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Networked interactability gate for the stamp slot collider.
    /// Defaults to true so stamps are always interactable out of the box.
    /// Day_01's tutorial path explicitly overrides this to false and re-enables
    /// it at the stamping beat. Any future tutorial can do the same.
    /// Applied on all clients via OnValueChanged and on late-joiners via OnNetworkSpawn.
    /// </summary>
    private NetworkVariable<bool> _slotInteractable = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Whether the stamp is currently sitting in its slot.
    /// Authoritative on the server; replicated to all clients so every machine
    /// agrees on the placed state before allowing a pickup interaction.
    /// </summary>
    private NetworkVariable<bool> _isPlaced = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        _spawnedStampRef.OnValueChanged  += OnSpawnedStampRefChanged;
        _slotInteractable.OnValueChanged += OnSlotInteractableChanged;
        _isPlaced.OnValueChanged         += OnIsPlacedChanged;

        // Apply current states for late-joiners.
        ApplySlotInteractable(_slotInteractable.Value);
        stampPlaceObjectSlot.IsPlaced = _isPlaced.Value;

        if (IsServer)
        {
            _isPlaced.Value = true;
            SpawnInkStamp();

            // Self-heal for resumed saves: never start Day 2+ with a tutorial-locked slot.
            if (TutorialGateRules.IsPastDay1 && !_slotInteractable.Value)
                _slotInteractable.Value = true;
        }
        else
        {
            // On clients, the NetworkVariable may already be populated if we joined late —
            // but the referenced NetworkObject may not yet be registered on this client if it
            // arrives later in the same spawn snapshot. Start a coroutine to retry every frame
            // until the reference resolves so client interactions never silently fail.
            if (!TryResolveSpawnedStamp(_spawnedStampRef.Value))
                StartCoroutine(RetryResolveSpawnedStamp());
        }
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        _spawnedStampRef.OnValueChanged  -= OnSpawnedStampRefChanged;
        _slotInteractable.OnValueChanged -= OnSlotInteractableChanged;
        _isPlaced.OnValueChanged         -= OnIsPlacedChanged;
    }

    /// <summary>Shows the ink count label when the player's reticle hovers over this stamp slot.</summary>
    protected override void OnHighlight()
    {
        base.OnHighlight();
        inkLabel?.Show(StampType);
    }

    /// <summary>Hides the ink count label when the reticle leaves this stamp slot.</summary>
    protected override void OnStopHighlight()
    {
        base.OnStopHighlight();
        inkLabel?.Hide();
    }

    private void OnSlotInteractableChanged(bool oldValue, bool newValue) => ApplySlotInteractable(newValue);

    private void OnIsPlacedChanged(bool oldValue, bool newValue) => stampPlaceObjectSlot.IsPlaced = newValue;

    private void ApplySlotInteractable(bool value)
    {
        if (!value)
            Debug.Log($"[InkStamp] '{name}' slot collider disabled (Day {TutorialGateRules.CurrentDay}).", this);

        Collider col = GetComponent<Collider>();
        if (col != null) col.enabled = value;
    }

    private void OnSpawnedStampRefChanged(NetworkObjectReference previous, NetworkObjectReference current)
    {
        if (!TryResolveSpawnedStamp(current))
            StartCoroutine(RetryResolveSpawnedStamp());
    }

    /// <summary>
    /// Attempts to resolve the spawned stamp pickup from a <see cref="NetworkObjectReference"/>.
    /// Returns true when the reference is successfully resolved.
    /// Returns false when the NetworkObject is not yet registered on this client (may retry later).
    /// </summary>
    private bool TryResolveSpawnedStamp(NetworkObjectReference stampRef)
    {
        if (!stampRef.TryGet(out NetworkObject stampNetObj)) return false;
        PickableObject stamp = stampNetObj.GetComponent<PickableObject>();
        if (stamp == null) return false;

        spawnedInkStamp = stamp;
        if (stamp is InkStampPickup stampPickup) stampPickup.HomeStation = this;
        // CanPickUpManually must be false so the player cannot grab the pickup directly —
        // only InkStamp.Interact (slot interaction) sets it to true before a pickup.
        // Collider state is authoritative via _networkInteractableOverride (set by
        // LockInteractableNetworked in SpawnInkStamp), so no local SetInteractable call needed.
        stamp.CanPickUpManually = false;
        return true;
    }

    /// <summary>
    /// Retries stamp resolution once per frame until it succeeds.
    /// This handles the NGO race where <see cref="_spawnedStampRef"/> already holds its final
    /// value when the client's <see cref="OnNetworkSpawn"/> fires, but the referenced
    /// <see cref="NetworkObject"/> has not yet been registered on this client (it arrives
    /// later in the same snapshot). Because the NetworkVariable does not change after this
    /// point, <see cref="OnSpawnedStampRefChanged"/> never fires — without this retry,
    /// <see cref="spawnedInkStamp"/> would remain null and client interactions with the
    /// stamp slot would silently fail.
    /// </summary>
    private System.Collections.IEnumerator RetryResolveSpawnedStamp()
    {
        while (spawnedInkStamp == null)
        {
            yield return null;
            TryResolveSpawnedStamp(_spawnedStampRef.Value);
        }
    }

    private void SpawnInkStamp()
    {
        NetworkObject inkStampNetObj = inkStampPickup.GetComponent<NetworkObject>();
        if (inkStampNetObj == null)
        {
            Debug.LogError("InkStamp: inkStampPickup prefab is missing a NetworkObject component.");
            return;
        }

        NetworkObject inkStamp = Instantiate(
            inkStampNetObj,
            stampPlaceObjectSlot.PlaceObjectPos.position,
            stampPlaceObjectSlot.PlaceObjectPos.rotation
        );
        inkStamp.Spawn();

        spawnedInkStamp = inkStamp.GetComponent<PickableObject>();
        if (spawnedInkStamp is InkStampPickup stampPickup) stampPickup.HomeStation = this;
        spawnedInkStamp.CanPickUpManually = false;
        // LockInteractableNetworked writes _networkInteractableOverride = 0 as a NetworkVariable
        // so every client receives the locked state reliably via OnValueChanged, regardless of
        // OnNetworkSpawn ordering. It also sets _interactableLocked = true on all clients,
        // which blocks OnHoldingClientChanged from re-enabling colliders on stamp release.
        spawnedInkStamp.LockInteractableNetworked();

        // Publishing to the NetworkVariable replicates the reference to all clients,
        // triggering OnSpawnedStampRefChanged which resolves spawnedInkStamp there too.
        _spawnedStampRef.Value = inkStamp;
    }

    /// <summary>
    /// Enables or disables interaction with this stamp slot on all clients.
    /// Routes through the server so the state persists for late-joiners via the NetworkVariable.
    /// </summary>
    public void SetSlotInteractable(bool value)
    {
        // Guard: DayActivated can be called before NGO spawns scene NetworkObjects
        // (e.g. during the debug skip-to-Day1 startup path). Silently ignore the call;
        // OnDayStarted re-applies the correct state once the network is ready.
        if (!IsSpawned) return;

        if (IsServer)
            WriteSlotInteractableServer(value);
        else
            SetSlotInteractableServerRpc(value);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetSlotInteractableServerRpc(bool value) => WriteSlotInteractableServer(value);

    /// <summary>
    /// Server-only write of <see cref="_slotInteractable"/>. Stamp slots are only ever
    /// tutorial-locked on Day 1 — from Day 2 onward they must always be usable, so any
    /// lock request past Day 1 is rejected and logged with its call stack so the caller
    /// can be identified.
    /// </summary>
    private void WriteSlotInteractableServer(bool value)
    {
        if (!value && TutorialGateRules.IsPastDay1)
        {
            Debug.LogWarning($"[InkStamp] Rejected lock of '{name}' on Day {TutorialGateRules.CurrentDay} — stamp slots are never locked after Day 1. Caller:\n{System.Environment.StackTrace}", this);
            value = true;
        }

        _slotInteractable.Value = value;
    }

    /// <summary>
    /// Permanently disables interaction with both this slot and the spawned stamp pickup on all clients.
    /// Call this once the player has returned the stamp and it should remain locked for the session.
    /// </summary>
    public void LockStampAndSlot()
    {
        SetSlotInteractable(false);
        if (spawnedInkStamp != null)
            spawnedInkStamp.LockInteractableNetworked();
    }

    /// <summary>True while the stamp is sitting in its slot; false once the player has picked it up.</summary>
    public bool IsStampInSlot => _isPlaced.Value;

    /// <summary>
    /// Fired on the local client the moment the player picks the ink stamp pickup up out of
    /// this station's slot. Passes this <see cref="InkStamp"/> station so subscribers can tell
    /// which color was grabbed (e.g. compare against a specific station reference).
    /// Subscribe in tutorial scripts to react when the player grabs a stamp from its slot.
    /// </summary>
    public static event System.Action<InkStamp> OnAnyStampPickedUp;

    protected override string DefaultInteractVerb => Loc.N("Take stamp");

    /// <summary>
    /// "[E] Take stamp" only when Interact would actually take it: the stamp is in the slot and the
    /// player's hands are empty. Returning the stamp shows its own "Put back" prompt via
    /// <see cref="Interactable.CanInteractWithItem"/>; an empty slot otherwise only highlights.
    /// </summary>
    public override bool ShowsInteractPrompt(PlayerInteractionController player) =>
        _isPlaced.Value && player != null && player.HeldObject == null;

    /// <summary>Only an empty slot takes items (the matching stamp); a filled slot never reports "Not compatible".</summary>
    public override bool AcceptsHeldItems => !_isPlaced.Value;

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) => Loc.N("Put back");

    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);

        // Lazy-resolve the stamp reference as a safety net: if the per-frame retry coroutine
        // hasn't completed yet (e.g. extreme network latency on first frame), attempt it now.
        if (spawnedInkStamp == null)
            TryResolveSpawnedStamp(_spawnedStampRef.Value);

        if (spawnedInkStamp == null)
        {
            Debug.LogWarning("InkStamp.Interact: spawnedInkStamp is not yet resolved on this client.");
            return;
        }

        // Guard against a race where two clients both see IsPlaced=true before the
        // server's NetworkVariable write propagates. Only the server mutates _isPlaced.
        if (player.pickupController.HeldObject == null && _isPlaced.Value)
        {
            if (IsServer)
                SetIsPlaced(false);
            else
                SetIsPlacedServerRpc(false);

            // Re-enable the pickup so PickUpObject can claim it; it will immediately disable
            // interactability again as its optimistic lock before the ownership RPC lands.
            spawnedInkStamp.CanPickUpManually = true;
            spawnedInkStamp.SetInteractable(true);

            player.pickupController.PickUpObject(spawnedInkStamp);

            OnAnyStampPickedUp?.Invoke(this);
        }
    }

    public override void InteractWithItem(PlayerInteractionController player, PickableObject item)
    {
        if (stampPlaceObjectSlot == null) return;
        if (item.ItemData != stampPlaceObjectSlot.itemThatCanBePlaced.ItemData) return;

        base.InteractWithItem(player, item);
        player.pickupController.DropObject(stampPlaceObjectSlot.PlaceObjectPos);

        // Re-lock the pickup immediately after it is returned to the slot.
        // InkStamp.Interact enabled colliders and set CanPickUpManually = true locally;
        // we must undo that here because LockStampAndSlot's LockInteractableNetworked call
        // will not fire OnValueChanged (the NV is already 0), so the colliders would otherwise
        // remain enabled on the machine that last interacted with the stamp.
        if (spawnedInkStamp != null)
        {
            spawnedInkStamp.CanPickUpManually = false;
            spawnedInkStamp.SetInteractable(false);
        }

        if (IsServer)
            SetIsPlaced(true);
        else
            SetIsPlacedServerRpc(true);
    }

    private void SetIsPlaced(bool value)
    {
        _isPlaced.Value = value;
        stampPlaceObjectSlot.IsPlaced = value;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetIsPlacedServerRpc(bool value) => SetIsPlaced(value);

    /// <summary>
    /// Server-only. Puts this holder's stamp back in its slot and marks the slot filled, the same
    /// end state as a player returning it (<see cref="InteractWithItem"/>). Used when the player
    /// holding the stamp disconnects or dies: the normal drop would leave the stamp on the floor
    /// while <see cref="_isPlaced"/> stays false, and since the stamp can only be taken through
    /// this holder, nobody could pick it up again. Returns false if the return could not be done.
    /// </summary>
    public bool ReturnStampToSlotServer(PickableObject stamp)
    {
        if (!IsServer || !IsSpawned || stamp == null || stamp != spawnedInkStamp) return false;
        if (stampPlaceObjectSlot == null || stampPlaceObjectSlot.PlaceObjectPos == null) return false;

        Transform slot = stampPlaceObjectSlot.PlaceObjectPos;
        NetworkObject slotOwner = slot.GetComponentInParent<NetworkObject>();
        if (slotOwner == null) return false;

        stamp.CanPickUpManually = false;
        stamp.PlaceInSlotFromServer(new NetworkObjectReference(slotOwner), GetRelativePath(slotOwner.transform, slot),
            slot.position, slot.rotation);
        SetIsPlaced(true);

        Debug.Log($"[InkStamp] Returned '{stamp.name}' to '{name}' after its holder left or dropped it.", this);
        return true;
    }

    private static string GetRelativePath(Transform root, Transform target)
    {
        if (target == root) return string.Empty;
        string path = target.name;
        for (Transform t = target.parent; t != null && t != root; t = t.parent)
            path = t.name + "/" + path;
        return path;
    }
}
