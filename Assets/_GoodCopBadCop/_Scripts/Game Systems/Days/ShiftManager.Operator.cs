using GoodCopBadCop.Broadcast;
using Unity.Netcode;
using UnityEngine;

public partial class ShiftManager
{
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void RestoreStudioPowerRpc(RpcParams rpc = default)
    {
        if (Broadcast.Phase != RadioPhase.Breaker || !Broadcast.GateUnlocked || !_studio || !_studio.Breaker ||
            !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client) ||
            !client.PlayerObject || !client.PlayerObject.TryGetComponent<PlayerHealth>(out var hp) || hp.IsDead ||
            (client.PlayerObject.transform.position - _studio.Breaker.transform.position).sqrMagnitude > 16f) return;
        SetRadioPhase(RadioPhase.Patching);
    }

    // Host only. The studio's normal visit tick runs even if nobody is at the panel.
    private void TickOperator()
    {
        var state = Broadcast;
        if (!_announcer || !_announcer.IsSpawned || _announcer.IsDead)
        {
            // An externally removed NPC must not strand the team at a locked relay.
            state.LoseOperator();
            _radio.Value = state;
            CompleteRadioVisit();
            return;
        }
        double now = NetworkManager.ServerTime.Time;
        if (!state.Released)
        {
            if (now < state.BreakAt) return;
            // The visit tick can arrive up to .2s after the scheduled snap.
            // Time the desk impact from the actual start of the breakout clip.
            state.BreakAt = now;
            state.Released = true;
            _radio.Value = state;
            _announcer.ReleaseOperator(NetworkManager.ConnectedClientsList.Count);
            return;
        }
        if (!state.DeskBroken) return;
        if (!state.Enraged && _announcer.BossHealthNormalized <= .5f)
        {
            state.Enraged = true;
            state.ScreamAt = now;
            _radio.Value = state;
            _announcer.EnrageOperator();
        }
        else if (_announcer.OperatorCanScream && now - System.Math.Max(state.BreakAt, state.ScreamAt) > 13 &&
                 now - state.OverloadAt > 4)
        {
            state.ScreamAt = now;
            _radio.Value = state;
            _announcer.PauseOperator(1.55f, true);
        }
    }

    internal bool IsStudioFurniture(Transform part) => _studio && _studio.IsFurniture(part);

    internal void CheckStudioDamage(double now)
    {
        var state = Broadcast;
        if (!IsServer || !state.Released || !_studio) return;
        int broken = _studio.CollectDamage(state, _announcer);
        if (broken == state.BrokenProps) return;
        state.BrokenProps = broken;
        state.ImpactAt = now;
        _radio.Value = state;
        SaveRadio();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void OverloadStudioRpc(RpcParams rpc = default)
    {
        var state = Broadcast;
        double now = NetworkManager.ServerTime.Time;
        if (!state.CanOverload(now) || !_announcer || _announcer.IsDead ||
            !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client) ||
            !client.PlayerObject || !client.PlayerObject.TryGetComponent<PlayerHealth>(out var health) ||
            health.IsDead || (client.PlayerObject.transform.position - _studio.Switch.position).sqrMagnitude > 16f ||
            (_announcer.transform.position - _studio.Switch.position).sqrMagnitude > 18f * 18f) return;
        state.OverloadAt = now;
        _radio.Value = state;
        _announcer.PauseOperator(3.6f, false);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void StruggleFreeRpc(RpcParams rpc = default)
    {
        if (Broadcast.Fighting && _announcer &&
            NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client) &&
            client.PlayerObject) _announcer.TryShakeOff(client.PlayerObject.NetworkObjectId);
    }
}
