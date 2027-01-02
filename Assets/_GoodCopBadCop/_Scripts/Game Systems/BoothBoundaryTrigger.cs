using UnityEngine;

/// <summary>
/// Trigger volume that marks a player as inside or outside the booth.
/// Attach this to a trigger-collider GameObject covering the booth interior.
/// When a player enters, their IsOutside flag is set to false.
/// When a player exits, their IsOutside flag is set to true.
/// </summary>
public class BoothBoundaryTrigger : MonoBehaviour
{
    public static bool IsInCheckpointBooth(Vector3 playerFeet)
    {
        if (PlayerSpawner.Instance == null) return false;
        Transform spawn = PlayerSpawner.Instance.GetBoothSpawnPoint(0);
        if (spawn == null) return false;

        // Other indoor areas use this trigger too. Identify the booth by its spawn.
        // The trigger starts above floor level, so sample both positions at head height.
        Vector3 offset = Vector3.up * 1.5f;
        foreach (var room in FindObjectsByType<BoothBoundaryTrigger>())
        {
            if (room.TryGetComponent<BoxCollider>(out var box) && box.enabled &&
                box.bounds.Contains(spawn.position + offset) && box.bounds.Contains(playerFeet + offset))
                return true;
        }
        return false;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!other.CompareTag("Player")) return;

        var player = other.GetComponentInParent<PlayerInstance>();
        if (player != null && player.IsLocalPlayer)
            player.RequestSetIsOutside(false);
    }

    private void OnTriggerExit(Collider other)
    {
        if (!other.CompareTag("Player")) return;

        var player = other.GetComponentInParent<PlayerInstance>();
        if (player != null && player.IsLocalPlayer)
            player.RequestSetIsOutside(true);
    }
}
