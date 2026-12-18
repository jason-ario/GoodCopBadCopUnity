using System;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// PostBox / mailbox interactable.
///
/// Mutant Activity threat: players deposit MutantBits here to fill the box, then call HQ for
/// pickup and a coupon reward (see <see cref="CollectableContainer"/>).
///
/// Daily newspaper: <see cref="DailyNewspaperSpawnManager"/> calls <see cref="PlaceNewspaperServer"/>
/// when today's paper lands in the box. While it waits, the mailbox (not the paper) is the target
/// and is held highlighted; Interact takes the paper straight into the player's hands, after which
/// the paper is a normal pickup and the mailbox highlight is released.
///
/// Setup requirements:
///   - NetworkObject on the PostBox GameObject (already present in scene).
///   - HighlightEffect (required by Interactable).
///   - Collider set to the Interactable layer.
///   - The MutantBit PickableItemData asset added to itemsThatCanInteractWith in the Inspector.
///   - Set _capacity to the desired max bits per collection (default 10).
///   - Set _couponRewardPerCollection to the desired coupon payout.
/// </summary>
public class PostBox : CollectableContainer
{
    [Header("Mail Audio")]
    [Tooltip("Played on every client when mail (the postman's newspaper) is put in the mailbox.")]
    [SerializeField] private AudioClip _mailDropSound;
    [SerializeField, Range(0f, 1f)] private float _mailDropVolume = 1f;
    [Tooltip("3D AudioSource on the mailbox the mail sound plays through. Auto-resolved from this " +
             "GameObject if left empty.")]
    [SerializeField] private AudioSource _mailAudioSource;

