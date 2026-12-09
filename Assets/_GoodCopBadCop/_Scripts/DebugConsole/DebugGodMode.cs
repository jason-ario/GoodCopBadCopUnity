#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Editor-only god mode for testing. While enabled, <see cref="PlayerHealth"/> ignores all damage and
/// <see cref="PlayerRadiation"/> stops gaining radiation / dealing radiation damage, for every player.
/// Unlike the per-player <c>IsInvincible</c> flags (which scripted transitions such as the day change
/// toggle back off), this is checked directly by the damage code, so nothing in gameplay can clear it.
/// Persisted in EditorPrefs so it survives the Play Mode domain reload and editor restarts.
/// Always false in builds. Toggle via "Good Cop Bad Cop/God Mode" or the Quick Play window.
/// </summary>
public static class DebugGodMode
{
#if UNITY_EDITOR
    private const string Key = "GCBC_DebugGodMode";
    private const string MenuPath = "Good Cop Bad Cop/God Mode";

    public static bool Enabled
    {
        get => EditorPrefs.GetBool(Key, false);
        set => EditorPrefs.SetBool(Key, value);
    }

    [MenuItem(MenuPath, false, 21)]
    private static void Toggle() => Enabled = !Enabled;

    [MenuItem(MenuPath, true)]
    private static bool ToggleValidate()
    {
        Menu.SetChecked(MenuPath, Enabled);
        return true;
    }
#else
    public static bool Enabled => false;
#endif
}
