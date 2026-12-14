using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Toolbars;
using UnityEngine;

/// <summary>
/// Quick scene switching: Good Cop Bad Cop/Open Main Scene (and Loading), plus a main-toolbar button.
/// Prompts to save modified scenes first and refuses while in Play mode.
/// </summary>
public static class SceneShortcutsMenu
{
    private const string MainScenePath = "Assets/_GoodCopBadCop/_Scenes/Main.unity";
    private const string LoadingScenePath = "Assets/_GoodCopBadCop/_Scenes/Loading.unity";

    [MenuItem("Good Cop Bad Cop/Open Main Scene", false, -1000)]
    public static void OpenMainScene() => OpenScene(MainScenePath);

    [MenuItem("Good Cop Bad Cop/Open Loading Scene", false, -999)]
    public static void OpenLoadingScene() => OpenScene(LoadingScenePath);

    [MenuItem("Good Cop Bad Cop/Open Main Scene", true)]
    [MenuItem("Good Cop Bad Cop/Open Loading Scene", true)]
    private static bool CanOpenScene() => !EditorApplication.isPlayingOrWillChangePlaymode;

    [MainToolbarElement("Good Cop Bad Cop/Open Main Scene", defaultDockPosition = MainToolbarDockPosition.Middle)]
    public static MainToolbarElement CreateMainSceneToolbarButton()
    {
        var content = new MainToolbarContent("Main Scene", "Open the Main scene");
        return new MainToolbarButton(content, OpenMainScene);
    }

    private static void OpenScene(string path)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[SceneShortcuts] Exit Play mode before switching scenes.");
            return;
        }

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(path) == null)
        {
            Debug.LogError($"[SceneShortcuts] Scene not found at '{path}'.");
            return;
        }

        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            return;

        EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
    }
}
