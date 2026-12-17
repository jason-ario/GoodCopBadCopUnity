using UnityEngine;

// Local interaction target. The scene ShiftManager owns replication and validates reach.
public sealed class RadioTransmitter : Interactable
{
    public override bool IsInteractable => ShiftManager.Instance != null && ShiftManager.Instance.Broadcast.Visiting;

    public override string GetInteractVerb(PlayerInteractionController player) =>
        ShiftManager.Instance.Broadcast.Disabled ? Loc.N("Restore transmission") : Loc.N("Cut transmission");

    public override void Interact(PlayerInteractionController player)
    {
        if (!IsInteractable) return;
        var shift = ShiftManager.Instance;
        shift.SwitchTransmitterServerRpc(!shift.Broadcast.Disabled);
    }
}
