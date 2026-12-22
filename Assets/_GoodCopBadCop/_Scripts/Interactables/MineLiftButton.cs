public sealed class MineLiftButton : Interactable
{
    public enum Control { Mine, Surface, Cage }
    public Control Station;

    public override bool IsInteractable => ShiftManager.Instance && ShiftManager.Instance.IsSpawned &&
        !DiegeticViewController.IsAnyViewActive && ShiftManager.Instance.LiftJourney.Accepts(Station);

    public override string GetInteractVerb(PlayerInteractionController player) =>
        Station != Control.Cage ? Loc.N("Call lift") :
        ShiftManager.Instance && ShiftManager.Instance.LiftJourney.GoingUp ?
            Loc.N("Descend to mine") : Loc.N("Ride to surface");

    public override void Interact(PlayerInteractionController player)
    {
        if (IsInteractable) ShiftManager.Instance.RequestLiftServerRpc(Station);
    }
}
