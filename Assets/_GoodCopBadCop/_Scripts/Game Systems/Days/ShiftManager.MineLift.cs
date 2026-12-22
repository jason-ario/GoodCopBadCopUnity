using Unity.Netcode;

public partial class ShiftManager
{
    private readonly NetworkVariable<double> _liftDeparture = new();
    public MineLift.Journey LiftJourney => new(_liftDeparture.Value, NetworkManager.ServerTime.Time);

    [Rpc(SendTo.Server)]
    public void RequestLiftServerRpc(MineLiftButton.Control station, RpcParams rpc = default)
    {
        var lift = UnityEngine.Object.FindAnyObjectByType<MineLift>();
        var trip = LiftJourney;
        if (!lift || !trip.Accepts(station) ||
            !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client)) return;

        var player = client.PlayerObject;
        var button = station == MineLiftButton.Control.Cage ? lift.Panel :
            station == MineLiftButton.Control.Mine ? lift.LowerCall : lift.UpperCall;
        if (!player || (player.transform.position - button.transform.position).sqrMagnitude > 16f ||
            (player.TryGetComponent<PlayerHealth>(out var health) && health.IsDead) ||
            (station == MineLiftButton.Control.Cage && !lift.Inside(player.transform.position))) return;

        foreach (var peer in NetworkManager.ConnectedClientsList)
            if (peer.PlayerObject && lift.InDoorway(peer.PlayerObject.transform.position)) return;

        _liftDeparture.Value = (trip.GoingUp ? -1 : 1) * (NetworkManager.ServerTime.Time + 1);
    }
}
