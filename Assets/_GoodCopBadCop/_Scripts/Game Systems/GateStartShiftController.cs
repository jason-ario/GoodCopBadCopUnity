using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Controls the start-shift gate.
/// Before the intro cutscene completes, interacting opens the start-shift screen.
/// Once the intro cutscene is done (<see cref="ShiftManager.OnShiftReady"/> fires),
/// the gate behaves like a standard gate — toggling open and closed, synced across the network.
/// Triggered by the Interact key (E / gamepad West), which works whether or not the player
/// is holding an item.
/// </summary>
public class GateStartShiftController : Interactable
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

    // Server-authoritative completion state. Until the Day 1 intro finishes, every player
    // interaction opens that player's own start-shift screen rather than toggling this gate.
    private readonly NetworkVariable<bool> _introComplete = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    [Header("Gate Animation")]
    [SerializeField] private Animator gateAnimator;
    [SerializeField] private Transform forwardMarker;

    [Header("Gate Audio")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip doorOpenClip;
    [SerializeField] private AudioClip doorCloseClip;
    [Tooltip("Distance (m) within which gate sounds play at full volume.")]
    [SerializeField, Min(0f)] private float audioMinDistance = 1f;
    [Tooltip("Distance (m) at which gate sounds fade to silence (linear rolloff).")]
    [SerializeField, Min(0.1f)] private float audioMaxDistance = 12f;

    [Header("Gate Settings")]
    [SerializeField] private float waitDelay = 0.5f;

    private bool _beingInteractedWith = false;

    public bool IsOpen => _gateOpen.Value;

    public override bool IsInteractable => base.IsInteractable && HasCampaignStarted;

    private bool HasCampaignStarted =>
        GameManager.Instance != null && GameManager.Instance.HasGameStarted;

    protected override void Awake()
    {
        base.Awake();
        // Gate sounds are replicated to every client; keep them positional and short-range
        // so players far from the gate don't hear it.
        SpatialAudioUtility.ConfigureShortRange3D(audioSource, audioMinDistance, audioMaxDistance);
    }

    private void Update()
    {
        // While the gate is actively swinging open/closed, the Animator keeps moving the
        // BoxCollider's ancestor Transform every frame. Physics.autoSyncTransforms is
        // disabled project-wide, so PhysX's cached collider pose would otherwise lag behind
        // for the whole transition, making the gate briefly (or, if interrupted, permanently)
        // un-raycastable. Force a sync for the duration of the transition only, to avoid
        // paying this cost every frame while the gate is idle.
        if (gateAnimator != null && gateAnimator.IsInTransition(0))
            Physics.SyncTransforms();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _gateOpen.OnValueChanged += OnGateStateChanged;
        _openedIn.OnValueChanged += OnOpenDirectionChanged;

        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnShiftReady += OnIntroComplete;
        CampaignManager.OnDayChanged += OnDayChanged;

        // A gate which becomes visible after campaign initialization must immediately reflect
        // that all days after Day 1 use regular gate interaction.
        if (IsServer && CampaignManager.Instance != null)
            _introComplete.Value = CampaignManager.Instance.CurrentDay != 1;

        // Sync visual state on late join.
        ApplyGateVisuals(_gateOpen.Value, _openedIn.Value);
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        _gateOpen.OnValueChanged -= OnGateStateChanged;
        _openedIn.OnValueChanged -= OnOpenDirectionChanged;

        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnShiftReady -= OnIntroComplete;
        
        CampaignManager.OnDayChanged -= OnDayChanged;
    }

    private void OnDayChanged(int day)
    {
        // The Day 1 start-shift screen remains available to every player until the intro ends.
        if (!IsServer) return;
        _introComplete.Value = day != 1;

        // Reset the gate to closed for the new day without the close SFX.
        ResetSilently();
    }

    /// <summary>
    /// Resets the gate to its closed state on all clients without playing the close sound.
    /// Must be called on the server.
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

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (!string.IsNullOrEmpty(interactVerb)) return interactVerb;
        if (IsDayOneIntroPending()) return Loc.N("Start shift");
        return _gateOpen.Value ? Loc.N("Close") : Loc.N("Open");
    }

    public override void Interact(PlayerInteractionController player)
    {
        if (!HasCampaignStarted)
            return;

        base.Interact(player);

        if (IsDayOneIntroPending())
        {
            RequestStartShiftScreenServerRpc();
            return;
        }

        if (!_beingInteractedWith)
            StartCoroutine(WaitAndToggleGate(player));
    }

    private bool IsDayOneIntroPending()
    {
        return CampaignManager.Instance != null &&
               CampaignManager.Instance.CurrentDay == 1 &&
               !_introComplete.Value;
    }

    private bool CanOfferDayOneStartShift() =>
        HasCampaignStarted && IsDayOneIntroPending() &&
        // Server-side: once a player has started the intro, don't hand out new start-shift screens.
        (ShiftManager.Instance == null || !ShiftManager.Instance.IsIntroCutsceneInProgress);

    private bool CanToggleGate() =>
        HasCampaignStarted && !IsDayOneIntroPending();

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestStartShiftScreenServerRpc(RpcParams rpcParams = default)
    {
        if (!CanOfferDayOneStartShift())
            return;

        ClientRpcParams targetPlayer = new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
        };
        OpenStartShiftScreenClientRpc(targetPlayer);
    }

    [ClientRpc]
    private void OpenStartShiftScreenClientRpc(ClientRpcParams clientRpcParams = default)
    {
        UIController.Instance?.OpenStartShiftScreen();
    }

    private IEnumerator WaitAndToggleGate(PlayerInteractionController player)
    {
        _beingInteractedWith = true;
        player.playerAnimationController.OpenDoor();

        // Determine open direction before the delay so local prediction is correct.
        bool openedIn = true;
        if (forwardMarker != null)
        {
            Vector3 doorForward = forwardMarker.forward;
            Vector3 playerToDoor = transform.position - player.transform.position;
            openedIn = Vector3.Dot(doorForward, playerToDoor) > 0f;
        }

        bool willBeOpen = !_gateOpen.Value;

        if (willBeOpen && audioSource != null && doorOpenClip != null)
            PlayGateSoundClientRpc(true);

        // Apply visuals immediately — the animation must play the instant the player
        // interacts, with no delay, on the interacting client's own prediction.
        ApplyGateVisuals(willBeOpen, openedIn);
        if (!willBeOpen && audioSource != null && doorCloseClip != null)
            audioSource.PlayOneShot(doorCloseClip);

        ToggleGateServerRpc(openedIn, NetworkManager.Singleton.LocalClientId);

        yield return new WaitForSeconds(waitDelay);
        _beingInteractedWith = false;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleGateServerRpc(bool openedIn, ulong senderClientId)
    {
        if (!CanToggleGate())
        {
            SendGateStateToClientRpc(_gateOpen.Value, _openedIn.Value, new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { senderClientId } }
            });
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

    [ClientRpc]
    private void SendGateStateToClientRpc(bool isOpen, bool openedIn, ClientRpcParams clientRpcParams = default)
    {
        ApplyGateVisuals(isOpen, openedIn);
    }

    /// <summary>Applies gate visuals on all clients except the one that predicted locally.</summary>
    [ClientRpc]
    private void BroadcastGateStateClientRpc(bool isOpen, bool openedIn, ulong excludeClientId)
    {
        if (NetworkManager.Singleton.LocalClientId == excludeClientId) return;

        ApplyGateVisuals(isOpen, openedIn);
        if (!isOpen && audioSource != null && doorCloseClip != null)
            audioSource.PlayOneShot(doorCloseClip);
    }

    [ClientRpc]
    private void PlayGateSoundClientRpc(bool opening)
    {
        if (audioSource == null) return;
        audioSource.PlayOneShot(opening ? doorOpenClip : doorCloseClip);
    }

    private void OnGateStateChanged(bool oldValue, bool newValue)
    {
    }

    private void OnOpenDirectionChanged(bool oldValue, bool newValue) { }

    private void ApplyGateVisuals(bool isOpen, bool openedIn)
    {
        gateAnimator.SetBool("OpenedIn", isOpen && openedIn);
        gateAnimator.SetBool("OpenedOut", isOpen && !openedIn);

        // The interactable BoxCollider (on a child of this Animator's hierarchy) is
        // physically moved by the gate-open/close animation. Physics.autoSyncTransforms
        // is disabled project-wide (see ProjectSettings/DynamicsManager.asset), so PhysX's
        // cached collider pose does not update on its own when the Animator moves the
        // Transform. Without this call, the collider silently goes stale as soon as the
        // gate is toggled once, and Physics.Raycast in PlayerInteractionController stops
        // registering hits against it even though it still looks correct visually.
        Physics.SyncTransforms();
    }

    /// <summary>Opens the gate on all clients. Must be called on the server.</summary>
    public void OpenGate()
    {
        if (!IsServer) return;
        _openedIn.Value = true;
        _gateOpen.Value = true;
        BroadcastGateStateClientRpc(true, true, ulong.MaxValue);
    }

    /// <summary>Closes the gate on all clients. Must be called on the server.</summary>
    public void CloseGate()
    {
        if (!IsServer) return;
        _gateOpen.Value = false;
        _openedIn.Value = false;
        BroadcastGateStateClientRpc(false, false, ulong.MaxValue);
    }

    /// <summary>
    /// Called when the intro cutscene ends. Switches the gate into simple open/close mode.
    /// </summary>
    private void OnIntroComplete()
    {
        if (IsServer)
            _introComplete.Value = true;
    }

    /// <summary>
    /// Forces the gate into post-intro state so interactions toggle it open/closed
    /// rather than opening the start-shift screen. Use this after debug skips that
    /// advance the day and reset <see cref="_introComplete"/>.
    /// </summary>
    public void ForceIntroComplete()
    {
        if (IsServer)
            _introComplete.Value = true;
    }
}
