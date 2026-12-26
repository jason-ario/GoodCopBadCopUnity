using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshObstacle))]
public class GateController : Interactable, IMutantPassable, ILockable
{
    private NetworkVariable<bool> _gateOpen = new NetworkVariable<bool>(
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

    [SerializeField] private Animator _animator;
    private bool _beingInteractedWith = false;
    [SerializeField] private float waitDelay = .5f;
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip doorOpenClip;
    [SerializeField] private AudioClip doorCloseClip;
    [SerializeField] private AudioClip lockedSound;
    [Tooltip("Distance (m) within which gate sounds play at full volume.")]
    [SerializeField, Min(0f)] private float audioMinDistance = 1f;
    [Tooltip("Distance (m) at which gate sounds fade to silence (linear rolloff).")]
    [SerializeField, Min(0.1f)] private float audioMaxDistance = 12f;
    [SerializeField] private Transform forwardMarker;

    [Tooltip("The LockController padlock on this gate. Animated alongside the gate when locked.")]
    [SerializeField] private LockController _lockController;

    private const string AnimLockedShakeParam = "LockedTriedOpening";

    private NavMeshObstacle _navMeshObstacle;

    [Header("Suspect Interaction")]
    [Tooltip("When enabled, the gate automatically opens when a suspect's collider enters the trigger radius.")]
    [SerializeField] private bool _autoOpenForSuspects = true;

    [Tooltip("Physical proximity radius (world units). Gate opens when a suspect collider is within this distance.")]
    [SerializeField] private float _suspectOpenRadius = 0.5f;

    [Tooltip("NavMesh approach radius (world units). Gate opens when a suspect's NavMeshAgent is navigating " +
             "toward the gate and within this distance — catches suspects blocked by the closed NavMeshObstacle.")]
    [SerializeField] private float _suspectNavApproachRadius = 4f;

    private static readonly Collider[] _suspectOverlapBuffer = new Collider[4];

    protected override void Awake()
    {
        base.Awake();
        _navMeshObstacle = GetComponent<NavMeshObstacle>();
        // Gate sounds are replicated to every client; keep them positional and short-range
        // so players far from the gate don't hear it.
        SpatialAudioUtility.ConfigureShortRange3D(audioSource, audioMinDistance, audioMaxDistance);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _navMeshObstacle = GetComponent<NavMeshObstacle>();
        _gateOpen.OnValueChanged  += OnGateStateChanged;
        _openedIn.OnValueChanged  += OnOpenDirectionChanged;
        _isLocked.OnValueChanged  += OnIsLockedChanged;
        CampaignManager.OnDayChanged += OnDayChanged;

        // In-scene NetworkObjects spawn in no guaranteed order. If the padlock spawned first, its
        // Lock()/Unlock() call on this gate was a no-op (IsServer is false until this behaviour
        // spawns), so adopt the padlock's current state here. A padlock that is still present
        // reports its own NetworkVariable (defaults to locked); a despawned one reports unlocked.
        if (IsServer && _lockController != null)
            _isLocked.Value = _lockController.IsLocked;

        // Sync visual state on late join.
        ApplyGateVisuals(_gateOpen.Value, _openedIn.Value);
        UpdateNavMeshObstacle(_gateOpen.Value);
    }

    private void Update()
    {
        if (!_autoOpenForSuspects) return;
        if (_gateOpen.Value || IsLocked) return;

        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        // Physical proximity — works when the agent can get physically close to the gate.
        int count = Physics.OverlapSphereNonAlloc(transform.position, _suspectOpenRadius, _suspectOverlapBuffer);
        for (int i = 0; i < count; i++)
        {
            if (_suspectOverlapBuffer[i] != null && _suspectOverlapBuffer[i].TryGetComponent<SuspectCharacter>(out var proxSuspect))
            {
                OpenForSuspect(proxSuspect);
                return;
            }
        }

        // NavMesh approach — catches suspects whose path is blocked by the closed NavMeshObstacle.
        // Opens the gate as soon as their agent is navigating toward it within the approach radius,
        // before they need to physically reach the proximity zone.
        foreach (SuspectCharacter suspect in SuspectCharacter.ActiveInstances)
        {
            UnityEngine.AI.NavMeshAgent agent = suspect.NavAgent;
            if (agent == null || !agent.enabled) continue;

            float dist = Vector3.Distance(suspect.transform.position, transform.position);
            if (dist > _suspectNavApproachRadius) continue;

            Vector3 toDestination = agent.destination - suspect.transform.position;
            if (toDestination.sqrMagnitude < 0.01f) continue;

            Vector3 toGate = transform.position - suspect.transform.position;

            // Open if the gate lies within a ~60° cone of the agent's travel direction.
            if (Vector3.Dot(toDestination.normalized, toGate.normalized) > 0.5f)
            {
                OpenForSuspect(suspect);
                return;
            }
        }
    }

    private int _passages;

    public void BeginPassage(Vector3 approach)
    {
        if (!IsServer || ++_passages != 1 || _gateOpen.Value) return;
        ForceOpen(forwardMarker && Vector3.Dot(forwardMarker.forward, approach - transform.position) > 0f);
    }

    public void EndPassage()
    {
        if (IsServer && _passages > 0 && --_passages == 0) CloseGate();
    }

    private void OpenForSuspect(SuspectCharacter suspect)
    {
        Vector3 toSuspect = suspect.transform.position - transform.position;
        bool openedIn = forwardMarker != null && Vector3.Dot(forwardMarker.forward, toSuspect) > 0f;
        ForceOpen(openedIn);
    }

    public override void OnNetworkDespawn()
    {
        _passages = 0;
        _gateOpen.OnValueChanged  -= OnGateStateChanged;
        _openedIn.OnValueChanged  -= OnOpenDirectionChanged;
        _isLocked.OnValueChanged  -= OnIsLockedChanged;
        CampaignManager.OnDayChanged -= OnDayChanged;
    }

    /// <summary>Closes the gate at the start of every new day without the close SFX.</summary>
    private void OnDayChanged(int day)
    {
        if (!IsServer) return;
        ResetSilently();
    }

    /// <summary>
    /// Resets the gate to its closed state on all clients without playing the close sound.
    /// Lock state is untouched. Must be called on the server.
    /// </summary>
    public void ResetSilently()
    {
        if (!IsServer) return;
        _gateOpen.Value = false;
        _openedIn.Value = false;
        SilentCloseVisualsClientRpc();
    }

    [ClientRpc]
    private void SilentCloseVisualsClientRpc()
    {
        ApplyGateVisuals(false, false);
    }

    // ── ILockable ─────────────────────────────────────────────────────────────

    /// <summary>
    /// True while the gate's own lock flag is set OR its spawned padlock is still locked. The
    /// padlock check is a safety net so the gate can never be opened while the padlock is on it,
    /// even if the padlock's Lock() call was missed. Despawned/destroyed padlocks are ignored so
    /// late-joining clients don't read the padlock's default (locked) value.
    /// </summary>
    public bool IsLocked =>
        _isLocked.Value
        || (_lockController != null && _lockController.IsSpawned && _lockController.IsLocked);

    /// <summary>Locks the gate so it cannot be opened. Must be called on the server.</summary>
    public void Lock()
    {
        if (!IsServer) return;
        _isLocked.Value = true;
    }

    /// <summary>Unlocks the gate so players can open it. Must be called on the server.</summary>
    public void Unlock()
    {
        if (!IsServer) return;
        _isLocked.Value = false;
    }

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (!string.IsNullOrEmpty(interactVerb)) return interactVerb;
        return _gateOpen.Value ? Loc.N("Close") : Loc.N("Open");
    }

