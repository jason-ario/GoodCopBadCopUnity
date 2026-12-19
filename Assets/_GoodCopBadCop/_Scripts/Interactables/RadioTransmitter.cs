using GoodCopBadCop.Broadcast;

// Local interaction target. The scene ShiftManager owns replication and validates reach.
public sealed class RadioTransmitter : Interactable
{
    public bool IsRelay;
    public TunerPanel Panel;
    private RadioTuner _tuner;

    public override bool IsInteractable => ShiftManager.Instance != null && !RadioTuner.IsOpen &&
        (IsRelay ? ShiftManager.Instance.Broadcast.Phase == RadioPhase.Tower :
            ShiftManager.Instance.Broadcast.Phase is RadioPhase.Tuning or RadioPhase.Visited);

    public override string GetInteractVerb(PlayerInteractionController player) =>
        IsRelay ? Loc.N("Tune tower relay") :
        ShiftManager.Instance.Broadcast.Phase == RadioPhase.Tuning ? Loc.N("Tune transmitter") :
        ShiftManager.Instance.Broadcast.Disabled ? Loc.N("Restore transmission") : Loc.N("Cut transmission");

    public override void Interact(PlayerInteractionController player)
    {
        if (!IsInteractable) return;
        var shift = ShiftManager.Instance;
        if (shift.Broadcast.NeedsTuning)
        {
            if (_tuner == null) _tuner = gameObject.AddComponent<RadioTuner>();
            _tuner.Open(player, Panel, IsRelay);
            return;
        }
        shift.SwitchTransmitterServerRpc(!shift.Broadcast.Disabled);
    }
}
