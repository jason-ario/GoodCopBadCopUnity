using UnityEngine;

/// <summary>Measures actual downward travel from the apex of a single airborne arc.</summary>
public struct PlayerFall
{
    private const float SafeDrop = 4f;
    private const float DamagePerMeter = 6f;
    private float _distance;
    private float _lastHeight;

    // Keep the contact move's distance available until the next grounding probe.
    public float DropDistance { get; private set; }

    // Start reaching out before a damaging impact, but ignore stairs and ordinary hops.
    public bool LongFall => _distance >= 2f;

    public bool GroundedForAnimation { get; private set; }

    // A tread edge can miss the ground probe even as the capsule steps up.
    // Carry existing support across one step, but never through jump takeoff.
    public void UpdateAnimationGrounding(bool probed, bool landed, float requestedY, float stepOffset)
    {
        GroundedForAnimation = landed || (requestedY <= 0f &&
            (probed || (GroundedForAnimation && DropDistance <= stepOffset)));
    }

    // Only count movement performed by the capsule. Teleports and scripted relocations
    // between moves must not turn the next step into a damaging fall.
    public int RecordMove(float before, float after, bool landed)
    {
        if (Mathf.Abs(before - _lastHeight) > .5f || after > before) _distance = 0;
        _lastHeight = after;
        _distance += Mathf.Max(0, before - after);
        DropDistance = _distance;
        if (!landed) return 0;

        int damage = Mathf.CeilToInt(Mathf.Max(0, _distance - SafeDrop) * DamagePerMeter);
        _distance = 0;
        return damage;
    }
}
