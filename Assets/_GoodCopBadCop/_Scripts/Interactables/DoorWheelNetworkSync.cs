using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>Replicate the wheel angle and its two hand contacts in the same network tick.</summary>
[RequireComponent(typeof(NetworkObject))]
[Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
public class DoorWheelNetworkSync : NetworkBehaviour
{
    private Transform _wheelTransform;
    private DiegeticOccupancy _occupancy;

    private struct WheelPose : INetworkSerializeByMemcpy
    {
        public ulong Operator;
        public float Z;
        public float Reach;
        public Vector4 Hands; // left and right angles, then left and right lift
    }

    private const ulong Nobody = ulong.MaxValue;
    private readonly NetworkVariable<WheelPose> _pose = new(new WheelPose { Operator = Nobody });
    private static readonly List<DoorWheelNetworkSync> Wheels = new();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetWheels() => Wheels.Clear();
    private WheelPose _sent;
    private bool _hasSent;

    public bool IsLocalAuthority { get; set; }
    internal Transform Wheel => _wheelTransform;
    internal Vector4 Hands => _pose.Value.Hands;
    internal float Reach => _pose.Value.Reach;

    public override void OnNetworkSpawn()
    {
        // The knob root is tilted to fit the hatch. Only spin the child used by input.
        var view = GetComponent<DoorWheelDiegeticController>();
        _wheelTransform = view.WheelTransform;
        _occupancy = view.Occupancy;
        _pose.OnValueChanged += ApplyPose;
        ApplyPose(default, _pose.Value);
        Wheels.Add(this);
    }

    public override void OnNetworkDespawn()
    {
        Wheels.Remove(this);
        _pose.OnValueChanged -= ApplyPose;
        _hasSent = IsLocalAuthority = false;
    }

    // Check both replicated values, including when the player spawns after the door.
    internal static DoorWheelNetworkSync OperatedBy(ulong client)
    {
        foreach (var wheel in Wheels)
            if (wheel && wheel._pose.Value.Operator == client && wheel._occupancy &&
                wheel._occupancy.IsOccupiedBy(client))
                return wheel;
        return null;
    }

    private void Update()
    {
        if (!IsLocalAuthority) _hasSent = false;
        if (!IsSpawned || !IsServer || _pose.Value.Operator == Nobody) return;
        if (_occupancy && _occupancy.IsOccupiedBy(_pose.Value.Operator)) return;
        // Covers normal release, rejection, and a disconnect during the turn.
        _pose.Value = new WheelPose { Z = _pose.Value.Z, Operator = Nobody };
    }

    internal void PublishPose(Vector4 hands, float reach)
    {
        if (!IsSpawned || !_wheelTransform) return;
        float z = _wheelTransform.localEulerAngles.z;
        if (_hasSent && _sent.Z == z && _sent.Reach == reach && _sent.Hands == hands) return;
        _hasSent = true;
        _sent = new WheelPose { Z = z, Reach = reach, Hands = hands };
        PublishPoseRpc(z, hands, reach);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void PublishPoseRpc(float z, Vector4 hands, float reach, RpcParams rpc = default)
    {
        ulong sender = rpc.Receive.SenderClientId;
        if (!_occupancy || !_occupancy.IsOccupiedBy(sender)) return;
        if (!(z >= 0 && z <= 360 && reach >= 0 && reach <= 1 &&
              Mathf.Abs(hands.x) <= 60 && Mathf.Abs(hands.y) <= 60 &&
              hands.z >= 0 && hands.z <= 1 && hands.w >= 0 && hands.w <= 1)) return;
        _pose.Value = new WheelPose { Operator = sender, Z = z, Hands = hands, Reach = reach };
    }

    private void ApplyPose(WheelPose previous, WheelPose current)
    {
        if (IsLocalAuthority || !_wheelTransform) return;
        Vector3 angles = _wheelTransform.localEulerAngles;
        angles.z = current.Z;
        _wheelTransform.localEulerAngles = angles;
    }
}