    // ── Keys (forwarded to the padlock so the whole gate is a key target) ──────

    /// <summary>The padlock guarding this gate, if any.</summary>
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
        // A locked gate that a mutant forced open can still be shut; the lock only blocks opening
        // (ToggleGateServerRpc applies the same rule server-side).
        if (IsLocked && !_gateOpen.Value)
        {
            PlayLockedTriedOpeningServerRpc();
            return;
        }

        base.Interact(player);

        if (!_beingInteractedWith)
            StartCoroutine(WaitAndToggleGate(player));
    }

    private IEnumerator WaitAndToggleGate(PlayerInteractionController player)
    {
        _beingInteractedWith = true;
        player.playerAnimationController.OpenDoor();

        // Determine open direction before the delay so local prediction is correct.
        Vector3 doorForward = forwardMarker.forward;
        Vector3 playerToDoor = transform.position - player.transform.position;
        bool openedIn = Vector3.Dot(doorForward, playerToDoor) > 0f;
        bool willBeOpen = !_gateOpen.Value;

        if (willBeOpen)
            PlayGateSoundClientRpc(true);

        // Apply visuals immediately on the interacting client — no pre-visual delay.
        ApplyGateVisuals(willBeOpen, openedIn);
        if (!willBeOpen)
            audioSource.PlayOneShot(doorCloseClip);

        ToggleGateServerRpc(openedIn, NetworkManager.Singleton.LocalClientId);

        yield return new WaitForSeconds(waitDelay);
        _beingInteractedWith = false;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleGateServerRpc(bool openedIn, ulong senderClientId)
    {
        if (_passages > 0)
        {
            BroadcastGateStateClientRpc(_gateOpen.Value, _openedIn.Value, ulong.MaxValue);
            return;
        }
        // Server-authoritative lock check: reject and correct any client that predicted an open
        // while the gate is actually locked.
        if (IsLocked && !_gateOpen.Value)
        {
            BroadcastGateStateClientRpc(_gateOpen.Value, _openedIn.Value, ulong.MaxValue);
            PlayLockedTriedOpeningClientRpc();
            return;
        }

        if (_gateOpen.Value)
        {
            _gateOpen.Value = false;
        }
        else
        {
            _openedIn.Value = openedIn;
            _gateOpen.Value = true;
        }

        // Broadcast to all clients except the one that already predicted locally.
        BroadcastGateStateClientRpc(_gateOpen.Value, _openedIn.Value, senderClientId);
    }

    /// <summary>Applies gate visuals on all clients except the one that predicted locally.</summary>
    [ClientRpc]
    private void BroadcastGateStateClientRpc(bool isOpen, bool openedIn, ulong excludeClientId)
    {
        if (NetworkManager.Singleton.LocalClientId == excludeClientId) return;

        ApplyGateVisuals(isOpen, openedIn);
        if (!isOpen)
            audioSource.PlayOneShot(doorCloseClip);
    }

    [ClientRpc]
    private void PlayGateSoundClientRpc(bool opening)
    {
        audioSource.PlayOneShot(opening ? doorOpenClip : doorCloseClip);
    }

    /// <summary>
    /// Broadcasts the locked-tried-opening feedback (gate shake + padlock shake + sound) to all
    /// clients when a player attempts to open the gate while it is locked.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void PlayLockedTriedOpeningServerRpc() => PlayLockedTriedOpeningClientRpc();

    [ClientRpc]
    private void PlayLockedTriedOpeningClientRpc()
    {
        _animator.SetTrigger(AnimLockedShakeParam);
        _lockController?.PlayLockedAnimation();

        if (lockedSound != null)
            audioSource.PlayOneShot(lockedSound);
    }

    private void OnIsLockedChanged(bool oldValue, bool newValue) { }

    private void OnGateStateChanged(bool oldValue, bool newValue)
    {
        // Authoritative state drives the NavMeshObstacle on every peer (incl. dedicated server).
        UpdateNavMeshObstacle(newValue);
    }

    private void UpdateNavMeshObstacle(bool isOpen)
    {
        if (_navMeshObstacle == null)
            _navMeshObstacle = GetComponent<NavMeshObstacle>();
        if (_navMeshObstacle != null)
            _navMeshObstacle.enabled = !isOpen;
    }

    private void OnOpenDirectionChanged(bool oldValue, bool newValue) { }

    private void ApplyGateVisuals(bool isOpen, bool openedIn)
    {
        _animator.SetBool("OpenedIn", isOpen && openedIn);
        _animator.SetBool("OpenedOut", isOpen && !openedIn);

        UpdateNavMeshObstacle(isOpen);
    }

    /// <summary>Resets the gate to its closed state. Must be called on the server.</summary>
    public void Reset()
    {
        if (!IsServer) return;
        _gateOpen.Value = false;
        _openedIn.Value = false;
        ForceCloseVisualsClientRpc();
    }

    [ClientRpc]
    private void ForceCloseVisualsClientRpc()
    {
        ApplyGateVisuals(false, false);
        audioSource.PlayOneShot(doorCloseClip);
    }

    /// <summary>Opens the gate on all clients. Must be called on the server.</summary>
    public void OpenGate()
    {
        if (!IsServer) return;
        _openedIn.Value = true;
        _gateOpen.Value = true;
        BroadcastGateStateClientRpc(true, true, ulong.MaxValue);
    }

    /// <summary>
    /// Forces the gate open on all clients without requiring player interaction.
    /// Must be called on the server.
    /// </summary>
    /// <param name="openedIn">Open direction. Defaults to inward (true), matching <see cref="OpenGate"/>.</param>
    public void ForceOpen(bool openedIn = true)
    {
        if (!IsServer) return;
        _openedIn.Value = openedIn;
        _gateOpen.Value = true;
        BroadcastGateStateClientRpc(true, openedIn, ulong.MaxValue);
        PlayGateSoundClientRpc(true);
    }

    /// <summary>Closes the gate on all clients. Must be called on the server.</summary>
    public void CloseGate()
    {
        Reset();
    }

    // ── IMutantPassable ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public bool IsBlockingMutant => !_gateOpen.Value;

    /// <inheritdoc/>
    public void OpenForMutant()
    {
        if (!IsServer) return;
        OpenGate();
        Debug.Log($"[GateController] Gate '{gameObject.name}' forced open by mutant.");
    }

    /// <inheritdoc/>
    public bool IsClosedToMutant => !_gateOpen.Value;

    /// <inheritdoc/>
    /// Swings away from the mutant (same convention as a player push). The padlock and lock
    /// flag are untouched, so players can still shut the gate afterwards but not reopen it.
    public void ForceOpenForFleeingMutant(Vector3 mutantPosition)
    {
        if (!IsServer || _gateOpen.Value) return;
        Vector3 forward = forwardMarker != null ? forwardMarker.forward : transform.forward;
        bool openedIn = Vector3.Dot(forward, transform.position - mutantPosition) > 0f;
        ForceOpen(openedIn);
        Debug.Log($"[GateController] Gate '{gameObject.name}' forced open by fleeing mutant (locked: {IsLocked}).");
    }
}
