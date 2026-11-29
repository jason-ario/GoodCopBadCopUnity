using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Marks a transform (player, NPC, thrown object) as something that pushes the
/// ground fog around. Velocity is derived from the transform delta each frame,
/// so it works for local and remote networked objects alike (purely visual,
/// client-side). Read by <see cref="GroundFogInteractionMap"/>.
/// </summary>
public class GroundFogInteractor : MonoBehaviour
{
    public static readonly List<GroundFogInteractor> Active = new List<GroundFogInteractor>();

    [Tooltip("Radius (m) of fog disturbed around this object.")]
    [SerializeField] private float radius = 0.9f;

    [Tooltip("How much fog is cleared while standing still (0-1).")]
    [Range(0f, 1f)]
    [SerializeField] private float idleClear = 0.35f;

    [Tooltip("How much fog is cleared at full speed (0-1).")]
    [Range(0f, 1f)]
    [SerializeField] private float movingClear = 1f;

    [Tooltip("Speed (m/s) treated as full speed (running).")]
    [SerializeField] private float fullSpeed = 6f;

    [Tooltip("Multiplier on the velocity pushed into the fog.")]
    [SerializeField] private float pushMultiplier = 1f;

    [Tooltip("Ignore this interactor when it is more than this many meters above the fog map follow height (e.g. on a roof). 0 = never ignore.")]
    [SerializeField] private float maxHeightAboveGround = 0f;

    private Vector3 _lastPosition;
    private Vector3 _smoothedVelocity;

    public float Radius => radius;
    public float MaxHeightAboveGround => maxHeightAboveGround;
    public Vector3 Velocity => _smoothedVelocity * pushMultiplier;

    public float Strength
    {
        get
        {
            float t = fullSpeed > 0.001f ? Mathf.Clamp01(_smoothedVelocity.magnitude / fullSpeed) : 1f;
            return Mathf.Lerp(idleClear, movingClear, t);
        }
    }

    private void OnEnable()
    {
        _lastPosition = transform.position;
        _smoothedVelocity = Vector3.zero;
        if (!Active.Contains(this)) Active.Add(this);
    }

    private void OnDisable()
    {
        Active.Remove(this);
    }

    private void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        Vector3 pos = transform.position;
        Vector3 rawVelocity = (pos - _lastPosition) / dt;
        _lastPosition = pos;

        // Teleport guard.
        if (rawVelocity.sqrMagnitude > 50f * 50f) rawVelocity = Vector3.zero;

        _smoothedVelocity = Vector3.Lerp(_smoothedVelocity, rawVelocity, 1f - Mathf.Exp(-12f * dt));
    }
}
