using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using Application = UnityEngine.Application;

// DefaultExecutionOrder removed — LateUpdate was replaced by per-document SocketFollow components
// (execution order 2) which track slot transforms directly and are unaffected by the folder's
// own script order.
public class FolderController : PickableObject
{
    private static string AlreadyStampedMessage => Loc.T("Already stamped");

    private NetworkVariable<bool> isOpen = new NetworkVariable<bool>(false);
    private NetworkVariable<bool> isStamped = new NetworkVariable<bool>(false);
    private NetworkVariable<StampContainer.StampType> _syncedStampType = new NetworkVariable<StampContainer.StampType>(
        StampContainer.StampType.Pass,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
    
    
    [Header("Set Up")]
    [SerializeField] private AudioClip folderPlaceClip;
    [SerializeField] private AudioClip folderOpenClip;
    [SerializeField] private AudioClip folderCloseClip;
    [SerializeField] Animator anim;

    /// <summary>IK target position for the camera (first-person) arm at the top of the stamp arc.</summary>
    public Transform stampUpTarget;
    /// <summary>IK target position for the camera (first-person) arm at the bottom of the stamp arc.</summary>
    public Transform stampDownTarget;
    
    [SerializeField] StampContainer stampContainer;
    [SerializeField] private AudioClip stampSound;
    private StampContainer.StampType _stampType;
    
    private bool isStamping;

    // Per-client state for the running UseStampSequence, kept in fields (not coroutine locals) so
    // FinishStampSequence can restore the player if the coroutine is cut short (folder despawned,
    // deactivated or StopAllCoroutines'd mid-stamp). Without this, an interrupted sequence left the
    // stamping player with CanControl = false for good.
    private bool _stampSequenceActive;
    private PlayerPickupController _stampSeqPpc;
    private bool _stampSeqIsLocalPlayer;
    private Transform _stampSeqSavedRightArmIKTarget;
    private Transform _stampSeqSavedCamRightArmRigIKTarget;

    /// <summary>
    /// True while a stamp sequence is in progress for this folder — server-authoritative on the
    /// server (<see cref="isStamping"/>), and set on every client for the duration of its local
    /// <see cref="UseStampSequence"/>. isStamped becomes true at the START of the sequence, so
    /// hand-off code must check this too: handing the folder off mid-stamp despawns it ~1s later
    /// (SuspectController.PassSequence), killing the sequence before it returns player control.
    /// </summary>
    public bool IsStampSequenceActive => isStamping || _stampSequenceActive;

    [Header("Camera")] 
    [SerializeField] private GameObject cinemachineVirtualCamera;
    [SerializeField] private CinemachineImpulseSource _impulseSource;

    [SerializeField] private Transform cameraRigPos;
    public UnityAction onStampedComplete;
    private bool isOpeningOrClosing;

    [Header("Document Slots")]
    [SerializeField] private Transform idCardSlot;
    [SerializeField] private Transform applicationSlot;

    /// <summary>
    /// Six generic exam-page slots (one per checklist category) used as a FIFO queue.
    /// Pages fill slot 0 → 5 in order of insertion. When a page is removed all
    /// subsequent pages shift down so the queue stays contiguous from slot 0.
    /// </summary>
    [SerializeField] private Transform[] examPageSlots = new Transform[ExamPageSlotCount];

    /// <summary>Number of exam-page slots: one per checklist category (see <see cref="AnomalyCategory"/>).</summary>
    public const int ExamPageSlotCount = 6;

    /// <summary>
    /// Slots where physical evidence items (FolderProofDocument) are placed.
    /// Fill these in the folder prefab Inspector — one Transform child per slot.
    /// </summary>
    [SerializeField] private Transform[] _evidenceSlots = new Transform[5];

    private FolderItem idCard;
    private FolderItem application;

    // Server-side ordered list: element i is the ExamPage currently in examPageSlots[i].
    // null entries mean the slot is empty. Only written on the server.
    private readonly ExamPage[] _examPageQueue = new ExamPage[ExamPageSlotCount];

    // Synced queue occupancy: each slot stores the item-data name of the page it holds,
    // or an empty string when the slot is free. Written by the server, read by all clients.
    // Used by every client to guard against duplicate adds and notebook interactions.
    private readonly NetworkVariable<Unity.Collections.FixedString64Bytes> _queueSlot0 =
        new NetworkVariable<Unity.Collections.FixedString64Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Unity.Collections.FixedString64Bytes> _queueSlot1 =
        new NetworkVariable<Unity.Collections.FixedString64Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Unity.Collections.FixedString64Bytes> _queueSlot2 =
        new NetworkVariable<Unity.Collections.FixedString64Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Unity.Collections.FixedString64Bytes> _queueSlot3 =
        new NetworkVariable<Unity.Collections.FixedString64Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Unity.Collections.FixedString64Bytes> _queueSlot4 =
        new NetworkVariable<Unity.Collections.FixedString64Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Unity.Collections.FixedString64Bytes> _queueSlot5 =
        new NetworkVariable<Unity.Collections.FixedString64Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private NetworkVariable<Unity.Collections.FixedString64Bytes>[] _queueSlots;

    public bool IsOpen => isOpen.Value;
    public bool IsStamped => isStamped.Value;
    public StampContainer.StampType StampType => stampContainer.Stamp;
    public bool IsHandedOff => isHandedOff.Value;

    /// <summary>
    /// True as soon as this machine has issued the hand-off (DeliverVerdict → OnHandOff), before
    /// the server-written <see cref="IsHandedOff"/> replicates back. Guards against a second
    /// hand-off being issued from this client during that round-trip.
    /// </summary>
    public bool HandOffRequestedLocally { get; private set; }

    private Coroutine _restingHandOffCheck;

    /// <summary>
    /// Called on the dropping client after a free placement. Polls briefly so a folder that ends
    /// up resting on the window hand-off point registers without needing to be re-placed (e.g. it
    /// settled onto the mat after release, or IsHeld was still replicating on a non-host client).
    /// </summary>
    public void BeginRestingHandOffCheck()
    {
        if (IsHandedOff || HandOffRequestedLocally) return;
        if (_restingHandOffCheck != null) StopCoroutine(_restingHandOffCheck);
        _restingHandOffCheck = StartCoroutine(RestingHandOffCheckRoutine());
    }

    private IEnumerator RestingHandOffCheckRoutine()
    {
        float endTime = Time.time + 2f;
        WaitForSeconds interval = new WaitForSeconds(0.1f);
        while (Time.time < endTime && !IsHandedOff && !HandOffRequestedLocally)
        {
            yield return interval;
            HandOffPoint.TryHandOffRestingFolder(this);
        }
        _restingHandOffCheck = null;
    }
    private NetworkVariable<bool> isHandedOff = new NetworkVariable<bool>();
    public List<PickableObject> documents;

    /// <summary>
    /// Fired on the local client whenever a document is successfully added to this folder.
    /// The argument is the document that was just filed.
    /// Fires for ID card and Application only — not exam pages.
    /// </summary>
    public static event System.Action<PickableObject> OnDocumentAdded;

    /// <summary>
    /// Fired on the local client the moment any FolderController is picked up by a player.
    /// Passes the picked-up instance so subscribers can track the live network object.
    /// Subscribe in tutorial scripts to react when the player grabs the folder from the drawer.
    /// </summary>
    public static event System.Action<FolderController> OnFolderEquipped;

    /// <summary>
    /// Fired on the local client when the folder is handed off to the window slot and
    /// the verdict is delivered. Subscribe in tutorial scripts to complete the final tutorial beat.
    /// </summary>
    public static event System.Action OnFolderHandedOff;

    /// <summary>
    /// Fired on the local client the moment any FolderController completes its stamp sequence.
    /// Static so subscribers don't need to track a specific instance.
    /// </summary>
    public static event System.Action OnAnyFolderStamped;

    /// <summary>
    /// Server-authoritative list of documents currently inside this folder.
    /// Populated via RegisterDocumentServerRpc so CleanupSpawnedFolder can despawn
    /// them on the server even though InteractWithItem only fires on the local client.
    /// </summary>
    private readonly List<NetworkObjectReference> _serverDocuments = new List<NetworkObjectReference>();

    /// <summary>
    /// Server-authoritative list of evidence documents filed in this folder.
    /// Stores the category alongside each document reference so PayOutResults can
    /// award bonuses without re-resolving the component at scoring time.
    /// </summary>
    private readonly List<(AnomalyCategory category, NetworkObjectReference docRef)> _evidenceDocuments
        = new List<(AnomalyCategory, NetworkObjectReference)>();

    /// <summary>Registers a document with this folder on the server so it can be despawned later.</summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void RegisterDocumentServerRpc(NetworkObjectReference documentRef)
    {
        if (!_serverDocuments.Contains(documentRef))
            _serverDocuments.Add(documentRef);
    }

    /// <summary>
    /// Removes a document from the server-side despawn list and broadcasts the removal to
    /// all clients so they stop following it in LateUpdate.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void UnregisterDocumentServerRpc(NetworkObjectReference documentRef)
    {
        _serverDocuments.Remove(documentRef);

        // Clear the document from the authoritative exam-page queue so it can be re-placed later.
        // RemoveDocument only works correctly on the server (where _examPageQueue is populated and
        // _queueSlots writes are authoritative), so this is the right place to call it.
        if (documentRef.TryGet(out NetworkObject netObj))
        {
            PickableObject doc = netObj.GetComponent<PickableObject>();
            if (doc != null)
            {
                RemoveDocument(doc, null);
                documents.Remove(doc);
            }
        }

        UnregisterDocumentClientRpc(documentRef);
    }

    [ClientRpc]
    private void UnregisterDocumentClientRpc(NetworkObjectReference documentRef)
    {
        if (!documentRef.TryGet(out NetworkObject netObj)) return;
        PickableObject doc = netObj.GetComponent<PickableObject>();
        if (doc != null) doc.ClearSocketFollow();
    }

    /// <summary>
    /// Late-join half of filing: a client that (re)connected after a document was filed missed
    /// every one-shot filing RPC, so rebuild the local folder association that
    /// <see cref="SyncDocumentAddedClientRpc"/> / AddToFolder set up for connected peers.
    /// Called by <see cref="PickableObject"/> once it has re-attached to its slot from the
    /// replicated folder-slot state. Local only; idempotent.
    /// </summary>
    public void RegisterFiledDocumentLocal(PickableObject doc)
    {
        if (doc == null) return;

        if (doc is IDCard card && idCard == null) idCard = card;
        else if (doc is ApplicationLetter letter && application == null) application = letter;

        if (!documents.Contains(doc)) documents.Add(doc);

        if (doc is FolderItem folderItem)
        {
            folderItem.insideThisFolder = this;
            folderItem.RefreshFolderState();
        }

        // Filed documents aren't children, so mirror a hidden (stowed / guidebook) folder.
        if (!gameObject.activeInHierarchy && doc.gameObject.activeSelf)
            doc.gameObject.SetActive(false);
    }

    /// <summary>Despawns all server-tracked documents. Called by SuspectController before despawning the folder.</summary>
    public void DespawnTrackedDocuments()
    {
        foreach (NetworkObjectReference docRef in _serverDocuments)
        {
            if (docRef.TryGet(out NetworkObject netObj))
                NetworkHelper.Despawn(netObj);
        }
        _serverDocuments.Clear();
        _evidenceDocuments.Clear();
    }

    /// <summary>
    /// Server-authoritative registration of a FolderProofDocument placed in this folder.
    /// Records the document in both the general despawn list and the evidence-scoring list.
    /// Called from the client that placed the item; always runs on the server.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void RegisterEvidenceDocumentServerRpc(NetworkObjectReference docRef, int categoryInt)
    {
        if (!_serverDocuments.Contains(docRef))
            _serverDocuments.Add(docRef);

        AnomalyCategory category = (AnomalyCategory)categoryInt;
        _evidenceDocuments.Add((category, docRef));

        Debug.Log($"[FolderController] Evidence registered: {category} ({_evidenceDocuments.Count} total).");
    }

    /// <summary>
    /// Returns how many evidence documents have been filed for each category.
    /// Keyed by AnomalyCategory; missing entries mean zero evidence for that category.
    /// Must only be called on the server (scoring is server-authoritative).
    /// </summary>
    public Dictionary<AnomalyCategory, int> GetEvidenceCountByCategory()
    {
        var result = new Dictionary<AnomalyCategory, int>();
        foreach (var (category, _) in _evidenceDocuments)
        {
            result.TryGetValue(category, out int current);
            result[category] = current + 1;
        }
        return result;
    }

    protected override void Awake()
    {
        base.Awake();

        // Stowing deactivates the folder's GameObject. By default an Animator wipes its state and
        // parameters on disable, so an open folder would come back visually closed while isOpen
        // (and the player's "HoldingFolderOpen" pose) still say open. Keep the state instead.
        if (anim != null)
            anim.keepAnimatorStateOnDisable = true;

        // Local-only hover-to-front for filed exam pages while zoomed on this folder. Added here
        // so every folder gets it without prefab wiring; add it to the prefab to tune values.
        if (!TryGetComponent(out FolderExamPageSifter _))
            gameObject.AddComponent<FolderExamPageSifter>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Sync visual state on spawn and when variables change
        isOpen.OnValueChanged += OnIsOpenChanged;
        if (anim != null)
            anim.SetBool("Open", isOpen.Value);

        // Filed documents are separate NetworkObjects (SocketFollow, not children), so the base
        // stow deactivation of this GameObject does not hide them — mirror it on every client.
        OnStowedNetworked += OnStowedAllClients;

        // Late-joiner sync: apply stamp visual immediately if already stamped.
        if (isStamped.Value)
            stampContainer.PlaceStamp(_syncedStampType.Value);

        // Fire the static stamp event on all clients whenever isStamped becomes true.
        // This ensures Day_01's OnFolderStamped handler fires on the server regardless
        // of which client triggered the stamp sequence.
        isStamped.OnValueChanged += (_, newValue) =>
        {
            if (newValue)
                OnAnyFolderStamped?.Invoke();
        };

        // Fire the static hand-off event on all clients whenever isHandedOff becomes true.
        isHandedOff.OnValueChanged += (_, newValue) =>
        {
            if (newValue)
                OnFolderHandedOff?.Invoke();
        };

        // Build the array accessor for the synced queue slots.
        _queueSlots = new NetworkVariable<Unity.Collections.FixedString64Bytes>[]
        {
            _queueSlot0, _queueSlot1, _queueSlot2, _queueSlot3, _queueSlot4, _queueSlot5
        };
    }

    /// <summary>
    /// Folders are runtime per-suspect objects whose lifecycle is owned by SuspectController.
    /// They historically never registered with the save registry (base OnNetworkSpawn was not
    /// called), so keep them out of workday captures/tombstones now that it is.
    /// </summary>
    public override bool IsPersistedInSave => false;

    public override void OnNetworkDespawn()
    {
        FolderDebug("OnNetworkDespawn", withStack: true);
        base.OnNetworkDespawn();
        isOpen.OnValueChanged -= OnIsOpenChanged;
        OnStowedNetworked     -= OnStowedAllClients;
    }

    /// <summary>
    /// Owner-local, immediate: hide filed documents the instant the folder is stowed, before the
    /// networked stowed flag round-trips (OnStowedAllClients covers every other client).
    /// </summary>
    public override void OnStowed()
    {
        base.OnStowed();
        FolderDebug("OnStowed (owner)");
        StopAllCoroutines();
        isOpeningOrClosing = false;
        SetDocumentsActive(false);
    }

    /// <summary>
    /// The guidebook takes over the hands: drop the open-folder pose too (Folder Open only exits
    /// when both hold bools clear), cancel a pending open (deactivation would kill the coroutine
    /// and leave isOpeningOrClosing latched), and hide filed documents — they follow slots via
    /// SocketFollow rather than being children, so they'd otherwise float next to the book.
    /// </summary>
    public override void OnHiddenForGuidebook()
    {
        base.OnHiddenForGuidebook();
        StopAllCoroutines();
        isOpeningOrClosing = false;
        playerPickupController?.PlayerAnimationController.SetAnimBool("HoldingFolderOpen", false);
        SetDocumentsActive(false);
    }

    public override void OnShownAfterGuidebook()
    {
        base.OnShownAfterGuidebook();
        if (isOpen.Value)
            playerPickupController?.PlayerAnimationController.SetAnimBool("HoldingFolderOpen", true);
        SetDocumentsActive(true);
        SyncOpenVisual();
    }

    /// <summary>
    /// Server / observers: the holder's guidebook hid or re-showed the folder, so hide or restore
    /// the filed documents with it (they follow slots, they aren't children).
    /// </summary>
    protected override void OnHiddenForGuidebookNetworked(bool hidden)
    {
        SetDocumentsActive(!hidden);
        if (!hidden) SyncOpenVisual();
    }

    /// <summary>
    /// Runs on every machine (including late updates on the owner) whenever the authoritative
    /// stowed state changes, keeping filed documents' visibility in sync with the folder.
    /// </summary>
    private void OnStowedAllClients(bool stowed)
    {
        FolderDebug($"OnStowedNetworked({stowed})");
        SetDocumentsActive(!stowed);
        if (!stowed) SyncOpenVisual();
    }

    /// <summary>
    /// The folder only becomes active again when it is unstowed (or first spawned), so restore
    /// documents and the open visual immediately on the owner without waiting for the network.
    /// </summary>
    private void OnEnable()
    {
        if (!IsSpawned) return;
        FolderDebug("OnEnable");
        SetDocumentsActive(true);
        SyncOpenVisual();
    }

    // ── TEMP diagnostics for "folder disappears when placed after stow/unstow" ──────────
    private const bool k_FolderDebug = true;

    private void FolderDebug(string evt, bool withStack = false)
    {
        if (!k_FolderDebug || !IsSpawned) return;
        string msg = $"[FolderDebug] {evt} | id={NetworkObjectId} frame={Time.frameCount} " +
                     $"active={gameObject.activeInHierarchy} pos={transform.position} scale={transform.lossyScale} " +
                     $"held={IsHeld} holder={HolderClientId} open={isOpen.Value} docs={documents?.Count ?? 0} " +
                     $"server={IsServer} owner={OwnerClientId}";
        if (withStack) msg += "\n" + System.Environment.StackTrace;
        Debug.Log(msg, this);
    }

    private void OnDisable()
    {
        FolderDebug("OnDisable", withStack: true);

        // Deactivation/destruction kills UseStampSequence — restore the player it locked.
        if (_stampSequenceActive)
        {
            Debug.LogWarning($"[FolderController] Stamp sequence interrupted (folder disabled) — restoring player state. NetworkObjectId={NetworkObjectId}");
            FinishStampSequence(interrupted: true);
        }
    }

    private void LateUpdate()
    {
        if (!k_FolderDebug || !IsSpawned || IsHeld) return;
        // Flag a placed folder that ends up far below the world or at a wildly different scale.
        if (transform.position.y < -20f || transform.lossyScale.sqrMagnitude < 0.0001f)
        {
            if (!_folderDebugFlagged) FolderDebug("ANOMALY (fell through world / zero scale)", withStack: true);
            _folderDebugFlagged = true;
        }
        else _folderDebugFlagged = false;
    }
    private bool _folderDebugFlagged;

    /// <summary>Snaps the folder's own Animator to the authoritative open state.</summary>
    private void SyncOpenVisual()
    {
        if (anim == null || !anim.isActiveAndEnabled) return;
        anim.SetBool("Open", isOpen.Value);
    }

    private void SetDocumentsActive(bool active)
    {
        if (documents == null) return;
        foreach (PickableObject doc in documents)
        {
            if (doc == null || doc.gameObject.activeSelf == active) continue;
            doc.gameObject.SetActive(active);
        }
        if (active) RefreshAllDocumentStates();
    }

    public override void Interact(PlayerInteractionController player)
    {
        if (isHandedOff.Value) return;
        
        base.Interact(player);
    }

    /// <summary>
    /// Drives the animator and document interactability whenever the folder's open state changes.
    /// Called on every client via the NetworkVariable callback so all machines stay in sync,
    /// regardless of which client owns the folder or filed the documents.
    /// </summary>
    private void OnIsOpenChanged(bool oldVal, bool newVal)
    {
        anim.SetBool("Open", newVal);

        AudioClip clip = newVal ? folderOpenClip : folderCloseClip;
        SFXController.Instance.PlayAtPosition(clip, transform.position);

        // Documents (ID card, Application, exam pages) have their own root collider(s) and
        // raycast-interaction state refreshed directly and immediately here — see
        // FolderItem.RefreshFolderState for the single simple rule this applies.
        RefreshAllDocumentStates();

        // Still push the networked override on the server so the state persists correctly
        // for late-joiners (see SetInteractableNetworked).
        if (IsServer)
        {
            PushDocumentInteractabilityNetworked(newVal && !IsHeld);
        }
    }

    public void OnHandOff()
    {
        HandOffRequestedLocally = true;
        // isHandedOff is Server-write-only. When this is called on a non-host client
        // (e.g. Player 2 delivering the verdict), writing it directly here would throw a
        // NetworkVariablePermissionException and abort the rest of DeliverVerdict() before it
        // ever reaches DeliverVerdictServerRpc — silently breaking verdict delivery for every
        // non-host player. Only write it here when we're actually the server; the server-side
        // call to OnHandOff() made from DeliverVerdictServerRpc performs the authoritative write.
        if (IsServer)
            isHandedOff.Value = true;
        SetOpenServerRpc(false);
        // OnFolderHandedOff is now fired via isHandedOff.OnValueChanged on all clients.
    }

    /// <summary>
    /// Sent by the server when a client's hand-off request was rejected (no suspect at the
    /// window yet). Clears the local <see cref="HandOffRequestedLocally"/> guard so the folder can
    /// be handed off again later; isHandedOff was never written, so the folder stays pickable.
    /// </summary>
    [ClientRpc]
    public void RejectHandOffClientRpc()
    {
        HandOffRequestedLocally = false;
    }

    /// <summary>
    /// Tells the server that this stamped folder is being held back for a deferred verdict
    /// (see <see cref="HandOffPoint.BlockVerdict"/>). <see cref="HandOffPoint.PendingVerdictFolder"/>
    /// is a per-process static, but the deferred delivery is only ever read on the server
    /// (it fires from a server-only dialogue completion callback). When a non-host client
    /// places the folder, only that client's own static would otherwise get set — the
    /// server's copy would stay null and the deferred verdict would be silently dropped.
    /// This routes the reference to the server via RPC when called from a non-host client so
    /// the server's static is always populated regardless of who placed the folder.
    /// </summary>
    public void NotifyPendingVerdictHandoff()
    {
        if (IsServer)
        {
            HandOffPoint.SetPendingVerdictFolder(this);
        }
        else
        {
            NotifyPendingVerdictHandoffServerRpc(GetComponent<NetworkObject>().NetworkObjectId);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void NotifyPendingVerdictHandoffServerRpc(ulong folderNetworkObjectId)
    {
        if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(folderNetworkObjectId, out NetworkObject folderNetObj))
        {
            Debug.LogError($"NotifyPendingVerdictHandoffServerRpc: could not find NetworkObject with id {folderNetworkObjectId}.");
            return;
        }

        FolderController folder = folderNetObj.GetComponent<FolderController>();
        if (folder == null)
        {
            Debug.LogError("NotifyPendingVerdictHandoffServerRpc: NetworkObject does not have a FolderController.");
            return;
        }

        HandOffPoint.SetPendingVerdictFolder(folder);
    }

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item)
    {
        if (IsStampItem(item)) return Loc.N("Stamp");
        return Loc.N("Add to folder");
    }

    /// <summary>Stamping is the stamp's tool function (LMB / RT); adding a document is a world interaction (E).</summary>
    public override HeldItemTargetKey GetItemTargetKey(PlayerInteractionController player, PickableObject item)
        => IsStampItem(item) ? HeldItemTargetKey.UseItem : HeldItemTargetKey.Interact;

    private static bool IsStampItem(PickableObject item)
    {
        string itemName = item != null && item.ItemData != null ? item.ItemData.name : null;
        return itemName != null && itemName.StartsWith("Stamp_");
    }

    public override void InteractWithItem(PlayerInteractionController playerInteractionController, PickableObject heldItem)
    {
        // Block all item interactions while the folder is being held by any player.
        // The holding player's client disables colliders optimistically in PickUpObject,
        // and _holdingClientId propagates the same state to every other client via
        // OnHoldingClientChanged → SetInteractable. This guard is a belt-and-suspenders
        // check that also catches edge cases where the collider state arrives late.
        Debug.Log($"[FolderController] InteractWithItem on client {NetworkManager.Singleton.LocalClientId}: held={heldItem?.ItemData?.name ?? "NULL"}, IsHeld={IsHeld}");
        if (IsHeld) return;

        base.InteractWithItem(playerInteractionController, heldItem);
        ulong clientId = playerInteractionController.NetworkObjectId;

        if (isStamped.Value == false)
        {
            if (heldItem.ItemData.name == "Stamp_Green" ||  heldItem.ItemData.name == "Stamp_Red" || heldItem.ItemData.name == "Stamp_Yellow")
            {
                if (!IsFaceUp())
                {
                    // Folder landed upside-down (e.g. after being thrown) — can't stamp its underside.
                    Debug.Log("[FolderController] Stamp blocked: folder is not facing upward.");
                    UIController.Instance?.ShowShopNotification("<color=red>" + Loc.T("Folder must be face-up to stamp!") + "</color>");
                    return;
                }

                // An open folder no longer blocks stamping: the server closes it in the same
                // request (see StartUseStampServerRpc), so the cover swings shut while the stamp
                // sequence plays instead of needing a second press. (WaitAndOpen only runs while
                // the folder is held, which is rejected above, so there is no pending open to cancel.)
                isOpeningOrClosing = false;

                Debug.Log("Interact with item");
                var inkStamp = heldItem.ItemData.PickUpPrefab.GetComponent<InkStampPickup>();
                StartUseStampServerRpc(clientId, inkStamp.StampType);
            }
        }
        else if (IsStampItem(heldItem))
        {
            // Folder already carries a verdict — tell the player instead of silently doing nothing.
            Debug.Log("[FolderController] Stamp blocked: folder already stamped.");
            UIController.Instance?.ShowErrorNotification(AlreadyStampedMessage);
        }

        if (heldItem.ItemData.name is "ID card" or "Application" or "Behavior Exam Page" or "Mutation Exam Page" or "Documentation Exam Page" or "Supernatural Exam Page" or "Biological Exam Page" or "Vitals Exam Page" or "Internal Exam Page")
        {
            AddDocument(heldItem, playerInteractionController.pickupController, true);
        }
        else if (heldItem.GetComponent<FolderProofDocument>() != null)
        {
            // Evidence items are detected by component rather than name so any proof document
            // prefab can be added without updating this whitelist.
            AddDocument(heldItem, playerInteractionController.pickupController, true);
        }

        if (heldItem.ItemData.name is "Documentation Exam Notebook" or "Supernatural Exam Notebook" or "Behavior Exam Notebook" or "Mutation Exam Notebook" or "Biological Exam Notebook" or "Vitals Exam Notebook" or "Internal Exam Notebook")
        {
            Debug.Log($"[FolderController] Notebook interaction on client {NetworkManager.Singleton.LocalClientId}: held={heldItem.ItemData.name}, hasPage={HasNotebookPage(heldItem.ItemData.name)}");
            if (HasNotebookPage(heldItem.ItemData.name) == false)
            {
                AddNotebookPaper(heldItem.ItemData.name, playerInteractionController.pickupController);
            }
            else
            {
                // This notebook's page is already filed — tell the player instead of silently doing nothing.
                UIController.Instance?.ShowShopNotification("<color=red>" + Loc.T("File already added") + "</color>");
            }
        }
    }

    /// <summary>
    /// True when the folder's cover normal is pointing generally upward, i.e. the folder is
    /// resting right-side-up rather than upside-down. Used to block stamping a folder that
    /// landed on its back after being thrown/dropped.
    /// Note: the folder's cover normal is the -transform.up direction (the mesh's local "up"
    /// axis is inverted relative to the visible cover face), so we dot against -transform.up.
    /// </summary>
    private bool IsFaceUp() => Vector3.Dot(-transform.up, Vector3.up) > 0f;

    bool HasNotebookPage(string itemName)
    {
        // Map notebook name → corresponding page item-data name.
        string pageName = itemName switch
        {
            "Mutation Exam Notebook"       => "Mutation Exam Page",
            "Behavior Exam Notebook"       => "Behavior Exam Page",
            "Supernatural Exam Notebook"    => "Supernatural Exam Page",
            "Documentation Exam Notebook"  => "Documentation Exam Page",
            "Biological Exam Notebook"     => "Biological Exam Page",
            "Vitals Exam Notebook"         => "Vitals Exam Page",
            "Internal Exam Notebook"       => "Internal Exam Page",
            _                              => null,
        };

        if (pageName == null) return false;
        return IsExamPageTypeInQueue(pageName);
    }

    /// <summary>
    /// Returns true if a page with the given item-data name is already present in the queue.
    /// On the server, reads the authoritative C# array. On clients, reads the synced
    /// NetworkVariables so the check works correctly everywhere.
    /// </summary>
    private bool IsExamPageTypeInQueue(string pageName)
    {
        if (IsServer)
        {
            foreach (ExamPage page in _examPageQueue)
            {
                if (page != null && page.ItemData.name == pageName) return true;
            }
            return false;
        }

        if (_queueSlots == null) return false;
        Unity.Collections.FixedString64Bytes key = pageName;
        foreach (var slot in _queueSlots)
        {
            if (slot.Value == key) return true;
        }
        return false;
    }

    /// <summary>
    /// Returns the index (0–5) of the first free queue slot, or -1 if all slots are full.
    /// On the server, reads the authoritative C# array. On clients, reads the synced
    /// NetworkVariables.
    /// </summary>
    private int GetFreeQueueSlotIndex()
    {
        if (IsServer)
        {
            for (int i = 0; i < _examPageQueue.Length; i++)
            {
                if (_examPageQueue[i] == null) return i;
            }
            return -1;
        }

        if (_queueSlots == null) return -1;
        for (int i = 0; i < _queueSlots.Length; i++)
        {
            if (_queueSlots[i].Value.IsEmpty) return i;
        }
        return -1;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void StartUseStampServerRpc(ulong interactingPlayerId, StampContainer.StampType stampType, RpcParams rpcParams = default)
    {
        Debug.Log($"[FolderController] StartUseStampServerRpc: isStamping={isStamping} isOpen={isOpen.Value} NetworkObjectId={NetworkObjectId}");
        if (isStamping) { Debug.LogWarning("[FolderController] Stamp blocked: already stamping."); return; }

        // Authoritative re-check: a client with stale isStamped state (e.g. two players stamping
        // at once) must not re-stamp the folder or consume ink.
        if (isStamped.Value)
        {
            Debug.LogWarning("[FolderController] Stamp blocked: folder already stamped (authoritative check).");
            AlreadyStampedClientRpc(new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
            });
            return;
        }

        if (!IsFaceUp()) { Debug.LogWarning("[FolderController] Stamp blocked: folder is not facing upward (authoritative check)."); return; }

        if (stampType == StampContainer.StampType.Quarantine && IsQuarantineFull())
        {
            Debug.LogWarning("[FolderController] Quarantine stamp blocked: quarantine slots are full.");
            QuarantineFullClientRpc(new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
            });
            return;
        }

        // Consume one ink use for limited stamp types; block and notify the requesting client if none remain.
        if (StampInkManager.Instance != null && !StampInkManager.Instance.ConsumeInk(stampType))
        {
            Debug.LogWarning($"[FolderController] Stamp blocked: no ink remaining for {stampType}.");
            NotEnoughInkClientRpc(new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
            });
            return;
        }