    // NetworkObjectId of the newspaper waiting in the box; 0 = empty.
    private readonly NetworkVariable<ulong> _waitingNewspaperId = new(
        0UL,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>True while today's newspaper is waiting in the mailbox.</summary>
    public bool HasNewspaper => IsSpawned && _waitingNewspaperId.Value != 0UL;

    // Scripted item waiting in the box (e.g. Day 5's gate key). Spawned only when taken.
    private readonly NetworkVariable<bool> _hasScriptedItem = new(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<FixedString64Bytes> _scriptedItemVerb = new(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // Server-only scripted item data.
    private PickableItemData _scriptedItemData;
    private Action<GameObject> _scriptedItemConfigure;
    private Action<NetworkObject> _scriptedItemTaken;

    /// <summary>True while a scripted item is waiting in the mailbox.</summary>
    public bool HasScriptedItem => IsSpawned && _hasScriptedItem.Value;

    protected override void Awake()
    {
        base.Awake();

        if (_mailAudioSource == null)
            _mailAudioSource = GetComponent<AudioSource>();
        if (_mailAudioSource != null)
            GoodCopBadCop.Audio.GameAudioMixer.Route(_mailAudioSource);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _waitingNewspaperId.OnValueChanged += OnWaitingNewspaperChanged;
        _hasScriptedItem.OnValueChanged += OnScriptedItemChanged;
        ApplyNewspaperHighlight();
        ApplyScriptedItemHighlight();
    }

    public override void OnNetworkDespawn()
    {
        _waitingNewspaperId.OnValueChanged -= OnWaitingNewspaperChanged;
        _hasScriptedItem.OnValueChanged -= OnScriptedItemChanged;
        SetForceHighlight(false, HighlightHold.MailboxNewspaper);
        SetForceHighlight(false, HighlightHold.MailboxScriptedItem);
        base.OnNetworkDespawn();
    }

    // ── Scripted item (server API) ────────────────────────────────────────────

    /// <summary>
    /// Server-only. Puts a scripted item "in" the mailbox: the box is held highlighted and its
    /// Interact prompt becomes <paramref name="interactVerb"/>. The item itself is only spawned
    /// when a player takes it (straight into their hands, first request wins).
    /// </summary>
    /// <param name="itemData">Item to spawn (its PickUpPrefab must be a registered network prefab).</param>
    /// <param name="interactVerb">English prompt verb (pass a <c>Loc.N</c> string), e.g. "Take key".</param>
    /// <param name="configureBeforeSpawn">Optional setup run on the instance right before Spawn.</param>
    /// <param name="onTaken">Optional callback with the spawned item once a player has taken it.</param>
    public void PlaceScriptedItemServer(PickableItemData itemData, string interactVerb,
        Action<GameObject> configureBeforeSpawn = null, Action<NetworkObject> onTaken = null)
    {
        if (!IsServer || itemData == null || itemData.PickUpPrefab == null) return;

        _scriptedItemData = itemData;
        _scriptedItemConfigure = configureBeforeSpawn;
        _scriptedItemTaken = onTaken;
        _scriptedItemVerb.Value = new FixedString64Bytes(interactVerb ?? string.Empty);
        _hasScriptedItem.Value = true;
    }

    /// <summary>Server-only. Removes any waiting scripted item without spawning it.</summary>
    public void ClearScriptedItemServer()
    {
        if (!IsServer) return;

        _scriptedItemData = null;
        _scriptedItemConfigure = null;
        _scriptedItemTaken = null;
        _hasScriptedItem.Value = false;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void TakeScriptedItemServerRpc(RpcParams rpcParams = default)
    {
        if (!_hasScriptedItem.Value || _scriptedItemData == null) return;

        PickableItemData itemData = _scriptedItemData;
        Action<GameObject> configure = _scriptedItemConfigure;
        Action<NetworkObject> onTaken = _scriptedItemTaken;
        ClearScriptedItemServer();

        NetworkObject item = PickableObjectRegistry.SpawnRuntimeItemServer(
            itemData, transform.position + Vector3.up * 0.3f, transform.rotation,
            configureBeforeSpawn: configure);
        if (item == null) return;

        onTaken?.Invoke(item);

        GiveItemClientRpc(
            new NetworkObjectReference(item),
            new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
            });
    }

    // ── Newspaper (server API) ────────────────────────────────────────────────

    /// <summary>
    /// Server-only. Registers <paramref name="paper"/> as waiting in the mailbox: the paper stops
    /// being a target, the mailbox becomes the target and is highlighted.
    /// </summary>
    public void PlaceNewspaperServer(Newspaper paper, bool playMailSound)
    {
        if (!IsServer || paper == null || !paper.IsSpawned) return;

        ClearNewspaperServer();
        paper.SetInMailboxServer(true);
        _waitingNewspaperId.Value = paper.NetworkObjectId;

        if (playMailSound)
            PlayMailDropSoundClientRpc();
    }

    /// <summary>Server-only. Empties the mailbox (e.g. before the paper is despawned).</summary>
    public void ClearNewspaperServer()
    {
        if (!IsServer) return;

        Newspaper paper = ResolveWaitingNewspaper();
        if (paper != null)
            paper.SetInMailboxServer(false);

        _waitingNewspaperId.Value = 0UL;
    }

    private Newspaper ResolveWaitingNewspaper()
    {
        ulong id = _waitingNewspaperId.Value;
        if (id == 0UL || NetworkManager == null || NetworkManager.SpawnManager == null) return null;

        return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject netObj)
            ? netObj.GetComponent<Newspaper>()
            : null;
    }

    // ── Interact ──────────────────────────────────────────────────────────────

    public override bool ShowsInteractPrompt(PlayerInteractionController player)
    {
        if (HasScriptedItem || HasNewspaper)
            return player.pickupController == null || player.pickupController.CanPickUpIntoHand;
        return base.ShowsInteractPrompt(player);
    }

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (HasScriptedItem)
        {
            string verb = _scriptedItemVerb.Value.ToString();
            return string.IsNullOrEmpty(verb) ? Loc.N("Take") : verb;
        }
        return HasNewspaper ? Loc.N("Take newspaper") : base.GetInteractVerb(player);
    }

    public override void Interact(PlayerInteractionController player)
    {
        if (HasScriptedItem)
        {
            if (player.pickupController != null && !player.pickupController.CanPickUpIntoHand) return;
            TakeScriptedItemServerRpc();
            return;
        }

        if (HasNewspaper)
        {
            if (player.pickupController != null && !player.pickupController.CanPickUpIntoHand) return;
            TakeNewspaperServerRpc();
            return;
        }

        base.Interact(player);
    }

    /// <summary>
    /// Server takes the paper out of the box (first request wins) and routes it to the requesting
    /// player's hands via a targeted ClientRpc. Clearing the mailbox state re-enables the paper as
    /// a normal pickup and releases the mailbox highlight on every client.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void TakeNewspaperServerRpc(RpcParams rpcParams = default)
    {
        Newspaper paper = ResolveWaitingNewspaper();
        if (paper == null || paper.IsHeld)
        {
            ClearNewspaperServer();
            return;
        }

        ClearNewspaperServer();

        GiveItemClientRpc(
            new NetworkObjectReference(paper.NetworkObject),
            new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
            });
    }

