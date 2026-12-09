using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// "Good Cop Bad Cop > Quick Play" window. Drag the spawn marker from the window into the Scene
/// view to set where you spawn, then press Play: <see cref="DebugConsole"/> hosts an offline
/// session and drops the player at the marker with no main menu, lobby, campaign start, day
/// scripts, pop-ups or cutscenes (see <see cref="QuickPlaySession"/>).
/// </summary>
public class QuickPlayWindow : EditorWindow
{
    private const string DragKey = "GCBC_QuickPlaySpawnDrag";
    private const string MarkerName = "--- Quick Play Spawn";
    private const float PlayerHeight = 2.35f;
    private const float PlayerRadius = 0.58f;

    private static readonly Color MarkerColor = new Color(0.2f, 1f, 0.45f, 1f);
    private static readonly Color PlayColor = new Color(0.35f, 0.85f, 0.45f, 1f);
    private static readonly Color StopColor = new Color(0.95f, 0.45f, 0.4f, 1f);

    private bool _dragHover;
    private Vector3 _dragPos;
    private GUIStyle _dragTitleStyle;
    private GUIStyle _dragSubStyle;

    [MenuItem("Good Cop Bad Cop/Quick Play")]
    public static void ShowWindow()
    {
        var window = GetWindow<QuickPlayWindow>("Quick Play");
        window.minSize = new Vector2(250f, 250f);
    }

    private void OnEnable()
    {
        SceneView.duringSceneGui += OnSceneGUI;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    private void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGUI;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
    }

    private void OnPlayModeChanged(PlayModeStateChange _) => Repaint();
    private void OnHierarchyChange() => Repaint();
    private void OnSelectionChange() => Repaint();

    // ─────────────────────────────────────────────────────────────────────────
    // Window GUI
    // ─────────────────────────────────────────────────────────────────────────

    private void OnGUI()
    {
        EnsureStyles();
        QuickPlaySpawnMarker marker = QuickPlaySpawnMarker.Find();
        bool isPlaying = EditorApplication.isPlaying;

        EditorGUILayout.Space(4f);

        using (new EditorGUI.DisabledScope(isPlaying))
        {
            Rect dragRect = GUILayoutUtility.GetRect(0f, 62f, GUILayout.ExpandWidth(true));
            DrawDragSource(dragRect, marker != null);
            HandleDragSource(dragRect);
        }

        EditorGUILayout.Space(6f);
        DrawMarkerSection(marker, isPlaying);

        GUILayout.FlexibleSpace();

        if (!isPlaying && Object.FindFirstObjectByType<DebugConsole>(FindObjectsInactive.Include) == null)
            EditorGUILayout.HelpBox("No DebugConsole in the open scenes — Quick Play needs Main.unity.", MessageType.Warning);

        DrawPlayButton(isPlaying);
        EditorGUILayout.Space(4f);
    }

