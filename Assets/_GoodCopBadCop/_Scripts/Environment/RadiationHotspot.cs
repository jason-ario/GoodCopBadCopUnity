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
    [Tooltip("Additional radiation per second added on top of the player's passive rate.")]
    [SerializeField] private float bonusRadiationPerSecond = 0.5f;

    [Tooltip("Optional compound shape (Water/Void boxes). When set, players are tested against it by " +
             "position instead of using trigger callbacks, and every player inside is affected.")]
    [SerializeField] private GoodCopBadCop.EnvironmentSystem.WaterVolume shape;

    [Header("Events")]
    public UnityEvent OnPlayerEnter;
    public UnityEvent OnPlayerExit;

    private PlayerRadiation _playerRadiation;
    private bool _playerInside;

    // Shape mode: players are re-scanned periodically instead of tracked through triggers.
    private const float PlayerScanInterval = 1f;
    private PlayerRadiation[] _knownPlayers = new PlayerRadiation[0];
    private float _nextPlayerScan;
    private readonly System.Collections.Generic.HashSet<PlayerRadiation> _insideShape =
        new System.Collections.Generic.HashSet<PlayerRadiation>();

    private void Awake()
    {
        Collider col = GetComponent<Collider>();
        col.isTrigger = true;
    }

    private void Update()
    {
        // Only the server drives radiation accumulation — mirrors the authority model used by
        // PlayerRadiation.Update() and OffTrailRadiation.Update(). This component is a plain
        // MonoBehaviour (not a NetworkBehaviour), so without this guard every client's own local
        // physics simulation of this trigger independently called AddRadiation() too, each
        // accumulating its own separate, unsynced amount on top of whatever the server was
        // already tracking authoritatively.
        if (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer)
            return;

        if (shape != null)
        {
            UpdateShapeMode();
            return;
        }

        if (!_playerInside || _playerRadiation == null) return;

        _playerRadiation.AddRadiation(bonusRadiationPerSecond * _playerRadiation.RadiationMultiplier * Time.deltaTime);
    }

    private void UpdateShapeMode()
    {
        if (Time.unscaledTime >= _nextPlayerScan)
        {
            _nextPlayerScan = Time.unscaledTime + PlayerScanInterval;
            _knownPlayers = FindObjectsByType<PlayerRadiation>(FindObjectsSortMode.None);
        }

        foreach (PlayerRadiation radiation in _knownPlayers)
        {
            if (radiation == null) continue;

            bool inside = radiation.isActiveAndEnabled && shape.Contains(radiation.transform.position);
            if (inside)
            {
                if (_insideShape.Add(radiation))
                {
                    OnPlayerEnter?.Invoke();
                    Debug.Log($"[RadiationHotspot] Player entered {gameObject.name}. Bonus rate: +{bonusRadiationPerSecond}/s");
                }
                radiation.AddRadiation(bonusRadiationPerSecond * radiation.RadiationMultiplier * Time.deltaTime);
            }
            else if (_insideShape.Remove(radiation))
            {
                OnPlayerExit?.Invoke();
                Debug.Log($"[RadiationHotspot] Player exited {gameObject.name}.");
            }
        }

        _insideShape.RemoveWhere(r => r == null);
    }

    private void OnTriggerEnter(Collider other)
    {
        if (shape != null) return;

        PlayerRadiation radiation = other.GetComponentInParent<PlayerRadiation>();
        if (radiation == null) return;

        _playerRadiation = radiation;
        _playerInside = true;
        OnPlayerEnter?.Invoke();

        Debug.Log($"[RadiationHotspot] Player entered {gameObject.name}. Bonus rate: +{bonusRadiationPerSecond}/s");
    }

    private void OnTriggerExit(Collider other)
    {
        if (shape != null) return;
        if (_playerRadiation == null) return;

        PlayerRadiation radiation = other.GetComponentInParent<PlayerRadiation>();
        if (radiation != _playerRadiation) return;

        _playerRadiation = null;
        _playerInside = false;
        OnPlayerExit?.Invoke();

        Debug.Log($"[RadiationHotspot] Player exited {gameObject.name}.");
    }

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
