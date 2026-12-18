using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DG.Tweening;
using GoodCopBadCop.Input;
using GoodCopBadCop.Population;
using GoodCopBadCop.SuspectPaperwork;
using TMPro;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Terminal kiosk. Navigation is server-authoritative: whichever client is currently
/// operating the terminal sends navigation requests to the server, the server resolves
/// them into a compact <see cref="NavSyncState"/> and stores it in a replicated
/// <see cref="NetworkVariable{T}"/>. Every client (including the host) reacts to changes
/// of that NetworkVariable by deterministically rebuilding the exact same screen locally,
/// so the monitor's rendered Canvas/RenderTexture content and camera on/off state are
/// identical for every player, not just the one currently interacting.
/// </summary>
public class PC : Interactable
{
    private enum TerminalSection { All, Active, Deceased, Quarantine, News }
    private enum TerminalScreen { RootMenu, RegistryMenu, List, Profile, NewsEntry }
    private enum LetterFilter { None, AF, GL, MR, SZ }

    private enum NavAction
    {
        EnterTerminal,
        ExitTerminal,
        OpenRootMenu,
        OpenRegistry,
        OpenAll,
        OpenActive,
        OpenDeceased,
        OpenQuarantine,
        OpenNews,
        OpenProfile,
        OpenNewsEntry,
        NextProfile,
        PreviousProfile,
        NextNews,
        PreviousNews,
        FilterLetters,
        ClearFilter,
        SetSearch,
        Back,
        // Opens a profile chosen by the requesting client's own (language-sorted) list, without a history entry.
        StepToProfile
    }

    /// <summary>
    /// The full description of what the terminal screen should currently be showing.
    /// Deliberately minimal (only identifiers, never data references) so it can be
    /// replicated via a NetworkVariable: every client rebuilds the identical UI from
    /// these identifiers plus its own local (already-synced-elsewhere) game data.
    /// </summary>
    private struct NavSyncState : INetworkSerializable, IEquatable<NavSyncState>
    {
        public TerminalScreen Screen;
        public TerminalSection Section;
        public LetterFilter Filter;
        public int SuspectIndex;
        public int NewsDay;
        public bool IsActive;
        public bool HasBack;
        public bool HasPrevious;
        public bool HasNext;
        /// <summary>Search text typed into the list screen's search bar. Kept while drilling into
        /// a profile/news entry so Prev/Next and Back stay within the search results.</summary>
        public FixedString64Bytes SearchQuery;

