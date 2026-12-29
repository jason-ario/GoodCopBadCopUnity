using System;
using System.Collections;
using DG.Tweening;
using HighlightPlus;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Events;

[RequireComponent(typeof(ParentConstraint))]
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(NetworkRigidbody))]
[RequireComponent(typeof(PickableColliderController))]
public class PickableObject : Interactable
{
    // Virtual methods allow overriding
    protected MeshRenderer[] meshRenderers;
    bool setSeeThrough = false;
    protected PlayerPickupController playerPickupController;
    [SerializeField] PickableItemData itemData;
    public PickableItemData ItemData => itemData;

    [Header("Throw Impact Audio")]
    [Tooltip("How long after being thrown this object will play its place/impact sound when it hits things.")]
    [SerializeField] private float throwImpactSfxDuration = 3.5f;

    [Tooltip("Minimum time between impact sounds while the throw impact window is active, so bumping multiple things in quick succession doesn't spam the sound.")]
    [SerializeField] private float throwImpactSfxCooldown = 0.5f;

    /// <summary>Time.time value after which impact sounds no longer play. -1 while inactive.</summary>
    private float _throwImpactWindowEndTime = -1f;

    /// <summary>Earliest Time.time at which the next impact sound is allowed to play.</summary>
    private float _nextImpactSfxAllowedTime;

    /// <summary>
    /// Server-only. Time.time until which collisions count as impacts of a player throw
    /// (<see cref="ThrowServerRpc"/>), feeding <see cref="OnPlayerThrowImpactServer"/>. Forced
    /// physics drops (death, disconnect) deliberately do not open it. -1 while inactive.
    /// </summary>
    private float _playerThrowImpactEndTime = -1f;
    private ulong _playerThrowerClientId = ulong.MaxValue;
    private ParentConstraint _parentConstraint;
    private SocketFollow _socketFollow;
    private InteractableCollider[] interactableColliders = Array.Empty<InteractableCollider>();
    protected Rigidbody _rb;
    private PickableColliderController _colliderController;
    public UnityAction OnEquip;
    public UnityAction OnUnEquip;

    /// <summary>
    /// Fired on the local client the moment this object is picked up by any player.
    /// Safe to subscribe from tutorial systems that need to react to a specific instance being grabbed.
    /// </summary>
    public event Action OnPickedUpEvent;

    /// <summary>
    /// Fired on the local client the moment this object is released/dropped by any player.
    /// Safe to subscribe from tutorial systems that need to react to a specific instance being placed.
    /// </summary>
    public event Action OnDroppedEvent;

    /// <summary>
    /// Fired on ALL instances (clients AND server) the moment this object is picked up by any player.
    /// Driven by the server-authoritative <see cref="_holdingClientId"/> NetworkVariable, so it
    /// fires on the server's instance even when a remote client does the pickup — unlike
    /// <see cref="OnEquip"/> which only fires on the local client.
    /// </summary>
    public event Action OnPickedUpNetworked;

    /// <summary>
    /// Fired on the requesting client when the server rejects its
    /// <see cref="ClaimHolderServerRpc"/>/<see cref="RequestOwnershipServerRpc"/> call because
    /// another player already claimed this object first (the race window between two players
    /// grabbing the same object in the same frame). <see cref="PlayerPickupController"/> should
    /// undo the optimistic local pickup it performed when this fires.
    /// </summary>
    public event Action OnGrabRejected;

    /// <summary>
    /// Fired on ALL instances (clients AND server) whenever this object's authoritative
    /// stowed state changes, driven by the server-authoritative <see cref="_isStowed"/>
    /// NetworkVariable. Subclasses with extra parts that aren't plain child renderers
    /// (e.g. <see cref="ExamNotebook"/>'s dynamically-spawned pages) should subscribe to
    /// this to hide/show those parts in sync on every client, rather than relying on
    /// <see cref="OnStowed"/>, which only runs on the local owner performing the stow.
    /// </summary>
    public event Action<bool> OnStowedNetworked;

    /// <summary>
    /// Fired on ALL instances (clients AND server) whenever the authoritative
    /// <see cref="_isContainedInSupplyBox"/> state changes. Unlike <see cref="OnPickedUpNetworked"/>,
    /// this is never suppressed by the interactable lock, so <see cref="SupplyBox"/> can reliably
    /// detect removal regardless of which player took the item.
    /// </summary>
    public event Action<bool> OnSupplyBoxContainmentChangedNetworked;

    /// <summary>True while this item is authoritatively contained by a supply box.</summary>
    public bool IsContainedInSupplyBox => _isContainedInSupplyBox.Value;

    /// <summary>
    /// True while this item is slotted into the given supply box. Reads only replicated state,
    /// so it gives the same answer on the server, host, and every client.
    /// </summary>
    public bool IsContainedInSupplyBoxOf(NetworkObject box) =>
        box != null &&
        _isContainedInSupplyBox.Value &&
        _supplyBoxSlotOwner.Value.NetworkObjectId == box.NetworkObjectId;
    protected bool isUsing;

    /// <summary>
    /// True while the local owner is actively using this item (e.g. holding LMB to mop).
    /// Exposed so external systems (e.g. <see cref="DialogueChoiceSystem"/>) can check
    /// whether use should be interrupted before locking player controls.
    /// </summary>
    public bool IsBeingUsed => isUsing;

    private float _reloadStart, _reloadDuration;
    public bool IsReloading => _reloadDuration > 0f && Time.time - _reloadStart < _reloadDuration;
    public float ReloadProgress => IsReloading ? (Time.time - _reloadStart) / _reloadDuration : 1f;

    // Called by the gun's existing successful reload RPC, on the owner and observers.
    protected void BeginReloadMotion(float duration)
    {
        _reloadStart = Time.time;
        _reloadDuration = duration;
    }

    public bool CanPickUpManually { get; set; } = true;

    // ── Player release rules ──────────────────────────────────────────────────
    // Per-instance versions of the PickableItemData flags. Input/HUD code asks these instead of the
    // asset so a subclass can lock one specific item in hand (e.g. KeyController's "must be used").

    /// <summary>Whether the holder may throw this item (MMB / ThrowObject).</summary>
    public virtual bool CanBeThrownByPlayer => ItemData == null || ItemData.canBeThrown;

    /// <summary>Whether this item may go into a hotbar slot / on the body. False keeps the hotbar locked while held.</summary>
    public virtual bool CanBeStowedByPlayer => ItemData == null || ItemData.canBeStowed;

    /// <summary>Whether the holder may put this item down with the placer (RMB / aim-ghost placement).</summary>
    public virtual bool CanBePlacedByPlayer => ItemData == null || !ItemData.cantUsePlacementBoard;

    /// <summary>
    /// When true, colliders are permanently disabled regardless of holder network-variable
    /// changes. Use <see cref="LockInteractable"/> / <see cref="UnlockInteractable"/> to
    /// set this — for tutorial-only scenarios where an object must stay non-interactable
    /// after being filed into a folder.
    /// </summary>
    private bool _interactableLocked;

    /// <summary>
    /// Permanently disables this object's colliders so that no subsequent holder
    /// network-variable change can re-enable them. Call <see cref="UnlockInteractable"/>
    /// to restore normal behaviour.
    /// </summary>
    public void LockInteractable()
    {
        _interactableLocked = true;
        SetInteractable(false);
    }

    /// <summary>Clears the permanent interactable lock and re-enables colliders.</summary>
    public void UnlockInteractable()
    {
        _interactableLocked = false;
        SetInteractable(true);
    }