    /// <summary>Received only by the player who took the item (newspaper or scripted item). Puts it in their hands.</summary>
    [ClientRpc]
    private void GiveItemClientRpc(NetworkObjectReference itemRef, ClientRpcParams rpcParams = default)
    {
        if (!itemRef.TryGet(out NetworkObject itemNO)) return;

        PickableObject item = itemNO.GetComponent<PickableObject>();
        if (item == null) return;

        PlayerPickupController ppc = NetworkManager.Singleton.LocalClient?.PlayerObject
            ?.GetComponent<PlayerPickupController>();

        ppc?.PickUpObject(item);
    }

    // ── Highlight / audio ─────────────────────────────────────────────────────

    private void OnWaitingNewspaperChanged(ulong previous, ulong current) => ApplyNewspaperHighlight();

    private void ApplyNewspaperHighlight()
        => SetForceHighlight(_waitingNewspaperId.Value != 0UL, HighlightHold.MailboxNewspaper);

    private void OnScriptedItemChanged(bool previous, bool current) => ApplyScriptedItemHighlight();

    private void ApplyScriptedItemHighlight()
        => SetForceHighlight(_hasScriptedItem.Value, HighlightHold.MailboxScriptedItem);

    [ClientRpc]
    private void PlayMailDropSoundClientRpc()
    {
        if (_mailDropSound == null) return;

        if (_mailAudioSource != null)
            _mailAudioSource.PlayOneShot(_mailDropSound, _mailDropVolume);
        else
            Debug.LogWarning("[PostBox] No AudioSource on the mailbox — mail drop sound skipped.", this);
    }

    // ── Mutant bits ───────────────────────────────────────────────────────────

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) => Loc.N("Deposit");

    /// <summary>
    /// Called by PlayerInteractionController when the player left-clicks the PostBox
    /// while holding a MutantBit. Despawns the bit and deposits it into the container.
    /// </summary>
    public override void InteractWithItem(PlayerInteractionController player, PickableObject item)
    {
        MutantBit bit = item as MutantBit;

        if (IsFull || IsAwaitingPickup || bit == null) return;

        base.InteractWithItem(player, item);

        // Release the bit from the player's hand (skips DropServerRpc so the bit
        // is not re-enabled as an interactable before it is despawned).
        player.pickupController.ReleaseHeldObjectForThrow();

        // Despawn the bit network-wide.
        bit.DespawnServerRpc();

        // Increment the fill counter on the server.
        DepositServerRpc();
    }

    protected override string GetDefaultInteractText() => $"Post Box ({FillCount}/{Capacity})";
    protected override string GetFullInteractText()    => "Call HQ for Pickup";
}
