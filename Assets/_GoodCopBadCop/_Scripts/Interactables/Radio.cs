using Unity.Netcode;
using GoodCopBadCop.Broadcast;
using UnityEngine;

/// <summary>
/// A networked interactable radio that behaves like a live station.
/// The station starts the moment the radio is first turned on and keeps
/// advancing through songs regardless of whether the radio is on or off.
/// Turning it off simply mutes the local AudioSource; turning it back on
/// re-syncs to the station's current playback position and unmutes.
/// All timing is driven by ServerTime so every client stays in sync.
/// </summary>
public class Radio : Interactable
{
    [SerializeField] private AudioClip[] songs;
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip   clickSound;

    [Tooltip("Distance from this radio within which it is considered 'in proximity' (used by AmbientMusicManager to duck ambient music while this radio is on and audible).")]
    [SerializeField] private float ambientDuckRange = 8f;

    /// <summary>Whether the radio is currently switched on (audible), for systems outside the audio pipeline (e.g. AmbientMusicManager).</summary>
    public bool IsOn => _isOn.Value;
    private readonly NetworkVariable<bool> _news = new(true);
    private NewsReceiver _receiver;

    public override string GetHoldInteractVerb(PlayerInteractionController player) =>
        _news.Value ? Loc.N("Tune to 88.4 FM · Music") : Loc.N("Tune to 93.7 FM · News");