    /// <summary>
    /// The client ID of the player currently holding this object.
    /// Set to ulong.MaxValue when no one is holding it.
    /// </summary>
    private NetworkVariable<ulong> _holdingClientId = new NetworkVariable<ulong>(
        ulong.MaxValue,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// Authoritative interactable state set by tutorial logic.
    /// Stored as a NetworkVariable so late-joining clients inherit the correct state.
    /// -1 = unset (defer to _holdingClientId logic), 0 = forced off, 1 = forced on.
    /// </summary>
    private NetworkVariable<int> _networkInteractableOverride = new NetworkVariable<int>(
        -1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// True while this object is stowed (hidden) at a player's hip anchor. Server-authoritative
    /// so every client — not just the local owner performing the stow — hides/shows the
    /// GameObject in sync. Without this, only the owner's local <c>SetActive(false)</c> call
    /// took effect, leaving the item visibly floating at the stow point for other players.
    /// </summary>
    /// <remarks>
    /// Carries the requester and its request sequence alongside the flag so the requesting peer can
    /// tell the echo of its LATEST request apart from echoes of earlier ones (rapid hotbar toggling
    /// produces stowed=true/false/true echoes). Server-forced writes use
    /// <see cref="StowState.ServerForced"/> and are applied by every peer.
    /// </remarks>
    private NetworkVariable<StowState> _isStowed = new NetworkVariable<StowState>(
        StowState.Forced(false),
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Replicated stowed flag plus the request that produced it.</summary>
    public struct StowState : INetworkSerializable, System.IEquatable<StowState>
    {
        /// <summary>Requester id used for server-forced changes (death drop, restore, release).</summary>
        public const ulong ServerForced = ulong.MaxValue;

        public bool  Stowed;
        public ulong RequesterClientId;
        public uint  RequestSeq;

        public static StowState Forced(bool stowed) =>
            new StowState { Stowed = stowed, RequesterClientId = ServerForced, RequestSeq = 0 };

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Stowed);
            serializer.SerializeValue(ref RequesterClientId);
            serializer.SerializeValue(ref RequestSeq);
        }

        public bool Equals(StowState other) =>
            Stowed == other.Stowed && RequesterClientId == other.RequesterClientId && RequestSeq == other.RequestSeq;

        public override bool Equals(object obj) => obj is StowState other && Equals(other);
        public override int GetHashCode() => System.HashCode.Combine(Stowed, RequesterClientId, RequestSeq);
    }

    /// <summary>
    /// True while the holder has this item hidden in hand because their guidebook is open.
    /// Server-authoritative so the server and every observer hide the item too; the holder
    /// applies it locally (see <see cref="GuidebookController"/>) and ignores the echo.
    /// Cleared by the server whenever the holder changes or the item is force-released.
    /// </summary>
    private NetworkVariable<bool> _isHiddenForGuidebook = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>True while the holder's guidebook is open and this held item is hidden on every peer.</summary>
    public bool IsHiddenForGuidebook => _isHiddenForGuidebook.Value;

    /// <summary>
    /// Holder-side, local-only: true from the moment the local <see cref="GuidebookController"/>
    /// hides this held item until it re-shows it. Unlike <see cref="IsHiddenForGuidebook"/> this
    /// doesn't wait for a server round-trip, so self-healing / echo paths that re-activate an
    /// "unexpectedly hidden" held item (<see cref="PlayerInventory"/> reconcile, stowed=false
    /// echoes) can tell the guidebook hide apart and leave the item hidden.
    /// </summary>
    public bool IsLocallyHiddenForGuidebook { get; set; }

    /// <summary>
    /// True while this item is physically contained by a supply box. The server writes this
    /// before spawning delivered contents, so every peer makes the item's colliders triggers
    /// and its rigidbodies kinematic before it can push against the box.
    /// </summary>
    private NetworkVariable<bool> _isContainedInSupplyBox = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// The supply box NetworkObject this item is slotted into while <see cref="_isContainedInSupplyBox"/>
    /// is true. <see cref="PlaceInSlotClientRpc"/> is a one-shot RPC that late-joining clients never
    /// receive, so this (with <see cref="_supplyBoxSlotPath"/>) lets them rebuild the local
    /// ParentConstraint on spawn instead of leaving the item frozen at its spawn-time position.
    /// </summary>
    private NetworkVariable<NetworkObjectReference> _supplyBoxSlotOwner = new NetworkVariable<NetworkObjectReference>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Relative path from <see cref="_supplyBoxSlotOwner"/> to the contents transform.</summary>
    private NetworkVariable<FixedString128Bytes> _supplyBoxSlotPath = new NetworkVariable<FixedString128Bytes>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// The folder NetworkObject this document is filed in (via <see cref="SocketFollow"/>), or
    /// default when not filed. Folder filing is otherwise broadcast only through one-shot
    /// ClientRpcs (<see cref="PlaceInSlotClientRpc"/>, ExamNotebook's NotifyPagePlacedInFolderClientRpc,
    /// FolderController.SyncDocumentAddedClientRpc), so a client that (re)connects after the
    /// document was filed would otherwise see it frozen at its spawn-time pose, unassociated
    /// with the folder. Server-written; cleared whenever the document leaves the slot.
    /// </summary>
    private NetworkVariable<NetworkObjectReference> _folderSlotOwner = new NetworkVariable<NetworkObjectReference>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Relative path from <see cref="_folderSlotOwner"/> to the slot transform. Empty when not filed.</summary>
    private NetworkVariable<FixedString128Bytes> _folderSlotPath = new NetworkVariable<FixedString128Bytes>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private Coroutine _lateJoinFolderSlotRoutine;

    /// <summary>
    /// Resolves the folder this object is filed in from the replicated slot state. Works on
    /// every peer, including clients that joined after the document was filed.
    /// </summary>
    public bool TryGetFiledFolder(out FolderController folder)
    {
        folder = null;
        if (_folderSlotPath.Value.IsEmpty) return false;
        if (!_folderSlotOwner.Value.TryGet(out NetworkObject owner) || owner == null) return false;
        folder = owner.GetComponent<FolderController>();
        return folder != null;
    }

    /// <summary>
    /// Server-only. Records that this object is filed into a folder slot so late-joining clients
    /// can rebuild the SocketFollow/folder association on spawn.
    /// </summary>
    public void RecordFolderSlotServer(NetworkObject folderNetObj, string slotRelativePath)
    {
        if (!IsServer || folderNetObj == null) return;
        _folderSlotOwner.Value = new NetworkObjectReference(folderNetObj);
        _folderSlotPath.Value = new FixedString128Bytes(slotRelativePath ?? string.Empty);
    }

    /// <summary>Server-only. Clears the replicated folder-slot record (no-op if not filed).</summary>
    private void ClearFolderSlotServer()
    {
        if (!IsServer || _folderSlotPath.Value.IsEmpty) return;
        _folderSlotOwner.Value = default;
        _folderSlotPath.Value = default;
    }

    /// <summary>Max seconds a late joiner waits for the supply box NetworkObject to resolve.</summary>
    private const float LateJoinSlotResolveTimeout = 5f;

    private Coroutine _lateJoinSlotRoutine;


    /// <summary>Returns true if any player is currently holding this object.</summary>
    public bool IsHeld => _holdingClientId.Value != ulong.MaxValue;

    /// <summary>Returns true if another player (not the local client) is currently holding this object.</summary>
    public bool IsHeldByOtherPlayer => _holdingClientId.Value != ulong.MaxValue &&
                                       _holdingClientId.Value != NetworkManager.Singleton.LocalClientId;

    /// <summary>
    /// When true, persistent highlight holds (tutorial/task call-outs) stay visible while this item
    /// is carried instead of being hidden. Default false. E.g. <see cref="FusePickup"/> keeps its
    /// "find the fuses" glow until it is seated in a fuse slot.
    /// </summary>
    protected virtual bool KeepHoldHighlightWhileHeld => false;

    /// <summary>Hides the hold glow while carried, unless <see cref="KeepHoldHighlightWhileHeld"/> opts out.</summary>
    private void ApplyHeldHighlightSuppression(bool held) =>
        SetHoldHighlightSuppressed(held && !KeepHoldHighlightWhileHeld);

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Picking up transfers ownership to the holder. Without this, NGO destroys every object a
        // disconnecting client owns before OnClientDisconnectCallback runs, so any item missed by
        // PlayerInventory's despawn drop would vanish instead of reaching the registry's sweep.
        if (IsServer) NetworkObject.DontDestroyWithOwner = true;

        _holdingClientId.OnValueChanged             += OnHoldingClientChanged;
        _networkInteractableOverride.OnValueChanged += OnNetworkInteractableOverrideChanged;
        _isStowed.OnValueChanged                    += OnIsStowedChanged;
        _isHiddenForGuidebook.OnValueChanged        += OnIsHiddenForGuidebookChanged;
        _isContainedInSupplyBox.OnValueChanged      += OnSupplyBoxContainmentChanged;

        // Apply tutorial override first; fall back to holder-based logic if unset.
        ApplyNetworkInteractableState();
        ApplySupplyBoxContainmentPhysics(_isContainedInSupplyBox.Value);

        // Late joiners must not see a held item glowing (task/tutorial holds are hidden while carried).
        ApplyHeldHighlightSuppression(IsHeld);

        // Late-joining clients need to inherit the current stowed / guidebook-hidden visibility too.
        gameObject.SetActive(!_isStowed.Value.Stowed && !_isHiddenForGuidebook.Value);
        if (_isHiddenForGuidebook.Value)
            OnHiddenForGuidebookNetworked(true);

        // Late-joining clients never received PlaceInSlotClientRpc for supply-box contents,
        // so rebuild the local slot attachment from the replicated box reference/path.
        if (!IsServer && _isContainedInSupplyBox.Value && isActiveAndEnabled)
            _lateJoinSlotRoutine = StartCoroutine(RestoreSupplyBoxSlotForLateJoin());

        // Same for documents filed into a folder before this client (re)connected.
        if (!IsServer && !_folderSlotPath.Value.IsEmpty && isActiveAndEnabled)
            _lateJoinFolderSlotRoutine = StartCoroutine(RestoreFolderSlotForLateJoin());

        PickableObjectRegistry.Instance.Register(this);
    }

    public override void OnNetworkDespawn()
    {
        // Diagnostics: OnNetworkDespawn runs synchronously inside the Despawn() call on the host,
        // so the logged stack names whatever despawned an item the local player is carrying.
        HeldItemDiagnostics.ReportIfOwnedByLocalPlayer(this, "despawned");

        // Run the "about to despawn" cleanup hook here — rather than only at the single
        // DespawnServerRpc call site — so it fires for EVERY despawn path (checkpoint/save
        // restore forcing a non-existent item away via ApplySaveData, DailyPickupSpawnManager
        // clearing leftovers, etc.), not just an explicit player-initiated despawn. Subclasses
        // like ExamNotebook rely on this to despawn objects that are logically part of them
        // but aren't NetworkObject children (e.g. dynamically-spawned pages) — otherwise those
        // are orphaned in the scene whenever this object is despawned through any other path.
        if (IsServer)
            OnBeforeDespawnServer();

        if (_lateJoinSlotRoutine != null)
        {
            StopCoroutine(_lateJoinSlotRoutine);
            _lateJoinSlotRoutine = null;
        }

        if (_lateJoinFolderSlotRoutine != null)
        {
            StopCoroutine(_lateJoinFolderSlotRoutine);
            _lateJoinFolderSlotRoutine = null;
        }

        base.OnNetworkDespawn();
        _holdingClientId.OnValueChanged             -= OnHoldingClientChanged;
        _networkInteractableOverride.OnValueChanged -= OnNetworkInteractableOverrideChanged;
        _isStowed.OnValueChanged                    -= OnIsStowedChanged;
        _isHiddenForGuidebook.OnValueChanged        -= OnIsHiddenForGuidebookChanged;
        _isContainedInSupplyBox.OnValueChanged      -= OnSupplyBoxContainmentChanged;

        PickableObjectRegistry.Instance.Unregister(this);
    }

    /// <summary>
    /// Applies the server-authoritative stowed state to this instance's GameObject on every
    /// client, keeping remote players' view of the object in sync with the owner's.
    /// </summary>
    private void OnIsStowedChanged(StowState previousState, StowState newState)
    {
        // The requesting peer already applied its stow/unstow locally. Any echo of one of its
        // requests other than the LATEST is stale (fast hotbar toggling sends true/false/true,
        // or a slot swap followed by a quick placement) — applying it would hide an item that's
        // back in hand, or re-show a stowed one, which PlayerInventory then treats as "released
        // to the world" and drops from its slot; the final echo then hid it again, deleting the
        // item for good. The old single-intent filter cleared itself on the first matching echo
        // and let the next stale one through. Server-forced writes are always applied.
        NetworkManager nm = NetworkManager;
        if (nm != null && newState.RequesterClientId == nm.LocalClientId && newState.RequestSeq != _localStowRequestSeq)
        {
            Debug.LogWarning($"[PickableObject] Ignored stale stowed={newState.Stowed} echo on '{name}' (request #{newState.RequestSeq}, latest local request #{_localStowRequestSeq}).", this);
            return;
        }

        bool newValue = newState.Stowed;

        // Deactivating kills any coroutine mid-flight on every peer, so drop the busy latches
        // here as well as in the owner's stow path — otherwise the item comes back "busy".
        if (newValue) ForceClearUseState();

        // An unstow echo arriving after the holder opened the guidebook must not re-show the item
        // under the book; the guidebook re-activates it on close.
        gameObject.SetActive(!newValue && !IsLocallyHiddenForGuidebook);
        OnStowedNetworked?.Invoke(newValue);
    }

    /// <summary>
    /// Server-authoritatively marks this item as contained in a supply box. Contained items keep
    /// every collider as a trigger and every Rigidbody kinematic, preventing their contents from
    /// imparting forces to the delivery box. The state is replicated to the host and all clients.
    /// </summary>
    public void SetSupplyBoxContainedNetworked(bool contained)
    {
        if (!IsServer)
        {
            Debug.LogWarning($"[PickableObject] Only the server can set supply-box containment for {name}.", this);
            return;
        }

        _isContainedInSupplyBox.Value = contained;
        if (!contained)
        {
            _supplyBoxSlotOwner.Value = default;
            _supplyBoxSlotPath.Value = default;
        }
        ApplySupplyBoxContainmentPhysics(contained);
    }

    /// <summary>
    /// Server-only overload that also records which supply box slot this item is attached to,
    /// so late-joining clients can re-establish the attachment on spawn. Safe to call before
    /// the item is spawned (values ship with the spawn payload).
    /// </summary>
    public void SetSupplyBoxContainedNetworked(NetworkObjectReference boxRef, string contentsPath)
    {
        if (!IsServer && NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer)
        {
            Debug.LogWarning($"[PickableObject] Only the server can set supply-box containment for {name}.", this);
            return;
        }

        _supplyBoxSlotOwner.Value = boxRef;
        _supplyBoxSlotPath.Value = new FixedString128Bytes(contentsPath ?? string.Empty);
        _isContainedInSupplyBox.Value = true;
        ApplySupplyBoxContainmentPhysics(true);
    }

    /// <summary>
    /// Late-join path: waits until the replicated supply box NetworkObject is resolvable on this
    /// client (spawn order within the initial sync isn't guaranteed), then applies the same local
    /// slot attachment that <see cref="PlaceInSlotClientRpc"/> performs for already-connected peers.
    /// </summary>
    private IEnumerator RestoreSupplyBoxSlotForLateJoin()
    {
        float deadline = Time.time + LateJoinSlotResolveTimeout;
        NetworkObject slotOwner = null;

        while (_isContainedInSupplyBox.Value && !_supplyBoxSlotOwner.Value.TryGet(out slotOwner))
        {
            if (Time.time > deadline)
            {
                Debug.LogWarning($"[PickableObject] Late-join: could not resolve supply box for {name} within {LateJoinSlotResolveTimeout}s.", this);
                _lateJoinSlotRoutine = null;
                yield break;
            }
            yield return null;
        }

        _lateJoinSlotRoutine = null;

        // Picked up (or released) while we were waiting — normal holder flow owns it now.
        if (!_isContainedInSupplyBox.Value || slotOwner == null) yield break;

        string path = _supplyBoxSlotPath.Value.ToString();
        Transform slot = string.IsNullOrEmpty(path) ? slotOwner.transform : slotOwner.transform.Find(path);
        if (slot == null)
        {
            Debug.LogWarning($"[PickableObject] Late-join: could not find slot '{path}' on {slotOwner.name} for {name}.", this);
            yield break;
        }

        PrepareForSlotLocal(slot.position, slot.rotation);
        AttachToSlotLocal(slotOwner, slot);
        ApplySupplyBoxContainmentPhysics(true);
        ApplyNetworkInteractableState();
    }

