using UnityEditor;
using UnityEngine;

/// <summary>
/// Large custom-drawn Play/Stop button shared by the Quick Play and Start Point windows.
/// Drawn with plain rects + labels (no cached skin textures), so it never degrades to bare text
/// after a domain reload. Host windows should set <c>wantsMouseMove = true</c> for the hover tint.
/// </summary>
public static class BigPlayButton
{
    public static readonly Color PlayColor = new Color(0.35f, 0.85f, 0.45f, 1f);
    public static readonly Color StopColor = new Color(0.95f, 0.45f, 0.4f, 1f);

    private static GUIStyle _titleStyle;
    private static GUIStyle _subtitleStyle;

    /// <summary>Draws the button and returns true when clicked. <paramref name="subtitle"/> is optional.</summary>
    public static bool Draw(string title, string subtitle, Color color, bool enabled, float height = 72f)
    {
        EnsureStyles();

        Rect rect = GUILayoutUtility.GetRect(0f, height, GUILayout.ExpandWidth(true));
        rect.xMin += 4f;
        rect.xMax -= 4f;

        bool hover = enabled && rect.Contains(Event.current.mousePosition);
        Color fill = color * (hover ? 0.8f : 0.62f);
        fill.a = enabled ? 1f : 0.35f;
        EditorGUI.DrawRect(rect, fill);

        Color border = color;
        border.a = enabled ? 1f : 0.4f;
        EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 2f), border);
        EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 2f, rect.width, 2f), border);
        EditorGUI.DrawRect(new Rect(rect.x, rect.y, 2f, rect.height), border);
        EditorGUI.DrawRect(new Rect(rect.xMax - 2f, rect.y, 2f, rect.height), border);

        Color prevContent = GUI.contentColor;
        GUI.contentColor = enabled ? Color.white : new Color(1f, 1f, 1f, 0.5f);
        if (string.IsNullOrEmpty(subtitle))
        {
            GUI.Label(rect, title, _titleStyle);
        }
        else
        {
            float mid = rect.y + rect.height * 0.5f;
            GUI.Label(new Rect(rect.x, mid - 26f, rect.width, 32f), title, _titleStyle);
            GUI.Label(new Rect(rect.x + 8f, mid + 6f, rect.width - 16f, 18f), subtitle, _subtitleStyle);
        }
        GUI.contentColor = prevContent;

        if (Event.current.type == EventType.MouseMove && EditorWindow.mouseOverWindow != null)
            EditorWindow.mouseOverWindow.Repaint();

        if (!enabled) return false;

        EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
        return GUI.Button(rect, GUIContent.none, GUIStyle.none);
    }

    private static void EnsureStyles()
    {
        // Static fields reset on domain reload, so these are always rebuilt fresh.
        if (_titleStyle != null) return;

        _titleStyle = new GUIStyle(EditorStyles.boldLabel)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = 22,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white },
            hover = { textColor = Color.white },
        };

        _subtitleStyle = new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = 11,
            clipping = TextClipping.Clip,
            normal = { textColor = new Color(1f, 1f, 1f, 0.85f) },
            hover = { textColor = new Color(1f, 1f, 1f, 0.85f) },
        };
    }
}
