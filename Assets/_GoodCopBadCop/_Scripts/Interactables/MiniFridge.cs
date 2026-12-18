using Unity.Netcode;
using UnityEngine;

public class MiniFridge : Interactable
{
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip fridgeOpenSound;
    [SerializeField] private AudioClip fridgeCloseSound;
    [SerializeField] private Animator animator;
    [SerializeField] private ElectricityController _electricityController;
    [SerializeField] private MiniFridgeDiegeticController _diegeticController;

    [Tooltip("Tracks whether another player is currently using this fridge's diegetic view.")]
    [SerializeField] private DiegeticOccupancy _occupancy;

    /// <summary>True when the fridge has an electricity source and that source is powered on.</summary>
    public bool IsPowered => _electricityController != null && _electricityController.IsPowerOn;

    private NetworkVariable<bool> _isOpen = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _isOpen.OnValueChanged += OnFridgeStateChanged;

        // Sync visual state on late join.
        animator.SetBool("Open", _isOpen.Value);
    }

    public override void OnNetworkDespawn()
    {
        _isOpen.OnValueChanged -= OnFridgeStateChanged;
    }

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (!string.IsNullOrEmpty(interactVerb)) return interactVerb;
        return _isOpen.Value ? Loc.N("Close") : Loc.N("Open");
    }

    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);

        if (_diegeticController != null && !_isOpen.Value)
        {
            // Same leak guard as ToolsLocker: the view won't open during dialogue, so don't
            // claim occupancy or open the door for a view that never appears.
            if (DiegeticViewController.IsLocalPlayerInDialogue())
                return;

            if (_occupancy != null && !_occupancy.TryClaim(player, _diegeticController))
                return;

            if (!_diegeticController.Open(player, this))
            {
                _occupancy?.Release();
                return;
            }

            // Open the door and enter the diegetic view together.
            RequestOpenServerRpc();
        }
        else
        {
            // No controller assigned, or door is already open — plain toggle.
            ToggleFridgeServerRpc();
        }
    }

    /// <summary>
    /// Closes the fridge door over the network and releases occupancy.
    /// Called by <see cref="MiniFridgeDiegeticController"/> when the player exits the view.
    /// </summary>
    public void RequestClose()
    {
        if (_isOpen.Value)
            RequestCloseServerRpc();

        _occupancy?.Release();
    }

    // ─── ServerRpcs ──────────────────────────────────────────────────────────

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleFridgeServerRpc()
    {
        _isOpen.Value = !_isOpen.Value;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestOpenServerRpc()
    {
        _isOpen.Value = true;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestCloseServerRpc()
    {
        _isOpen.Value = false;
    }

    // ─── Callbacks ───────────────────────────────────────────────────────────

    private void OnFridgeStateChanged(bool oldValue, bool newValue)
    {
        animator.SetBool("Open", newValue);
        audioSource.PlayOneShot(newValue ? fridgeOpenSound : fridgeCloseSound);
    }
}
