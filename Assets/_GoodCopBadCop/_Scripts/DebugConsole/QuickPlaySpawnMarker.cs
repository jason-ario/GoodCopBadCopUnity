using UnityEngine;

/// <summary>
/// Scene marker for the editor "Quick Play" window: Quick Play spawns the local player here
/// (feet at the marker's position, facing its Y rotation). Placed by dragging from the window
/// into the Scene view. The GameObject is tagged EditorOnly, so it never ships in builds.
/// </summary>
[DisallowMultipleComponent]
public class QuickPlaySpawnMarker : MonoBehaviour
{
    [Tooltip("Spawn with IsOutside = true (outdoor player light/ambience). Leave off for interiors such as the booth or bunker.")]
    [SerializeField] private bool spawnOutside;

    public bool SpawnOutside
    {
        get => spawnOutside;
        set => spawnOutside = value;
    }

    /// <summary>Spawn rotation: yaw only, so the player never spawns tilted.</summary>
    public Quaternion SpawnRotation => Quaternion.Euler(0f, transform.eulerAngles.y, 0f);

    public static QuickPlaySpawnMarker Find() =>
        FindFirstObjectByType<QuickPlaySpawnMarker>(FindObjectsInactive.Include);

#if UNITY_EDITOR
    // Matches the player prefab's CharacterController (height 2.35, radius 0.58, pivot at feet).
    private const float GizmoHeight = 2.35f;
    private const float GizmoRadius = 0.58f;
    private static readonly Color GizmoColor = new Color(0.2f, 1f, 0.45f, 1f);

    private void OnDrawGizmos()
    {
        DrawMarker(0.35f);
    }

    private void OnDrawGizmosSelected()
    {
        DrawMarker(1f);
    }

    private void DrawMarker(float alpha)
    {
        Vector3 feet = transform.position;
        Quaternion rot = SpawnRotation;
        Color c = GizmoColor;
        c.a = alpha;
        Gizmos.color = c;

        Vector3 bottom = feet + Vector3.up * GizmoRadius;
        Vector3 top = feet + Vector3.up * (GizmoHeight - GizmoRadius);
        Gizmos.DrawWireSphere(bottom, GizmoRadius);
        Gizmos.DrawWireSphere(top, GizmoRadius);
        foreach (Vector3 dir in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
            Gizmos.DrawLine(bottom + dir * GizmoRadius, top + dir * GizmoRadius);

        // Facing arrow at eye height.
        Vector3 eye = feet + Vector3.up * (GizmoHeight - 0.35f);
        Vector3 fwd = rot * Vector3.forward;
        Vector3 tip = eye + fwd * 1.2f;
        Gizmos.DrawLine(eye, tip);
        Gizmos.DrawLine(tip, tip - rot * new Vector3(0.25f, 0f, 0.3f));
        Gizmos.DrawLine(tip, tip - rot * new Vector3(-0.25f, 0f, 0.3f));

        UnityEditor.Handles.color = c;
        UnityEditor.Handles.DrawWireDisc(feet, Vector3.up, GizmoRadius);
        UnityEditor.Handles.Label(feet + Vector3.up * (GizmoHeight + 0.25f), "Quick Play Spawn");
    }
#endif
}
