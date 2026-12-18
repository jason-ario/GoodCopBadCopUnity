using Unity.Netcode;
using UnityEngine;

public class StackOfFolders : Interactable
{
    [SerializeField] private PickableItemData folder;

    /// <summary>
    /// When false the stack is locked and cannot be interacted with.
    /// Defaults to true so the stack works normally outside of Day 1.
    /// On Day 1, <see cref="Day_01"/> locks it at start and unlocks it when the folder
    /// tutorial step begins.
    /// </summary>
    private readonly NetworkVariable<bool> _isInteractable = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    /// <summary>
    /// Locks or unlocks the stack. When locked, players cannot grab a folder from it.
    /// Safe to call from any client — forwards to the server if needed.
    /// </summary>
    public void SetInteractable(bool value)
    {
        // Guard: DayActivated can be called before NGO spawns scene NetworkObjects
        // (e.g. during a debug skip). Writing to the NetworkVariable before this object has
        // spawned is silently dropped by Netcode without erroring, which left this stack
        // stuck in whatever state it last held — mirrors the same guard on InkStamp.SetSlotInteractable.
        if (!IsSpawned) return;

        if (IsServer)
            WriteInteractableServer(value);
        else
            SetInteractableServerRpc(value);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetInteractableServerRpc(bool value) => WriteInteractableServer(value);

    /// <summary>
    /// Server-only write of <see cref="_isInteractable"/>. The stack is only ever tutorial-locked
    /// on Day 1; any lock request past Day 1 is rejected and logged with its call stack.
    /// </summary>
    private void WriteInteractableServer(bool value)
    {
        if (!value && TutorialGateRules.IsPastDay1)
        {
            Debug.LogWarning($"[StackOfFolders] Rejected lock of '{name}' on Day {TutorialGateRules.CurrentDay} — the folder stack is never locked after Day 1. Caller:\n{System.Environment.StackTrace}", this);
            value = true;
        }

        // Every server-side lock is logged with its caller so a "stack is locked" report can be
        // traced to whoever re-locked it (Day 1 start vs. a stray client/late-join request).
        if (!value && _isInteractable.Value)
            Debug.Log($"[StackOfFolders] Server locking '{name}' on Day {TutorialGateRules.CurrentDay}. Caller:\n{System.Environment.StackTrace}", this);

        _isInteractable.Value = value;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Self-heal for resumed saves: never start Day 2+ with a tutorial-locked stack.
        if (IsServer && TutorialGateRules.IsPastDay1 && !_isInteractable.Value)
            _isInteractable.Value = true;
    }

    protected override string DefaultInteractVerb => Loc.N("Take folder");

    public override void Interact(PlayerInteractionController player)
    {
        if (!_isInteractable.Value)
        {
            Debug.Log($"[StackOfFolders] Interact ignored — stack is locked (Day {TutorialGateRules.CurrentDay}).", this);
            return;
        }

        base.Interact(player);

        player.pickupController.SpawnAndPickUp(folder, transform);
    }
}
