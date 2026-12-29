using System.Linq;
using System.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GoodCopBadCop.PhonePlay
{
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public sealed class PhonePlayWindow : DebugStartPointWindow
    {
        const string Pending = PhonePlayStream.AddressKey;
        const string Previous = "GCBC.PhonePlay.StartScene";
        [SerializeField] DebugStartPoint selected;
        [SerializeField] int day = 1;
        [SerializeField] DebugDayStartMode mode;
        protected override DebugStartPoint Selected { get => selected; set => selected = value; }
        protected override int StartDay { get => day; set => day = value; }
        protected override DebugDayStartMode StartMode { get => mode; set => mode = value; }
        string[] addresses;
        int choice;
        static PhonePlayStream stream;
        static string failure;

        [MenuItem("Good Cop Bad Cop/Phone Play")]
        static void Open() => GetWindow<PhonePlayWindow>("Phone Play").minSize = new Vector2(410, 540);

        protected override void OnEnable()
        {
            base.OnEnable();
            addresses = Dns.GetHostAddresses(Dns.GetHostName()).Where(ip =>
            {
                var b = ip.GetAddressBytes();
                return b.Length == 4 && (b[0] == 10 || b[0] == 192 && b[1] == 168 ||
                    b[0] == 172 && b[1] >= 16 && b[1] <= 31);
            }).Select(ip => ip.ToString()).Append("127.0.0.1").ToArray();
            choice = 0;
        }

        [InitializeOnLoadMethod]
        static void Register()
        {
            EditorApplication.playModeStateChanged -= Changed;
            EditorApplication.playModeStateChanged += Changed;
        }

        static void Changed(PlayModeStateChange state)
        {
            string address = SessionState.GetString(Pending, "");
            if (address == "") return;
            if (state == PlayModeStateChange.ExitingPlayMode && stream) stream.Shutdown();
            if (state != PlayModeStateChange.EnteredPlayMode && state != PlayModeStateChange.EnteredEditMode) return;
            var path = SessionState.GetString(Previous, "");
            EditorSceneManager.playModeStartScene = path == "" ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                stream = null;
                SessionState.EraseString(Pending);
                return;
            }
            var host = new GameObject("Phone Play");
            DontDestroyOnLoad(host);
            stream = host.AddComponent<PhonePlayStream>();
            stream.Begin(address);
        }

        void OnInspectorUpdate() => Repaint();

        protected override void OnGUI()
        {
            EditorGUILayout.LabelField("Phone Play", EditorStyles.boldLabel);
            if (stream)
            {
                EditorGUILayout.SelectableLabel("https://" + stream.Address + ":8443", GUILayout.Height(22));
                EditorGUILayout.LabelField(stream.Status, EditorStyles.boldLabel);
                EditorGUILayout.HelpBox("Keep the Game tab visible and focused. Pair the controller with your phone and press a button in Safari.", MessageType.Info);
                if (GUILayout.Button("Stop Play Mode")) EditorApplication.ExitPlaymode();
                return;
            }
            if (failure != null) EditorGUILayout.HelpBox(failure, MessageType.Error);
            EditorGUILayout.HelpBox("Use a trusted Wi-Fi network. Choose the PC address on that network. Safari will warn about the temporary certificate. 127.0.0.1 is PC only.", MessageType.Info);
            choice = EditorGUILayout.Popup("PC address", choice, addresses);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling))
            {
                base.OnGUI();
            }
        }

        protected override void DrawPlayButton(DebugStartPoint point)
        {
            string subtitle = point == DebugStartPoint.None ? "Main menu and lobby" : GetSelectionLabel(point);
            if (BigPlayButton.Draw("▶  PHONE PLAY", subtitle, BigPlayButton.PlayColor, true))
                Play(addresses[choice], selected, day, mode);
        }

        public static void Play(string address, DebugStartPoint point = DebugStartPoint.None,
            int day = 1, DebugDayStartMode mode = DebugDayStartMode.InsideBunker)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            var loading = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/_GoodCopBadCop/_Scenes/Loading.unity");
            if (!loading) { failure = "Loading scene missing."; return; }
            failure = null;
            SessionState.SetString(Previous, AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene) ?? "");
            PhonePlayStream.SetStart(point, day, mode);
            SessionState.SetString(Pending, address);
            EditorSceneManager.playModeStartScene = loading;
            EditorApplication.EnterPlaymode();
        }
    }
}
