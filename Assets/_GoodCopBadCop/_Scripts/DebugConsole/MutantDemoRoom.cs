using System.Net;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace GoodCopBadCop.Debugging
{
    // Standalone test scene. No lobby, campaign or booth is required.
    public sealed class MutantDemoRoom : MonoBehaviour
    {
        [SerializeField] private NetworkManager managerPrefab;
        [SerializeField] private NetworkObject playerPrefab;
        [SerializeField] private SuspectData[] roster;
        [SerializeField] private Transform playerMark;
        [SerializeField] private Transform[] observerMarks;
        [SerializeField] private Transform mutantMark;
        [SerializeField] private Camera roomCamera;

        private const ushort Port = 7791;
        private NetworkManager session;
        private NetworkObject mutant;
        private int selection;
        private ulong target;
        private NetworkObject teammate;
        private bool watchTeammate;
        private string address = "127.0.0.1";
        private string notice = "";
        private bool connected;
        private bool hud = true;
        private bool starting;

        private void Start()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void Connect(bool host, bool lan)
        {
            if (session != null || NetworkManager.Singleton != null)
            {
                notice = "A network session is already open.";
                return;
            }
            if (!host && (!IPAddress.TryParse(address, out var ip) ||
                          ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
            {
                notice = "Enter the host's IPv4 address.";
                return;
            }

            session = Instantiate(managerPrefab);
            var transport = session.GetComponent<UnityTransport>();
            transport.SetConnectionData(host ? "127.0.0.1" : address, Port, host && lan ? "0.0.0.0" : null);
            var config = session.NetworkConfig;
            config.NetworkTransport = transport;
            config.EnableSceneManagement = false; // Both peers already opened this room.
            config.ProtocolVersion = 7791;
            config.ConnectionApproval = true;
            session.ConnectionApprovalCallback = (request, response) =>
            {
                response.Approved = session.ConnectedClientsIds.Count <= observerMarks.Length;
                response.CreatePlayerObject = false;
                response.Reason = response.Approved ? "" : "Room full";
            };
            session.OnClientConnectedCallback += Joined;
            session.OnClientDisconnectCallback += Left;
            starting = true;
            notice = "Connecting…";
            if (!(host ? session.StartHost() : session.StartClient()))
                Disconnect("Could not start. Check the address and port.");
        }

        private void Joined(ulong id)
        {
            if (session.IsServer)
            {
                if (watchTeammate)
                {
                    watchTeammate = false;
                    ResetRoom(false);
                }
                var mark = id == NetworkManager.ServerClientId ? playerMark : observerMarks[session.ConnectedClientsIds.Count - 2];
                var player = Instantiate(playerPrefab, mark.position, mark.rotation);
                player.SpawnAsPlayerObject(id);
            }
            if (id != session.LocalClientId) return;
            connected = true;
            starting = false;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void Left(ulong id)
        {
            if (session == null || session.ShutdownInProgress) return;
            if (!session.IsServer) Disconnect("Disconnected. Check the host address.");
            else if (id == target)
            {
                ClearMutant();
                target = NetworkManager.ServerClientId;
            }
        }

        private void Disconnect(string message)
        {
            if (session != null)
            {
                session.OnClientConnectedCallback -= Joined;
                session.OnClientDisconnectCallback -= Left;
                session.Shutdown();
                Destroy(session.gameObject);
                session = null;
            }
            starting = connected = false;
            roomCamera.enabled = true;
            notice = message;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void OnDestroy()
        {
            if (session == null) return;
            session.OnClientConnectedCallback -= Joined;
            session.OnClientDisconnectCallback -= Left;
            if (!session.ShutdownInProgress) session.Shutdown();
            Destroy(session.gameObject);
        }

        private void ClearMutant()
        {
            if (mutant != null && mutant.IsSpawned) mutant.Despawn();
            mutant = null;
        }

        private void ResetRoom(bool launch)
        {
            if (!session.IsServer) return;
            ClearMutant();
            if (teammate != null && teammate.IsSpawned) teammate.Despawn();
            teammate = null;
            int observer = 0;
            Transform victim = null;
            foreach (var client in session.ConnectedClientsList)
            {
                var player = client.PlayerObject;
                if (player == null) continue;
                bool chosen = !watchTeammate && client.ClientId == target;
                var mark = chosen ? playerMark : observerMarks[observer++];
                player.GetComponent<PlayerHealth>().ResetHealth();
                player.GetComponent<PlayerInstance>().SetPosition(mark);
                if (chosen) victim = player.transform;
            }
            // Like FakeTeammateTester, use a spawned non-local player body with real health.
            if (watchTeammate)
            {
                teammate = Instantiate(playerPrefab, playerMark.position, playerMark.rotation);
                teammate.Spawn();
                victim = teammate.transform;
            }
            if (!launch || victim == null) return;
            var suspect = Instantiate(roster[selection].CharacterPrefab, mutantMark.position, mutantMark.rotation);
            var enemy = suspect.GetComponent<MutantEnemy>();
            enemy.DisableAutoInit();
            enemy.DemoTarget = victim;
            mutant = suspect.GetComponent<NetworkObject>();
            mutant.Spawn();
            suspect.ActivateAsLegacyMutant(victim);
        }

        private void Update()
        {
            if (!connected || session == null) return;
            if (roomCamera.enabled && session.LocalClient.PlayerObject != null) roomCamera.enabled = false;
            if (UnityEngine.Input.GetKeyDown(KeyCode.F1)) hud = !hud;
            if (!session.IsServer) return;
            int step = (UnityEngine.Input.GetKeyDown(KeyCode.RightArrow) ? 1 : 0) - (UnityEngine.Input.GetKeyDown(KeyCode.LeftArrow) ? 1 : 0);
            if (step != 0)
            {
                selection = (selection + step + roster.Length) % roster.Length;
                ResetRoom(false);
            }
            if (UnityEngine.Input.GetKeyDown(KeyCode.F2))
            {
                var ids = session.ConnectedClientsIds;
                watchTeammate = ids.Count == 1 && !watchTeammate;
                for (int i = 0; i < ids.Count; i++)
                    if (ids[i] == target)
                    {
                        target = ids[(i + 1) % ids.Count];
                        break;
                    }
                ResetRoom(false);
            }
            if (UnityEngine.Input.GetKeyDown(KeyCode.Backspace)) ResetRoom(false);
            if (UnityEngine.Input.GetKeyDown(KeyCode.Return) || UnityEngine.Input.GetKeyDown(KeyCode.KeypadEnter)) ResetRoom(true);
        }

        private void OnGUI()
        {
            if (!connected)
            {
                GUILayout.BeginArea(new Rect((Screen.width - 370) / 2f, (Screen.height - 238) / 2f, 370, 238), GUI.skin.box);
                GUILayout.Label("<b>MUTANT ATTACK ROOM</b>     /     " + roster.Length + " SUSPECTS");
                GUILayout.Space(8);
                if (starting)
                {
                    if (GUILayout.Button("Cancel")) Disconnect("");
                }
                else
                {
                    if (GUILayout.Button("Solo     /     First person", GUILayout.Height(34))) Connect(true, false);
                    if (GUILayout.Button("Host on LAN", GUILayout.Height(34))) Connect(true, true);
                    GUILayout.Label("Join a friend    ·    Host IPv4    /    UDP " + Port);
                    GUILayout.BeginHorizontal();
                    address = GUILayout.TextField(address, 15, GUILayout.Height(27));
                    if (GUILayout.Button("Join", GUILayout.Width(80), GUILayout.Height(27))) Connect(false, true);
                    GUILayout.EndHorizontal();
                }
                GUILayout.Label(notice);
                GUILayout.EndArea();
                return;
            }
            if (!hud || session == null) return;
            GUILayout.BeginArea(new Rect(16, 16, 348, session.IsServer ? 112 : 64), GUI.skin.box);
            if (session.IsServer)
            {
                GUILayout.Label($"<b>{selection + 1:00} / {roster.Length}    {roster[selection].name}</b>     ·     Left / Right");
                string victim = watchTeammate ? "Teammate" : target == session.LocalClientId ? "You" : "Player " + target;
                var health = (watchTeammate ? teammate : session.ConnectedClients[target].PlayerObject)?.GetComponent<PlayerHealth>();
                GUILayout.Label($"F2   Target   {victim}     ·     {health?.Health:0} HP     ·     {session.ConnectedClientsIds.Count} online");
                GUILayout.Label("Enter   Attack / replay      Backspace   Reset");
            }
            else GUILayout.Label($"Player {session.LocalClientId}     ·     Host controls the encounter");
            GUILayout.Label("F1   Hide panel     ·     WASD   Move");
            GUILayout.EndArea();
        }
    }
}