    /// <summary>
    /// Late-join path for folder filing: waits for the folder NetworkObject to resolve on this
    /// client, then applies the same SocketFollow attachment <see cref="PlaceInSlotClientRpc"/>
    /// performs for connected peers and registers the document with the folder locally.
    /// </summary>
    private IEnumerator RestoreFolderSlotForLateJoin()
    {
        float deadline = Time.time + LateJoinSlotResolveTimeout;
        NetworkObject slotOwner = null;

        while (!_folderSlotPath.Value.IsEmpty && !_folderSlotOwner.Value.TryGet(out slotOwner))
        {
            if (Time.time > deadline)
            {
                Debug.LogWarning($"[PickableObject] Late-join: could not resolve folder for filed {name} within {LateJoinSlotResolveTimeout}s.", this);
                _lateJoinFolderSlotRoutine = null;
                yield break;
            }
            yield return null;
        }

        _lateJoinFolderSlotRoutine = null;

        // Taken out of the folder while we were waiting — normal holder flow owns it now.
        if (_folderSlotPath.Value.IsEmpty || slotOwner == null || IsHeld) yield break;

        FolderController folder = slotOwner.GetComponent<FolderController>();
        string path = _folderSlotPath.Value.ToString();
        Transform slot = slotOwner.transform.Find(path);
        if (folder == null || slot == null)
        {
            Debug.LogWarning($"[PickableObject] Late-join: could not find folder slot '{path}' on {slotOwner.name} for {name}.", this);
            yield break;
        }

        PrepareForSlotLocal(slot.position, slot.rotation);
        AttachToSlotLocal(slotOwner, slot);
        folder.RegisterFiledDocumentLocal(this);
        Debug.Log($"[PickableObject] Late-join: restored filed {name} into {slotOwner.name}/{path} (folder id={slotOwner.NetworkObjectId}).", this);
    }

    private void OnSupplyBoxContainmentChanged(bool previousValue, bool newValue)
    {
        ApplySupplyBoxContainmentPhysics(newValue);
        OnSupplyBoxContainmentChangedNetworked?.Invoke(newValue);
    }

    private void ApplySupplyBoxContainmentPhysics(bool contained)
    {
        if (contained)
        {
            foreach (Collider collider in GetComponentsInChildren<Collider>(true))
            {
                if (collider != null)
                    collider.isTrigger = true;
            }

            foreach (Rigidbody rigidbody in GetComponentsInChildren<Rigidbody>(true))
            {
                if (rigidbody != null)
                    rigidbody.isKinematic = true;
            }

            return;
        }

        // Once released from the box, defer to the existing held/free collider behavior. The
        // normal pickup flow controls Rigidbody simulation (only throws make it non-kinematic).
        if (IsHeld)
            _colliderController?.SetHeld();
        else
            _colliderController?.SetReleased();
    }

    /// <summary>
    /// Requests that the server mark this object stowed/unstowed so the visibility change
    /// replicates to every client, not just the local optimistic change made by the owner
    /// (see <see cref="PlayerPickupController.StowCurrentItemToPoint"/> /
    /// <see cref="PlayerPickupController.UnstowItemToHand"/>).
    /// </summary>
    public void RequestSetStowedNetworked(bool stowed)
    {
        // Number every request so OnIsStowedChanged only honours the echo of the latest one.
        // Server-forced changes (death drop, disconnect rescue, restore) carry no requester and
        // are never filtered, so nothing needs to expire.
        _localStowRequestSeq++;
        SetStowedServerRpc(stowed, _localStowRequestSeq);
    }

    /// <summary>Local, per-peer counter of this peer's stow/unstow requests for this item.</summary>
    private uint _localStowRequestSeq;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetStowedServerRpc(bool stowed, uint requestSeq, RpcParams rpcParams = default)
    {
        _isStowed.Value = new StowState
        {
            Stowed            = stowed,
            RequesterClientId = rpcParams.Receive.SenderClientId,
            RequestSeq        = requestSeq
        };
    }

    /// <summary>
    /// Called by the holder's <see cref="GuidebookController"/> after it has hidden / re-shown
    /// this held item locally. Replicates the hidden state to the server and every observer so
    /// the item never blocks the body-space guidebook other players see.
    /// </summary>
    public void RequestSetHiddenForGuidebookNetworked(bool hidden)
    {
        if (!IsSpawned) return;
        SetHiddenForGuidebookServerRpc(hidden);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetHiddenForGuidebookServerRpc(bool hidden, RpcParams rpcParams = default)
    {
        // Only the current holder may hide the item; a late "hide" arriving after a drop or
        // hand-off must not make a free/someone else's item vanish. Un-hiding is always allowed.
        if (hidden && rpcParams.Receive.SenderClientId != _holdingClientId.Value) return;
        _isHiddenForGuidebook.Value = hidden;
    }

    /// <summary>Server-only: clears the guidebook-hidden state (release, force-drop, restore).</summary>
    private void ClearHiddenForGuidebookServer()
    {
        if (IsServer && _isHiddenForGuidebook.Value)
            _isHiddenForGuidebook.Value = false;
    }

    /// <summary>
    /// Applies the replicated guidebook-hidden state on the server and observers. The holder
    /// skips it: its <see cref="GuidebookController"/> already toggled the item locally, in the
    /// right order relative to its own use/inspect cleanup hooks.
    /// </summary>
    private void OnIsHiddenForGuidebookChanged(bool previousValue, bool newValue)
    {
        NetworkManager nm = NetworkManager;
        if (nm != null && _holdingClientId.Value == nm.LocalClientId) return;

        if (newValue) ForceClearUseState();
        gameObject.SetActive(!newValue && !_isStowed.Value.Stowed);
        OnHiddenForGuidebookNetworked(newValue);
    }

    /// <summary>
    /// Runs on the server and observers (never the holder) when the holder's guidebook hides or
    /// re-shows this item. Override to hide extra visuals that are not children of this object
    /// (filed folder documents, notebook pages, supply-box contents). The holder uses
    /// <see cref="OnHiddenForGuidebook"/> / <see cref="OnShownAfterGuidebook"/> instead.
    /// </summary>
    protected virtual void OnHiddenForGuidebookNetworked(bool hidden) { }

    /// <summary>
    /// Stable identifier used to match this instance to its saved checkpoint data across a
    /// scene reload. Scene-placed objects keep the same GameObject/parent names across a
    /// reload, so the full hierarchy path is a reliable deterministic key (NetworkObject's
    /// GlobalObjectIdHash is internal and, for runtime-spawned prefab instances, shared across
    /// every copy — unsuitable for telling multiple placed pickables of the same prefab apart).
    ///
    /// Computed once and cached: some pickables really are reparented at runtime (folder /
    /// notebook / socket slots use NetworkObject.TrySetParent), which changed the path and made
    /// the id captured at save time differ from the one this object registered with — so
    /// <see cref="PickableObjectRegistry.RestoreAll"/> silently skipped it.
    /// </summary>
    public string SaveId => _cachedSaveId ??= BuildHierarchyPath();

    /// <summary>
    /// Whether this pickable participates in workday save/load. Non-persistent items (e.g. ink
    /// stamps) are never captured, never tombstoned, and ignored by every restore path, so they
    /// always keep their scene-authored placement on load.
    /// </summary>
    public virtual bool IsPersistedInSave => true;

    private string _cachedSaveId;

    /// <summary>Assigns the durable identity of a runtime-spawned item before NGO registers it.</summary>
    public void SetRuntimeSaveId(string saveId)
    {
        if (string.IsNullOrWhiteSpace(saveId))
            throw new ArgumentException("A runtime pickable save id is required.", nameof(saveId));

        _cachedSaveId = saveId;
    }

    private string _runtimeItemName;
    private int _runtimeItemIndex = -1;

    /// <summary>True when this item was spawned at runtime from an <see cref="ItemDatabase"/> entry.</summary>
    public bool HasRuntimeSource => _runtimeItemIndex >= 0 || !string.IsNullOrEmpty(_runtimeItemName);

    /// <summary>
    /// Server-only, call before Spawn. Gives a runtime-spawned item a unique durable save id and
    /// records its <see cref="ItemDatabase"/> source so a load can re-instantiate it. Without this,
    /// every copy shares a "Name(Clone)" hierarchy id and is silently dropped on load.
    /// </summary>
    public void AssignRuntimeItemIdentity(PickableItemData itemData, string saveId = null)
    {
        if (itemData == null)
            throw new ArgumentNullException(nameof(itemData));

        _runtimeItemName = itemData.name;
        _runtimeItemIndex = ItemDatabase.Instance != null ? ItemDatabase.Instance.GetItemIndex(itemData) : -1;
        _cachedSaveId = string.IsNullOrWhiteSpace(saveId)
            ? $"Runtime/{itemData.name}/{Guid.NewGuid():N}"
            : saveId;
    }

    private string BuildHierarchyPath()
    {
        var path = name;
        for (Transform t = transform.parent; t != null; t = t.parent)
            path = t.name + "/" + path;
        return path;
    }

    /// <summary>Captures this object's current position/rotation for checkpoint saving.</summary>
    public PickableObjectSaveData CaptureSaveData()
    {
        var data = new PickableObjectSaveData
        {
            HasExistenceState = true,
            Exists = true,
            Id = SaveId,
            Position = transform.position,
            EulerRotation = transform.eulerAngles,
            HasRuntimeSource = HasRuntimeSource,
            RuntimeItemName = _runtimeItemName,
            RuntimeItemIndex = _runtimeItemIndex
        };

        // Remember the supply box slot so a load can put the item back inside its box. The
        // restore pass (ApplySaveData) detaches it first, so this is the only record of it.
        if (_isContainedInSupplyBox.Value && !IsHeld &&
            _supplyBoxSlotOwner.Value.TryGet(out NetworkObject boxNetObj) &&
            boxNetObj.TryGetComponent(out PickableObject boxPickable))
        {
            data.SupplyBoxId = boxPickable.SaveId;
            data.SupplyBoxSlotPath = _supplyBoxSlotPath.Value.ToString();
        }

        InternalBattery battery = GetComponent<InternalBattery>();
        if (battery != null)
        {
            data.HasInternalBatteryCharge = true;
            data.InternalBatteryCharge = battery.GetBatteryLevel();
        }

        MeleeWeaponDurability durability = GetComponent<MeleeWeaponDurability>();
        if (durability != null)
        {
            data.HasDurability = true;
            data.Durability = durability.CaptureDurability();
        }

        CaptureMutableSaveData(data);
        return data;
    }

    /// <summary>Subclass hook for saveable mutable item state such as ammo, contents, or mode.</summary>
    protected virtual void CaptureMutableSaveData(PickableObjectSaveData data) { }

    // For newly spawned, partially used supplies. Reuse the pickup's resource limits
    // without resetting its physics, ownership or position as a full restore would.
    internal void InitializeResourceServer(int amount)
    {
        if (IsServer && !IsHeld)
            RestoreMutableSaveData(new PickableObjectSaveData { HasResourceAmount = true, ResourceAmount = amount });
    }

    /// <summary>Server-only subclass hook that reapplies saved mutable item state.</summary>
    protected virtual void RestoreMutableSaveData(PickableObjectSaveData data) { }


    /// <summary>
    /// Server-only: forces this object back to a saved position/rotation, releasing any
    /// holder and clearing physics velocity, then broadcasts the new transform to all clients.
    /// Used when retrying into the Dusk/post-shift phase so pickables reset to their
    /// last-checkpoint placement instead of wherever they were left during the failed attempt.
    /// </summary>
    public void ApplySaveData(PickableObjectSaveData data)
    {
        if (data == null) return;
        if (!IsServer)
        {
            Debug.LogWarning($"[PickableObject] ApplySaveData called on non-server for {name}; ignoring.");
            return;
        }

        if (data.HasExistenceState && !data.Exists)
        {
            if (NetworkObject != null && NetworkObject.IsSpawned)
                NetworkHelper.Despawn(NetworkObject);
            return;
        }

        if (_isStowed.Value.Stowed)
            _isStowed.Value = StowState.Forced(false);
        ClearHiddenForGuidebookServer();
        gameObject.SetActive(true);
        RemoveParent();

        // The restore detaches the item from any supply box slot, so it is no longer contained.
        // Leaving the flag set would keep the box reporting non-empty forever.
        if (_isContainedInSupplyBox.Value)
            SetSupplyBoxContainedNetworked(false);
        ClearFolderSlotServer();

        _holdingClientId.Value = ulong.MaxValue;
        NetworkObject.RemoveOwnership();

        transform.position = data.Position;
        transform.rotation = Quaternion.Euler(data.EulerRotation);

        if (_rb != null)
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
            _rb.isKinematic = true;
        }

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;

        InternalBattery battery = GetComponent<InternalBattery>();
        if (data.HasInternalBatteryCharge && battery != null)
            battery.RestoreBatteryLevelServer(data.InternalBatteryCharge);

        MeleeWeaponDurability durability = GetComponent<MeleeWeaponDurability>();
        if (data.HasDurability && durability != null)
            durability.RestoreDurabilityServer(data.Durability);

        RestoreMutableSaveData(data);
        ApplySaveDataBroadcastClientRpc(data.Position, data.EulerRotation);
    }

