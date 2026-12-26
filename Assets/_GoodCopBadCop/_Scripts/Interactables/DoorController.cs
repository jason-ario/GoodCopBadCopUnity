using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshObstacle))]
public class DoorController : Interactable, IMutantPassable, ILockable
{
    private NetworkVariable<bool> _doorOpen = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private NetworkVariable<bool> _openedIn = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private NetworkVariable<bool> _isLocked = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // When true, players cannot target or toggle the door (e.g. while a scripted NPC is walking
    // through it and a player closing it would re-enable the NavMeshObstacle mid-path).
    private NetworkVariable<bool> _interactionBlocked = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    /// <summary>
    /// Fired on all clients when this door opens (transitions from closed to open).
    /// Unsubscribe after the first use if you only want a one-shot trigger.
    /// </summary>
    public event System.Action OnDoorOpened;

    [SerializeField] private Animator _animator;
    private bool _beingInteractedWith = false;
    [SerializeField] private float waitDelay = .5f;
    [SerializeField] AudioSource audioSource;
    [SerializeField] AudioClip doorOpenClip;
    [SerializeField] AudioClip doorCloseClip;
    private NavMeshObstacle _navMeshObstacle;

    [Header("Lock")]
    [Tooltip("Staff entrance. Officers unlock it as they enter or leave, and it latches on closing.")]
    [SerializeField] private bool _staffAccess;
    [SerializeField] private MachineShake _machineShake;
    [SerializeField] private AudioSource _lockedDoorAudio;
    [SerializeField] private AudioClip _doorShakeClip;
    [SerializeField, LocalizeField] private string[] _tryToLeaveTutorialText;
    [Tooltip("When enabled, this door automatically locks when the shift starts and unlocks when it ends.")]
    [SerializeField] private bool _lockDuringShift = false;
    [Tooltip("Optional LockController padlock on this door (add one with the inspector's Add Padlock button).")]
    [SerializeField] private LockController _lockController;

    [Header("Unlock")]
    [SerializeField] private AudioClip _unlockSound;
    [Tooltip("Optional visual toggled when the door unlocks (e.g. a green indicator light).")]
    [SerializeField] private GameObject _unlockedIndicator;

    [Header("Mutant Interaction")]
    [Tooltip("Sound played when a mutant bangs on this door. Falls back to the locked-door shake clip if unassigned.")]
    [SerializeField] private AudioClip _mutantBangClip;

    [Header("Suspect Interaction")]
    [Tooltip("When enabled, the door automatically opens when a suspect's collider enters the trigger radius.")]
    [SerializeField] private bool _autoOpenForSuspects = true;

    [Tooltip("Distance (world units) within which a nearby suspect triggers an automatic door open.")]
    [SerializeField] private float _suspectOpenRadius = 0.5f;

    private static readonly Collider[] _suspectOverlapBuffer = new Collider[4];

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _navMeshObstacle = GetComponent<NavMeshObstacle>();
        _doorOpen.OnValueChanged += OnDoorStateChanged;
        _openedIn.OnValueChanged += OnOpenDirectionChanged;
        _isLocked.OnValueChanged += OnLockedStateChanged;

        if (_lockDuringShift)
        {
            ShiftManager.Instance.OnDoorLock += ForceCloseAndLock;
            ShiftManager.Instance.OnDoorUnlock += Unlock;
        }

        // In-scene NetworkObjects spawn in no guaranteed order: if the padlock spawned first, its
        // Lock()/Unlock() call here was a no-op, so adopt its state (see GateController).
        if (IsServer && _lockController != null)
            _isLocked.Value = _lockController.IsLocked;

        if (IsServer && _staffAccess) _isLocked.Value = !_doorOpen.Value;

