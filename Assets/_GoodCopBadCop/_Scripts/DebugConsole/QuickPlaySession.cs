#if UNITY_EDITOR
using UnityEditor;

/// <summary>
/// Editor-only flag set by the "Quick Play" window right before it enters Play Mode.
/// <see cref="DebugConsole"/> reads it in Awake/Start: when set, it hides the main menu, hosts an
/// offline session and spawns the player at the <see cref="QuickPlaySpawnMarker"/> without
/// starting the campaign (no day scripts, pop-ups or cutscenes). Stored in SessionState so it
/// survives the domain reload on entering Play Mode; cleared again on returning to Edit Mode.
/// </summary>
public static class QuickPlaySession
{
    private const string Key = "GCBC_QuickPlayPending";

    public static bool IsActive
    {
        get => SessionState.GetBool(Key, false);
        set => SessionState.SetBool(Key, value);
    }
}
#endif