    /// <summary>Received on all clients after a checkpoint restore; mirrors the server's authoritative transform.</summary>
    [ClientRpc]
    private void ApplySaveDataBroadcastClientRpc(Vector3 position, Vector3 eulerRotation)
    {
        RemoveParent();
        ClearSocketFollow();
        transform.position = position;
        transform.rotation = Quaternion.Euler(eulerRotation);

        NetworkObject.AutoObjectParentSync = true;

        if (_rb != null) _rb.isKinematic = true;

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;
    }

    private void OnHoldingClientChanged(ulong previous, ulong current)
    {
        if (current == ulong.MaxValue) _reloadDuration = 0f;
        // A guidebook hide belongs to the hand that applied it; never let it outlive that hold.
        if (previous != current)
            ClearHiddenForGuidebookServer();

        // Being grabbed ends any in-flight throw, so a later place/drop is never treated as an impact.
        if (current != ulong.MaxValue)
        {
            _playerThrowImpactEndTime = -1f;
            _playerThrowerClientId = ulong.MaxValue;
        }

        // An item becomes physically independent as soon as a player claims it. The server
        // clears the replicated containment state, allowing the usual held/drop/throw flow to
        // resume identically on the host and all clients.
        if (current != ulong.MaxValue && _isContainedInSupplyBox.Value && IsServer)
            _isContainedInSupplyBox.Value = false;

        // Likewise, a claimed document is no longer filed in a folder.
        if (current != ulong.MaxValue && IsServer)
            ClearFolderSlotServer();

        // Persistent highlight holds (mail delivery, tutorial, junk affordance, arrows) are hidden
        // on every machine while any player carries this item, and re-shown on release if any hold
        // is still claimed. Runs before the interactable-lock early-out so it is never skipped.
        ApplyHeldHighlightSuppression(current != ulong.MaxValue);

        // Update trigger state on all clients, independent of the interactable lock — except
        // for a filed FolderItem (ID card, Application, exam page), whose root collider is
        // solely owned and driven by FolderController/FolderItem.RefreshFolderState based on
        // the folder's open/held state, not this document's own held state. Running this
        // unconditionally here raced with (and could clobber) that decision the instant a
        // document's own IsHeld flips to false on being dropped into the folder.
        FolderItem fi = this as FolderItem;
        bool isFiledFolderItem = fi != null && fi.insideThisFolder != null;
        if (!isFiledFolderItem)
        {
            if (current != ulong.MaxValue)
                _colliderController?.SetHeld();
            else
                _colliderController?.SetReleased();
        }

        if (_interactableLocked) return;
        // Only apply holder-based logic when no tutorial override is active.
        if (_networkInteractableOverride.Value == -1)
            SetInteractable(current == ulong.MaxValue);

        if (isFiledFolderItem)
            fi.RefreshFolderState();

        // Notify all instances (including server) when this object transitions to being held.
        if (previous == ulong.MaxValue && current != ulong.MaxValue)
            OnPickedUpNetworked?.Invoke();

        // Fires on every machine (including the server) only once the authoritative
        // held state has actually changed — unlike a local OnDropped() call, which can run
        // before the ReleaseHolderServerRpc that clears this NetworkVariable has taken
        // effect. Subclasses that need to react to a reliably-correct "no longer held"
        // transition (e.g. FolderController re-enabling its filed documents) should
        // override OnHeldStateChanged rather than relying on OnDropped's timing.
        OnHeldStateChanged(current != ulong.MaxValue);
    }

    /// <summary>
    /// Called on every machine whenever this object's authoritative <see cref="IsHeld"/>
    /// state actually changes (i.e. after the <c>_holdingClientId</c> NetworkVariable has
    /// updated) — including on the server, regardless of which client picked up or dropped
    /// the object. Prefer this over reacting inside <see cref="OnDropped"/> for logic that
    /// depends on the held state being authoritatively correct, since OnDropped runs
    /// immediately and locally on the dropping client, before the corresponding
    /// ReleaseHolderServerRpc round-trip has necessarily completed.
    /// </summary>
    protected virtual void OnHeldStateChanged(bool isHeld) { }

    private void OnNetworkInteractableOverrideChanged(int previous, int current)
        => ApplyNetworkInteractableState();

    /// <summary>
    /// Re-applies whatever interactable state is already authoritatively decided (the
    /// networked tutorial/folder override if one is active, otherwise plain holder-based
    /// logic) by calling <see cref="SetInteractable"/> again with that same resolved value.
    /// Safe to call any time something else (e.g. <see cref="PickableColliderController.SetHeld"/>
    /// via <see cref="SetSocketFollow"/>) may have subsequently clobbered collider/interactable
    /// state out from under the already-decided value — this does not introduce a new or
    /// different decision, so it cannot "fight" the networked state the way calling
    /// <see cref="SetInteractable"/> with an independently-computed value could.
    /// </summary>
    public void ApplyNetworkInteractableState()
    {
        if (_networkInteractableOverride.Value != -1)
        {
            _interactableLocked = _networkInteractableOverride.Value == 0;
            SetInteractable(_networkInteractableOverride.Value == 1);
        }
        else
        {
            _interactableLocked = false;
            SetInteractable(_holdingClientId.Value == ulong.MaxValue);
        }
    }

    /// <summary>
    /// Sets interactability on all clients via the server so the state persists
    /// for late-joiners. Prefer this over <see cref="SetInteractable"/> for tutorial gates.
    /// </summary>
    public void SetInteractableNetworked(bool value)
    {
        if (IsServer)
        {
            _networkInteractableOverride.Value = value ? 1 : 0;
        }
        else
        {
            // Guard: RPCs require the NetworkObject to be spawned. If called before
            // NGO has registered this scene object on the client (e.g. during
            // StartGameClientRpc → StartCampaign), skip silently — the server will
            // set the authoritative NetworkVariable value regardless.
            if (!IsSpawned) return;
            SetInteractableNetworkedServerRpc(value);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetInteractableNetworkedServerRpc(bool value)
        => _networkInteractableOverride.Value = value ? 1 : 0;

    /// <summary>
    /// Permanently disables interactability on all clients via the server.
    /// Use <see cref="UnlockInteractableNetworked"/> to restore normal behaviour.
    /// </summary>
    public void LockInteractableNetworked()
    {
        if (IsServer)
            _networkInteractableOverride.Value = 0;
        else
            LockInteractableNetworkedServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void LockInteractableNetworkedServerRpc()
        => _networkInteractableOverride.Value = 0;

    /// <summary>
    /// Clears the networked interactable lock and restores holder-based logic on all clients.
    /// </summary>
    public void UnlockInteractableNetworked()
    {
        if (IsServer)
            _networkInteractableOverride.Value = -1;
        else
            UnlockInteractableNetworkedServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void UnlockInteractableNetworkedServerRpc()
        => _networkInteractableOverride.Value = -1;

    protected override bool WhiteHoverOutline => true;

    protected override void Awake()
    {
        if (itemData != null) itemData.ConfigurePickup(gameObject);
        base.Awake();
        meshRenderers = GetComponentsInChildren<MeshRenderer>(true);
        interactableColliders = GetComponentsInChildren<InteractableCollider>(true);
        _parentConstraint = GetComponent<ParentConstraint>();
        _socketFollow = GetComponent<SocketFollow>();
        _rb = GetComponent<Rigidbody>();
        if (_rb != null) _rb.isKinematic = true;
        _colliderController = GetComponent<PickableColliderController>();
        _restScale = transform.localScale;
        DisableNetworkScaleSync();
    }

    /// <summary>
    /// Pickables never change scale for gameplay — the only scale change is the purely cosmetic,
    /// locally-driven placement punch. Replicating scale through NetworkTransform let a mid-punch
    /// value become the authoritative scale (threshold-gated deltas / interpolation snapshots),
    /// leaving the item permanently inflated after placement. Must run before spawn.
    /// </summary>
    private void DisableNetworkScaleSync()
    {
        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt == null) return;
        nt.SyncScaleX = false;
        nt.SyncScaleY = false;
        nt.SyncScaleZ = false;
    }

    // -------------------------------------------------------------------------
    // Scale punch (placement feedback)
    // -------------------------------------------------------------------------

    private Vector3 _restScale;
    private Tween _scalePunchTween;

    /// <summary>The object's authored localScale, captured in Awake. Scale punches always
    /// start from and return to this value so rapid pickup/drop can never compound the scale.</summary>
    public Vector3 RestScale => _restScale;

    /// <summary>
    /// Plays a DOPunchScale relative to <see cref="RestScale"/>. Any in-flight punch is stopped
    /// and the scale is snapped back to rest first, so the punch never starts from an inflated scale.
    /// </summary>
    public void PlayScalePunch(Vector3 strengthMultiplier, float duration, int vibrato, float elasticity)
    {
        StopScalePunch();
        _scalePunchTween = transform
            .DOPunchScale(Vector3.Scale(_restScale, strengthMultiplier), duration, vibrato, elasticity)
            .SetLink(gameObject)
            // OnKill (fires on completion too) so any interruption also lands back on rest scale.
            .OnKill(() => { if (this != null) transform.localScale = _restScale; });
    }

    /// <summary>Kills any active scale punch and restores <see cref="RestScale"/>.</summary>
    public void StopScalePunch()
    {
        if (_scalePunchTween != null && _scalePunchTween.IsActive())
            _scalePunchTween.Kill();
        _scalePunchTween = null;
        EnsureRestScaleCaptured();
        transform.localScale = _restScale;
    }

    /// <summary>
    /// Overrides the rest scale for objects whose gameplay scale differs from their prefab's
    /// authored localScale (e.g. exam pages, authored at ~129 to sit inside a 0.1-scaled
    /// notebook but living unparented in the world). Without this, StopScalePunch (every grab)
    /// and PlayScalePunch (every placement) snap the object to its authored prefab scale.
    /// Applies the scale immediately unless a placement punch is in flight (its OnKill lands on
    /// the new rest scale).
    /// </summary>
    public void SetRestScale(Vector3 scale)
    {
        if (scale.sqrMagnitude < 1e-10f) return;
        _restScale = scale;
        if (_scalePunchTween == null || !_scalePunchTween.IsActive())
            transform.localScale = scale;
    }

    private void EnsureRestScaleCaptured()
    {
        // Safety net for subclasses that override Awake without calling base.Awake().
        if (_restScale == Vector3.zero)
            _restScale = transform.localScale;
    }

    /// <summary>Registers the caller as the player holding this object on the server.</summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ClaimHolderServerRpc(RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;

        // Arbitrate: if another client already claimed this object first (two players grabbing
        // the same object in the same frame), reject the later request instead of silently
        // overwriting the holder — otherwise both clients end up believing they hold it.
        if (_holdingClientId.Value != ulong.MaxValue && _holdingClientId.Value != clientId)
        {
            NotifyGrabRejectedClientRpc(new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            });
            return;
        }

        _holdingClientId.Value = clientId;
    }

    /// <summary>Tells the requesting client that its grab/ownership claim was rejected because
    /// another player already holds this object, so it can revert its optimistic local pickup.</summary>
    [ClientRpc]
    private void NotifyGrabRejectedClientRpc(ClientRpcParams clientRpcParams = default)
    {
        OnGrabRejected?.Invoke();
    }

    /// <summary>Clears the holder registration on the server, making the object free to grab.</summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ReleaseHolderServerRpc()
    {
        _holdingClientId.Value = ulong.MaxValue;
    }

    /// <summary>
    /// The client currently registered as holding this object, or <see cref="ulong.MaxValue"/>
    /// when free. Note that a stowed item deliberately keeps its holder registration so another
    /// player can't grab it out of someone's inventory — see
    /// <see cref="PlayerPickupController.StowCurrentItemToPoint"/>.
    /// </summary>
    public ulong HolderClientId => _holdingClientId.Value;

    /// <summary>
    /// Server-only hook for <see cref="ForceReleaseToWorldServer(Vector3, Quaternion)"/> and
    /// <see cref="ForceDropWithPhysicsServer"/>, called after the holder, stow and parent state
    /// are cleared. Return true after placing the item somewhere authored (e.g. a stamp back in
    /// its holder) to skip the world drop. Items that only a station can hand out would otherwise
    /// end up unreachable on the floor when their holder disconnects or dies.
    /// </summary>
    protected virtual bool TryReturnHomeOnForcedReleaseServer() => false;

    /// <summary>
    /// Server-only rescue path used when a holder vanishes without dropping its items (quit,
    /// crash, timeout) — see <see cref="PickableObjectRegistry"/>'s disconnect sweep. A client
    /// that disappears can no longer deliver <see cref="ReleaseHolderServerRpc"/> /
    /// <see cref="DropServerRpc"/>, which would otherwise leave the object hidden
    /// (<c>_isStowed</c> stuck true) and/or permanently locked to a client id that will never
    /// come back, making it unpickable for everyone. Frees the holder, clears the stowed flag so
    /// every client re-activates the GameObject, and re-broadcasts the drop transform.
    /// </summary>
    public void ForceReleaseToWorldServer()
    {
        ForceReleaseToWorldServer(transform.position, transform.rotation);
    }

    /// <summary>
    /// Server-only forced release that also assigns the final world pose. Used by the workday
    /// restore path to evacuate saved player inventory items to a deterministic recovery point.
    /// </summary>
    public virtual void ForceReleaseToWorldServer(Vector3 position, Quaternion rotation)
    {
        if (!IsServer)
        {
            Debug.LogWarning($"[PickableObject] ForceReleaseToWorldServer called on non-server for {name}; ignoring.");
            return;
        }

        // Clear the hidden state first so the object is visible/active again on every client.
        if (_isStowed.Value.Stowed) _isStowed.Value = StowState.Forced(false);
        ClearHiddenForGuidebookServer();
        gameObject.SetActive(true);

        _holdingClientId.Value = ulong.MaxValue;

        RemoveParent();
        ClearSocketFollow();
        ClearFolderSlotServer();

        if (TryReturnHomeOnForcedReleaseServer()) return;

        transform.position = position;
        transform.rotation = rotation;

        if (_rb != null && !_rb.isKinematic)
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
            _rb.isKinematic = true;
        }

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;

        if (NetworkObject.OwnerClientId != NetworkManager.ServerClientId)
            NetworkObject.RemoveOwnership();

        SetInteractable(true);

        // Reuses the normal free-drop broadcast so clients position the object before NT
        // re-enables, exactly as they would for a player-initiated drop.
        DropBroadcastClientRpc(position, rotation, ulong.MaxValue, 0);
    }

