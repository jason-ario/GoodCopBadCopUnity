using GoodCopBadCop.Broadcast;

// Local interaction target. The scene ShiftManager owns replication and validates reach.
public sealed class RadioTransmitter : Interactable
{
    public bool IsRelay;
    public TunerPanel Panel;

    public override bool IsInteractable => ShiftManager.Instance != null && !DiegeticViewController.IsAnyViewActive &&
        (IsRelay ? ShiftManager.Instance.Broadcast.Phase == RadioPhase.Tower :
            ShiftManager.Instance.Broadcast.Phase is RadioPhase.Tuning or RadioPhase.Visited ||
            ShiftManager.Instance.Broadcast.CanOverload(ShiftManager.Instance.NetworkManager.ServerTime.Time));

    public override string GetInteractVerb(PlayerInteractionController player) =>
        IsRelay ? Loc.N("Tune tower relay") :
        ShiftManager.Instance.Broadcast.Fighting ? Loc.N("Overload speakers") :
        ShiftManager.Instance.Broadcast.Phase == RadioPhase.Tuning ? Loc.N("Tune transmitter") :
        ShiftManager.Instance.Broadcast.Disabled ? Loc.N("Restore transmission") : Loc.N("Cut transmission");

    public override void Interact(PlayerInteractionController player)
    {
        if (!IsInteractable) return;
        var shift = ShiftManager.Instance;
        if (shift.Broadcast.Fighting) { shift.OverloadStudioRpc(); return; }
        if (shift.Broadcast.NeedsTuning)
        {
            GetComponent<RadioTuner>().OpenPanel(player);
            return;
        }
        shift.SwitchTransmitterServerRpc(!shift.Broadcast.Disabled);
    }
}