    private void EnsureStyles()
    {
        if (_dragTitleStyle != null) return;
        _dragTitleStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 13 };
        _dragSubStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, wordWrap = true };
    }

    private void DrawDragSource(Rect rect, bool hasMarker)
    {
        Color fill = MarkerColor;
        fill.a = GUI.enabled ? 0.18f : 0.06f;
        EditorGUI.DrawRect(rect, fill);

        Color border = MarkerColor;
        border.a = GUI.enabled ? 0.9f : 0.3f;
        EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1f), border);
        EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), border);
        EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1f, rect.height), border);
        EditorGUI.DrawRect(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), border);

        GUI.Label(new Rect(rect.x, rect.y + 10f, rect.width, 20f), "Spawn Marker", _dragTitleStyle);
        GUI.Label(new Rect(rect.x + 6f, rect.y + 30f, rect.width - 12f, 28f),
            hasMarker ? "Drag into the Scene view to move your spawn" : "Drag into the Scene view to place your spawn",
            _dragSubStyle);

        if (GUI.enabled)
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Pan);
    }

    private void HandleDragSource(Rect rect)
    {
        if (!GUI.enabled) return;

        Event e = Event.current;
        int id = GUIUtility.GetControlID(FocusType.Passive);

        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown:
                if (e.button == 0 && rect.Contains(e.mousePosition))
                {
                    GUIUtility.hotControl = id;
                    e.Use();
                }
                break;

            case EventType.MouseDrag:
                if (GUIUtility.hotControl == id)
                {
                    GUIUtility.hotControl = 0;
                    DragAndDrop.PrepareStartDrag();
                    DragAndDrop.objectReferences = new Object[0];
                    DragAndDrop.paths = new string[0];
                    DragAndDrop.SetGenericData(DragKey, true);
                    DragAndDrop.StartDrag("Quick Play Spawn");
                    e.Use();
                }
                break;

            case EventType.MouseUp:
                if (GUIUtility.hotControl == id)
                {
                    GUIUtility.hotControl = 0;
                    e.Use();
                }
                break;
        }
    }

    private void DrawMarkerSection(QuickPlaySpawnMarker marker, bool isPlaying)
    {
        if (marker == null)
        {
            EditorGUILayout.HelpBox("No spawn marker yet — Quick Play falls back to the booth spawn point.", MessageType.Info);
            using (new EditorGUI.DisabledScope(isPlaying || SceneView.lastActiveSceneView == null))
            {
                if (GUILayout.Button("Place at Scene View Center"))
                    PlaceAtSceneViewCenter();
            }
            return;
        }

        using (new EditorGUI.DisabledScope(isPlaying))
        {
            Transform t = marker.transform;

            EditorGUI.BeginChangeCheck();
            Vector3 pos = EditorGUILayout.Vector3Field("Position", t.position);
            float yaw = EditorGUILayout.Slider("Facing (Yaw)", Mathf.Repeat(t.eulerAngles.y, 360f), 0f, 360f);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(t, "Edit Quick Play Spawn");
                t.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
                EditorSceneManager.MarkSceneDirty(marker.gameObject.scene);
            }

            var so = new SerializedObject(marker);
            so.Update();
            EditorGUILayout.PropertyField(so.FindProperty("spawnOutside"), new GUIContent("Spawn Outside"));
            so.ApplyModifiedProperties();

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Select"))
                    Selection.activeGameObject = marker.gameObject;

                if (GUILayout.Button("Frame"))
                {
                    Selection.activeGameObject = marker.gameObject;
                    SceneView.lastActiveSceneView?.FrameSelected();
                }

                if (GUILayout.Button("Delete"))
                    Undo.DestroyObjectImmediate(marker.gameObject);
            }
        }
    }

    private void DrawPlayButton(bool isPlaying)
    {
        Color prev = GUI.backgroundColor;
        GUI.backgroundColor = isPlaying ? StopColor : PlayColor;

        using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || (EditorApplication.isPlayingOrWillChangePlaymode && !isPlaying)))
        {
            string label = isPlaying ? "Stop" : "Quick Play";
            if (GUILayout.Button(label, GUILayout.Height(40f)))
            {
                if (isPlaying)
                {
                    EditorApplication.isPlaying = false;
                }
                else
                {
                    QuickPlaySession.IsActive = true;
                    EditorApplication.isPlaying = true;
                }
            }
        }

        GUI.backgroundColor = prev;
        DebugGodMode.Enabled = EditorGUILayout.ToggleLeft(
            new GUIContent("God Mode", "No damage or radiation for any player (editor only, persists between sessions)."),
            DebugGodMode.Enabled);
        EditorGUILayout.LabelField(
            isPlaying
                ? (QuickPlaySession.IsActive ? "Quick Play running — no day active." : "Normal play session running.")
                : "Skips menus, lobby, campaign start and all day scripts.",
            EditorStyles.centeredGreyMiniLabel);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Scene view drop target
    // ─────────────────────────────────────────────────────────────────────────

    private void OnSceneGUI(SceneView sceneView)
    {
        Event e = Event.current;
        bool isOurDrag = DragAndDrop.GetGenericData(DragKey) is bool flag && flag;

        if (!isOurDrag)
        {
            if (_dragHover)
            {
                _dragHover = false;
                sceneView.Repaint();
            }
            return;
        }

        switch (e.type)
        {
            case EventType.DragUpdated:
                if (EditorApplication.isPlaying)
                {
                    DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
                    break;
                }

                DragAndDrop.visualMode = DragAndDropVisualMode.Move;
                _dragPos = PickGroundPoint(e.mousePosition);
                _dragHover = true;
                e.Use();
                sceneView.Repaint();
                break;

            case EventType.DragPerform:
                if (EditorApplication.isPlaying) break;

                DragAndDrop.AcceptDrag();
                PlaceMarker(PickGroundPoint(e.mousePosition), sceneView);
                DragAndDrop.SetGenericData(DragKey, null);
                _dragHover = false;
                e.Use();
                Repaint();
                break;

            case EventType.DragExited:
                _dragHover = false;
                sceneView.Repaint();
                break;

            case EventType.Repaint:
                if (_dragHover)
                    DrawDropPreview(_dragPos, YawFromCamera(sceneView));
                break;
        }
    }

    private static void DrawDropPreview(Vector3 feet, float yaw)
    {
        Handles.color = MarkerColor;
        Handles.DrawWireDisc(feet, Vector3.up, PlayerRadius);
        Handles.DrawWireDisc(feet + Vector3.up * PlayerHeight, Vector3.up, PlayerRadius);
        Handles.DrawLine(feet, feet + Vector3.up * PlayerHeight);

        Vector3 eye = feet + Vector3.up * (PlayerHeight - 0.35f);
        Handles.ArrowHandleCap(0, eye, Quaternion.Euler(0f, yaw, 0f), 1.2f, EventType.Repaint);
        Handles.Label(feet + Vector3.up * (PlayerHeight + 0.25f), "Quick Play Spawn");
    }

    private static Vector3 PickGroundPoint(Vector2 guiPosition)
    {
        if (HandleUtility.PlaceObject(guiPosition, out Vector3 placed, out _))
            return placed;

        Ray ray = HandleUtility.GUIPointToWorldRay(guiPosition);
        if (Physics.Raycast(ray, out RaycastHit hit, 5000f, ~0, QueryTriggerInteraction.Ignore))
            return hit.point;

        if (new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float distance))
            return ray.GetPoint(distance);

        return ray.GetPoint(10f);
    }

    private static float YawFromCamera(SceneView sceneView)
    {
        if (sceneView == null || sceneView.camera == null) return 0f;

        Vector3 forward = sceneView.camera.transform.forward;
        forward.y = 0f;
        return forward.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(forward).eulerAngles.y : 0f;
    }

    private static void PlaceAtSceneViewCenter()
    {
        SceneView sceneView = SceneView.lastActiveSceneView;
        if (sceneView == null) return;

        Ray ray = sceneView.camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        Vector3 point = Physics.Raycast(ray, out RaycastHit hit, 5000f, ~0, QueryTriggerInteraction.Ignore)
            ? hit.point
            : sceneView.pivot;

        PlaceMarker(point, sceneView);
    }

    private static void PlaceMarker(Vector3 position, SceneView sceneView)
    {
        QuickPlaySpawnMarker marker = QuickPlaySpawnMarker.Find();
        Quaternion rotation = Quaternion.Euler(0f, YawFromCamera(sceneView), 0f);

        if (marker == null)
        {
            var go = new GameObject(MarkerName, typeof(QuickPlaySpawnMarker)) { tag = "EditorOnly" };
            Undo.RegisterCreatedObjectUndo(go, "Place Quick Play Spawn");
            marker = go.GetComponent<QuickPlaySpawnMarker>();
        }
        else
        {
            Undo.RecordObject(marker.transform, "Move Quick Play Spawn");
        }

        marker.transform.SetPositionAndRotation(position, rotation);
        EditorSceneManager.MarkSceneDirty(marker.gameObject.scene);
        Selection.activeGameObject = marker.gameObject;
    }
}

/// <summary>
/// Clears <see cref="QuickPlaySession"/> whenever the editor is back in (or stays in) Edit Mode,
/// so a normal Play press never inherits a Quick Play request — including when entering Play Mode
/// was aborted (e.g. by compile errors) and no play-mode-change callback fired.
/// </summary>
[InitializeOnLoad]
internal static class QuickPlaySessionCleanup
{
    static QuickPlaySessionCleanup()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.EnteredEditMode)
                QuickPlaySession.IsActive = false;
        };

        EditorApplication.update += () =>
        {
            if (QuickPlaySession.IsActive && !EditorApplication.isPlayingOrWillChangePlaymode)
                QuickPlaySession.IsActive = false;
        };
    }
}