    /// <summary>
    /// Server-only forced release that lets the item fall with real physics — the same end state
    /// as <see cref="ThrowServerRpc"/> (server simulates, NetworkTransform replicates, every peer
    /// drops its constraint/socket follow), but launched with <paramref name="velocity"/> (pass
    /// <see cref="Vector3.zero"/> for a plain drop). Also un-stows hidden inventory items and frees
    /// the holder, so it works for items the holder can no longer release themselves (e.g. a
    /// player who just died). Items without a Rigidbody are snapped to the ground below instead
    /// of being left hanging in mid-air.
    /// </summary>
    public void ForceDropWithPhysicsServer(Vector3 position, Vector3 velocity)
    {
        if (!IsServer)
        {
            Debug.LogWarning($"[PickableObject] ForceDropWithPhysicsServer called on non-server for {name}; ignoring.");
            return;
        }

        if (_isStowed.Value.Stowed) _isStowed.Value = StowState.Forced(false);
        ClearHiddenForGuidebookServer();
        gameObject.SetActive(true);

        _holdingClientId.Value = ulong.MaxValue;

        RemoveParent();
        ClearSocketFollow();
        ClearFolderSlotServer();

        if (TryReturnHomeOnForcedReleaseServer()) return;

        if (NetworkObject.OwnerClientId != NetworkManager.ServerClientId)
            NetworkObject.RemoveOwnership();

        NetworkObject.AutoObjectParentSync = true;

        if (_rb == null)
        {
            // No physics body to fall with: place it on whatever is below instead of floating.
            Vector3 groundPos = position;
            if (Physics.Raycast(position + Vector3.up * 0.25f, Vector3.down, out RaycastHit hit, 25f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                groundPos = hit.point;

            transform.position = groundPos;

            NetworkTransform placeNt = GetComponent<NetworkTransform>();
            if (placeNt != null) placeNt.enabled = true;

            DropBroadcastClientRpc(groundPos, transform.rotation, ulong.MaxValue, 0);
            StartForcedDropSettleSync();
            return;
        }

        transform.position = position;

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;

        EnsureThrowCollidersSolid();

        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        _rb.isKinematic = false;
        _rb.linearVelocity = velocity;
        _rb.angularVelocity = Vector3.zero;
        _rb.WakeUp();

        ThrowBroadcastClientRpc(position, velocity);
        StartForcedDropSettleSync();
    }

    private const float ForcedDropSettleMinWait = 0.5f;
    private const float ForcedDropSettleMaxWait = 8f;
    private Coroutine _forcedDropSettleRoutine;

    private void StartForcedDropSettleSync()
    {
        if (_forcedDropSettleRoutine != null) StopCoroutine(_forcedDropSettleRoutine);
        _forcedDropSettleRoutine = StartCoroutine(ForcedDropSettleSyncRoutine());
    }

    /// <summary>
    /// Server-only. After a <see cref="ForceDropWithPhysicsServer"/> drop comes to rest, teleports
    /// the item to its final pose through <see cref="NetworkTransform"/>. NT only sends deltas while
    /// the body moves, so a peer whose copy was inactive/disabled during the fall (e.g. the dying
    /// client's stowed hotbar items, re-shown only when its local death teardown runs) would
    /// otherwise keep the item hanging at the drop origin forever. Aborts if anyone grabs it.
    /// </summary>
    private IEnumerator ForcedDropSettleSyncRoutine()
    {
        yield return new WaitForSeconds(ForcedDropSettleMinWait);

        float elapsed = ForcedDropSettleMinWait;
        while (_rb != null && !_rb.isKinematic && !_rb.IsSleeping() && elapsed < ForcedDropSettleMaxWait)
        {
            yield return null;
            elapsed += Time.deltaTime;
        }

        _forcedDropSettleRoutine = null;

        if (!IsServer || !IsSpawned || IsHeld || _isStowed.Value.Stowed) yield break;

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt == null || !nt.enabled || !nt.CanCommitToTransform) yield break;

        nt.Teleport(transform.position, transform.rotation, transform.localScale);
    }

    /// <summary>
    /// Local (non-server) half of a server-forced drop for the peer that was holding the item:
    /// detaches it from any hand/slot follow and hands its pose back to <see cref="NetworkTransform"/>,
    /// kinematic like every other observer. Idempotent with <see cref="ThrowBroadcastClientRpc"/> /
    /// <see cref="DropBroadcastClientRpc"/>, and covers the case where those arrived while this
    /// copy was inactive (stowed) and didn't fully take effect.
    /// </summary>
    public void PrepareForServerDropLocal()
    {
        RemoveParent();
        ClearSocketFollow();

        if (IsServer) return;

        NetworkObject.AutoObjectParentSync = true;
        if (_rb != null) _rb.isKinematic = true;

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;
    }

    /// <summary>
    /// Transfers NetworkObject ownership to the requesting client and simultaneously
    /// registers them as the holder, eliminating the need for a separate ClaimHolderServerRpc call.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void RequestOwnershipServerRpc(RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;

        // Same race-condition guard as ClaimHolderServerRpc: don't let a later request steal
        // (or merely re-confirm over) an object another client already claimed this frame.
        if (_holdingClientId.Value != ulong.MaxValue && _holdingClientId.Value != clientId)
        {
            NotifyGrabRejectedClientRpc(new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            });
            return;
        }