    public override void InteractHold(PlayerInteractionController player) => TuneServerRpc(!_news.Value);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void TuneServerRpc(bool news, RpcParams rpc = default)
    {
        if (!NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client) ||
            client.PlayerObject == null || (client.PlayerObject.transform.position - transform.position).sqrMagnitude > 25f) return;
        _news.Value = news;
        if (!IsOn) HandleToggleServer();
    }

    private void StationChanged(bool previous, bool news)
    {
        audioSource.mute = !IsOn || news;
        _receiver.Tune();
    }

    /// <summary>Distance within which this radio is considered close enough to duck ambient music while it is on.</summary>
    public float AmbientDuckRange => ambientDuckRange;

    /// <summary>The AudioSource that plays the station's songs. GameAudioMixer routes it to the Music group.</summary>
    public AudioSource MusicSource => audioSource;

    // Whether the radio is currently muted (off) or audible (on).
    private readonly NetworkVariable<bool> _isOn = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // Set to true the first time the radio is switched on. The station never stops after this.
    private readonly NetworkVariable<bool> _stationRunning = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // Server-only shuffled playlist queue.
    private int[] _shuffledQueue;
    private int   _queuePosition;

    // Index of the song the station is currently on.
    private readonly NetworkVariable<int> _currentSongIndex = new NetworkVariable<int>(
        -1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // Server network time at which the current song started. Used to seek clients to the right position.
    private readonly NetworkVariable<double> _songStartNetworkTime = new NetworkVariable<double>(
        0d,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // -------------------------------------------------------------------------
    // Netcode lifecycle
    // -------------------------------------------------------------------------

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Route the song source into the Music mixer group so the Music volume setting applies.
        GoodCopBadCop.Audio.GameAudioMixer.Route(audioSource);

        if (_receiver == null) _receiver = NewsReceiver.Create(transform, ambientDuckRange);
        _receiver.gameObject.SetActive(true);
        _news.OnValueChanged += StationChanged;
        _isOn.OnValueChanged             += OnIsOnChanged;
        _currentSongIndex.OnValueChanged += OnSongIndexChanged;
        ShiftManager.OnDayTransitionBlackout += HandleDayTransitionBlackout;

        // Sync late-joining clients: start playing at the correct position, then
        // apply the mute state so off-clients still hear nothing.
        if (_stationRunning.Value && _currentSongIndex.Value >= 0)
        {
            PlayAtCurrentNetworkPosition(_currentSongIndex.Value);
            audioSource.mute = !IsOn || _news.Value;
        }
    }

    public override void OnNetworkDespawn()
    {
        _news.OnValueChanged -= StationChanged;
        if (_receiver != null) _receiver.gameObject.SetActive(false);
        _isOn.OnValueChanged             -= OnIsOnChanged;
        _currentSongIndex.OnValueChanged -= OnSongIndexChanged;
        ShiftManager.OnDayTransitionBlackout -= HandleDayTransitionBlackout;
    }

    /// <summary>
    /// Switches the radio off between days (server write; the station itself keeps running,
    /// so the next interaction turns it back on at the live position).
    /// </summary>
    private void HandleDayTransitionBlackout()
    {
        if (!IsServer) return;
        _isOn.Value = false;
        _news.Value = true;
    }

    // -------------------------------------------------------------------------
    // Local receiver and server playlist clock
    // -------------------------------------------------------------------------

    private void Update()
    {
        if (!IsSpawned || _receiver == null || !NetworkManager.IsListening) return;
        var signal = ShiftManager.Instance != null ? ShiftManager.Instance.Broadcast : default;
        _receiver.Listen(IsOn && _news.Value, IsOn && !_news.Value, signal, NetworkManager.ServerTime.Time);

        if (!IsServer || !_stationRunning.Value) return;
        if (songs == null || songs.Length == 0) return;
        if (NetworkManager.Singleton == null) return;

        int idx = _currentSongIndex.Value;
        if (idx < 0 || idx >= songs.Length || songs[idx] == null) return;

        double elapsed = NetworkManager.Singleton.ServerTime.Time - _songStartNetworkTime.Value;
        if (elapsed >= songs[idx].length)
            PickNextSong();
    }

    // -------------------------------------------------------------------------
    // Interaction
    // -------------------------------------------------------------------------

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (!string.IsNullOrEmpty(interactVerb)) return interactVerb;
        return IsOn ? (_news.Value ? Loc.N("Turn off · 93.7 FM") : Loc.N("Turn off · 88.4 FM")) : Loc.N("Turn on");
    }

    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);

        if (IsServer)
            HandleToggleServer();
        else
            RequestToggleServerRpc();
    }

    // -------------------------------------------------------------------------
    // Server logic
    // -------------------------------------------------------------------------

    /// <summary>
    /// Handles toggling the radio. Starts the station on first use,
    /// then simply flips the mute state on subsequent interactions.
    /// </summary>
    private void HandleToggleServer()
    {
        if (!_stationRunning.Value)
        {
            // First press — start the station and immediately unmute.
            _stationRunning.Value = true;
            _isOn.Value           = true;
            PickNextSong();
        }
        else
        {
            // Station is already running; just toggle the audible state.
            _isOn.Value = !_isOn.Value;
        }
    }

    /// <summary>
    /// Advances to the next song in the shuffled queue. Re-shuffles when the
    /// queue is exhausted, ensuring no song repeats until all others have played.
    /// </summary>
    private void PickNextSong()
    {
        if (songs == null || songs.Length == 0) return;

        // Build or advance the queue.
        if (_shuffledQueue == null || _queuePosition >= _shuffledQueue.Length)
            BuildShuffledQueue();

        _songStartNetworkTime.Value = NetworkManager.Singleton.ServerTime.Time;
        _currentSongIndex.Value     = _shuffledQueue[_queuePosition++];
    }

    /// <summary>
    /// Builds a new shuffled queue using a Fisher-Yates shuffle.
    /// Avoids placing the last-played song first so there is no immediate repeat
    /// when the queue wraps around.
    /// </summary>
    private void BuildShuffledQueue()
    {
        int count = songs.Length;
        _shuffledQueue = new int[count];

        for (int i = 0; i < count; i++)
            _shuffledQueue[i] = i;

        // Fisher-Yates shuffle.
        for (int i = count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (_shuffledQueue[i], _shuffledQueue[j]) = (_shuffledQueue[j], _shuffledQueue[i]);
        }

        // If the first entry in the new queue matches the song that just finished,
        // swap it with the last entry to prevent an immediate repeat.
        if (count > 1 && _shuffledQueue[0] == _currentSongIndex.Value)
            (_shuffledQueue[0], _shuffledQueue[count - 1]) = (_shuffledQueue[count - 1], _shuffledQueue[0]);

        _queuePosition = 0;
    }

    // -------------------------------------------------------------------------
    // RPCs
    // -------------------------------------------------------------------------

    /// <summary>
    /// Relays a toggle request from a non-host client to the server.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestToggleServerRpc()
    {
        HandleToggleServer();
    }

    // -------------------------------------------------------------------------
    // NetworkVariable callbacks
    // -------------------------------------------------------------------------

    private void OnIsOnChanged(bool oldValue, bool newValue)
    {
        // The automatic between-days switch-off happens behind the blackout — stay silent.
        bool autoOff = !newValue && ShiftManager.Instance != null && ShiftManager.Instance.IsDayTransitionRunningLocally;
        if (!autoOff)
            PlayClickSound();

        if (newValue)
        {
            // The AudioSource keeps running while muted, so only re-sync if the clip
            // actually stopped (e.g. it finished while the radio was off).
            if (!audioSource.isPlaying && _currentSongIndex.Value >= 0)
                PlayAtCurrentNetworkPosition(_currentSongIndex.Value);

            audioSource.mute = _news.Value;
        }
        else
        {
            audioSource.mute = true;
        }
    }

    private void OnSongIndexChanged(int oldValue, int newValue)
    {
        if (newValue < 0) return;

        // Play the new song at the correct position; respect the current mute state.
        PlayAtCurrentNetworkPosition(newValue);
        audioSource.mute = !IsOn || _news.Value;
    }

    // -------------------------------------------------------------------------
    // Local audio helpers
    // -------------------------------------------------------------------------

    /// <summary>
    /// Plays the on/off click cue locally. Uses PlayClipAtPoint so it is heard
    /// on every client regardless of the radio's current mute state and doesn't
    /// interfere with the music AudioSource.
    /// </summary>
    private void PlayClickSound()
    {
        if (clickSound == null) return;
        AudioSource.PlayClipAtPoint(clickSound, transform.position);
    }

    /// <summary>
    /// Loads the clip at <paramref name="songIndex"/>, seeks to the position
    /// the station is currently at based on ServerTime, and starts playback.
    /// </summary>
    private void PlayAtCurrentNetworkPosition(int songIndex)
    {
        if (audioSource == null) return;
        if (songs == null || songIndex < 0 || songIndex >= songs.Length) return;

        AudioClip clip = songs[songIndex];
        if (clip == null) return;

        double elapsed  = NetworkManager.Singleton.ServerTime.Time - _songStartNetworkTime.Value;
        float  seekTime = Mathf.Clamp((float)elapsed, 0f, clip.length - 0.05f);

        audioSource.clip = clip;
        audioSource.loop = false;
        audioSource.time = seekTime;
        audioSource.Play();
    }
}
