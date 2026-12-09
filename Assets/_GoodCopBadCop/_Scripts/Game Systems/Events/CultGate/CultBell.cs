using UnityEngine;

/// <summary>
/// Local, purely cosmetic swinging/ringing bell for the Day 5 gate disturbance
/// (<see cref="CultGateEvent"/>). Not networked: the event broadcasts each strike to every peer
/// and each peer swings and rings its own copy.
///
/// The bell model's meshes are all pivoted at the model origin, so on Awake this builds a
/// "Bell Swing Pivot" at the top-centre of the swing parts' combined bounds and reparents them
/// under it. Each <see cref="Strike"/> kicks a damped pendulum about <see cref="_swingAxis"/>
/// (in this object's local space) and plays a ring clip.
/// </summary>
public class CultBell : MonoBehaviour
{
    [Header("Swing")]
    [Tooltip("Parts that swing together as one rigid bell (the bell body and anything hanging from it).")]
    [SerializeField] private Transform[] _swingParts;

    [Tooltip("Swing axis in this object's local space.")]
    [SerializeField] private Vector3 _swingAxis = Vector3.right;

    [Tooltip("Extra offset (local space, metres) applied to the auto-computed pivot at the top of the bell.")]
    [SerializeField] private Vector3 _pivotOffset = Vector3.zero;

    [Tooltip("Angular velocity (deg/s) added by each strike. Strikes alternate direction.")]
    [SerializeField] private float _strikeImpulse = 120f;

    [Tooltip("Pendulum spring stiffness — higher swings back faster.")]
    [SerializeField] private float _stiffness = 22f;

    [Tooltip("Pendulum damping — higher settles sooner.")]
    [SerializeField] private float _damping = 1.4f;

    [Tooltip("Swing angle limit (degrees).")]
    [SerializeField] private float _maxAngle = 30f;

    [Header("Audio")]
    [SerializeField] private AudioSource _audioSource;
    [SerializeField] private AudioClip[] _ringClips;
    [SerializeField, Range(0f, 1f)] private float _ringVolume = 1f;
    [SerializeField] private Vector2 _pitchRange = new Vector2(0.94f, 1.04f);

    private Transform _pivot;
    private Quaternion _pivotRest;
    private Vector3 _restCenterLocal;
    private Vector3 _restSizeLocal;
    private bool _hasCenter;
    private float _angle;
    private float _velocity;
    private float _nextStrikeSign = 1f;

    /// <summary>World-space centre of the bell at rest (falls back to this transform's position).</summary>
    public Vector3 BellCenter
    {
        get
        {
            BuildPivot();
            return _hasCenter ? transform.TransformPoint(_restCenterLocal) : transform.position;
        }
    }

    /// <summary>
    /// The swinging bell's resting bounds in this object's local space (centre and size).
    /// Used by <see cref="CultBellInteractable"/> to fit its interact collider. False if no swing renderers.
    /// </summary>
    public bool TryGetRestBoundsLocal(out Vector3 center, out Vector3 size)
    {
        BuildPivot();
        center = _restCenterLocal;
        size = _restSizeLocal;
        return _hasCenter;
    }

    private void Awake() => BuildPivot();

    private void BuildPivot()
    {
        if (_pivot != null || _swingParts == null || _swingParts.Length == 0) return;

        bool found = false;
        Bounds bounds = default;
        foreach (Transform part in _swingParts)
        {
            if (part == null) continue;
            foreach (Renderer r in part.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                if (!found) { bounds = r.bounds; found = true; }
                else bounds.Encapsulate(r.bounds);
            }
        }

        if (!found)
        {
            Debug.LogWarning("[CultBell] No renderers under the swing parts — the bell won't swing.", this);
            return;
        }

        _restCenterLocal = transform.InverseTransformPoint(bounds.center);
        Vector3 localSize = transform.InverseTransformVector(bounds.size);
        _restSizeLocal = new Vector3(Mathf.Abs(localSize.x), Mathf.Abs(localSize.y), Mathf.Abs(localSize.z));
        _hasCenter = true;

        var pivotGo = new GameObject("Bell Swing Pivot");
        _pivot = pivotGo.transform;
        _pivot.SetParent(transform, false);
        _pivot.position = new Vector3(bounds.center.x, bounds.max.y, bounds.center.z) + transform.TransformVector(_pivotOffset);
        _pivot.localRotation = Quaternion.identity;
        _pivotRest = _pivot.localRotation;

        foreach (Transform part in _swingParts)
            if (part != null) part.SetParent(_pivot, true);
    }

    /// <summary>Local. Kicks the bell and plays a ring. <paramref name="intensity"/> scales the swing.</summary>
    public void Strike(float intensity = 1f)
    {
        _velocity += _nextStrikeSign * _strikeImpulse * Mathf.Max(0f, intensity);
        _nextStrikeSign = -_nextStrikeSign;

        if (_audioSource != null && _ringClips != null && _ringClips.Length > 0)
        {
            AudioClip clip = _ringClips[Random.Range(0, _ringClips.Length)];
            if (clip != null)
            {
                _audioSource.pitch = Random.Range(_pitchRange.x, _pitchRange.y);
                _audioSource.PlayOneShot(clip, _ringVolume);
            }
        }
    }

    /// <summary>Local. Stops the swing immediately and returns the bell to rest.</summary>
    public void ResetBell()
    {
        _angle = 0f;
        _velocity = 0f;
        _nextStrikeSign = 1f;
        if (_pivot != null) _pivot.localRotation = _pivotRest;
    }

    private void Update()
    {
        if (_pivot == null) return;
        if (Mathf.Abs(_angle) < 0.01f && Mathf.Abs(_velocity) < 0.01f) return;

        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        float accel = -_stiffness * _angle - _damping * _velocity;
        _velocity += accel * dt;
        _angle += _velocity * dt;

        if (Mathf.Abs(_angle) > _maxAngle)
        {
            _angle = Mathf.Sign(_angle) * _maxAngle;
            _velocity *= -0.3f;
        }

        Vector3 axis = _swingAxis.sqrMagnitude > 0.0001f ? _swingAxis.normalized : Vector3.right;
        _pivot.localRotation = _pivotRest * Quaternion.AngleAxis(_angle, axis);
    }
}
