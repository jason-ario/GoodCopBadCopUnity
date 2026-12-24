using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Trigger zone that increases the player's radiation accumulation rate
/// while they remain inside it. Attach to a GameObject with a Trigger Collider.
/// </summary>
[RequireComponent(typeof(Collider))]
public class RadiationHotspot : MonoBehaviour
{
    [Header("Hotspot Settings")]
    [Tooltip("Radiation units per second before mask protection.")]
    [SerializeField] private float bonusRadiationPerSecond = 4f;

    [Tooltip("Optional compound shape (Water/Void boxes). When set, players are tested against it by " +
             "position instead of using trigger callbacks, and every player inside is affected.")]
    [SerializeField] private GoodCopBadCop.EnvironmentSystem.WaterVolume shape;

    [Header("Events")]
    public UnityEvent OnPlayerEnter;
    public UnityEvent OnPlayerExit;

    private Collider _volume;
    private readonly System.Collections.Generic.List<PlayerRadiation> _inside = new();

    private void Awake()
    {
        _volume = GetComponent<Collider>();
        _volume.isTrigger = true;
    }

    // Test the root once per officer, including players spawning or teleporting into the volume.
    public bool Contains(Vector3 position)
    {
        if (shape) return shape.Contains(position);
        if (!_volume) _volume = GetComponent<Collider>();
        return _volume.enabled && _volume.bounds.Contains(position) &&
               (_volume.ClosestPoint(position) - position).sqrMagnitude < .000001f;
    }

    private void Update()
    {
        var network = NetworkManager.Singleton;
        if (!network || !network.IsServer) return;

        for (int i = _inside.Count - 1; i >= 0; i--)
        {
            var previous = _inside[i];
            if (previous && previous.isActiveAndEnabled && previous.IsActivePlayer &&
                Contains(previous.transform.position)) continue;
            _inside.RemoveAt(i);
            OnPlayerExit?.Invoke();
        }

        foreach (var client in network.ConnectedClientsList)
        {
            if (!client.PlayerObject || !client.PlayerObject.TryGetComponent(out PlayerRadiation player) ||
                !player.isActiveAndEnabled || !player.IsActivePlayer) continue;
            if (!_inside.Contains(player))
            {
                if (!Contains(player.transform.position)) continue;
                _inside.Add(player);
                OnPlayerEnter?.Invoke();
            }
            player.ExposeToHotspot(bonusRadiationPerSecond, Time.deltaTime);
        }
    }

    private void OnDisable() => _inside.Clear();

#if UNITY_EDITOR
    private void OnDrawGizmos()
    {
        if (shape != null) return; // the WaterVolumeBox pieces draw their own gizmos
        Gizmos.color = new Color(0f, 1f, 0f, 0.15f);
        Collider col = GetComponent<Collider>();
        if (col is BoxCollider box)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawCube(box.center, box.size);
            Gizmos.color = new Color(0f, 1f, 0f, 0.6f);
            Gizmos.DrawWireCube(box.center, box.size);
        }
        else if (col is SphereCollider sphere)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawSphere(sphere.center, sphere.radius);
            Gizmos.color = new Color(0f, 1f, 0f, 0.6f);
            Gizmos.DrawWireSphere(sphere.center, sphere.radius);
        }
        Gizmos.matrix = Matrix4x4.identity;
    }
#endif
}