        // Server-authoritative hook for subclasses (e.g. FolderController mid-stamp) to reject
        // a grab regardless of holder/collider state. Closes the race window where a second
        // client's optimistic local pickup (collider disable) lands before the first client's
        // in-progress action (which never claims IsHeld, e.g. stamping) has a chance to lock
        // the object out. Rejecting here fires OnGrabRejected so the requester undoes its
        // optimistic pickup — see PlayerPickupController.OnPendingGrabRejected.
        if (!CanBeGrabbedByServer(clientId))
        {
            NotifyGrabRejectedClientRpc(new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            });
            return;
        }

        NetworkObject.ChangeOwnership(clientId);
        _holdingClientId.Value = clientId;
    }

    /// <summary>
    /// Server-only extension point checked at the top of <see cref="RequestOwnershipServerRpc"/>.
    /// Override to reject a pickup while this object is in a state that shouldn't be
    /// interrupted by another player grabbing it (e.g. a folder mid-stamp). Only ever
    /// invoked on the server, so it's safe to read server-only fields here.
    /// </summary>
    protected virtual bool CanBeGrabbedByServer(ulong requestingClientId) => true;

    [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
    internal void ReceiveStolenItemRpc(NetworkObjectReference original, RpcParams rpc = default)
    {
        if (!PlayerInstance.Instance || !original.TryGet(out var source, NetworkManager)) return;
        var hand = PlayerInstance.Instance.PlayerPickupController;
        if (!hand || !hand.HeldObject || hand.HeldObject.NetworkObject != source) return;
        hand.ReleaseHeldObjectLocallyForServerDrop();
        hand.PickUpObject(this);
    }

    /// <summary>Returns NetworkObject ownership back to the server.</summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ReleaseOwnershipServerRpc()
    {
        NetworkObject.RemoveOwnership();
    }

    /// <summary>
    /// Asks the server to despawn this object. Safe to call from any client —
    /// the server validates the object is still spawned before despawning.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void DespawnServerRpc()
    {
        NetworkHelper.Despawn(NetworkObject);
    }

    /// <summary>
    /// Server-only extension point invoked right before this object is despawned, from
    /// <see cref="OnNetworkDespawn"/> — which fires for every despawn path (explicit
    /// <see cref="DespawnServerRpc"/> calls, checkpoint/save restore forcing a non-existent
    /// item away via <see cref="ApplySaveData"/>, systems like DailyPickupSpawnManager
    /// clearing leftovers, etc.). Override to despawn any additional NetworkObjects that
    /// are logically part of this item but aren't its children (e.g. <see cref="ExamNotebook"/>'s
    /// dynamically-spawned pages) — otherwise they'd be orphaned in the scene after this object
    /// is destroyed. Only ever invoked on the server.
    /// </summary>
    protected virtual void OnBeforeDespawnServer() { }

    /// <summary>
    /// Places this object into a slot that is a child of another NetworkObject (e.g. a folder slot).
    /// NT stays disabled on all clients; the ParentConstraint is applied to the resolved slot so
    /// the document follows the folder everywhere — on the server and all observer clients.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void PlaceInSlotServerRpc(NetworkObjectReference slotOwnerRef, string slotRelativePath, Vector3 position, Quaternion rotation)
    {
        PlaceInSlotFromServer(slotOwnerRef, slotRelativePath, position, rotation);
    }

    /// <summary>
    /// Server-only equivalent of PlaceInSlotServerRpc. Performs the server-side slot work and
    /// broadcasts PlaceInSlotClientRpc to all clients. Call this when already executing on the
    /// server (e.g. from within another ServerRpc or any server-only method) to avoid the
    /// ServerRpc code-gen wrapper suppressing the subsequent ClientRpc broadcast.
    /// </summary>
    public void PlaceInSlotFromServer(NetworkObjectReference slotOwnerRef, string slotRelativePath, Vector3 position, Quaternion rotation)
    {
        Debug.Assert(IsServer, $"[PickableObject] PlaceInSlotFromServer called on non-server for {name}");

        RemoveParent();

        // Prevent NGO from fighting the slot constraint by re-syncing the scene-hierarchy parent.
        NetworkObject.AutoObjectParentSync = false;

        // Escape any NGO-established parent hierarchy (e.g. when spawned as a notebook child
        // via TrySetParent). Must be done after disabling AutoObjectParentSync so NGO does not
        // replicate this local detach — each client handles it independently in the ClientRpc.
        if (transform.parent != null)
            transform.SetParent(null, worldPositionStays: true);

        transform.position = position;
        transform.rotation = rotation;

        NetworkObject.RemoveOwnership();

        // Disable NT on server — the ParentConstraint will drive position on all clients.
        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = false;

        // Persist folder filing for clients that (re)connect later; any other slot clears it.
        if (slotOwnerRef.TryGet(out NetworkObject slotOwnerNetObj) &&
            slotOwnerNetObj.GetComponent<FolderController>() != null)
            RecordFolderSlotServer(slotOwnerNetObj, slotRelativePath);
        else
            ClearFolderSlotServer();

        Debug.Log($"[PickableObject] PlaceInSlotFromServer: broadcasting PlaceInSlotClientRpc for {name} slotPath='{slotRelativePath}'");
        PlaceInSlotClientRpc(slotOwnerRef, slotRelativePath, position, rotation);
    }

    /// <summary>
    /// Received on all clients. Resolves the slot transform and either registers the document
    /// with FolderController for lag-free LateUpdate following, or falls back to SetParent
    /// (ParentConstraint) for non-folder slot owners.
    /// </summary>
    [ClientRpc]
    private void PlaceInSlotClientRpc(NetworkObjectReference slotOwnerRef, string slotRelativePath, Vector3 position, Quaternion rotation)
    {
        Debug.Log($"[PlaceInSlotClientRpc] Received on client {NetworkManager.Singleton.LocalClientId} for {name} | slotRelativePath='{slotRelativePath}' | currentParent={transform.parent?.name ?? "none"}");

        // The RPC has now delivered the authoritative placement; any pending late-join restore is redundant.
        if (_lateJoinSlotRoutine != null)
        {
            StopCoroutine(_lateJoinSlotRoutine);
            _lateJoinSlotRoutine = null;
        }
        if (_lateJoinFolderSlotRoutine != null)
        {
            StopCoroutine(_lateJoinFolderSlotRoutine);
            _lateJoinFolderSlotRoutine = null;
        }

        PrepareForSlotLocal(position, rotation);

        if (!slotOwnerRef.TryGet(out NetworkObject slotOwner))
        {
            Debug.LogError($"[PlaceInSlotClientRpc] Could not resolve slotOwnerRef on client {NetworkManager.Singleton.LocalClientId} for {name}");
            return;
        }

        Transform slot = string.IsNullOrEmpty(slotRelativePath)
            ? slotOwner.transform
            : slotOwner.transform.Find(slotRelativePath);

        if (slot == null)
        {
            Debug.LogWarning($"PlaceInSlotClientRpc: could not find slot '{slotRelativePath}' on {slotOwner.name}");
            return;
        }

        AttachToSlotLocal(slotOwner, slot);
    }

    /// <summary>
    /// Local (per-peer) half of slot placement: detaches from any hierarchy/constraint, snaps to the
    /// given pose, disables NetworkTransform, and makes the object kinematic with trigger colliders.
    /// </summary>
    private void PrepareForSlotLocal(Vector3 position, Quaternion rotation)
    {
        RemoveParent();

        // Prevent NGO from re-syncing the scene-hierarchy parent and fighting the constraint.
        NetworkObject.AutoObjectParentSync = false;

        // Escape any NGO-established parent hierarchy (e.g. when this page was spawned as a
        // child of the notebook via TrySetParent). Must happen after disabling AutoObjectParentSync
        // so NGO treats this as a local-only detach and does not replicate it.
        if (transform.parent != null)
            transform.SetParent(null, worldPositionStays: true);

        transform.position = position;
        transform.rotation = rotation;

        // Keep NT disabled — position is driven on all clients without NetworkTransform.
        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = false;

        // Stay kinematic while in the slot; AutoObjectParentSync stays false so
        // NGO does not try to replicate the local constraint-driven parent.
        if (_rb != null) _rb.isKinematic = true;

        // Keep colliders as triggers while the object is constrained to a slot.
        // Solid colliders on a parented object fight the slot geometry and can block
        // trigger-based placement detection (e.g. PlaceObjectSlot raycasts).
        _colliderController?.SetHeld();
    }

    /// <summary>
    /// Local (per-peer) half of slot placement: follows the resolved slot via SocketFollow for
    /// folder slots, or via the ParentConstraint for every other slot owner (e.g. supply boxes).
    /// </summary>
    private void AttachToSlotLocal(NetworkObject slotOwner, Transform slot)
    {
        // Use SocketFollow for folder slots so documents track the slot at execution order 2,
        // after PlayerPickupController (order 1) has already moved the folder to its final
        // pitched position. ParentConstraint evaluates before LateUpdate and would lag one frame.
        FolderController folder = slotOwner.GetComponent<FolderController>();
        if (folder != null)
        {
            Debug.Log($"[PlaceInSlotClientRpc] SocketFollow {name} → slot={slot.name} on client {NetworkManager.Singleton.LocalClientId}");
            SetSocketFollow(slot);

            // SetSocketFollow above unconditionally disables this object's physics colliders
            // via PickableColliderController.SetHeld() (correct for most slotted items, which
            // shouldn't physically collide while kinematically following a socket). But for
            // FolderItems (ID card, Application, exam pages) this runs AFTER — and therefore
            // wins over — whatever collider/interactable state was already authoritatively
            // decided, since this ClientRpc always arrives at least one network tick later.
            // Refresh directly from the folder's live open/held state — the single source of
            // truth — rather than the separate networked override, which can be stale or
            // never have been told about this folder association yet.
            if (this is FolderItem folderItem)
            {
                // insideThisFolder may not be set yet on this client (e.g. it wasn't the one
                // that physically filed the document) — RefreshFolderState is a no-op without
                // it, so ensure the association exists before refreshing.
                if (folderItem.insideThisFolder == null)
                    folderItem.insideThisFolder = folder;

                folderItem.RefreshFolderState();
            }
        }
        else
        {
            SetParent(slot);
        }
    }

    /// <summary>
    /// Sets the world position and rotation on the server before releasing ownership,
    /// so NetworkTransform propagates the correct drop location to all clients.
    /// After setting the authoritative transform, a ClientRpc broadcasts the drop position
    /// to every client so they can position the object correctly before re-enabling NT —
    /// preventing NT from snapping to its stale interpolation buffer (the held position at
    /// pickup time, which may differ if the character moved while carrying the object).
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void DropServerRpc(Vector3 position, Quaternion rotation)
    {
        DropServer(position, rotation, ulong.MaxValue, 0);
    }

    /// <summary>
    /// Local-only (never replicated) counter of this client's own hand actions on this object:
    /// bumped by every local pickup (<see cref="NoteLocalPickup"/>) and every hand drop
    /// (<see cref="RequestDropNetworked"/>). A drop's echo (<see cref="DropBroadcastClientRpc"/>)
    /// carries the value sent with the drop; if the counter has moved on by the time the echo
    /// lands, this client already picked the object back up and the echo is stale.
    /// </summary>
    private uint _localHoldActionSeq;

    /// <summary>Call on the picking-up client as part of an optimistic local pickup.</summary>
    public void NoteLocalPickup() => _localHoldActionSeq++;

    /// <summary>True when this object is the item currently in the local player's hand.</summary>
    private bool IsInLocalPlayersHand()
    {
        PlayerInstance local = PlayerInstance.Instance;
        return local != null
            && local.PlayerPickupController != null
            && local.PlayerPickupController.HeldObject == this;
    }

    /// <summary>
    /// Hand-drop entry point for <see cref="PlayerPickupController"/>. Same as
    /// <see cref="DropServerRpc"/>, but tags the drop so a stale echo can't detach the object
    /// from this client's hand if it re-grabs it before the server's broadcast comes back.
    /// </summary>
    public void RequestDropNetworked(Vector3 position, Quaternion rotation)
    {
        _localHoldActionSeq++;
        if (_localHoldActionSeq == 0) _localHoldActionSeq = 1; // 0 means "untagged"
        DropFromHandServerRpc(position, rotation, _localHoldActionSeq);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void DropFromHandServerRpc(Vector3 position, Quaternion rotation, uint requestSeq, RpcParams rpcParams = default)
    {
        DropServer(position, rotation, rpcParams.Receive.SenderClientId, requestSeq);
    }

    private void DropServer(Vector3 position, Quaternion rotation, ulong requesterClientId, uint requestSeq)
    {
        RemoveParent();
        ClearFolderSlotServer();

        transform.position = position;
        transform.rotation = rotation;

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;

        NetworkObject.RemoveOwnership();

        // Tell every client the exact drop position so they set it before re-enabling NT.
        DropBroadcastClientRpc(position, rotation, requesterClientId, requestSeq);
    }

    /// <summary>
    /// Received on all clients after a free drop. Sets the drop position before re-enabling NT
    /// so NT never has a chance to interpolate from its stale pre-pickup buffer position.
    /// Also restores parent sync suppressed during the hold. The Rigidbody stays kinematic —
    /// placed objects are stationary; only <see cref="ThrowServerRpc"/> enables physics.
    /// <para>
    /// <paramref name="requesterClientId"/>/<paramref name="requestSeq"/> identify a hand drop
    /// (see <see cref="RequestDropNetworked"/>); forced/server drops pass
    /// <c>ulong.MaxValue</c>/<c>0</c> and are always applied.
    /// </para>
    /// </summary>
    [ClientRpc]
    private void DropBroadcastClientRpc(Vector3 position, Quaternion rotation, ulong requesterClientId, uint requestSeq)
    {
        // Stale echo of this client's own drop: on a non-host client, drop -> re-grab can happen
        // faster than the server round-trip, so the echo lands AFTER PickUpObject has already
        // constrained the object to this player's hand. Applying it would tear the constraint
        // off and re-enable NT, leaving the item frozen at the old drop spot while this player
        // still plays the hold pose. The server already processed drop then pickup in order, so
        // nothing else needs undoing here.
        if (requestSeq != 0
            && NetworkManager != null
            && requesterClientId == NetworkManager.LocalClientId
            && requestSeq != _localHoldActionSeq)
        {
            Debug.LogWarning($"[PickableObject] Ignored stale drop echo on '{name}' (drop #{requestSeq}, latest local hand action #{_localHoldActionSeq}).", this);
            return;
        }

        // Stale drop by ANOTHER player: e.g. the host spams pick-up/put-down, this client grabs
        // the item during one of the host's "down" windows, and one of the host's drop broadcasts
        // is still in flight. It lands after PickUpObject already put the item in this client's
        // hand and would tear it out (client sees it on the floor, everyone else sees it held).
        // Server-ordering makes any hand drop that reaches us while we hold the item stale:
        //  - if our grab was accepted, the server processed that drop BEFORE our claim;
        //  - if our grab is being rejected, the rejection RPC was sent before any later drop
        //    and arrives first, so OnPendingGrabRejected has already released our hand.
        // Not applied on the server/host: its RPCs run synchronously in authoritative order (and
        // its own DropObject still has the item in hand at the moment this executes locally).
        // Forced/server drops (requestSeq == 0) always apply.
        if (requestSeq != 0 && !IsServer && IsInLocalPlayersHand())
        {
            Debug.LogWarning($"[PickableObject] Ignored stale drop by client {requesterClientId} on '{name}': it is in the local player's hand (drop #{requestSeq}).", this);
            return;
        }

        RemoveParent();
        ClearSocketFollow();
        transform.position = position;
        transform.rotation = rotation;

        NetworkObject.AutoObjectParentSync = true;

        if (_rb != null) _rb.isKinematic = true;

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;
    }

    /// <summary>
    /// Called from the throwing client after <see cref="PlayerPickupController.ReleaseHeldObjectForThrow"/>.
    /// Authoritatively positions the object, applies throw velocity on the server (new owner),
    /// re-enables NetworkTransform, and broadcasts to all clients. When <c>NetworkRigidbody</c>
    /// is present, it automatically keeps non-owner clients kinematic and driven by NT while
    /// the server runs the physics simulation.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void ThrowServerRpc(Vector3 position, Vector3 velocity, RpcParams rpcParams = default)
    {
        _playerThrowImpactEndTime = Time.time + throwImpactSfxDuration;
        _playerThrowerClientId = rpcParams.Receive.SenderClientId;

        RemoveParent();
        ClearFolderSlotServer();
        transform.position = position;

        // Ensure server is the owner so NT authority (and NetworkRigidbody authority) is here.
        NetworkObject.RemoveOwnership();

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;

        EnsureThrowCollidersSolid();

        if (_rb != null)
        {
            // Small/thin items (e.g. the flashlight) travel farther than their own thickness per
            // physics step at throw speed and tunnel through floors under Discrete detection.
            // Speculative CCD also stays valid once the body is made kinematic again on pickup.
            _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            _rb.isKinematic = false;
            _rb.linearVelocity = velocity;
        }

        ThrowBroadcastClientRpc(position, velocity);
    }

    /// <summary>
    /// Server-side guarantee that the thrown item has solid, enabled physics colliders before
    /// it becomes non-kinematic. Items whose only collider doubles as an
    /// <see cref="InteractableCollider"/> (e.g. the flashlight) rely on
    /// <see cref="SetInteractable"/> to re-enable it, which is skipped while the item is
    /// interactable-locked or under a tutorial override — leaving a simulated body with no
    /// collider that falls straight through the ground. Only the physics <see cref="Collider"/>
    /// is enabled here; the <see cref="InteractableCollider"/> MonoBehaviour is left untouched,
    /// so interactability gating (see PlayerInteractionController.ResolveInteractable) is unchanged.
    /// </summary>
    private void EnsureThrowCollidersSolid()
    {
        _colliderController?.SetReleased();

        foreach (Collider col in GetComponents<Collider>())
        {
            if (col != null && !col.isTrigger) col.enabled = true;
        }

        foreach (InteractableCollider interactableCollider in interactableColliders)
        {
            if (interactableCollider == null) continue;
            Collider col = interactableCollider.GetComponent<Collider>();
            if (col != null && !col.isTrigger) col.enabled = true;
        }
    }

    /// <summary>
    /// Received on all clients after a throw. Repositions the object and re-enables
    /// <c>NetworkTransform</c>. Non-owner clients stay kinematic — NT drives their position
    /// from the server's authoritative physics simulation. The server already has physics
    /// active from <see cref="ThrowServerRpc"/>.
    /// </summary>
    [ClientRpc]
    private void ThrowBroadcastClientRpc(Vector3 position, Vector3 velocity)
    {
        RemoveParent();
        ClearSocketFollow();
        transform.position = position;

        NetworkObject.AutoObjectParentSync = true;

        NetworkTransform nt = GetComponent<NetworkTransform>();
        if (nt != null) nt.enabled = true;

        StartThrowImpactSfxWindow();

        // Non-owner clients stay kinematic; NT replicates the server physics simulation.
        // The server instance set isKinematic = false in ThrowServerRpc.
        if (IsServer) return;
        if (_rb != null) _rb.isKinematic = true;
    }

    /// <summary>
    /// Opens the window during which collisions play the item's place/impact sound.
    /// Called on every client (and the host) right when a throw is broadcast.
    /// </summary>
    private void StartThrowImpactSfxWindow()
    {
        _throwImpactWindowEndTime = Time.time + throwImpactSfxDuration;
        _nextImpactSfxAllowedTime = Time.time;
    }

    /// <summary>
    /// Server-only hook for every collision while a player throw is in flight (from
    /// <see cref="ThrowServerRpc"/> until the impact window ends or the item is grabbed).
    /// Override for throw reactions such as breaking on impact. <paramref name="throwerClientId"/>
    /// lets overrides ignore the thrower's own body right after release.
    /// </summary>
    protected virtual void OnPlayerThrowImpactServer(Collision collision, ulong throwerClientId) { }

    private void OnCollisionEnter(Collision collision)
    {
        if (IsServer && Time.time <= _playerThrowImpactEndTime)
            OnPlayerThrowImpactServer(collision, _playerThrowerClientId);

        if (Time.time > _throwImpactWindowEndTime) return;
        if (Time.time < _nextImpactSfxAllowedTime) return;
        if (itemData == null || itemData.PickupSound == null) return;
        if (SFXController.Instance == null) return;

        SFXController.Instance.PlayAtPosition(itemData.PickupSound, transform.position);
        _nextImpactSfxAllowedTime = Time.time + throwImpactSfxCooldown;
    }

    public virtual void OnPickedUp()
    {
        OnPickedUpEvent?.Invoke();

        // Local prediction: hide the hold glow immediately for the picking-up player; the
        // _holdingClientId change then applies the same state authoritatively on every machine.
        ApplyHeldHighlightSuppression(true);

        // Being picked up ends any active throw-impact window; colliders are disabled while
        // held anyway, but this also prevents a stale window from carrying into the next throw.
        _throwImpactWindowEndTime = -1f;

        if (itemData != null && itemData.PickupSound != null)
        {
            SFXController.Instance.PlayAtPosition(itemData.PickupSound, transform.position);
        }
        // Do NOT despawn — reparenting is handled by PlayerPickupController
    }

    protected virtual bool PlayPickupSoundOnDrop => true;

    public virtual void OnDropped()
    {
        // Immediate local revert to solid before the _holdingClientId NetworkVariable
        // propagates back from the server (avoids a brief window where the thrown/dropped
        // object is still a trigger on the local client).
        _colliderController?.SetReleased();

        // Fall back to the authoritative held state (so a rejected/aborted pickup never stays
        // suppressed); the glow returns once the release replicates via OnHoldingClientChanged.
        ApplyHeldHighlightSuppression(IsHeld);

        OnDroppedEvent?.Invoke();

        if (PlayPickupSoundOnDrop && itemData != null && itemData.PickupSound != null)
        {
            SFXController.Instance.PlayAtPosition(itemData.PickupSound, transform.position);
        }
    }

    /// <summary>
    /// Track a socket from its pre-aligned pose. Placement targets use zero offsets.
    /// </summary>
    public void SetParent(Transform parent, Vector3 positionOffset = default, Vector3 rotationOffset = default)
    {
        ConstraintSource source = new ConstraintSource();
        RemoveParent();

        // A constrained object must be kinematic. Otherwise, on the authority, gravity moves
        // the Rigidbody (and its colliders) every physics step while the constraint snaps the
        // transform back every frame, so the colliders flip between two poses. Interaction
        // raycasts then alternate between this object and whatever is beneath it (e.g. the
        // daily fax flickering against the mini fridge). The prefab's saved Rigidbody is
        // non-kinematic, and NetworkRigidbody restores that on spawn, so force it here.
        if (_rb != null && !_rb.isKinematic)
        {
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
            _rb.isKinematic = true;
        }

        source.sourceTransform = parent;
        source.weight = 1;
        _parentConstraint.AddSource(source);
        _parentConstraint.SetTranslationOffset(0, positionOffset);
        _parentConstraint.SetRotationOffset(0, rotationOffset);
        _parentConstraint.constraintActive = true;
    }

    /// <summary>Deactivates the ParentConstraint and removes all sources.</summary>
    public void RemoveParent()
    {
        _parentConstraint.constraintActive = false;
        if (_parentConstraint.sourceCount > 0)
        {
            _parentConstraint.RemoveSource(0);
        }
    }

    /// <summary>
    /// Server-only. Releases the ParentConstraint but leaves the object frozen exactly where it
    /// currently is: Rigidbody kinematic (no gravity, so it doesn't fall) and physics colliders
    /// set to triggers (so it doesn't push against, or settle into, whatever it overlaps). The
    /// colliders remain enabled, so interaction raycasts still hit it. Replicated to every peer.
    ///
    /// Used once a scripted delivery animation (e.g. the fax machine ejecting a paper) finishes,
    /// so the item no longer depends on the constraint while waiting to be picked up. The normal
    /// pickup/drop flow restores physics afterwards (<see cref="PickableColliderController.SetReleased"/>).
    /// </summary>
    public void ReleaseConstraintInPlaceNetworked()
    {
        if (!IsServer)
        {
            Debug.LogWarning($"[PickableObject] ReleaseConstraintInPlaceNetworked must be called on the server ({name}).", this);
            return;
        }

        ReleaseConstraintInPlaceLocal();
        ReleaseConstraintInPlaceClientRpc(transform.position, transform.rotation);
    }

    [ClientRpc]
    private void ReleaseConstraintInPlaceClientRpc(Vector3 position, Quaternion rotation)
    {
        if (IsServer) return;

        transform.SetPositionAndRotation(position, rotation);
        ReleaseConstraintInPlaceLocal();
    }

    private void ReleaseConstraintInPlaceLocal()
    {
        RemoveParent();

        if (_rb != null)
        {
            if (!_rb.isKinematic)
            {
                _rb.linearVelocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
            }
            _rb.isKinematic = true;
        }

        // Only the physics colliders. InteractableCollider markers are already triggers
        // and are owned by SetInteractable.
        foreach (Collider col in GetComponentsInChildren<Collider>(true))
        {
            if (col == null || col.GetComponent<InteractableCollider>() != null) continue;
            col.isTrigger = true;
        }

        Physics.SyncTransforms();
    }

    /// <summary>
    /// Enables the <see cref="SocketFollow"/> component on this object and points it at
    /// <paramref name="slot"/> so it tracks the slot's world transform every LateUpdate.
    /// Creates the component lazily if the prefab does not already have one.
    /// The Rigidbody is forced kinematic and physics colliders are disabled so the object
    /// follows its slot cleanly without fighting the physics simulation.
    /// </summary>
    public void SetSocketFollow(Transform slot)
    {
        if (_socketFollow == null)
            _socketFollow = gameObject.AddComponent<SocketFollow>();

        _socketFollow.SetTarget(slot);
        _socketFollow.enabled = true;

        if (_rb != null) _rb.isKinematic = true;
        _colliderController?.SetHeld();
    }

    /// <summary>
    /// Enables the <see cref="SocketFollow"/> component and configures it to follow
    /// <paramref name="source"/> using a fixed local-space offset rather than reading a
    /// child transform's world position. Position is computed via
    /// <c>source.TransformPoint(localPosition)</c> and rotation via
    /// <c>source.rotation * localRotation</c>, so the result always reflects the source's
    /// definitive per-frame transform — including pitch applied after animation rigging.
    /// Creates the component lazily if the prefab does not already have one.
    /// The Rigidbody is forced kinematic and physics colliders are disabled so the object
    /// follows its source cleanly without fighting the physics simulation.
    /// </summary>
    public void SetSocketFollowWithLocalOffset(Transform source, Vector3 localPosition, Quaternion localRotation)
    {
        if (_socketFollow == null)
            _socketFollow = gameObject.AddComponent<SocketFollow>();

        _socketFollow.SetTargetWithLocalOffset(source, localPosition, localRotation);
        _socketFollow.enabled = true;

        if (_rb != null) _rb.isKinematic = true;
        _colliderController?.SetHeld();
    }

    /// <summary>
    /// Disables and clears the <see cref="SocketFollow"/> component so this object stops
    /// tracking a folder slot. Call this on drop or when the slot is no longer valid.
    /// </summary>
    public void ClearSocketFollow()
    {
        if (_socketFollow == null) return;
        _socketFollow.SetTarget(null);
        _socketFollow.enabled = false;
    }

    public virtual void OnEquipped(PlayerPickupController player)
    {
        SetInteractable(false);

        // Guarantee a clean slate: an item can arrive back in a hand carrying a stale busy latch
        // from a previous use that was interrupted (deactivated while stowed, dropped mid-swing,
        // stop-use lost while input was gated). Without this the item would be dead on arrival.
        ForceClearUseState();
        // Re-enable physics colliders as triggers so the held object passes through
        // world geometry without blocking. SetInteractable disabled them; we restore
        // them here as triggers so they still detect overlaps but don't physically block.
        _colliderController?.SetHeld();

        playerPickupController = player;

        if (itemData.pickupAnimBool != null)
        {
            playerPickupController.PlayerAnimationController.SetAnimBool(itemData.pickupAnimBool, true);
        }
        
        OnEquip?.Invoke();
    }
    
    public virtual void OnUnequip(PlayerPickupController player)
    {
        _reloadDuration = 0f;
        if (!_interactableLocked)
            SetInteractable(true);
        
        if (isUsing)
        {
            OnStopUse();
        }

        if (itemData.pickupAnimBool != null)
        {
            playerPickupController.PlayerAnimationController.SetAnimBool(itemData.pickupAnimBool, false);
        }

        if (itemData.usesTwoArms)
        {
            player.PlayerAnimationController.DisableLeftArmMask();
            player.PlayerAnimationController.DisableRightArmMask();
        }
        
        OnUnEquip?.Invoke();
    }
    
    /// <summary>
    /// Picking up needs a free hand (or a free hotbar slot to swap to), so only offer the Interact
    /// prompt when that's possible (pressing it with both slots full still reaches
    /// <see cref="Interact"/> and shows "Inventory full").
    /// </summary>
    public override bool ShowsInteractPrompt(PlayerInteractionController player) =>
        player.pickupController == null || player.pickupController.CanPickUpIntoHand;

    protected override string DefaultInteractVerb => Loc.N("Pick up");

    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);
        
        if (!CanPickUpManually) { LogPickupRejected("CanPickUpManually=false"); return; }

        // IsHeldByOtherPlayer relies on a NetworkVariable that only updates after a server
        // round-trip. To close the race window where two players click the same object in the
        // same frame, also reject the interaction if the object's colliders are already
        // disabled — they are disabled locally and immediately in PickUpObject before the RPC
        // lands, acting as an optimistic lock visible to both players on the same client.
        if (IsHeldByOtherPlayer) { LogPickupRejected("IsHeldByOtherPlayer"); return; }
        if (!IsInteractable()) { LogPickupRejected("no enabled collider (IsInteractable()=false)"); return; }

        player.pickupController.PickUpObject(this);
    }

    // TEMP DIAGNOSTIC (Day 1 exam notebook not re-pickable in IL2CPP build) — remove once fixed.
    private void LogPickupRejected(string reason) =>
        Debug.LogWarning($"[PickupDiag] Pickup of '{name}' rejected: {reason} | {DescribeInteractState()}");

    /// <summary>
    /// TEMP DIAGNOSTIC: one-line dump of everything that gates picking this object up
    /// (holder, networked override/lock, root + cached InteractableCollider state, layer).
    /// </summary>
    public string DescribeInteractState()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"active={gameObject.activeInHierarchy} enabled={enabled} layer={LayerMask.LayerToName(gameObject.layer)} ");
        sb.Append($"spawned={IsSpawned} holder={(IsSpawned ? _holdingClientId.Value.ToString() : "n/a")} ");
        sb.Append($"override={(IsSpawned ? _networkInteractableOverride.Value.ToString() : "n/a")} locked={_interactableLocked} ");
        sb.Append($"canPickUp={CanPickUpManually} stowed={(IsSpawned && _isStowed.Value.Stowed)} ");
        sb.Append("rootColliders=[");
        foreach (Collider col in GetComponents<Collider>())
            sb.Append($"{col.GetType().Name}(en={col.enabled},trig={col.isTrigger}) ");
        sb.Append("] cachedICs=[");
        if (interactableColliders != null)
        {
            foreach (var ic in interactableColliders)
            {
                if (ic == null) { sb.Append("null "); continue; }
                Collider c = ic.GetComponent<Collider>();
                sb.Append($"{ic.name}(ic={ic.enabled},col={(c != null && c.enabled)},act={ic.gameObject.activeInHierarchy}) ");
            }
        }
        sb.Append(']');
        return sb.ToString();
    }

    /// <summary>
    /// Returns true if at least one of this object's own colliders is currently enabled,
    /// meaning no one has yet claimed an optimistic local lock on it.
    /// </summary>
    private bool IsInteractable()
    {
        foreach (Collider col in GetComponents<Collider>())
        {
            if (col.enabled) return true;
        }

        if (interactableColliders.Length > 0)
        {
            foreach (var ic in interactableColliders)
            {
                if (ic.GetComponent<Collider>().enabled) return true;
            }
        }

        return false;
    }

    public virtual void SetInteractable(bool value)
    {
        foreach (Collider col in GetComponents<Collider>())
        {
            col.enabled = value;
        }

        foreach (var interactableCollider in interactableColliders)
        {
            if (interactableCollider == null) continue;
            // Disable both the physics Collider and the InteractableCollider MonoBehaviour.
            // PlayerInteractionController resolves the Interactable from InteractableCollider
            // and gates on interactable.enabled — if the collider component itself is disabled
            // the raycast misses it, but disabling the MonoBehaviour is a belt-and-suspenders
            // guard that also prevents hover-highlighting non-interactable child objects.
            interactableCollider.enabled = value;
            interactableCollider.GetComponent<Collider>().enabled = value;
        }

        // Re-enabling must never leave a carried item with live solid colliders (they push the
        // holder backwards through walls). Re-assert the held state owned by the collider controller.
        if (value && IsHeld)
            _colliderController?.SetHeld();
    }

    /// <summary>
    /// Rebuilds the cached interactable collider list from current children.
    /// Call this after a child object is detached so stale despawned references are cleared.
    /// </summary>
    protected void RefreshInteractableColliders()
    {
        interactableColliders = GetComponentsInChildren<InteractableCollider>(true);
    }

    /// <summary>
    /// Replaces the interactable collider cache with an explicit array.
    /// Use this when the default GetComponentsInChildren scan would include colliders
    /// from child objects that manage their own interactability independently.
    /// </summary>
    protected void OverrideInteractableColliders(InteractableCollider[] colliders)
    {
        interactableColliders = colliders;
    }

    /// <summary>
    /// Called on the owner client just before this object is stowed to a player's hip anchor.
    /// Override to perform cleanup (e.g. turn off a flashlight) before the GameObject deactivates.
    /// </summary>
    public virtual void OnStowed() { }

    /// <summary>
    /// Called on the local holder just before the guidebook opens and hides this held item
    /// (local <c>SetActive(false)</c>, no drop/stow). Override to leave any use / inspect mode and
    /// hide extra visuals that are not children of this object.
    /// Base drops the item's hold-pose bool: hold states (e.g. Holding Exam Notebook, Folder Closed)
    /// only exit back to the arms layer's None state when their bool clears, and HoldingGuidebook is
    /// only reachable from None — leaving the bool set keeps the arms stuck in the item pose.
    /// </summary>
    public virtual void OnHiddenForGuidebook()
    {
        SetHoldPoseBool(false);
    }

    /// <summary>
    /// Called on the local holder right after the guidebook closes and re-activates this held item.
    /// Base restores the hold-pose bool cleared in <see cref="OnHiddenForGuidebook"/>.
    /// </summary>
    public virtual void OnShownAfterGuidebook()
    {
        SetHoldPoseBool(true);
    }

    private void SetHoldPoseBool(bool value)
    {
        if (playerPickupController == null || itemData == null || string.IsNullOrEmpty(itemData.pickupAnimBool)) return;
        playerPickupController.PlayerAnimationController.SetAnimBool(itemData.pickupAnimBool, value);
    }

    /// <summary>
    /// Action name for LMB / RT with this item in hand, used in place (no target), e.g. "Take photo",
    /// "Read", "Turn on". Shown by <see cref="HeldItemUsePrompt"/> as "[LMB] {verb}". Return null when
    /// LMB does nothing with this item right now (the prompt is then hidden). May be state-dependent.
    /// Every subclass whose <see cref="OnStartUse"/> does something must override this.
    /// </summary>
    public virtual string GetHeldUseVerb() => null;
    /// <summary>
    /// When true (default), LMB / RT with this item in hand also applies it to Interact-key
    /// deposit targets (<see cref="HeldItemTargetKey.Interact"/>) as an alternative to E.
    /// Override to false for items whose LMB must always be their own in-place use
    /// (e.g. <see cref="ExamNotebook"/>: LMB opens checklist mode, E tears a page into a folder).
    /// </summary>
    public virtual bool UseItemAppliesToInteractTargets => true;



    public virtual void OnStartUse()
    {
        isUsing = true;
    }
    
    public virtual void OnBodyStartUse()
    {
        
    }

    public virtual void OnBodyStopUse()
    {
    }
    
    
    public virtual void OnStopUse()
    {
        isUsing = false;
    }

    /// <summary>
    /// Failsafe: silently clears every "currently busy / in use" latch on this item without
    /// firing gameplay side effects or RPCs. Safe to call at any time, including on a
    /// deactivated or despawning object.
    ///
    /// Exists because latches guarded by coroutines are lost whenever the GameObject is
    /// deactivated (a stow calls <c>SetActive(false)</c>, which kills running coroutines mid-way
    /// so the code that would have cleared the latch never runs) or whenever a stop-use signal
    /// is dropped because input was gated that frame. The item then stayed "busy" forever and
    /// ignored all further use input until it was dropped and picked up again.
    ///
    /// Subclasses that track their own busy state (swing cooldowns, use routines, animator
    /// bools) MUST override this and reset that state too, calling base first.
    /// </summary>
    public virtual void ForceClearUseState()
    {
        isUsing = false;
    }

    /// <summary>
    /// Gracefully ends an in-progress use (running <see cref="OnStopUse"/> so effects, particles
    /// and animator bools are torn down properly) and then hard-clears any residual latch via
    /// <see cref="ForceClearUseState"/>. Used by the stow path and the stuck-use watchdog.
    /// </summary>
    public void AbortUse()
    {
        if (isUsing)
        {
            try
            {
                OnStopUse();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[PickableObject] OnStopUse threw while aborting use on {name}: {e}", this);
            }
        }

        ForceClearUseState();
    }

    public void OnDroppedFromBody()
    {
      
    }


    public void SetPlacementClone()
    {
        _parentConstraint.enabled = false;
        if (_rb != null) _rb.isKinematic = true;
        // Disable InteractableCollider raycast markers so the ghost can't be picked up.
        SetInteractable(false);
        // Re-enable physics colliders as triggers: ghost must not physically block anything
        // but should still pass through world geometry cleanly without disabling colliders
        // (disabled colliders on a Rigidbody generate spurious physics warnings).
        _colliderController?.SetHeld();
    }

    /// <summary>
    /// Called on the local ghost clone immediately after it is spawned by the ObjectPlacer.
    /// Override to suppress any visual or audio state that should not appear on the ghost
    /// (e.g. lights, particles). The clone is never network-spawned, so do not call RPCs here.
    /// </summary>
    public virtual void OnSpawnedAsPlacementClone() { }
}