        // Sync visual state on late join
        ApplyDoorVisuals(_doorOpen.Value, _openedIn.Value);
        ApplyLockedVisuals(_isLocked.Value);
    }

    private void Update()
    {
        if (_staffAccess || !_autoOpenForSuspects) return;
        if (_doorOpen.Value || _isLocked.Value) return;
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        int count = Physics.OverlapSphereNonAlloc(transform.position, _suspectOpenRadius, _suspectOverlapBuffer);
        for (int i = 0; i < count; i++)
        {
            if (_suspectOverlapBuffer[i] != null && _suspectOverlapBuffer[i].TryGetComponent<SuspectCharacter>(out _))
            {
                ForceOpen();
                return;
            }
        }
    }

    public override void OnNetworkDespawn()
    {
        _doorOpen.OnValueChanged -= OnDoorStateChanged;
        _openedIn.OnValueChanged -= OnOpenDirectionChanged;
        _isLocked.OnValueChanged -= OnLockedStateChanged;

        if (_lockDuringShift && ShiftManager.Instance != null)
        {
            ShiftManager.Instance.OnDoorLock -= ForceCloseAndLock;
            ShiftManager.Instance.OnDoorUnlock -= Unlock;
        }
    }

    /// <summary>
    /// False while <see cref="SetInteractionBlocked"/> has blocked player interaction, so the
    /// reticle can't target or highlight the door.
    /// </summary>
    public override bool IsInteractable => base.IsInteractable && !_interactionBlocked.Value;

    /// <summary>
    /// Blocks or re-allows player interaction with this door on all clients. Scripted
    /// <see cref="ForceOpen"/>/<see cref="Reset"/> calls still work while blocked.
    /// Only callable from the server.
    /// </summary>
    public void SetInteractionBlocked(bool blocked)
    {
        if (!IsServer) return;
        _interactionBlocked.Value = blocked;
    }

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (!string.IsNullOrEmpty(interactVerb)) return interactVerb;
        if (_staffAccess) return _doorOpen.Value ? Loc.N("Close and lock") : Loc.N("Unlock and open");
        return _doorOpen.Value ? Loc.N("Close") : Loc.N("Open");
    }

    // ── Keys (forwarded to the padlock so the whole door is a key target) ──────

    /// <summary>The padlock guarding this door, if any.</summary>
    public LockController Padlock => _lockController;

    private bool PadlockAccepts(PickableObject item) =>
        _lockController != null && _lockController.IsSpawned && _lockController.CanInteractWithItem(item);

    public override bool CanInteractWithItem(PickableObject item) =>
        PadlockAccepts(item) || base.CanInteractWithItem(item);

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) =>
        PadlockAccepts(item) ? _lockController.GetItemUseVerb(player, item) : base.GetItemUseVerb(player, item);

    public override void InteractWithItem(PlayerInteractionController player, PickableObject item)
    {
        if (PadlockAccepts(item))
        {
            _lockController.InteractWithItem(player, item);
            return;
        }

        base.InteractWithItem(player, item);
    }

    public override void Interact(PlayerInteractionController player)
    {
        if (_interactionBlocked.Value) return;

        base.Interact(player);

        // A locked door can still be shut if something forced it open (e.g. a fleeing mutant
        // breaking out of the booth) — the lock only blocks opening.
        if (!_staffAccess && _isLocked.Value && !_doorOpen.Value)
        {
            if (!_beingInteractedWith)
                StartCoroutine(TryToOpenLockedDoor());
            return;
        }

        if (!_beingInteractedWith)
        {
            StartCoroutine(WaitAndToggleDoor(player));
        }
    }

    private IEnumerator TryToOpenLockedDoor()
    {
        _beingInteractedWith = true;

        if (_lockedDoorAudio != null && _doorShakeClip != null)
            _lockedDoorAudio.PlayOneShot(_doorShakeClip);

        if (_machineShake != null)
            _machineShake.isRunning = true;

        yield return new WaitForSeconds(0.7f);

        if (_machineShake != null)
            _machineShake.isRunning = false;

        if (_tryToLeaveTutorialText != null && _tryToLeaveTutorialText.Length > 0)
            MegaphoneDialogueManager.Instance.SayDoorLocked(_tryToLeaveTutorialText);

        _beingInteractedWith = false;
    }

    private IEnumerator WaitAndToggleDoor(PlayerInteractionController player)
    {
        _beingInteractedWith = true;
        player.playerAnimationController.OpenDoor();

        // Determine open direction before the delay so prediction is correct.
        Vector3 doorForward = transform.forward;
        Vector3 playerToDoor = transform.position - player.transform.position;
        bool openedIn = Vector3.Dot(doorForward, playerToDoor) > 0f;
        bool willBeOpen = !_doorOpen.Value;

        if (willBeOpen)
        {
            PlayDoorSoundClientRpc(true);
        }

        // Apply visuals immediately on the interacting client — no pre-visual delay.
        ApplyDoorVisuals(willBeOpen, openedIn);
        if (!willBeOpen)
        {
            audioSource.PlayOneShot(doorCloseClip);
        }

        ToggleDoorServerRpc(openedIn);

        yield return new WaitForSeconds(waitDelay);
        _beingInteractedWith = false;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleDoorServerRpc(bool openedIn, RpcParams rpc = default)
    {
        ulong senderClientId = rpc.Receive.SenderClientId;
        if (_staffAccess && (!NetworkManager.ConnectedClients.TryGetValue(senderClientId, out var client) ||
            !client.PlayerObject || Vector3.Distance(transform.position, client.PlayerObject.transform.position) > 5f))
        {
            BroadcastDoorStateClientRpc(_doorOpen.Value, _openedIn.Value, ulong.MaxValue);
            return;
        }
        // Reject toggles that raced the block (sent just before it replicated) and resync the
        // sender's predicted visuals back to the authoritative state.
        if (_interactionBlocked.Value)
        {
            BroadcastDoorStateClientRpc(_doorOpen.Value, _openedIn.Value, ulong.MaxValue);
            return;
        }

        if (_doorOpen.Value)
        {
            _doorOpen.Value = false;
            if (_staffAccess) Lock();
        }
        else
        {
            if (_staffAccess) Unlock();
            _openedIn.Value = openedIn;
            _doorOpen.Value = true;
        }

        // Broadcast visuals to all clients except the one that already predicted.
        BroadcastDoorStateClientRpc(_doorOpen.Value, _openedIn.Value, senderClientId);
    }

    /// <summary>
    /// Applies door visuals on all clients except the one that predicted it locally.
    /// </summary>
    [ClientRpc]
    private void BroadcastDoorStateClientRpc(bool isOpen, bool openedIn, ulong excludeClientId)
    {
        if (NetworkManager.Singleton.LocalClientId == excludeClientId) return;

        ApplyDoorVisuals(isOpen, openedIn);
        if (!isOpen)
        {
            audioSource.PlayOneShot(doorCloseClip);
        }
    }

    [ClientRpc]
    private void PlayDoorSoundClientRpc(bool opening)
    {
        audioSource.PlayOneShot(opening ? doorOpenClip : doorCloseClip);

        if (opening)
            OnDoorOpened?.Invoke();
    }

    private void OnDoorStateChanged(bool oldValue, bool newValue)
    {
        // Only used for late-joining clients that missed the BroadcastDoorStateClientRpc.
    }

    private void OnOpenDirectionChanged(bool oldValue, bool newValue)
    {
        // Only used for late-joining clients that missed the BroadcastDoorStateClientRpc.
    }

    private void OnLockedStateChanged(bool oldValue, bool newValue)
    {
        ApplyLockedVisuals(newValue);
    }

    private void ApplyDoorVisuals(bool isOpen, bool openedIn)
    {
        _animator.SetBool("OpenedIn", isOpen && openedIn);
        _animator.SetBool("OpenedOut", isOpen && !openedIn);

        if (_navMeshObstacle != null)
            _navMeshObstacle.enabled = !isOpen;
    }

    private void ApplyLockedVisuals(bool isLocked)
    {
        if (_unlockedIndicator != null)
            _unlockedIndicator.SetActive(!isLocked);
    }

    public void Reset(bool silent = false)
    {
        if (!IsServer) return;
        _doorOpen.Value = false;
        if (_staffAccess) Lock();
        _openedIn.Value = false;
        ForceCloseVisualsClientRpc(silent);
    }

    [ClientRpc]
    private void ForceCloseVisualsClientRpc(bool silent = false)
    {
        ApplyDoorVisuals(false, false);
        if (!silent)
            audioSource.PlayOneShot(doorCloseClip);
    }

    /// <summary>
    /// Forces the door shut and locks it. Subscribed to ShiftManager.OnDoorLock.
    /// </summary>
    public void ForceCloseAndLock()
    {
        if (!IsServer) return;
        Reset();
        Lock();
    }
    /// <summary>Replicated lock state (valid on every client).</summary>
    public bool IsLocked => _isLocked.Value;



    /// <summary>
    /// Locks the door on all clients. Only callable from the server.
    /// </summary>
    public void Lock()
    {
        if (!IsServer) return;
        _isLocked.Value = true;
    }

    /// <summary>
    /// Unlocks the door on all clients and plays the unlock sound.
    /// Only callable from the server.
    /// </summary>
    public void Unlock()
    {
        if (!IsServer) return;
        _isLocked.Value = false;
        PlayUnlockSoundClientRpc();
    }

    /// <summary>
    /// Forces the door open on all clients without requiring player interaction.
    /// Defaults to opening outward. Only callable from the server.
    /// </summary>
    public void ForceOpen(bool openedIn = false)
    {
        if (!IsServer) return;
        if (_staffAccess && IsLocked) Unlock();
        _openedIn.Value = openedIn;
        _doorOpen.Value = true;
        BroadcastDoorStateClientRpc(true, openedIn, ulong.MaxValue);
        PlayDoorSoundClientRpc(true);
    }

    [ClientRpc]
    private void PlayUnlockSoundClientRpc()
    {
        if (_unlockSound != null)
            SFXController.Instance.PlayAtPosition(_unlockSound, transform.position, maxDistance: 15f);
    }

    // ── IMutantPassable ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    /// Locked doors are treated as impassable — mutants cannot force them open.
    public bool IsBlockingMutant => !_doorOpen.Value && !_isLocked.Value;

    /// <summary>
    /// True when the door is physically closed (NavMeshObstacle active),
    /// regardless of whether it is locked or unlocked.
    /// </summary>
    public bool IsDoorClosed => !_doorOpen.Value;

    /// <inheritdoc/>
    public bool IsClosedToMutant => IsDoorClosed;

    /// <inheritdoc/>
    public void OpenForMutant()
    {
        if (!IsServer || _isLocked.Value) return;
        ForceOpen();
        Debug.Log($"[DoorController] Door '{gameObject.name}' forced open by mutant.");
    }

    /// <summary>
    /// Forces the door open for a fleeing mutant trapped behind it, ignoring the lock (the lock
    /// stays set, so players can shut it again but not reopen it). Swings away from
    /// <paramref name="mutantPosition"/>, like a player push. Server only.
    /// </summary>
    public void ForceOpenForFleeingMutant(Vector3 mutantPosition)
    {
        if (!IsServer || _doorOpen.Value || (_staffAccess && IsLocked)) return;
        bool openedIn = Vector3.Dot(transform.forward, transform.position - mutantPosition) > 0f;
        ForceOpen(openedIn);
        Debug.Log($"[DoorController] Door '{gameObject.name}' forced open by fleeing mutant (locked: {_isLocked.Value}).");
    }

    /// <summary>
    /// Plays the mutant-bang impact sound and briefly shakes the door on all clients.
    /// Called server-side from <see cref="MutantEnemy"/> when a mutant hits this door.
    /// </summary>
    [ClientRpc]
    public void PlayMutantBangClientRpc()
    {
        AudioClip clip = _mutantBangClip != null ? _mutantBangClip : _doorShakeClip;
        AudioSource source = _lockedDoorAudio != null ? _lockedDoorAudio : audioSource;

        if (clip != null && source != null)
            source.PlayOneShot(clip);

        if (_machineShake != null)
            StartCoroutine(MutantBangShakeCoroutine());
    }

    private IEnumerator MutantBangShakeCoroutine()
    {
        _machineShake.isRunning = true;
        yield return new WaitForSeconds(0.3f);
        _machineShake.isRunning = false;
    }
}