        public static NavSyncState Root(bool active) => new NavSyncState
        {
            Screen = TerminalScreen.RootMenu,
            Section = TerminalSection.All,
            Filter = LetterFilter.None,
            SuspectIndex = -1,
            NewsDay = -1,
            IsActive = active,
            HasBack = false,
            HasPrevious = false,
            HasNext = false,
            SearchQuery = default
        };

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Screen);
            serializer.SerializeValue(ref Section);
            serializer.SerializeValue(ref Filter);
            serializer.SerializeValue(ref SuspectIndex);
            serializer.SerializeValue(ref NewsDay);
            serializer.SerializeValue(ref IsActive);
            serializer.SerializeValue(ref HasBack);
            serializer.SerializeValue(ref HasPrevious);
            serializer.SerializeValue(ref HasNext);
            serializer.SerializeValue(ref SearchQuery);
        }

        public bool Equals(NavSyncState other) =>
            Screen == other.Screen && Section == other.Section && Filter == other.Filter &&
            SuspectIndex == other.SuspectIndex && NewsDay == other.NewsDay && IsActive == other.IsActive &&
            HasBack == other.HasBack && HasPrevious == other.HasPrevious && HasNext == other.HasNext &&
            SearchQuery.Equals(other.SearchQuery);

        /// <summary>True when the two states only differ by their search query.</summary>
        public bool EqualsIgnoringSearch(NavSyncState other)
        {
            other.SearchQuery = SearchQuery;
            other.HasPrevious = HasPrevious;
            other.HasNext = HasNext;
            return Equals(other);
        }

        public override bool Equals(object obj) => obj is NavSyncState other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Screen, Section, Filter, SuspectIndex, NewsDay, IsActive);
    }

    private const string VillageName = "Saplavi";
    private const int DefaultTerminalPopulation = 300;
    private const int MaxSearchQueryBytes = 60;
    private static readonly DateTime NewspaperStartDate = new DateTime(1989, 10, 20);

    [Header("Data")]
    [SerializeField] private SuspectSet _suspectSet;
    [SerializeField] private NewspaperContentScriptable[] _newspaperContentScriptables;

    [Header("Set Up")]
    [SerializeField] private GameObject computerCamera;
    [SerializeField] private Transform lookAtTarget;
    [SerializeField] private Transform standPos;
    [SerializeField] private SimpleCanvasCursorFromMouseDelta _virtualCanvasCursor;
    [Tooltip("The Camera that renders the terminal UI onto the monitor's render texture. Only needs to be active while a player is using the terminal.")]
    [SerializeField] private GameObject screenRenderCamera;
    [SerializeField] private AudioClip enterPCViewSfx;

    [Header("Idle Sound")]
    [Tooltip("Dedicated looping AudioSource used for the terminal's idle hum while the PC view is active. Should have loop enabled and playOnAwake disabled.")]
    [SerializeField] private AudioSource idleAudioSource;
    [SerializeField] private AudioClip idleSfx;
    [SerializeField, Range(0f, 1f)] private float idleSfxVolume = 1f;
    [SerializeField] private float idleFadeDuration = 0.5f;

    [Header("Terminal")]
    [SerializeField] private TextMeshProUGUI header;
    [SerializeField] private FileListView fileListView;
    [SerializeField] private ProfileView profileView;
    [SerializeField] private NewsView newsView;
    [SerializeField] private ClickablePCElement backButton;
    [SerializeField] private ClickablePCElement previousButton;
    [SerializeField] private ClickablePCElement nextButton;
    [SerializeField] private SimpleCanvasCursorFromMouseDelta mouseCursor;



    [VContainer.Inject] private IPopulationModel _populationModel;

    // ── Networked navigation state (server-authoritative) ───────────────────────
    private readonly NetworkVariable<NavSyncState> _navState = new NetworkVariable<NavSyncState>(
        NavSyncState.Root(false),
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Debug "current day" override, replicated so every client's deterministic list rebuilding stays in sync.</summary>
    private readonly NetworkVariable<int> _debugDayOverrideNet = new NetworkVariable<int>(
        -1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // ── Server-only bookkeeping (never networked directly; only its effects are) ─
    private readonly Stack<NavSyncState> _serverHistory = new();
    private bool _serverRestoring;

    // ── Local, per-player state ──────────────────────────────────────────────────
    /// <summary>True while the local player is operating any PC terminal (blocks the guidebook, etc.).</summary>
    public static bool IsLocalPlayerUsingTerminal { get; private set; }

    private bool _pcActive;
    private bool pcActive
    {
        get => _pcActive;
        set
        {
            if (_pcActive == value) return;
            _pcActive = value;
            IsLocalPlayerUsingTerminal = value;
        }
    }
    private int _debugCurrentDayOverride = -1;
    private PlayerInteractionController _player;
    private Coroutine _idleFadeCoroutine;
    private NavSyncState _lastAppliedState;
    private bool _hasAppliedState;

    private void Start()
    {
        CloseAllScreens();
        SetScreenRenderCameraActive(false);
        SetComputerCameraActive(false);
        if (fileListView != null)
            fileListView.SearchQueryChanged += HandleSearchQueryChanged;
        Loc.LanguageChanged += HandleLanguageChanged;
    }

    public override void OnDestroy()
    {
        pcActive = false;
        if (fileListView != null)
            fileListView.SearchQueryChanged -= HandleSearchQueryChanged;
        Loc.LanguageChanged -= HandleLanguageChanged;
        base.OnDestroy();
    }

    // Names, sort order and letter buckets depend on the local language: re-render the current screen.
    private void HandleLanguageChanged()
    {
        if (_hasAppliedState && _navState.Value.IsActive)
            ApplySyncedState(_navState.Value);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _navState.OnValueChanged += HandleNavStateChanged;
        ShiftManager.OnDayTransitionBlackout += HandleDayTransitionBlackout;
        ApplySyncedState(_navState.Value);
    }

    public override void OnNetworkDespawn()
    {
        _navState.OnValueChanged -= HandleNavStateChanged;
        ShiftManager.OnDayTransitionBlackout -= HandleDayTransitionBlackout;
        base.OnNetworkDespawn();
    }

    /// <summary>
    /// Powers the terminal down between days. Runs on every peer: the server resets the
    /// replicated nav state to off, and any peer still operating the terminal is kicked out
    /// of the PC view locally so the new day starts with it idle until someone interacts.
    /// </summary>
    private void HandleDayTransitionBlackout()
    {
        if (pcActive)
            ForceExitPCForDayTransition();

        if (IsServer && _navState.Value.IsActive)
            ServerExitTerminal();
    }

    private void ForceExitPCForDayTransition()
    {
        pcActive = false;
        SetComputerCameraActive(false);
        if (UIController.Instance != null) UIController.Instance.HideBackButton();
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;
        if (_virtualCanvasCursor != null) _virtualCanvasCursor.enabled = false;
        RefreshSearchField(_navState.Value);
        UIController.Instance?.ShowPlayerUI();
        if (_player == null) return;
        _player.SetCanInteract(true, "");
        // Screen is black: snap the camera back instead of tweening it.
        _player.playerMovementController.ResetCameraPos(true, 0f, () => _player.playerMovementController.SetCanControl(true));
        _player = null;
    }

    private void HandleNavStateChanged(NavSyncState previous, NavSyncState current) => ApplySyncedState(current);

    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);
        SFXController.Instance?.Play(enterPCViewSfx);
        player.playerMovementController.SetCanControl(false);
        player.SetCanInteract(false, "");
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Confined;
        ShowPCBackButton();
        UIController.Instance?.ClosePlayerUI();

        if (lookAtTarget != null)
            player.playerMovementController.LookAtTarget(lookAtTarget.transform);
        if (standPos != null)
        {
            player.transform.DOMove(standPos.position, 0.5f);
            player.transform.DORotate(standPos.rotation.eulerAngles, 0.5f);
        }
        if (computerCamera != null)
            player.playerMovementController.MoveCameraTo(computerCamera.transform);
        SetComputerCameraActive(true);

        pcActive = true;
        _player = player;
        if (_virtualCanvasCursor != null)
            _virtualCanvasCursor.enabled = true;

        if (!_navState.Value.IsActive)
            Navigate(NavAction.EnterTerminal);
        else
            RefreshSearchField(_navState.Value);
    }

    private void Update()
    {
        // While the search bar owns the keyboard, Escape only unfocuses it.
        if (pcActive && Input.GetButtonDown("Back") && !TextInputFocus.IsCapturingKeyboard)
            HandleBackButton();
    }

    public void DebugSetCurrentDay(int currentDay)
    {
        _debugCurrentDayOverride = currentDay;
        if (IsSpawned)
            DebugSetCurrentDayRpc(currentDay);
        else
            _debugDayOverrideNet.Value = currentDay;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void DebugSetCurrentDayRpc(int currentDay) => _debugDayOverrideNet.Value = currentDay;

    public void DebugOpenTerminal()
    {
        pcActive = true;
        if (_virtualCanvasCursor != null)
            _virtualCanvasCursor.enabled = true;
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Confined;
        ShowPCBackButton();
        UIController.Instance?.ClosePlayerUI();

        if (!_navState.Value.IsActive)
            Navigate(NavAction.EnterTerminal);
        else
            RefreshSearchField(_navState.Value);
    }

    // ── Public navigation API (buttons / other components call these) ───────────

    public void OpenScreen(GameObject screen) => Navigate(NavAction.OpenRootMenu);

    public void CloseAllScreens()
    {
        SetViewActive(fileListView, false);
        SetViewActive(profileView, false);
        SetViewActive(newsView, false);
    }

    public void OpenRegistry() => Navigate(NavAction.OpenRegistry);
    public void OpenResidents() => OpenActive();
    public void OpenActive() => Navigate(NavAction.OpenActive);
    public void OpenAll() => Navigate(NavAction.OpenAll);
    public void OpenDeceased() => Navigate(NavAction.OpenDeceased);
    public void OpenQuarantine() => Navigate(NavAction.OpenQuarantine);
    public void OpenNews() => Navigate(NavAction.OpenNews);

    public void OpenProfilePage(SuspectData suspectData)
    {
        int index = GetSuspectIndex(suspectData);
        if (index < 0) return;
        Navigate(NavAction.OpenProfile, suspectIndex: index);
    }

    public void OpenNewsEntryPage(TerminalNewsEntry newsEntry)
    {
        if (newsEntry == null) return;
        Navigate(NavAction.OpenNewsEntry, newsDay: newsEntry.Day);
    }

    public void OpenNextProfile() => StepProfileLocal(1);
    public void OpenPreviousProfile() => StepProfileLocal(-1);

    public bool CanOpenNextProfile() => _navState.Value.Screen == TerminalScreen.Profile && ComputeHasNext(_navState.Value);
    public bool CanOpenPreviousProfile() => _navState.Value.Screen == TerminalScreen.Profile && ComputeHasPrevious(_navState.Value);

    /// <summary>
    /// Next/previous profile in the LOCAL player's list order. Suspect lists are sorted by the local language
    /// (<see cref="SortSuspects"/>), so clients can disagree on order; the requester resolves the target and the
    /// server only opens that suspect index.
    /// </summary>
    private void StepProfileLocal(int direction)
    {
        NavSyncState current = _navState.Value;
        if (current.Screen != TerminalScreen.Profile) return;

        List<SuspectData> list = GetVisibleSuspects(current);
        int pos = FindSuspectPosition(list, current.SuspectIndex);
        if (pos < 0) return;

        int newPos = Mathf.Clamp(pos + direction, 0, list.Count - 1);
        if (newPos == pos) return;
        Navigate(NavAction.StepToProfile, suspectIndex: GetSuspectIndex(list[newPos]));
    }

    public string GetTerminalStatus(SuspectData suspectData)
    {
        string status = GetBaseStatus(suspectData);
        if (status != "QUARANTINED" || _navState.Value.Section != TerminalSection.Quarantine)
            return status;
        int daysLeft = SuspectRunRecords.Instance != null ? SuspectRunRecords.Instance.GetRemainingQuarantineDays(suspectData, GetCurrentDay()) : 0;
        return $"QUARANTINED - {daysLeft} {(daysLeft == 1 ? "DAY" : "DAYS")} LEFT";
    }

    public void FilterAF() => Navigate(NavAction.FilterLetters, filter: LetterFilter.AF);
    public void FilterGL() => Navigate(NavAction.FilterLetters, filter: LetterFilter.GL);
    public void FilterMR() => Navigate(NavAction.FilterLetters, filter: LetterFilter.MR);
    public void FilterSZ() => Navigate(NavAction.FilterLetters, filter: LetterFilter.SZ);
    public void ClearLetterFilter() => Navigate(NavAction.ClearFilter);

    public void SetSearchQuery(string query) => Navigate(NavAction.SetSearch, search: ToSearchQuery(query));

    private void HandleSearchQueryChanged(string query)
    {
        if (pcActive)
            SetSearchQuery(query);
    }

    // ── Request / dispatch plumbing ──────────────────────────────────────────────

    /// <summary>
    /// Entry point for every navigation intent. When networked, forwards the request to
    /// the server (which is the sole writer of <see cref="_navState"/>); every client then
    /// re-renders from the resulting synced state. When not networked (editor preview /
    /// terminal emulator scenes with no NetworkManager), applies and renders immediately.
    /// </summary>
    private void Navigate(NavAction action, int suspectIndex = -1, int newsDay = -1, LetterFilter filter = LetterFilter.None, FixedString64Bytes search = default)
    {
        if (IsSpawned)
        {
            RequestNavigateRpc(action, suspectIndex, newsDay, filter, search);
        }
        else
        {
            ApplyNavAction(action, suspectIndex, newsDay, filter, search);
            ApplySyncedState(_navState.Value);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestNavigateRpc(NavAction action, int suspectIndex, int newsDay, LetterFilter filter, FixedString64Bytes search) =>
        ApplyNavAction(action, suspectIndex, newsDay, filter, search);

    private void ApplyNavAction(NavAction action, int suspectIndex, int newsDay, LetterFilter filter, FixedString64Bytes search)
    {
        switch (action)
        {
            case NavAction.EnterTerminal: ServerEnterTerminal(); break;
            case NavAction.ExitTerminal: ServerExitTerminal(); break;
            case NavAction.OpenRootMenu: ServerOpenRootMenu(false); break;
            case NavAction.OpenRegistry: ServerOpenRegistry(true); break;
            case NavAction.OpenAll: ServerOpenSection(TerminalSection.All, true); break;
            case NavAction.OpenActive: ServerOpenSection(TerminalSection.Active, true); break;
            case NavAction.OpenDeceased: ServerOpenSection(TerminalSection.Deceased, true); break;
            case NavAction.OpenQuarantine: ServerOpenSection(TerminalSection.Quarantine, true); break;
            case NavAction.OpenNews: ServerOpenSection(TerminalSection.News, true); break;
            case NavAction.OpenProfile: ServerOpenProfileInternal(suspectIndex, true); break;
            case NavAction.OpenNewsEntry: ServerOpenNewsEntryInternal(newsDay, true); break;
            case NavAction.NextProfile: ServerStepProfile(1); break;
            case NavAction.PreviousProfile: ServerStepProfile(-1); break;
            case NavAction.NextNews: ServerStepNews(1); break;
            case NavAction.PreviousNews: ServerStepNews(-1); break;
            case NavAction.FilterLetters: ServerApplyFilter(filter); break;
            case NavAction.ClearFilter: ServerApplyFilter(LetterFilter.None); break;
            case NavAction.SetSearch: ServerApplySearch(search); break;
            case NavAction.Back: ServerGoBack(); break;
            case NavAction.StepToProfile: ServerOpenProfileInternal(suspectIndex, false); break;
        }
    }

    // ── Server-authoritative navigation logic ────────────────────────────────────

    private void ServerCommit(NavSyncState state, bool pushHistory)
    {
        if (pushHistory)
            ServerPushHistory();

        state.IsActive = true;
        state.HasBack = _serverHistory.Count > 0;
        state.HasPrevious = ComputeHasPrevious(state);
        state.HasNext = ComputeHasNext(state);
        _navState.Value = state;
    }

    private void ServerPushHistory()
    {
        if (!_serverRestoring)
            _serverHistory.Push(_navState.Value);
    }

    private void ServerEnterTerminal()
    {
        _serverHistory.Clear();
        _serverRestoring = false;
        ServerOpenRootMenu(false);
    }

    private void ServerExitTerminal()
    {
        _serverHistory.Clear();
        _navState.Value = NavSyncState.Root(false);
    }

    private void ServerGoBack()
    {
        if (_serverHistory.Count == 0)
        {
            ServerExitTerminal();
            return;
        }

        NavSyncState previous = _serverHistory.Pop();
        _serverRestoring = true;
        ServerCommit(previous, false);
        _serverRestoring = false;
    }

    private void ServerOpenRootMenu(bool pushHistory) => ServerCommit(new NavSyncState
    {
        Screen = TerminalScreen.RootMenu,
        Section = TerminalSection.All,
        Filter = LetterFilter.None,
        SuspectIndex = -1,
        NewsDay = -1
    }, pushHistory);

    private void ServerOpenRegistry(bool pushHistory) => ServerCommit(new NavSyncState
    {
        Screen = TerminalScreen.RegistryMenu,
        Section = TerminalSection.All,
        Filter = LetterFilter.None,
        SuspectIndex = -1,
        NewsDay = -1
    }, pushHistory);

    private void ServerOpenSection(TerminalSection section, bool pushHistory) => ServerCommit(new NavSyncState
    {
        Screen = TerminalScreen.List,
        Section = section,
        Filter = LetterFilter.None,
        SuspectIndex = -1,
        NewsDay = -1
    }, pushHistory);

    private void ServerOpenProfileInternal(int suspectIndex, bool pushHistory)
    {
        if (suspectIndex < 0) return;
        NavSyncState next = _navState.Value;
        next.Screen = TerminalScreen.Profile;
        next.SuspectIndex = suspectIndex;
        ServerCommit(next, pushHistory);
    }

    private void ServerOpenNewsEntryInternal(int day, bool pushHistory)
    {
        NavSyncState next = _navState.Value;
        next.Screen = TerminalScreen.NewsEntry;
        next.Section = TerminalSection.News;
        next.NewsDay = day;
        ServerCommit(next, pushHistory);
    }

    private void ServerStepProfile(int direction)
    {
        NavSyncState current = _navState.Value;
        if (current.Screen != TerminalScreen.Profile) return;

        List<SuspectData> list = GetVisibleSuspects(current);
        int pos = FindSuspectPosition(list, current.SuspectIndex);
        if (pos < 0) return;

        int newPos = Mathf.Clamp(pos + direction, 0, list.Count - 1);
        ServerOpenProfileInternal(GetSuspectIndex(list[newPos]), false);
    }

    private void ServerStepNews(int direction)
    {
        NavSyncState current = _navState.Value;
        if (current.Screen != TerminalScreen.NewsEntry) return;

        List<TerminalNewsEntry> entries = GetVisibleNewsEntries(current);
        int pos = entries.FindIndex(e => e.Day == current.NewsDay);
        if (pos < 0) return;

        int newPos = Mathf.Clamp(pos + direction, 0, entries.Count - 1);
        ServerOpenNewsEntryInternal(entries[newPos].Day, false);
    }

    private void ServerApplySearch(FixedString64Bytes search)
    {
        NavSyncState current = _navState.Value;
        if (!current.IsActive || current.Screen != TerminalScreen.List) return;
        if (current.SearchQuery.Equals(search)) return;

        NavSyncState next = current;
        next.SearchQuery = search;
        ServerCommit(next, false);
    }

    private void ServerApplyFilter(LetterFilter filter)
    {
        NavSyncState current = _navState.Value;
        if (current.Screen != TerminalScreen.List || current.Section == TerminalSection.News) return;

        NavSyncState next = current;
        next.Filter = filter;
        ServerCommit(next, false);
    }

    private bool ComputeHasPrevious(NavSyncState state)
    {
        if (state.Screen == TerminalScreen.Profile)
            return FindSuspectPosition(GetVisibleSuspects(state), state.SuspectIndex) > 0;
        if (state.Screen == TerminalScreen.NewsEntry)
            return GetVisibleNewsEntries(state).FindIndex(e => e.Day == state.NewsDay) > 0;
        return false;
    }

    private bool ComputeHasNext(NavSyncState state)
    {
        if (state.Screen == TerminalScreen.Profile)
        {
            List<SuspectData> list = GetVisibleSuspects(state);
            int pos = FindSuspectPosition(list, state.SuspectIndex);
            return pos >= 0 && pos < list.Count - 1;
        }
        if (state.Screen == TerminalScreen.NewsEntry)
        {
            List<TerminalNewsEntry> entries = GetVisibleNewsEntries(state);
            int pos = entries.FindIndex(e => e.Day == state.NewsDay);
            return pos >= 0 && pos < entries.Count - 1;
        }
        return false;
    }

    // ── Client-side rendering (runs identically on every client, incl. host) ────

    private void ApplySyncedState(NavSyncState state)
    {
        // Typing in the search bar only changes the query; skip the full cursor reset so the
        // hovered element (usually the search bar itself) doesn't replay its hover sound per key.
        bool searchOnlyChange = _hasAppliedState && state.IsActive && _lastAppliedState.IsActive &&
                                state.Screen == TerminalScreen.List && state.EqualsIgnoringSearch(_lastAppliedState);
        _lastAppliedState = state;
        _hasAppliedState = true;

        SetScreenRenderCameraActive(state.IsActive);

        if (!state.IsActive)
        {
            CloseAllScreens();
            StopIdleSound();
            RefreshSearchField(state);
            RefreshNavigationButtonsSynced(state);
            return;
        }

        PlayIdleSound();

        switch (state.Screen)
        {
            case TerminalScreen.RootMenu:
                ShowFileList(VillageName, $"Population: {GetPopulationAliveForTerminal()}", new List<PCListItemModel>
                {
                    new PCListItemModel("Registry", PCListItemIcon.Folder, () => Navigate(NavAction.OpenRegistry)),
                    new PCListItemModel("News", PCListItemIcon.Folder, () => Navigate(NavAction.OpenNews))
                });
                break;
            case TerminalScreen.RegistryMenu:
                ShowFileList("Registry", "Index", new List<PCListItemModel>
                {
                    new PCListItemModel("All", PCListItemIcon.Folder, () => Navigate(NavAction.OpenAll)),
                    new PCListItemModel("Active", PCListItemIcon.Folder, () => Navigate(NavAction.OpenActive)),
                    new PCListItemModel("Quarantine", PCListItemIcon.Folder, () => Navigate(NavAction.OpenQuarantine)),
                    new PCListItemModel("Deceased", PCListItemIcon.Folder, () => Navigate(NavAction.OpenDeceased))
                });
                break;
            case TerminalScreen.List:
                RenderListScreen(state);
                break;
            case TerminalScreen.Profile:
                RenderProfileScreen(state);
                break;
            case TerminalScreen.NewsEntry:
                RenderNewsEntryScreen(state);
                break;
        }

        RefreshSearchField(state);
        RefreshNavigationButtonsSynced(state);

        if (searchOnlyChange)
            RefreshMouseTargetsOnly();
        else
            RefreshMouseDelayed();
    }

    private void RenderListScreen(NavSyncState state)
    {
        string query = state.SearchQuery.ToString();
        bool searching = !string.IsNullOrWhiteSpace(query);

        if (state.Section == TerminalSection.News)
        {
            List<TerminalNewsEntry> entries = BuildNewsEntries();
            List<TerminalNewsEntry> visibleEntries = FilterNewsBySearch(entries, query);
            string summary = searching
                ? GetSearchSummary(visibleEntries.Count, entries.Count)
                : entries.Count > 0 ? $"NEWS ARCHIVE: {entries.Count} ISSUES" : "NEWS ARCHIVE: NO ISSUES";
            ShowFileList("News", summary, WithNoMatchesPlaceholder(BuildNewsItems(visibleEntries), searching));
            return;
        }

        List<SuspectData> filteredList = ApplyLetterFilter(GetSectionBaseList(state.Section), state.Filter);
        List<SuspectData> visibleList = FilterSuspectsBySearch(filteredList, query, state.Section);
        string label = searching ? GetSearchSummary(visibleList.Count, filteredList.Count) : GetSectionSummary(state.Section);
        ShowFileList("Registry", label, WithNoMatchesPlaceholder(BuildSuspectItems(visibleList, state.Section), searching));
    }

    private void RenderProfileScreen(NavSyncState state)
    {
        SuspectData suspect = GetSuspectByIndex(state.SuspectIndex);
        if (suspect == null) return;

        CloseAllScreens();
        SetHeader("Profile");
        SetViewActive(profileView, true);
        profileView.Show(suspect, GetProfileEntryReason(suspect), GetProfileLastEntryDate(suspect), GetProfileStatus(suspect));
    }

    private void RenderNewsEntryScreen(NavSyncState state)
    {
        TerminalNewsEntry entry = BuildNewsEntries().Find(e => e.Day == state.NewsDay);
        if (entry == null) return;

        CloseAllScreens();
        SetHeader("News");
        SetViewActive(newsView, true);
        newsView.Show(entry);
    }

    private void ShowFileList(string headerText, string label, IReadOnlyList<PCListItemModel> items)
    {
        // Don't toggle the file list off/on here: that would disable the search bar and drop its
        // keyboard focus every time the list re-renders while the player is typing.
        SetViewActive(profileView, false);
        SetViewActive(newsView, false);
        SetHeader(headerText);
        SetViewActive(fileListView, true);
        fileListView.Show(label, items);
    }

    private void RefreshSearchField(NavSyncState state)
    {
        if (fileListView == null) return;
        bool visible = state.IsActive && state.Screen == TerminalScreen.List;
        fileListView.ConfigureSearch(visible, state.SearchQuery.ToString(), pcActive);
    }

    private static List<PCListItemModel> WithNoMatchesPlaceholder(List<PCListItemModel> items, bool searching)
    {
        if (searching && items.Count == 0)
            items.Add(new PCListItemModel("NO MATCHING RECORDS", PCListItemIcon.Unknown, null, null, false));
        return items;
    }

    private static string GetSearchSummary(int matches, int total) => $"MATCHES: {matches}/{total}";

    private List<PCListItemModel> BuildSuspectItems(IReadOnlyList<SuspectData> suspects, TerminalSection section)
    {
        var items = new List<PCListItemModel>();
        if (suspects == null) return items;
        for (int i = 0; i < suspects.Count; i++)
        {
            SuspectData suspect = suspects[i];
            if (suspect == null) continue;
            string displayName = GetListDisplayName(suspect);
            string status = GetListStatus(suspect, section);
            string text = string.IsNullOrWhiteSpace(status) ? displayName : displayName + " - " + status;
            int index = GetSuspectIndex(suspect);
            items.Add(new PCListItemModel(text, PCListItemIcon.Profile, () => Navigate(NavAction.OpenProfile, suspectIndex: index), suspect.IDPhoto));
        }
        return items;
    }

    private string GetListStatus(SuspectData suspect, TerminalSection section)
    {
        if (section == TerminalSection.Deceased)
            return GetDeathDate(suspect);

        if (section == TerminalSection.Quarantine)
        {
            int daysLeft = SuspectRunRecords.Instance != null
                ? SuspectRunRecords.Instance.GetRemainingQuarantineDays(suspect, GetCurrentDay())
                : 0;
            return $"{daysLeft} {(daysLeft == 1 ? "DAY" : "DAYS")} LEFT";
        }

        string status = GetTerminalStatus(suspect);
        return status == "CLEAR" ? string.Empty : status;
    }

    private string GetDeathDate(SuspectData suspect)
    {
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspect);
        return record != null && record.killedOnDay > 0
            ? FormatTerminalNumericDate(NewspaperStartDate.AddDays(record.killedOnDay - 1))
            : "unknown";
    }

    /// <summary>
    /// Short numeric terminal date (death / last entry). English keeps the original "MM/dd/yy"; other languages use
    /// their lockit numeric form via <see cref="LocalizedDate"/>.
    /// </summary>
    private static string FormatTerminalNumericDate(DateTime date)
    {
        return Loc.CurrentLanguage == Loc.SourceLanguage
            ? date.ToString("MM/dd/yy", System.Globalization.CultureInfo.InvariantCulture)
            : LocalizedDate.Format(date, LocalizedDate.Style.Numeric);
    }

    private List<PCListItemModel> BuildNewsItems(List<TerminalNewsEntry> entries)
    {
        var items = new List<PCListItemModel>();
        if (entries == null) return items;
        for (int i = 0; i < entries.Count; i++)
        {
            TerminalNewsEntry newsEntry = entries[i];
            string newsHeader = newsEntry?.Content != null ? newsEntry.Content.headerText : "MISSING NEWS ENTRY";
            string date = newsEntry != null ? newsEntry.Date : "UNKNOWN DATE";
            int day = newsEntry?.Day ?? -1;
            items.Add(new PCListItemModel($"{date} - {newsHeader}", PCListItemIcon.Unknown, () => Navigate(NavAction.OpenNewsEntry, newsDay: day), null, newsEntry?.Content != null));
        }
        return items;
    }

    private void RefreshNavigationButtonsSynced(NavSyncState state)
    {
        ConfigureButton(backButton, state.IsActive && state.HasBack, () => Navigate(NavAction.Back));

        bool profileScreen = state.Screen == TerminalScreen.Profile;
        bool newsScreen = state.Screen == TerminalScreen.NewsEntry;

        // Profile order is per-client (language-sorted), so evaluate prev/next locally; news order is shared.
        bool showPrevious = state.IsActive && (profileScreen ? ComputeHasPrevious(state) : newsScreen && state.HasPrevious);
        bool showNext = state.IsActive && (profileScreen ? ComputeHasNext(state) : newsScreen && state.HasNext);

        ConfigureButton(previousButton, showPrevious, profileScreen ? () => StepProfileLocal(-1) : () => Navigate(NavAction.PreviousNews));
        ConfigureButton(nextButton, showNext, profileScreen ? () => StepProfileLocal(1) : () => Navigate(NavAction.NextNews));
    }

    private static void ConfigureButton(ClickablePCElement button, bool visible, Action onClick)
    {
        if (button == null) return;
        button.gameObject.SetActive(visible);
        button.SetClickHandler(visible ? onClick : null);
    }

    // ── Deterministic data helpers (identical results on every client) ──────────

    private List<SuspectData> GetSectionBaseList(TerminalSection section)
    {
        switch (section)
        {
            case TerminalSection.Active: return GetActiveSuspects();
            case TerminalSection.Deceased: return SortSuspects(GetAllNamedSuspects().Where(IsDeceased));
            case TerminalSection.Quarantine: return GetQuarantineSuspects();
            case TerminalSection.News: return new List<SuspectData>();
            default: return GetAllNamedSuspects();
        }
    }

    private List<SuspectData> GetQuarantineSuspects()
    {
        int day = GetCurrentDay();
        IEnumerable<SuspectData> suspects = SuspectRunRecords.Instance != null
            ? SuspectRunRecords.Instance.GetActiveQuarantineRecords(day).Where(r => r?.SuspectData != null).Select(r => r.SuspectData)
            : Enumerable.Empty<SuspectData>();
        return SortSuspects(suspects);
    }

    private static List<SuspectData> ApplyLetterFilter(List<SuspectData> baseList, LetterFilter filter)
    {
        if (baseList == null) return new List<SuspectData>();
        if (filter == LetterFilter.None) return baseList;

        return baseList
            .Where(s => s != null && !string.IsNullOrWhiteSpace(s.LastName))
            .Where(s => InFilterRange(GetAlphabetFilterChar(Loc.Name(s.LastName)), filter))
            .ToList(); // baseList is already in local-language order (SortSuspects)
    }

    /// <summary>
    /// Letter buckets follow the script of the (localized) last name: Latin A–F / G–L / M–R / S–Z,
    /// Cyrillic А–Е / Ж–Л / М–Р / С–Я. Other scripts only appear unfiltered.
    /// </summary>
    private static bool InFilterRange(char c, LetterFilter filter)
    {
        (char start, char end) = c >= '\u0400' && c <= '\u04FF' ? GetCyrillicFilterRange(filter) : GetFilterRange(filter);
        return c >= start && c <= end;
    }

    private static (char, char) GetCyrillicFilterRange(LetterFilter filter) => filter switch
    {
        LetterFilter.AF => ('А', 'Е'),
        LetterFilter.GL => ('Ж', 'Л'),
        LetterFilter.MR => ('М', 'Р'),
        LetterFilter.SZ => ('С', 'Я'),
        _ => ('А', 'Я')
    };

    private static (char, char) GetFilterRange(LetterFilter filter) => filter switch
    {
        LetterFilter.AF => ('A', 'F'),
        LetterFilter.GL => ('G', 'L'),
        LetterFilter.MR => ('M', 'R'),
        LetterFilter.SZ => ('S', 'Z'),
        _ => ('A', 'Z')
    };

    // ── Search ──────────────────────────────────────────────────────────────────

    /// <summary>The suspects shown for a state's section after the letter filter and search query.</summary>
    private List<SuspectData> GetVisibleSuspects(NavSyncState state) =>
        FilterSuspectsBySearch(ApplyLetterFilter(GetSectionBaseList(state.Section), state.Filter), state.SearchQuery.ToString(), state.Section);

    private List<TerminalNewsEntry> GetVisibleNewsEntries(NavSyncState state) =>
        FilterNewsBySearch(BuildNewsEntries(), state.SearchQuery.ToString());

    private List<SuspectData> FilterSuspectsBySearch(List<SuspectData> suspects, string query, TerminalSection section)
    {
        string[] terms = GetSearchTerms(query);
        if (suspects == null || terms.Length == 0) return suspects ?? new List<SuspectData>();

        // Names/status/headers are matched in English AND every translated language (Loc.*SearchText), not just the
        // local one: the query is replicated, so every client must get the same result list regardless of language.
        return suspects.Where(s => s != null && MatchesAllTerms(
            $"{s.LastName}, {s.FirstName} {Loc.NameSearchText(s.LastName)} {Loc.NameSearchText(s.FirstName)} {s.IDNumber} {Loc.SourceSearchText(GetListStatus(s, section))}", terms)).ToList();
    }

    private static List<TerminalNewsEntry> FilterNewsBySearch(List<TerminalNewsEntry> entries, string query)
    {
        string[] terms = GetSearchTerms(query);
        if (entries == null || terms.Length == 0) return entries ?? new List<TerminalNewsEntry>();

        return entries.Where(e => e != null && MatchesAllTerms(
            $"{e.Date} {Loc.SourceSearchText(e.Content?.headerText)} {Loc.SourceSearchText(e.Content?.subheaderText)}", terms)).ToList();
    }

    private static string[] GetSearchTerms(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<string>();
        return NormalizeForAlphabet(query).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Accent/case-insensitive: every whitespace-separated term must appear somewhere.</summary>
    private static bool MatchesAllTerms(string haystack, string[] terms)
    {
        string normalized = NormalizeForAlphabet(haystack);
        for (int i = 0; i < terms.Length; i++)
        {
            if (normalized.IndexOf(terms[i], StringComparison.Ordinal) < 0)
                return false;
        }
        return true;
    }

    /// <summary>Converts typed text to the replicated query, truncated to fit a FixedString64Bytes.</summary>
    private static FixedString64Bytes ToSearchQuery(string query)
    {
        string value = (query ?? string.Empty).TrimStart();
        while (value.Length > 0 && Encoding.UTF8.GetByteCount(value) > MaxSearchQueryBytes)
            value = value.Substring(0, value.Length - 1);
        return new FixedString64Bytes(value);
    }

    private int GetSuspectIndex(SuspectData suspect)
    {
        if (suspect == null || _suspectSet == null || _suspectSet.suspects == null) return -1;
        return _suspectSet.suspects.IndexOf(suspect);
    }

    private SuspectData GetSuspectByIndex(int index)
    {
        if (_suspectSet == null || _suspectSet.suspects == null || index < 0 || index >= _suspectSet.suspects.Count) return null;
        return _suspectSet.suspects[index];
    }

    private int FindSuspectPosition(List<SuspectData> list, int suspectIndex)
    {
        SuspectData target = GetSuspectByIndex(suspectIndex);
        if (target == null || list == null) return -1;
        return list.IndexOf(target);
    }

    private static bool HasTerminalName(SuspectData suspect)
    {
        return suspect != null && !string.IsNullOrWhiteSpace(suspect.LastName) && !string.IsNullOrWhiteSpace(suspect.FirstName);
    }

    private static char GetAlphabetFilterChar(string lastName)
    {
        string normalized = NormalizeForAlphabet(lastName);
        return string.IsNullOrEmpty(normalized) ? '\0' : normalized[0];
    }

    private static string NormalizeForAlphabet(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string normalized = value.Trim().Normalize(NormalizationForm.FormD);
        StringBuilder builder = new StringBuilder(normalized.Length);
        for (int i = 0; i < normalized.Length; i++)
        {
            char character = normalized[i];
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToUpperInvariant(character));
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private string GetSectionSummary(TerminalSection section)
    {
        switch (section)
        {
            case TerminalSection.Quarantine:
                int day = GetCurrentDay();
                int active = SuspectRunRecords.Instance != null ? SuspectRunRecords.Instance.GetActiveQuarantineCount(day) : 0;
                int open = Mathf.Max(0, SuspectRunRecords.QuarantineSlotLimit - active);
                return $"QUARANTINE: {active}/{SuspectRunRecords.QuarantineSlotLimit} USED, {open} OPEN";
            case TerminalSection.Deceased:
                return $"DECEASED: {GetDeceasedCount()}";
            case TerminalSection.Active:
                return $"ACTIVE: {GetActiveSuspects().Count}";
            default:
                return $"RECORDS: {GetAllNamedSuspects().Count}";
        }
    }

    private int GetDeceasedCount() => GetAllNamedSuspects().Count(IsDeceased);
    private bool IsDeceased(SuspectData suspect) => SuspectRunRecords.Instance?.GetRecord(suspect)?.isKilled == true;
    private int GetPopulationAliveForTerminal() => _populationModel != null ? _populationModel.PopulationAlive.CurrentValue : DefaultTerminalPopulation;

    private void SetHeader(string text)
    {
        if (header != null) header.text = text;
    }

    private static void SetViewActive(Component view, bool active)
    {
        if (view != null) view.gameObject.SetActive(active);
    }

    private void RefreshMouseNow()
    {
        if (mouseCursor != null) mouseCursor.SetScreenContent();
    }

    /// <summary>Picks up newly spawned list items without resetting hover/click state.</summary>
    private void RefreshMouseTargetsOnly()
    {
        if (mouseCursor != null) mouseCursor.RefreshClickableElements();
    }

    private void RefreshMouseDelayed()
    {
        RefreshMouseNow();
        if (gameObject.activeInHierarchy) StartCoroutine(WaitAndRefreshMouse());
    }

    private IEnumerator WaitAndRefreshMouse()
    {
        yield return new WaitForEndOfFrame();
        yield return new WaitForEndOfFrame();
        RefreshMouseNow();
    }

    private void ShowPCBackButton()
    {
        if (UIController.Instance == null) return;
        UIController.Instance.HideBackButton();
        UIController.Instance.ShowBackButton(HandleBackButton);
    }

    private void HandleBackButton()
    {
        if (_navState.Value.HasBack)
        {
            Navigate(NavAction.Back);
            return;
        }
        ExitPC();
    }

    private void ExitPC()
    {
        pcActive = false;
        SetComputerCameraActive(false);
        if (UIController.Instance != null) UIController.Instance.HideBackButton();
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;
        if (_virtualCanvasCursor != null) _virtualCanvasCursor.enabled = false;
        RefreshSearchField(_navState.Value);
        Navigate(NavAction.ExitTerminal);
        UIController.Instance?.ShowPlayerUI();
        if (_player == null) return;
        _player.SetCanInteract(true, "");
        _player.playerMovementController.ResetCameraPos(false, 0.5f, () => _player.playerMovementController.SetCanControl(true));
    }

    private void PlayIdleSound()
    {
        if (idleAudioSource == null || idleSfx == null)
            return;

        if (_idleFadeCoroutine != null)
            StopCoroutine(_idleFadeCoroutine);

        idleAudioSource.clip = idleSfx;
        idleAudioSource.loop = true;
        if (!idleAudioSource.isPlaying)
            idleAudioSource.Play();

        _idleFadeCoroutine = StartCoroutine(FadeIdleVolume(idleSfxVolume, idleFadeDuration, stopOnComplete: false));
    }

    private void StopIdleSound()
    {
        if (idleAudioSource == null || !idleAudioSource.isPlaying)
            return;

        if (_idleFadeCoroutine != null)
            StopCoroutine(_idleFadeCoroutine);

        _idleFadeCoroutine = StartCoroutine(FadeIdleVolume(0f, idleFadeDuration, stopOnComplete: true));
    }

    private IEnumerator FadeIdleVolume(float targetVolume, float duration, bool stopOnComplete)
    {
        float startVolume = idleAudioSource.volume;
        float elapsed = 0f;

        if (duration > 0f)
        {
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                idleAudioSource.volume = Mathf.Lerp(startVolume, targetVolume, elapsed / duration);
                yield return null;
            }
        }

        idleAudioSource.volume = targetVolume;

        if (stopOnComplete)
            idleAudioSource.Stop();

        _idleFadeCoroutine = null;
    }

    private void SetScreenRenderCameraActive(bool active)
    {
        if (screenRenderCamera != null)
            screenRenderCamera.SetActive(active);
    }

    /// <summary>
    /// Toggles the local-only CinemachineCamera that frames the monitor. Only the interacting
    /// client calls this (from Interact/ExitPC), so other players' views are unaffected.
    /// </summary>
    private void SetComputerCameraActive(bool active)
    {
        if (computerCamera != null && computerCamera.activeSelf != active)
            computerCamera.SetActive(active);
    }

    private int GetCurrentDay()
    {
        int overrideDay = _debugDayOverrideNet.Value >= 0 ? _debugDayOverrideNet.Value : _debugCurrentDayOverride;
        if (overrideDay >= 0) return overrideDay;
        return CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 1;
    }

    private List<TerminalNewsEntry> BuildNewsEntries()
    {
        var entries = new List<TerminalNewsEntry>();
        if (_newspaperContentScriptables == null || _newspaperContentScriptables.Length == 0) return entries;
        int lastDay = Mathf.Min(Mathf.Max(1, GetCurrentDay()), _newspaperContentScriptables.Length);
        for (int day = lastDay; day >= 1; day--)
        {
            NewspaperContentScriptable content = _newspaperContentScriptables[day - 1];
            if (content == null) continue;
            string date = LocalizedDate.Format(NewspaperStartDate.AddDays(day - 1), LocalizedDate.Style.Named, uppercase: true);
            entries.Add(new TerminalNewsEntry(day, date, content));
        }
        return entries;
    }

    private List<SuspectData> GetAllNamedSuspects()
    {
        if (_suspectSet == null || _suspectSet.suspects == null) return new List<SuspectData>();
        // Distinct: a SuspectData listed twice in the set must still appear once in the terminal.
        return SortSuspects(_suspectSet.suspects.Where(s => s != null).Distinct());
    }

    private List<SuspectData> GetActiveSuspects()
    {
        return SortSuspects(GetAllNamedSuspects().Where(IsActiveSuspect));
    }

    private bool IsActiveSuspect(SuspectData suspect)
    {
        return !IsDeceased(suspect) && !IsInQuarantine(suspect);
    }

    private bool IsInQuarantine(SuspectData suspect)
    {
        return SuspectRunRecords.Instance != null && SuspectRunRecords.Instance.IsInActiveQuarantine(suspect, GetCurrentDay());
    }

    /// <summary>
    /// Alphabetical by last name, then first name, in the LOCAL player's language (names via <see cref="Loc.Name"/>).
    /// Re-evaluated on every render, so a language change re-sorts. Order is per-client; navigation that depends on
    /// it is resolved locally (<see cref="StepProfileLocal"/>). The source last name breaks ties deterministically.
    /// </summary>
    private static List<SuspectData> SortSuspects(IEnumerable<SuspectData> suspects)
    {
        return suspects.Where(HasTerminalName)
            .OrderBy(s => SortKey(s.LastName), StringComparer.Ordinal)
            .ThenBy(s => SortKey(s.FirstName), StringComparer.Ordinal)
            .ThenBy(s => s.LastName, StringComparer.Ordinal)
            .ThenBy(s => s.FirstName, StringComparer.Ordinal)
            .ToList();
    }

    private static string SortKey(string name) => NormalizeForAlphabet(Loc.Name(name));

    /// <summary>"Last, First" as shown in the terminal list, in the local language.</summary>
    private static string GetListDisplayName(SuspectData suspect) => Loc.Name(suspect.LastName) + ", " + Loc.Name(suspect.FirstName);

    private string GetProfileEntryReason(SuspectData suspectData)
    {
        if (suspectData == null) return string.Empty;
        if (!HasMetSuspect(suspectData)) return "unknown";
        SuspectPaperworkModel model = new SuspectPaperworkModel();
        SuspectPaperworkService service = new SuspectPaperworkService(model);
        SuspectPaperworkState state = service.BuildForPreview(suspectData, suspectData.IDPhoto, Array.Empty<string>(), GetPaperworkDay(), GetSuspectSetIndex(suspectData), localize: true);
        model.Dispose();
        return string.IsNullOrWhiteSpace(state.EntryReason) ? "unknown" : state.EntryReason;
    }

    private bool HasMetSuspect(SuspectData suspectData)
    {
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        return record != null && (record.daysShown > 0 || record.lastDayShown > 0 || record.hasEnteredCity || record.isKilled || record.quarantinedOnDay >= 0);
    }

    private string GetProfileLastEntryDate(SuspectData suspectData)
    {
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        if (record == null || record.lastDayShown <= 0) return "unknown";
        return FormatTerminalNumericDate(NewspaperStartDate.AddDays(record.lastDayShown - 1));
    }

    private int GetPaperworkDay()
    {
        if (ShiftManager.Instance != null) return ShiftManager.Instance.CurrentDay;
        if (CampaignManager.Instance != null) return CampaignManager.Instance.CurrentDay;
        return 1;
    }

    private int GetSuspectSetIndex(SuspectData suspectData)
    {
        if (suspectData == null || _suspectSet == null || _suspectSet.suspects == null) return 0;
        int index = _suspectSet.suspects.IndexOf(suspectData);
        return index >= 0 ? index : 0;
    }

    private string GetProfileStatus(SuspectData suspectData) => ToProfileDisplayStatus(GetBaseStatus(suspectData));

    private static string ToProfileDisplayStatus(string status)
    {
        return status switch
        {
            "DECEASED" => "Deceased",
            "QUARANTINED" => "Quarantined",
            "REPLACED" => "Replaced",
            _ => "Alive"
        };
    }

    private string GetBaseStatus(SuspectData suspectData)
    {
        if (suspectData == null) return "CLEAR";
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        if (record == null) return "CLEAR";
        if (record.isReplacement) return "REPLACED";
        if (record.isKilled) return "DECEASED";
        if (SuspectRunRecords.Instance != null && SuspectRunRecords.Instance.IsInActiveQuarantine(suspectData, GetCurrentDay())) return "QUARANTINED";
        return "CLEAR";
    }
}
