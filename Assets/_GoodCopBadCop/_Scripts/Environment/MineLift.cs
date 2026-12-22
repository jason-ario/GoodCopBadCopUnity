using UnityEngine;

// The scene ShiftManager replicates one departure time. Each peer animates the same
// journey and carries only its locally controlled character.
[DefaultExecutionOrder(-100)]
public sealed class MineLift : MonoBehaviour
{
    public Transform Cage, LowerGate, UpperGate, Rope;
    public BoxCollider LowerGuard, UpperGuard;
    public MineLiftButton LowerCall, UpperCall, Panel;
    public AudioSource Motor, Latch;

    public const float GateTime = 1f, TravelTime = 9f;
    public const float Duration = TravelTime + GateTime * 2;
    private bool _initialized, _moving;

    void OnEnable() => _initialized = false;

    public readonly struct Journey
    {
        public readonly float Height, LowerOpen, UpperOpen;
        public readonly bool Busy, GoingUp;

        // Zero is parked underground. The sign records direction, including for late joins.
        public Journey(double departure, double now)
        {
            GoingUp = departure > 0;
            float elapsed = departure == 0 ? Duration : (float)(now - (System.Math.Abs(departure) - 1));
            Busy = elapsed < Duration;
            float travel = (elapsed - GateTime) / TravelTime;
            float closing = Mathf.SmoothStep(1, 0, elapsed / GateTime);
            float opening = Mathf.SmoothStep(0, 1, (elapsed - GateTime - TravelTime) / GateTime);
            Height = Mathf.SmoothStep(0, 1, GoingUp ? travel : 1 - travel);
            LowerOpen = GoingUp ? closing : opening;
            UpperOpen = GoingUp ? opening : closing;
        }

        public bool Accepts(MineLiftButton.Control control) => !Busy &&
            (control == MineLiftButton.Control.Cage ||
             control == (GoingUp ? MineLiftButton.Control.Mine : MineLiftButton.Control.Surface));
    }

    public bool InDoorway(Vector3 position)
    {
        var offset = position - Cage.position;
        return Mathf.Abs(offset.y) < 3 && Mathf.Abs(offset.x + 2.18f) < .75f && Mathf.Abs(offset.z) < 2.2f;
    }

    public bool Inside(Vector3 position)
    {
        var offset = position - Cage.position;
        return offset.y > -.3f && offset.y < 3.8f && Mathf.Abs(offset.x) < 2.05f && Mathf.Abs(offset.z) < 2.05f;
    }

    void Update()
    {
        var shift = ShiftManager.Instance;
        if (!shift || !shift.IsSpawned) return;
        var trip = shift.LiftJourney;
        if (_initialized && !_moving && !trip.Busy && Mathf.Approximately(Cage.position.y,
                trip.GoingUp ? UpperGuard.transform.position.y : LowerGuard.transform.position.y)) return;

        var local = PlayerInstance.Instance;
        Apply(trip, _initialized && local ? local.GetComponent<CharacterController>() : null);
        if (trip.Busy != _moving)
        {
            if (trip.Busy) Motor.Play();
            else Motor.Stop();
            if (_initialized) Latch.Play();
        }
        _initialized = true;
        _moving = trip.Busy;
    }

    public void Apply(Journey trip, CharacterController rider)
    {
        Vector3 bottom = LowerGuard.transform.position, top = UpperGuard.transform.position;
        LowerGate.position = bottom + Vector3.up * (3.65f * trip.LowerOpen);
        UpperGate.position = top + Vector3.up * (3.65f * trip.UpperOpen);
        LowerGuard.enabled = trip.Busy || trip.GoingUp;
        UpperGuard.enabled = trip.Busy || !trip.GoingUp;

        var next = Vector3.Lerp(bottom, top, trip.Height);
        var delta = next - Cage.position;
        bool carrying = rider && rider.enabled && Inside(rider.transform.position);
        if (carrying && delta.y > 0) rider.Move(delta);
        Cage.position = next;
        Rope.position = next + Vector3.up * 4.2f;
        Rope.localScale = new Vector3(1, top.y + 6.8f - Rope.position.y, 1);
        Physics.SyncTransforms();
        if (carrying && delta.y < 0) rider.Move(delta);
    }
}