        isStamping = true;

        // Stamping an open folder closes it as part of the same sequence (only once every check
        // above has passed, so a rejected stamp leaves the folder open). OnIsOpenChanged runs the
        // close animation and disables filed-document colliders on every client while the stamp
        // arm comes down, so the stamp lands on the closed cover.
        if (isOpen.Value)
            isOpen.Value = false;

        isStamped.Value = true;
        Debug.Log($"[FolderController] isStamped set to true on server. NetworkObjectId={NetworkObjectId}");

        StartUseStampClientRpc(interactingPlayerId, stampType);
    }

    /// <summary>
    /// Server-authoritative rejection of pickup attempts while this folder is mid-stamp.
    /// The folder is never marked "held" during the stamp sequence (it sits on the desk while
    /// the player holds the stamp item — see <see cref="InteractWithItem"/>), so the usual
    /// holder-based grab guard in <see cref="PickableObject.RequestOwnershipServerRpc"/> never
    /// engages here. The client-side collider disable in <see cref="StartUseStampClientRpc"/>
    /// only takes effect after the ClientRpc round-trip, leaving a window where another
    /// client's optimistic pickup can reach the server first. Checking the server-only
    /// <see cref="isStamping"/> flag here closes that window authoritatively.
    /// </summary>
    protected override bool CanBeGrabbedByServer(ulong requestingClientId)
    {
        return !isStamping;
    }

    private bool IsQuarantineFull()
    {
        int currentDay = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : -1;
        return SuspectRunRecords.Instance != null
               && !SuspectRunRecords.Instance.HasQuarantineSlot(currentDay);
    }

    [ClientRpc]
    private void QuarantineFullClientRpc(ClientRpcParams clientRpcParams = default)
    {
        UIController.Instance?.ShowShopNotification("<color=red>" + Loc.T("5/5 quarantine slots full!") + "</color>");
    }

    [ClientRpc]
    private void AlreadyStampedClientRpc(ClientRpcParams clientRpcParams = default)
    {
        UIController.Instance?.ShowErrorNotification(AlreadyStampedMessage);
    }

    [ClientRpc]
    private void NotEnoughInkClientRpc(ClientRpcParams clientRpcParams = default)
    {
        UIController.Instance?.ShowShopNotification("<color=red>" + Loc.T("NOT ENOUGH INK") + "</color>");
    }

    [ClientRpc]
    private void StartUseStampClientRpc(ulong interactingPlayerId, StampContainer.StampType stampType)
    {
        // Find the player instance that initiated the stamp
        NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(interactingPlayerId, out var playerObj);
        if (playerObj == null)
        {
            // No sequence will run to clear the server's latch — don't leave the folder
            // permanently "mid-stamp" (that would block pickup and hand-off forever).
            if (IsServer) isStamping = false;
            return;
        }

        // Lock the folder against pickup on every client for the duration of the sequence.
        SetInteractable(false);

        playerPickupController = playerObj.GetComponent<PlayerPickupController>();
        _stampSequenceActive = true;
        StartCoroutine(UseStampSequence(stampType));
    }

    /// <summary>Writes the stamp type on the server, then broadcasts the visual to all clients.</summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void PlaceStampServerRpc(StampContainer.StampType stampType)
    {
        _syncedStampType.Value = stampType;
        PlaceStampClientRpc(stampType);
    }

    /// <summary>Applies the stamp visual on every client, including the one that triggered the stamp.</summary>
    [ClientRpc]
    private void PlaceStampClientRpc(StampContainer.StampType stampType)
    {
        stampContainer.PlaceStamp(stampType);
    }

    public override void OnEquipped(PlayerPickupController player)
    {
        base.OnEquipped(player);
        OnFolderEquipped?.Invoke(this);

        // Notify the server so server-side tutorial coroutines that wait on OnFolderEquipped
        // receive the event even when a non-host client picks up the folder.
        NotifyFolderEquippedServerRpc();

        if (isOpen.Value)
        {
            player.PlayerAnimationController.SetAnimBool("HoldingFolderOpen", true);
            // Documents lock the instant the folder becomes held — handled by
            // OnHeldStateChanged once the networked holder state actually updates,
            // not here (see OnHeldStateChanged / ApplyDocumentInteractability).
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void NotifyFolderEquippedServerRpc()
    {
        // On the host/server the local OnFolderEquipped already fired in OnEquipped.
        // Only re-fire for a dedicated server (IsHost is false) or when the picking
        // client is not the host.
        if (!IsHost)
            OnFolderEquipped?.Invoke(this);
    }

    /// <summary>
    /// Called by the client that added an ID card or Application so the server:
    ///   1. Fires OnDocumentAdded for server-side tutorial coroutines.
    ///   2. Broadcasts the document association to every other client via ClientRpc so
    ///      they resolve their local idCard/application references and make the document
    ///      interactable when the folder is open.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SyncDocumentAddedServerRpc(NetworkObjectReference documentRef, string itemName, RpcParams rpcParams = default)
    {
        // Resolve the document on the server so we can fix its interactable state.
        // The document was previously locked via SetInteractableNetworked(false) before it was
        // filed — _networkInteractableOverride is 0 on every client. We must clear that override
        // so OnIsOpenChanged (which now uses SetInteractableNetworked) drives the state correctly.
        // Using UnlockInteractableNetworked resets to -1 so normal holder/open-state logic applies.
        if (documentRef.TryGet(out NetworkObject netObj))
        {
            PickableObject doc = netObj.GetComponent<PickableObject>();
            if (doc != null)
            {
                // Clear the tutorial override — the direct RefreshFolderState call below sets
                // the correct collider/interactable state immediately, on the server, right now.
                doc.SetInteractableNetworked(isOpen.Value && !IsHeld);
                (doc as FolderItem)?.RefreshFolderState();

                // Only fire OnDocumentAdded for non-host filers — the host already fired it
                // locally in AddDocument, so re-firing here would double-count in the tutorial.
                bool senderIsHost = rpcParams.Receive.SenderClientId == 0ul;
                if (!senderIsHost)
                    OnDocumentAdded?.Invoke(doc);
            }
        }

        // Broadcast to all clients except the sender so they resolve the reference locally.
        ClientRpcParams clientParams = new ClientRpcParams
        {
            Send = new ClientRpcSendParams
            {
                TargetClientIds = GetAllClientsExcept(rpcParams.Receive.SenderClientId)
            }
        };
        SyncDocumentAddedClientRpc(documentRef, itemName, clientParams);
    }

    /// <summary>
    /// Received on every client except the one that originally filed the document.
    /// Resolves the local reference and registers the folder association, then refreshes this
    /// document's own collider/interactable state directly and immediately via
    /// FolderItem.RefreshFolderState — the single source of truth, safe to call on any client.
    /// </summary>
    [ClientRpc]
    private void SyncDocumentAddedClientRpc(NetworkObjectReference documentRef, string itemName, ClientRpcParams clientParams = default)
    {
        if (!documentRef.TryGet(out NetworkObject netObj)) return;
        PickableObject doc = netObj.GetComponent<PickableObject>();
        if (doc == null) return;

        if (itemName == "ID card")
        {
            if (idCard != null) return;
            idCard = doc.GetComponent<IDCard>();
            if (idCard != null)
            {
                idCard.insideThisFolder = this;
                documents.Add(idCard);
                idCard.RefreshFolderState();
            }
            OnDocumentAdded?.Invoke(doc);
        }
        else if (itemName == "Application")
        {
            if (application != null) return;
            application = doc.GetComponent<ApplicationLetter>();
            if (application != null)
            {
                application.insideThisFolder = this;
                documents.Add(application);
                application.RefreshFolderState();
            }
            OnDocumentAdded?.Invoke(doc);
        }
    }

    /// <summary>Returns all currently connected client IDs except the one specified.</summary>
    private System.Collections.Generic.List<ulong> GetAllClientsExcept(ulong excludedClientId)
    {
        var ids = new System.Collections.Generic.List<ulong>();
        foreach (ulong id in NetworkManager.Singleton.ConnectedClientsIds)
        {
            if (id != excludedClientId)
                ids.Add(id);
        }
        return ids;
    }
    public override void OnUnequip(PlayerPickupController player)
    {
        base.OnUnequip(player);
        player.PlayerAnimationController.SetAnimBool("HoldingFolderOpen", false);
    }

    IEnumerator UseStampSequence(StampContainer.StampType stampType)
    {
        // Clear the hover outline through the Interactable API (respects any HighlightHold claims)
        // rather than writing HighlightEffect.highlighted directly.
        Highlight(false);

        // Force the Rigidbody kinematic before the stamp animation begins. If the folder was
        // thrown and came to rest on top of something (desk, another object) without ever being
        // picked back up, its Rigidbody is still non-kinematic (see PickableObject.ThrowServerRpc)
        // and remains subject to physics. Leaving it non-kinematic during the stamp sequence can
        // let it clip through the surface it's resting on once the animation perturbs it. Placed/
        // resting objects are always kinematic elsewhere in PickableObject, so this just applies
        // the same invariant here.
        if (_rb != null) _rb.isKinematic = true;

        // Capture into a local so that any subsequent write to the instance field
        // (e.g. from OnEquipped on another interaction) cannot corrupt this coroutine
        // across its yield points.
        PlayerPickupController ppc = playerPickupController;

        // Only the stamping player's local client locks controls and activates the cinematic camera.
        bool isStampingLocalPlayer = ppc.IsLocalPlayer;
        _stampSeqPpc = ppc;
        _stampSeqIsLocalPlayer = isStampingLocalPlayer;
        if (isStampingLocalPlayer) PlayerInstance.Instance.CanControl = false;

        if (isStampingLocalPlayer)
        {
            cinemachineVirtualCamera.SetActive(true);
        }

        ppc.PlayerAnimationController.SetAnimBoolLocal("HoldingStamp", true);

        // Detach the external IK target so LateUpdate stops overriding the rig target
        // for the duration of the sequence, then restore it when the sequence completes.
        // We then drive rightArmRigIKTarget (the fixed rig constraint target) directly via DOTween.
        Transform savedRightArmIKTarget = ppc.PlayerAnimationController.RightArmIKTarget;
        _stampSeqSavedRightArmIKTarget = savedRightArmIKTarget;
        ppc.PlayerAnimationController.RightArmIKTarget = null;
        // Tell the proxy passthrough in Update not to overwrite the rig target while the
        // stamp sequence owns it directly via DOTween.
        ppc.PlayerAnimationController.DriveRightArmRigTargetDirectly = true;

        Transform savedCamRightArmRigIKTarget = null;
        if (isStampingLocalPlayer)
        {
            savedCamRightArmRigIKTarget = ppc.PlayerAnimationController.CamRightArmRigIKTarget;
            ppc.PlayerAnimationController.CamRightArmRigIKTarget = null;
        }
        _stampSeqSavedCamRightArmRigIKTarget = savedCamRightArmRigIKTarget;

        yield return new WaitForSeconds(.25f);

        // Drive a full forward lean on all clients for the duration of the stamp so the
        // character visibly hunches toward the folder from a third-person perspective.
        // LockBodyLeanFactor prevents PlayerMovementController from overriding the scripted
        // lean each frame. The lean still applies to bones so the body tilts forward and
        // ApplyLocalBodyLean + SolveTwoBoneIK bend the arm naturally from the closer shoulder.
        if (isStampingLocalPlayer)
        {
            ppc.PlayerAnimationController.SetBodyLeanDirect(1f, 1f);
            ppc.PlayerAnimationController.LockBodyLeanFactor = true;
        }

        ppc.GetComponent<PlayerMovementController>().LookAtTarget(transform);

        // Resolve body-arm targets, falling back to the camera-arm targets when unassigned.
        Transform bodyUp   = stampUpTarget;
        Transform bodyDown = stampDownTarget;

        // Diagnostic: log the IK target state on every client so we can verify what's null.
        Debug.Log($"[FolderController] UseStampSequence — client={NetworkManager.Singleton.LocalClientId} " +
                  $"isStampingLocalPlayer={isStampingLocalPlayer} " +
                  $"ppc={ppc?.name ?? "NULL"} " +
                  $"RightArmRigIKTarget={ppc?.PlayerAnimationController?.RightArmRigIKTarget?.name ?? "NULL"} " +
                  $"bodyUp={bodyUp?.name ?? "NULL"} bodyDown={bodyDown?.name ?? "NULL"}");

        // Drive the fixed rig constraint target directly (external passthrough is null'd above).
        // This works on all clients because the coroutine is started via ClientRpc.
        if (ppc.PlayerAnimationController.RightArmRigIKTarget != null)
        {
            ppc.PlayerAnimationController.RightArmRigIKTarget.position = bodyDown.position;
            ppc.PlayerAnimationController.RightArmRigIKTarget.DORotate(
                bodyUp.rotation.eulerAngles, .25f);
            ppc.PlayerAnimationController.RightArmRigIKTarget.DOMove(bodyUp.position, .5f);
        }
        else
        {
            Debug.LogError("[FolderController] RightArmRigIKTarget is null on this client — body arm IK will not drive during stamp.");
        }

        // Drive the camera-arm IK target only on the stamping player's local client.
        if (isStampingLocalPlayer)
        {
            ppc.PlayerAnimationController.CamRightArmIKTarget.position = stampDownTarget.position;
            ppc.PlayerAnimationController.CamRightArmIKTarget.DORotate(
                stampUpTarget.rotation.eulerAngles, .25f);
            ppc.PlayerAnimationController.CamRightArmIKTarget.DOMove(stampUpTarget.position, .5f);

            ppc.PlayerMovementController.CameraTransform.DOMove(cameraRigPos.transform.position, .25f);
            ppc.PlayerMovementController.CameraTransform.DORotate(cameraRigPos.transform.rotation.eulerAngles, .25f);
        }

        ppc.PlayerAnimationController.TurnRightArmRigOnAndOff(.5f, .5f);
        yield return new WaitForSeconds(.5f);

        ppc.PlayerAnimationController.RightArmRigIKTarget?.DORotate(
            bodyDown.rotation.eulerAngles, .25f);
        ppc.PlayerAnimationController.RightArmRigIKTarget?.DOMove(bodyDown.position, .25f);

        if (isStampingLocalPlayer)
        {
            ppc.PlayerAnimationController.CamRightArmIKTarget?.DORotate(
                stampDownTarget.rotation.eulerAngles, .25f);
            ppc.PlayerAnimationController.CamRightArmIKTarget?.DOMove(stampDownTarget.position, .25f);
        }

        // Runs on every client (ClientRpc) — must be positional, not the 2D SFX source.
        SFXController.Instance.PlayAtPosition(stampSound, transform.position, maxDistance: 10f);

        // Only the stamping player sends the ServerRpc — avoids duplicate calls from every client.
        if (isStampingLocalPlayer)
        {
            yield return new WaitForSeconds(.25f);
            PlaceStampServerRpc(stampType);
        }

        yield return new WaitForSeconds(.2f);

        // Cinemachine impulses are world-space and heard by whichever camera is live on this
        // machine, so generating on every client (this coroutine runs via ClientRpc) shook
        // nearby teammates. Only the stamping player's own camera should feel it.
        if (isStampingLocalPlayer)
            _impulseSource.GenerateImpulse();
        yield return new WaitForSeconds(.25f);

        ppc.PlayerAnimationController.RightArmRigIKTarget?.DORotate(
            bodyUp.rotation.eulerAngles, .25f);
        ppc.PlayerAnimationController.RightArmRigIKTarget?.DOMove(bodyUp.position, .25f);

        if (isStampingLocalPlayer)
        {
            ppc.PlayerAnimationController.CamRightArmIKTarget?.DORotate(
                stampUpTarget.rotation.eulerAngles, .25f);
            ppc.PlayerAnimationController.CamRightArmIKTarget?.DOMove(stampUpTarget.position, .25f);
        }

        yield return new WaitForSeconds(.5f);

        FinishStampSequence(interrupted: false);

        // Do NOT force the outline back on here. This sequence runs on every client (ClientRpc),
        // and on observers nothing is hovering the folder, so a forced `highlighted = true` stuck
        // on until they happened to aim at it and away. Hover re-highlights the folder on the next
        // frame for whoever is actually looking at it; persistent holds are owned by their callers.

        // Restore interactability now that the sequence is done.
        // Skip if the folder was picked up mid-sequence — _holdingClientId already
        // controls the collider state in that case and must not be overridden here.
        if (!IsHeld)
            SetInteractable(true);

        onStampedComplete?.Invoke();
        Debug.Log($"[FolderController] UseStampSequence complete — isStamped NetworkVariable will fire OnAnyFolderStamped on all clients. NetworkObjectId={NetworkObjectId}");
        // OnAnyFolderStamped is now fired via isStamped.OnValueChanged on all clients.

        // If the folder was stamped while already sitting at the window hand-off point, its
        // earlier placement was rejected as unstamped and nothing re-checks it — the player had
        // to pick it up and set it down again. Only the stamping player's client does this so
        // DeliverVerdict is issued exactly once.
        if (isStampingLocalPlayer)
        {
            // isStamped is server-written; on a laggy non-host client it may not have
            // replicated yet by the end of the sequence.
            float timeout = Time.time + 3f;
            while (!isStamped.Value && Time.time < timeout)
                yield return null;

            HandOffPoint.TryHandOffRestingFolder(this);
        }
    }

    /// <summary>
    /// Undoes everything <see cref="UseStampSequence"/> changed on the stamping player: IK
    /// targets, the HoldingStamp pose, the lean lock, the cinematic camera and — most
    /// importantly — <see cref="PlayerInstance.CanControl"/>. Runs at the normal end of the
    /// sequence, and from <see cref="OnDisable"/> if the folder is despawned/deactivated
    /// mid-stamp (which kills the coroutine). Idempotent via <see cref="_stampSequenceActive"/>.
    /// </summary>
    private void FinishStampSequence(bool interrupted)
    {
        if (!_stampSequenceActive) return;
        _stampSequenceActive = false;
        isStamping = false;

        PlayerPickupController ppc = _stampSeqPpc;
        bool isLocal = _stampSeqIsLocalPlayer;
        _stampSeqPpc = null;

        if (ppc != null && ppc.PlayerAnimationController != null)
        {
            // Restore the external IK target so the pickup system resumes driving the rig target,
            // and release the direct-drive lock so the proxy passthrough resumes.
            ppc.PlayerAnimationController.RightArmIKTarget = _stampSeqSavedRightArmIKTarget;
            ppc.PlayerAnimationController.DriveRightArmRigTargetDirectly = false;

            if (isLocal)
                ppc.PlayerAnimationController.CamRightArmRigIKTarget = _stampSeqSavedCamRightArmRigIKTarget;

            ppc.PlayerAnimationController.SetAnimBoolLocal("HoldingStamp", false);

            if (isLocal)
            {
                // Release the lean lock so the camera-offset-driven lean takes over.
                ppc.PlayerAnimationController.LockBodyLeanFactor = false;
            }
        }

        _stampSeqSavedRightArmIKTarget = null;
        _stampSeqSavedCamRightArmRigIKTarget = null;

        if (!isLocal) return;

        if (ppc != null && ppc.PlayerMovementController != null)
        {
            // An interrupted sequence may still have the camera tweening toward cameraRigPos.
            if (interrupted) ppc.PlayerMovementController.CameraTransform.DOKill();

            // Snap the player's camera to its normal first-person look pose while the folder vcam
            // still owns the view (hidden). The Cinemachine blend then goes straight from the
            // folder shot to the head, instead of tweening the player camera back from the rig
            // pos through the leaning body (which clipped and fought mouse look for ~0.5s).
            ppc.PlayerMovementController.SnapCameraToLookPose();
        }

        // The vcam is a child of this folder: when interrupted by deactivation/destruction it is
        // going away with us, and toggling it during that would error.
        if (!interrupted && cinemachineVirtualCamera != null)
            cinemachineVirtualCamera.SetActive(false);

        if (PlayerInstance.Instance != null)
            PlayerInstance.Instance.CanControl = true;
    }

    /// <summary>LMB toggles the folder open or closed.</summary>
    public override string GetHeldUseVerb() => isOpen.Value ? Loc.N("Close") : Loc.N("Open");

    public override void OnStartUse()
    {
        if (isOpeningOrClosing == false && isOpen.Value == false)
        {
            playerPickupController.PlayerAnimationController.SetAnimBool("HoldingFolderOpen", true);
            StopAllCoroutines();
            StartCoroutine(WaitAndOpen());
        }
        else
        {
            playerPickupController.PlayerAnimationController.SetAnimBool("HoldingFolderOpen", false);
            StopAllCoroutines();
            SetOpenServerRpc(false);
            isOpeningOrClosing = false;
        }
    }

    /// <summary>Routes open/close state changes through the server so the NetworkVariable write is always authoritative.</summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetOpenServerRpc(bool open)
    {
        isOpen.Value = open;
    }

    /// <summary>True during the short delay between an open request and the networked open.</summary>
    public bool IsOpeningOrClosing => isOpeningOrClosing;

    /// <summary>
    /// Opens the held folder exactly like LMB does (same "HoldingFolderOpen" pose and delay),
    /// but never closes it. Used by the held-item zoom to open a closed folder before zooming.
    /// Returns true if an open was started or is already in progress.
    /// </summary>
    public bool RequestOpen()
    {
        if (isOpen.Value) return false;
        if (isOpeningOrClosing) return true;
        if (playerPickupController == null) return false;

        playerPickupController.PlayerAnimationController.SetAnimBool("HoldingFolderOpen", true);
        StopAllCoroutines();
        StartCoroutine(WaitAndOpen());
        return true;
    }

    IEnumerator WaitAndOpen()
    {
        isOpeningOrClosing = true;
        yield return new WaitForSeconds(.1f);
        SetOpenServerRpc(true);
        isOpeningOrClosing = false;
    }

    /// <summary>
    /// Returns the slot Transform for the given item name.
    /// For exam pages this is the next free slot in the FIFO queue; for ID card and
    /// Application it returns their dedicated slots.
    /// Returns null if the item type is unknown or all exam slots are full.
    /// </summary>
    public Transform GetSlotForPage(string itemName)
    {
        if (itemName == "ID card")        return idCardSlot;
        if (itemName == "Application")    return applicationSlot;

        // For any exam page, find the current slot this type already occupies (used
        // when resolving an existing placement from the server side after AddDocument),
        // or fall back to the next free slot when called from RequestAddToFolderServerRpc.
        if (_queueSlots != null)
        {
            Unity.Collections.FixedString64Bytes key = itemName;
            for (int i = 0; i < _queueSlots.Length; i++)
            {
                if (_queueSlots[i].Value == key)
                    return (i < examPageSlots.Length) ? examPageSlots[i] : null;
            }

            // Not yet in queue — return the next free slot (used during AddDocument flow).
            int free = GetFreeQueueSlotIndex();
            return (free >= 0 && free < examPageSlots.Length) ? examPageSlots[free] : null;
        }

        return null;
    }

    /// <summary>
    /// Registers a page into a slot using the same network-safe path that DropObject uses:
    /// PlaceInSlotServerRpc disables NT everywhere and broadcasts PlaceInSlotClientRpc so all
    /// clients register the document in FolderController.LateUpdate.
    /// </summary>
    private void PlacePageInSlotNetworked(PickableObject page, Transform slot)
    {
        NetworkObject slotOwner = slot.GetComponentInParent<NetworkObject>();
        if (slotOwner == null)
        {
            // Fallback: local constraint only (should never happen in practice).
            Debug.LogError($"[FolderController] PlacePageInSlotNetworked: no NetworkObject parent found for slot '{slot.name}' — falling back to local constraint.");
            page.SetParent(slot);
            return;
        }

        Debug.Log($"[FolderController] PlacePageInSlotNetworked: server prep for {page.name} → slot={slot.name} slotOwner={slotOwner.name} IsSpawned={page.NetworkObject?.IsSpawned}");

        // Server-side prep: release the constraint, hand ownership back to server, and stop NGO
        // from replicating parent changes. ExamNotebook.NotifyPagePlacedInFolderClientRpc (sent by
        // RequestAddToFolderServerRpc after AddDocument) handles all client-side detach and slot
        // registration via the notebook's NetworkObject, which reliably reaches all clients.
        page.RemoveParent();
        page.NetworkObject.RemoveOwnership();
        page.NetworkObject.AutoObjectParentSync = false;

        RegisterDocumentServerRpc(new NetworkObjectReference(page.NetworkObject));
    }

    /// <summary>
    /// True when nothing is filed in any of this folder's slots (ID card, Application, exam
    /// pages, evidence). Safe on any client: filed documents track their slot via an enabled
    /// <see cref="SocketFollow"/> on every peer, unlike the server-only queue/despawn lists.
    /// </summary>
    public bool IsEmpty()
    {
        var slots = new HashSet<Transform>();
        if (idCardSlot != null) slots.Add(idCardSlot);
        if (applicationSlot != null) slots.Add(applicationSlot);
        foreach (Transform slot in examPageSlots)
            if (slot != null) slots.Add(slot);
        foreach (Transform slot in _evidenceSlots)
        {
            if (slot == null) continue;
            if (slot.childCount > 0) return false;
            slots.Add(slot);
        }

        // Include inactive: a stowed folder deactivates its filed documents (SetDocumentsActive).
        foreach (SocketFollow follow in FindObjectsByType<SocketFollow>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (follow.enabled && follow.Target != null && slots.Contains(follow.Target))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Returns every <see cref="ExamPage"/> currently filed into one of this folder's
    /// <see cref="examPageSlots"/>, resolved client-side by matching each live page's
    /// <see cref="SocketFollow"/> target against this folder's slot transforms. Safe to call
    /// on any client — unlike <c>_examPageQueue</c>, which is only ever populated on the server.
    /// Used by <see cref="FolderScoreTab"/> to total the anomaly score of checked checklist items.
    /// </summary>
    public List<ExamPage> GetFiledExamPages()
    {
        var result = new List<ExamPage>();
        ExamPage[] allPages = FindObjectsByType<ExamPage>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);

        foreach (Transform slot in examPageSlots)
        {
            if (slot == null) continue;

            foreach (ExamPage page in allPages)
            {
                SocketFollow follow = page.GetComponent<SocketFollow>();
                if (follow != null && follow.Target == slot)
                {
                    result.Add(page);
                    break;
                }
            }
        }

        return result;
    }

    // Mirrors PlayerPickupController.GetRelativePath so we can build slot paths from here.
    // Public so ExamNotebook.RequestAddToFolderServerRpc can compute the slot path when
    // broadcasting NotifyPagePlacedInFolderClientRpc.
    public static string GetRelativePath(Transform root, Transform target)
    {
        if (target == root) return string.Empty;
        System.Collections.Generic.List<string> parts = new System.Collections.Generic.List<string>();
        Transform current = target;
        while (current != null && current != root)
        {
            parts.Insert(0, current.name);
            current = current.parent;
        }
        return string.Join("/", parts);
    }

    public void AddDocument(PickableObject pickableObject, PlayerPickupController player, bool dropObject)
    {
        string itemName = pickableObject.ItemData.name;
        Debug.Log("Try add document");

        if (itemName == "ID card")
        {
            if (idCard != null) return;
            player.DropObject(idCardSlot);
            idCard = pickableObject.GetComponent<IDCard>();
            idCard.AddToFolder(this);
            OnDocumentAdded?.Invoke(pickableObject);
            // Sync the association to all other clients and notify the server for tutorial coroutines.
            SyncDocumentAddedServerRpc(new NetworkObjectReference(pickableObject.NetworkObject), itemName);
            return;
        }

        if (itemName == "Application")
        {
            if (application != null) return;
            player.DropObject(applicationSlot);
            application = pickableObject.GetComponent<ApplicationLetter>();
            application.AddToFolder(this);
            OnDocumentAdded?.Invoke(pickableObject);
            // Sync the association to all other clients and notify the server for tutorial coroutines.
            SyncDocumentAddedServerRpc(new NetworkObjectReference(pickableObject.NetworkObject), itemName);
            return;
        }

        // --- Evidence documents: any PickableObject with a FolderProofDocument component ---
        FolderProofDocument proofDoc = pickableObject.GetComponent<FolderProofDocument>();
        if (proofDoc != null)
        {
            AddEvidenceDocument(pickableObject, proofDoc, player);
            return;
        }

        // --- Exam pages: queue logic ---
        bool isExamPage = itemName is
            "Behavior Exam Page" or "Mutation Exam Page" or "Supernatural Exam Page" or
            "Documentation Exam Page" or "Biological Exam Page" or "Vitals Exam Page" or "Internal Exam Page";

        if (!isExamPage) return;

        // One page per type.
        if (IsExamPageTypeInQueue(itemName)) return;

        int slotIndex = GetFreeQueueSlotIndex();
        if (slotIndex < 0)
        {
            Debug.LogWarning($"[FolderController] AddDocument: all {examPageSlots.Length} exam slots are full — cannot add {itemName}.");
            return;
        }

        Transform targetSlot = examPageSlots[slotIndex];
        ExamPage examPage = pickableObject.GetComponent<ExamPage>();

        // Set the local folder association BEFORE any RPC that can trigger
        // SetInteractableNetworked, mirroring the ID card / Application order in this same
        // method (see the "ID card" and "Application" branches above, which call
        // AddToFolder before their sync RPC). ExamPage.SetInteractable only converts this
        // page's collider into a trigger when insideThisFolder is already non-null — if the
        // server resolves SetInteractableNetworked before this local field is set, the
        // ExamPage override's early-out leaves the base class's full collider disable in
        // place permanently, i.e. the page's collider gets disabled instead of turned into
        // a trigger.
        examPage.AddToFolder(this);

        if (dropObject)
        {
            // Direct-drop path: called on the local client from InteractWithItem.
            // targetSlot here is only a same-frame best guess for the optimistic local drop —
            // on a non-host client, GetFreeQueueSlotIndex() above read the (possibly stale)
            // synced NetworkVariables, so it can pick the same slot as a page that was just
            // added moments earlier but hasn't replicated back yet. The slot selection and
            // NetworkVariable write must therefore be re-resolved authoritatively on the
            // server (see RegisterExamPageInQueueServerRpc), which also corrects every
            // client's visual placement via SnapExamPageToSlotClientRpc if the guess was wrong.
            RegisterExamPageInQueueServerRpc(new NetworkObjectReference(pickableObject.NetworkObject));
            player.DropObject(targetSlot);
        }
        else
        {
            // Notebook path: always called on the server from RequestAddToFolderServerRpc.
            _examPageQueue[slotIndex] = examPage;
            _queueSlots[slotIndex].Value = itemName;
            PlacePageInSlotNetworked(examPage, targetSlot);
        }
    }

    /// <summary>
    /// Places a FolderProofDocument item in the next free evidence slot, snapping it
    /// visually to the folder and registering it server-side for scoring.
    /// </summary>
    private void AddEvidenceDocument(PickableObject pickableObject, FolderProofDocument proofDoc, PlayerPickupController player)
    {
        // Find a free evidence slot.
        int freeSlot = -1;
        for (int i = 0; i < _evidenceSlots.Length; i++)
        {
            if (_evidenceSlots[i] != null && _evidenceSlots[i].childCount == 0)
            {
                freeSlot = i;
                break;
            }
        }

        if (freeSlot < 0)
        {
            Debug.LogWarning("[FolderController] All evidence slots are full — cannot add more evidence.");
            return;
        }

        // Snap the item to its slot (same pattern as ID card / application placement).
        player.DropObject(_evidenceSlots[freeSlot]);

        // Notify the suspect this evidence has been filed.
        proofDoc.OnPlacedInFolder(this);

        // Register server-side for scoring and despawn.
        RegisterEvidenceDocumentServerRpc(
            new NetworkObjectReference(pickableObject.NetworkObject),
            (int)proofDoc.Category);

        Debug.Log($"[FolderController] Evidence '{pickableObject.ItemData.name}' ({proofDoc.Category}) filed in slot {freeSlot}.");
    }

    /// <summary>
    /// Server-authoritative registration of a directly-dropped exam page into the queue.
    /// Called from AddDocument (dropObject=true) so the _examPageQueue and _queueSlots
    /// writes always happen on the server regardless of which client initiated the drop.
    /// The free slot is resolved here — on the server — rather than trusting a
    /// client-supplied index, because a non-host client's own free-slot guess can be based
    /// on stale NetworkVariable state and collide with a slot another page just took.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RegisterExamPageInQueueServerRpc(NetworkObjectReference pageRef)
    {
        if (!pageRef.TryGet(out NetworkObject netObj)) return;
        ExamPage examPage = netObj.GetComponent<ExamPage>();
        if (examPage == null) return;

        // Re-check the one-page-per-type rule authoritatively — the client-side check in
        // AddDocument can also be stale for the same reason as the slot index.
        if (IsExamPageTypeInQueue(examPage.ItemData.name)) return;

        int slotIndex = GetFreeQueueSlotIndex();
        if (slotIndex < 0)
        {
            Debug.LogWarning($"[FolderController] RegisterExamPageInQueueServerRpc: all {examPageSlots.Length} exam slots are full — cannot register {examPage.ItemData.name}.");
            return;
        }

        _examPageQueue[slotIndex] = examPage;
        _queueSlots[slotIndex].Value = examPage.ItemData.name;

        // Track this page so DespawnTrackedDocuments() (called when the folder/suspect is
        // cleaned up) actually despawns it. Direct-drop pages previously never reached
        // _serverDocuments — only the notebook path did, via PlacePageInSlotNetworked —
        // so a directly-dropped exam page could linger in the scene after the folder was gone.
        if (!_serverDocuments.Contains(pageRef))
            _serverDocuments.Add(pageRef);

        // Ensure the server's own authoritative instance already knows about the folder
        // association before flipping the networked interactable state below — otherwise
        // ExamPage.SetInteractable's insideThisFolder == null early-out (see AddToFolder call
        // in AddDocument) leaves the server's copy of the page with its collider fully
        // disabled instead of converted to a trigger.
        if (examPage.insideThisFolder == null)
            examPage.insideThisFolder = this;

        // Apply the folder's current open+held state so a page added to a closed or held
        // folder is immediately non-interactable on all clients, and one added to an open,
        // unheld folder remains interactable — matching the SyncDocumentAddedServerRpc
        // behaviour for idCard and application. RefreshFolderState recomputes live from
        // insideThisFolder, so this server instance is guaranteed correct.
        examPage.SetInteractableNetworked(isOpen.Value && !IsHeld);
        examPage.RefreshFolderState();

        // Correct every client's visual placement to the authoritative slot in case the
        // dropping client's optimistic guess (used for the immediate player.DropObject call)
        // didn't match the slot actually resolved here.
        SnapExamPageToSlotClientRpc(pageRef, slotIndex);

        Debug.Log($"[FolderController] RegisterExamPageInQueueServerRpc: registered {examPage.ItemData.name} at queue slot {slotIndex}");
    }

    /// <summary>
    /// Received on all clients after a directly-dropped exam page is authoritatively
    /// registered into a queue slot. Re-points the page's SocketFollow to the correct slot
    /// Transform, correcting any client whose optimistic local drop guessed a different slot.
    /// </summary>
    [ClientRpc]
    private void SnapExamPageToSlotClientRpc(NetworkObjectReference pageRef, int slotIndex)
    {
        if (!pageRef.TryGet(out NetworkObject netObj)) return;
        PickableObject doc = netObj.GetComponent<PickableObject>();
        if (doc == null || slotIndex < 0 || slotIndex >= examPageSlots.Length) return;

        // Set the folder association BEFORE SetSocketFollow so the association is already in
        // place when we restore interactability afterward (see below).
        if (doc is FolderItem folderItem)
        {
            folderItem.insideThisFolder = this;
            if (!documents.Contains(doc))
                documents.Add(doc);
        }

        doc.SetSocketFollow(examPageSlots[slotIndex]);

        // SetSocketFollow above unconditionally disables the document's physics colliders via
        // PickableColliderController.SetHeld() (appropriate for slot-following generally), but
        // this ClientRpc always arrives after RegisterExamPageInQueueServerRpc's earlier
        // SetInteractableNetworked call above, so it wins and leaves the page's collider (and
        // its InteractableCollider raycast marker) disabled regardless of the folder's actual
        // open state. Re-apply the folder's live state directly here — the last step in this
        // chain — so it isn't left clobbered by SetHeld().
        (doc as FolderItem)?.RefreshFolderState();

        // AddDocument's direct-drop path only calls AddToFolder (which sets insideThisFolder)
        // locally on whichever client physically dropped the page — every other client (and the
        // server, if the dropper wasn't the host) never learns the association. Same gap as the
        // notebook path fixed in ExamNotebook.NotifyPagePlacedInFolderClientRpc: without this,
        // insideThisFolder is inconsistent across machines, so the SetInteractable folder-guard
        // and RemovePromFolder evaluate differently per client — pages end up grabbable on some
        // machines but permanently stuck non-interactable on others.
    }

    public void RemoveDocument(PickableObject pickableObject, PlayerPickupController player)
    {
        string itemName = pickableObject.ItemData.name;
        Debug.Log("Try remove document");
        
        if (itemName == "ID card")
        {
            idCard = null;
            return;
        }
        
        if (itemName == "Application")
        {
            application = null;
            return;
        }

        // --- Exam pages: find, remove, and compact the queue ---
        int removedIndex = -1;
        for (int i = 0; i < _examPageQueue.Length; i++)
        {
            if (_examPageQueue[i] != null && _examPageQueue[i].ItemData.name == itemName)
            {
                removedIndex = i;
                break;
            }
        }

        if (removedIndex < 0) return;

        // Shift all entries after the removed index one step forward.
        int lastIndex = _examPageQueue.Length - 1;
        for (int i = removedIndex; i < lastIndex; i++)
        {
            _examPageQueue[i]    = _examPageQueue[i + 1];
            _queueSlots[i].Value = _queueSlots[i + 1].Value;

            // Shift the page's SocketFollow target to the new slot so it tracks correctly.
            if (_examPageQueue[i] != null)
            {
                // Keep the replicated slot record in step, or a client that joins later
                // rebuilds this page in its OLD slot (stacked on top of its neighbour).
                if (IsServer && i < examPageSlots.Length && examPageSlots[i] != null)
                    _examPageQueue[i].RecordFolderSlotServer(NetworkObject, GetRelativePath(transform, examPageSlots[i]));

                ShiftDocumentSlotClientRpc(
                    new NetworkObjectReference(_examPageQueue[i].NetworkObject),
                    i);
            }
        }

        // Clear the last slot.
        _examPageQueue[lastIndex]    = null;
        _queueSlots[lastIndex].Value = default;
    }

    /// <summary>
    /// Broadcasts a slot-shift to all clients so every machine's SocketFollow component
    /// on the page points to the correct new slot Transform after a page is removed from the queue.
    /// </summary>
    [ClientRpc]
    private void ShiftDocumentSlotClientRpc(NetworkObjectReference pageRef, int newSlotIndex)
    {
        if (!pageRef.TryGet(out NetworkObject netObj)) return;
        PickableObject doc = netObj.GetComponent<PickableObject>();
        if (doc == null || newSlotIndex < 0 || newSlotIndex >= examPageSlots.Length) return;

        // Redirect the SocketFollow to the new slot — no list bookkeeping needed.
        doc.SetSocketFollow(examPageSlots[newSlotIndex]);

        // Restore the correct interactable/collider state afterward — see the matching
        // comment in SnapExamPageToSlotClientRpc for why SetSocketFollow's SetHeld() call
        // must not be left as the last word on this document's collider state.
        (doc as FolderItem)?.RefreshFolderState();
    }

    public void AddNotebookPaper(string itemName, PlayerPickupController player)
    {
        if (itemName == "Mutation Exam Notebook")
        {
            player.HeldObject.GetComponent<ExamNotebook>().AddToFolder(this);
        }
        
        if (itemName == "Behavior Exam Notebook")
        {
            player.HeldObject.GetComponent<ExamNotebook>().AddToFolder(this);
        }
        
        if (itemName == "Supernatural Exam Notebook")
        {
            player.HeldObject.GetComponent<ExamNotebook>().AddToFolder(this);
        }
        
        if (itemName == "Biological Exam Notebook")
        {
            player.HeldObject.GetComponent<ExamNotebook>().AddToFolder(this);
        }

        if (itemName == "Vitals Exam Notebook")
        {
            player.HeldObject.GetComponent<ExamNotebook>().AddToFolder(this);
        }
        
        if (itemName == "Documentation Exam Notebook")
        {
            player.HeldObject.GetComponent<ExamNotebook>().AddToFolder(this);
        }

        if (itemName == "Internal Exam Notebook")
        {
            player.HeldObject.GetComponent<ExamNotebook>().AddToFolder(this);
        }
    }

    public override void OnDropped()
    {
        FolderDebug("OnDropped");
        base.OnDropped();
        // The authoritative re-enable now happens in OnHeldStateChanged, which fires once
        // _holdingClientId has actually finished updating on the server — OnDropped runs
        // immediately on the dropping client, which can be before that NetworkVariable
        // write (via ReleaseHolderServerRpc) has taken effect, so relying on it here alone
        // raced and could leave documents permanently stuck non-interactable.
    }

    /// <summary>
    /// Fires on every machine, including the server, exactly when this folder's authoritative
    /// held state changes — regardless of which client picked it up or dropped it. Used
    /// instead of OnDropped to avoid the race where OnDropped (running immediately and only
    /// on the dropping client) could check IsHeld before ReleaseHolderServerRpc's effect on
    /// _holdingClientId had actually propagated, permanently leaving filed documents
    /// non-interactable even after the folder was placed down and open.
    /// Documents should only ever be interactable while the folder is both open AND not held,
    /// so every held-state transition (pickup or release) recomputes and applies that combined
    /// state — locking immediately on pickup, and unlocking only if the folder is also open
    /// on release.
    /// </summary>
    protected override void OnHeldStateChanged(bool isHeld)
    {
        FolderDebug($"OnHeldStateChanged({isHeld})");
        // isOpen.Value is already correctly synced locally on every client at this point
        // (this callback only fires once _holdingClientId itself has finished syncing), so
        // refresh every document's collider/interactable state directly and immediately here.
        RefreshAllDocumentStates();

        if (IsServer)
        {
            PushDocumentInteractabilityNetworked(isOpen.Value && !isHeld);
        }
    }

    /// <summary>
    /// Continuously self-corrects every filed document's collider/interactable state every
    /// frame, straight from this folder's live open/held state. This is intentionally
    /// belt-and-suspenders on top of the explicit RefreshAllDocumentStates() calls in
    /// OnIsOpenChanged/OnHeldStateChanged/document-filing: those cover every known event, but
    /// several other systems (SetSocketFollow's SetHeld(), the folder's own
    /// PickableColliderController, a document's own held-state callback) have repeatedly been
    /// found to clobber a document's collider state after the "correct" event already applied
    /// it, via timing/ordering this class does not control. Since RefreshFolderState is a
    /// cheap, pure function of live state (a handful of Collider field writes, no allocations
    /// once JIT-inlined), running it every frame guarantees the visible state is never wrong
    /// for more than one frame, no matter what else touches these colliders in between.
    /// </summary>
    private void Update()
    {
        RefreshAllDocumentStates();
    }

    /// <summary>
    /// The single place that refreshes every filed document's own root physical collider(s)
    /// and raycast-interaction state, straight from the folder's current live open/held state.
    /// See <see cref="FolderItem.RefreshFolderState"/> for the exact rule applied per document.
    /// Call this — not any cached "interactable" bool — from every event that could change a
    /// document's correct state: filing it, opening/closing the folder, or picking up/dropping
    /// the folder. Because each document recomputes from live state rather than a separate
    /// NetworkVariable round-trip, nothing else in the pickup/collider systems can clobber or
    /// race this — see PickableColliderController's FolderItem exclusion for the one other
    /// system that used to fight this.
    ///
    /// Iterates <see cref="documents"/> rather than the private idCard/application fields or
    /// <c>_examPageQueue</c> — the latter is populated only on the server (see its declaration
    /// comment), so refreshing from it left every non-host client's exam pages permanently
    /// un-refreshed. <c>documents</c> is the one collection every AddToFolder/ClientRpc path
    /// (direct-drop, notebook, ID card, Application) actually populates on every machine.
    /// </summary>
    private void RefreshAllDocumentStates()
    {
        if (documents == null) return;

        foreach (PickableObject doc in documents)
        {
            if (doc is not FolderItem folderItem) continue;

            // Defensive: this folder already considers doc filed (it's in `documents`), so
            // make sure the document's own back-reference agrees, in case the specific RPC
            // that would have set it was missed or arrived out of order on this client.
            if (folderItem.insideThisFolder == null)
                folderItem.insideThisFolder = this;

            folderItem.RefreshFolderState();
        }
    }

    /// <summary>
    /// Server-only: pushes the given interactable state to the ID card, application, and every
    /// queued exam page via the networked path so the state persists correctly for late-joiners
    /// and clears any stale tutorial override. Does not replace <see cref="ApplyDocumentInteractability"/>
    /// — that call already applied the visible state immediately on every client.
    /// </summary>
    private void PushDocumentInteractabilityNetworked(bool interactable)
    {
        if (idCard != null)       idCard.SetInteractableNetworked(interactable);
        if (application != null)  application.SetInteractableNetworked(interactable);

        foreach (ExamPage examPage in _examPageQueue)
        {
            if (examPage != null) examPage.SetInteractableNetworked(interactable);
        }
    }

    /// <summary>
    /// Returns the set of category type names (e.g. "PhysicalAnomaly") for every checked
    /// checkbox across all exam pages in this folder. Used by the verdict scoring system
    /// to determine which categories the player identified.
    /// Checklist items reference specific anomaly leaf classes (e.g. "NameWrongAnomaly"),
    /// so each checked item's full type hierarchy is walked up to and including its category
    /// base class — mirroring the matching done by <see cref="ExamContainsAnomaly"/> and
    /// <see cref="AnomalyController.HasActiveAnomalyOfCategory"/> — so a checked leaf-level
    /// item is correctly recognized as identifying its parent category.
    /// </summary>
    public HashSet<string> GetCheckedCategoryNames()
    {
        var result = new HashSet<string>();

        foreach (ExamPage examPage in _examPageQueue)
        {
            if (examPage == null) continue;
            foreach (ChecklistItem item in examPage.ChecklistItems)
            {
                if (item == null || !item.IsChecked || string.IsNullOrEmpty(item.AnomalyTypeName))
                    continue;

                result.Add(item.AnomalyTypeName);

                // Walk up the type hierarchy so a leaf anomaly name (e.g. "NameWrongAnomaly")
                // also registers its category ancestors (e.g. "DocumentationAnomaly").
                System.Type t = System.Type.GetType(item.AnomalyTypeName);
                while (t != null && t != typeof(Anomaly))
                {
                    result.Add(t.Name);
                    t = t.BaseType;
                }
            }
        }

        return result;
    }

    public bool ExamContainsAnomaly(Anomaly anomaly)
    {
        foreach (ExamPage examPage in _examPageQueue)
        {
            if (examPage == null) continue;
            Debug.Log("Checking exam page:" + examPage.name);

            ChecklistItem[] checklistItems = examPage.ChecklistItems;
            if (checklistItems == null) continue;

            foreach (ChecklistItem item in checklistItems)
            {
                // Walk the anomaly's type hierarchy so that a category-level reference
                // (e.g. AnomalyTypeName = "PhysicalAnomaly") matches any subclass
                // (e.g. BlueVeinsAnomaly : PhysicalAnomaly).
                System.Type t = anomaly.GetType();
                while (t != null)
                {
                    Debug.Log($"Checking: {item.AnomalyTypeName} vs {t.Name}, IsChecked: {item.IsChecked}");
                    if (item.AnomalyTypeName == t.Name && item.IsChecked)
                        return true;
                    if (t == typeof(Anomaly)) break;
                    t = t.BaseType;
                }
            }
        }

        return false;
    }

    public Anomaly[] GetAnomaliesInFolder()
    {
        List<Anomaly> anomaliesFound = new List<Anomaly>();

        foreach (ExamPage examPage in _examPageQueue)
        {
            if (examPage == null) continue;

            ChecklistItem[] checklistItems = examPage.ChecklistItems;
            foreach (ChecklistItem item in checklistItems)
            {
                if (item != null && item.IsChecked && item.AnomalyTypeReference is Anomaly anomaly)
                {
                    if (!anomaliesFound.Contains(anomaly))
                        anomaliesFound.Add(anomaly);
                }
            }
        }

        return anomaliesFound.ToArray();
    }

    /// <summary>
    /// Returns true if this folder is currently held by another player and contains a page
    /// matching <paramref name="itemName"/> in its synced queue slots.
    /// Safe to call on any client — uses only networked state (_holdingClientId, _queueSlots).
    /// </summary>
    public bool IsPageHeldByAnotherPlayer(string itemName)
    {
        if (!IsHeldByOtherPlayer) return false;
        if (_queueSlots == null) return false;

        Unity.Collections.FixedString64Bytes key = itemName;
        foreach (var slot in _queueSlots)
        {
            if (slot.Value == key) return true;
        }
        return false;
    }
}