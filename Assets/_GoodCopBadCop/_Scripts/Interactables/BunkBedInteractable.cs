using System;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Interactable placed on the bunk bed. Always opens the bed camera view on interact.
/// When the shift is over, shows the "End the day?" confirmation popup.
/// Otherwise shows "Can't sleep yet" with only the Back UI for exit.
/// On confirmation plays a sound effect and triggers
/// <see cref="ShiftManager.StartInBetweenShiftSequence"/>.
///
/// MULTIPLAYER CONTRACT — two invariants this class exists to guarantee:
/// <list type="number">
/// <item><b>Clocked out means sleepable, unconditionally, on every peer.</b> <see cref="CanSleep"/>
/// reads <see cref="TimecardMachine.HasClockedOutThisCycle"/>, which is backed by a replicated
/// <c>NetworkVariable</c>. There is deliberately NO local cached copy of that flag: a cache can be
/// missed (event subscription races, a respawned bed, a late joiner who never received the
/// fire-once punch event) and a missed cache is a player who is locked out of ending the day with
/// no way to recover. Reading replicated state means the answer converges for everyone, always.</item>
/// <item><b>Ending the day is a team action.</b> Whichever player confirms, <see cref="_endDayConfirmed"/>
/// replicates and every peer runs <see cref="ApplyEndDayConfirmed"/> — so the other player's bed
/// view / "End the day?" popup is dismissed and their control restored instead of leaving them
/// frozen behind a stale popup while the end-of-shift report comes up underneath it.</item>
/// </list>
/// </summary>
[RequireComponent(typeof(BoxCollider))]
public class BunkBedInteractable : Interactable
{
    [Header("Bed Camera")]
    [Tooltip("CinemachineCamera that becomes active while the End Day popup is shown.")]
    [SerializeField] private CinemachineCamera _bedCamera;

    [Header("Audio")]
    [Tooltip("Sound played when the player confirms ending the day.")]
    [SerializeField] private AudioClip _endDaySFX;

    [Header("Tutorial Objective List")]
    [Tooltip("Text shown in the tutorial objective overlay once the shift is over and the player " +
             "may go to bed. Day 1 drives its own scripted go-to-bed sequence, so this is skipped on Day 1.")]
    [SerializeField, LocalizeField] private string _goToBedObjectiveText = "Go to bed for the night";
    [Tooltip("Seconds the completed objective row stays visible (struck through) before it is removed.")]
    [SerializeField] private float _objectiveCompletedLingerDuration = 1f;

    private static readonly string InteractTextReady    = Loc.N("Sleep");
    private static readonly string InteractTextNotReady = Loc.N("Finish remaining tasks to end the day");
    private static string ClockOutFirstMessage => "<color=red>" + Loc.T("Clock out to end the day") + "</color>";

    /// <summary>
    /// Fired locally when the player confirms ending the day at the bunk bed.
    /// Subscribe server-side (e.g. Day_01) to dismiss the "go to bed" marker/highlight.
    ///
    /// Raised on EVERY peer (driven off <see cref="_endDayConfirmed"/>), not just the player who
    /// pressed the button — the tutorial marker/highlight this drives is per-client presentation,
    /// so firing it only on the confirming client left the other player staring at a bunk-bed
    /// arrow for a day that had already ended.
    /// </summary>
    public static event Action OnSleepConfirmed;

    private PlayerInteractionController _interactingPlayer;

    /// <summary>
    /// Local first-person arms, local body mesh, and other players' body meshes hidden while the
    /// bed view is open — mirrors <see cref="DiegeticViewController"/> (tool locker) so nothing
    /// occludes the bed camera. Purely local visibility; restored in <see cref="RestorePlayerVisibility"/>.
    /// </summary>
    private readonly System.Collections.Generic.List<GameObject> _hiddenPlayerObjects = new();

    /// <summary>
    /// Tracks the tutorial objective overlay row shown once <see cref="CanSleep"/> first becomes
    /// true for the current cycle. Day 1 drives its own scripted go-to-bed sequence (a world-space
    /// arrow/marker, see Day_01.ShowGoToBedMarker), so this row is only added on days other than
    /// Day 1 — see <see cref="UpdateInteractText"/>.
    /// </summary>
    private TutorialObjectiveItem _goToBedObjective;

    /// <summary>
    /// Server-owned latch: true once ANY player has confirmed ending the day for the current
    /// cycle. Serves three purposes at once:
    /// <list type="bullet">
    /// <item>replicates the confirmation so every peer tears down its own bed view (see
    /// <see cref="ApplyEndDayConfirmed"/>) — the fix for "the other player's clock-out screen
    /// stayed up";</item>
    /// <item>de-duplicates simultaneous confirms into a single end-of-shift report, since the
    /// server clears/sets it before broadcasting;</item>
    /// <item>tells a late joiner the day is already over rather than offering them a popup that
    /// would fire a second report.</item>
    /// </list>
    /// Reset by the server on shift/day start.
    /// </summary>
    private readonly NetworkVariable<bool> _endDayConfirmed = new(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>
    /// Debug/tutorial escape hatch. When true, <see cref="CanSleep"/> always returns true.
    /// Set by <see cref="Day_01"/> while its "go to bed" tutorial marker is active — by the time
    /// that marker shows, Day 1's own tutorial gating (clock-out already succeeded, bunker door
    /// already opened) has already proven the day is genuinely done, so sleeping should never be
    /// blocked here even on a path that bypassed part of the normal clock-out bookkeeping (e.g. a
    /// debug day skip). Reset to false once sleep is confirmed or the marker is dismissed.
    /// </summary>
    public static bool ForceAllowSleep = false;

    /// <summary>
    /// True once the team has clocked out for the day — that is the ONLY condition, by design.
    /// Clocking out is already gated by <see cref="ShiftManager.TryEnableClockOut"/> on every
    /// other end-of-day requirement (all suspects processed, all pending daily tasks complete, no
    /// live mutant breach), so re-checking any of that here could only ever produce a false
    /// negative that traps the player.
    ///
    /// Reads <see cref="TimecardMachine.HasClockedOutThisCycle"/> — replicated server-authoritative
    /// state — directly, with no local cached copy. A cache is what previously made clocking out
    /// "sometimes" fail to unlock the bed: it was set from the fire-once
    /// <see cref="TimecardMachine.OnClockOutAllClients"/> event, which a peer can miss entirely
    /// (subscription-order race, respawned bed object, or a player who joined after the punch).
    /// </summary>
    private bool CanSleep => ForceAllowSleep || TimecardMachine.HasClockedOutThisCycle;

    // ─── Lifecycle ───────────────────────────────────────────────────────────

    protected override void Awake()
    {
        base.Awake();
        interactText = InteractTextNotReady;

        // Bed camera starts inactive; Cinemachine blends to it when activated.
        if (_bedCamera != null)
            _bedCamera.gameObject.SetActive(false);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // Subscribe here rather than OnEnable — OnNetworkSpawn is called after the network
        // is fully initialised so ShiftManager.Instance is guaranteed to be available.
        if (ShiftManager.Instance != null)
        {
            ShiftManager.Instance.OnShiftEnd   += HandleShiftEnd;
            ShiftManager.Instance.OnShiftStart += HandleShiftStart;
            ShiftManager.Instance.OnDayStart   += HandleDayStart;
        }

        // State-driven (not fire-once), so this ALSO fires at spawn on a late joiner with the
        // inherited value — which is what makes the bed correctly sleepable for a player who
        // joined after the team already punched out.
        TimecardMachine.OnClockedOutStateChanged += HandleClockedOutStateChanged;

        _endDayConfirmed.OnValueChanged += HandleEndDayConfirmedChanged;

        // Keep the interact label in sync whenever task state changes.
        TaskRegistry.OnTaskListChanged  += UpdateInteractText;
        TaskRegistry.OnTaskStateChanged += UpdateInteractText;

        // Resolve the label from replicated state immediately. Without this a late joiner whose
        // team had already clocked out would keep the "Finish remaining tasks" reticle hint
        // forever, since every event that refreshes it had already fired before they connected.
        UpdateInteractText();
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();

        if (ShiftManager.Instance != null)
        {
            ShiftManager.Instance.OnShiftEnd   -= HandleShiftEnd;
            ShiftManager.Instance.OnShiftStart -= HandleShiftStart;
            ShiftManager.Instance.OnDayStart   -= HandleDayStart;
        }

        TimecardMachine.OnClockedOutStateChanged -= HandleClockedOutStateChanged;

        _endDayConfirmed.OnValueChanged -= HandleEndDayConfirmedChanged;

        TaskRegistry.OnTaskListChanged  -= UpdateInteractText;
        TaskRegistry.OnTaskStateChanged -= UpdateInteractText;
    }

    // ─── Event handlers ──────────────────────────────────────────────────────

    /// <summary>
    /// Reacts to the replicated clock-out flag on every peer — including the value a late joiner
    /// inherits at spawn. Refreshes the reticle label, and if this player happens to be sitting in
    /// the bed view on the "Can't sleep yet" popup at the moment the OTHER player punches out,
    /// upgrades it in place to the confirmable "End the day?" popup instead of making them back
    /// out and re-interact.
    /// </summary>
    private void HandleClockedOutStateChanged(bool clockedOut)
    {
        UpdateInteractText();

        Debug.Log($"[BunkBedInteractable] HandleClockedOutStateChanged({clockedOut}) — CanSleep={CanSleep}.");

        if (!clockedOut || _interactingPlayer == null || _endDayConfirmed.Value) return;
        if (!CanSleep) return;

        UIController.Instance.OpenEndDayPopup(OnConfirmEndDay, OnCancelEndDay);
    }

    /// <summary>
    /// Refreshes the bed's label/objective once the shift ends. Day 1 adds no row here: its
    /// scripted sequence (Day_01.ShowOpenBunkerTask → "Go to bed for the night") owns the
    /// end-of-day checklist, so any extra row here would sit on top of those steps.
    /// </summary>
    private void HandleShiftEnd()
    {
        UpdateInteractText();
    }

    /// <summary>Resets end-of-day state when a new shift begins.</summary>
    private void HandleShiftStart()
    {
        interactText = InteractTextNotReady;
        _goToBedObjective = null;
        ClearEndDayConfirmed();
        ForceCloseBedViewIfStuck();
    }

    /// <summary>Resets end-of-day state as soon as a new day begins, before the next shift starts.</summary>
    private void HandleDayStart()
    {
        interactText = InteractTextNotReady;
        _goToBedObjective = null;
        ClearEndDayConfirmed();
        ForceCloseBedViewIfStuck();
    }

    /// <summary>Server-only clear of the end-of-day latch; replicates the reset to every peer.</summary>
    private void ClearEndDayConfirmed()
    {
        if (!IsSpawned || !IsServer) return;
        _endDayConfirmed.Value = false;
    }

    /// <summary>
    /// Last-resort teardown run on every peer at the start of a new shift/day. Normal cleanup
    /// (<see cref="ApplyEndDayConfirmed"/> / <see cref="OnCancelEndDay"/>) only ever closes the bed
    /// view for whichever local player is cached in <see cref="_interactingPlayer"/> — but that
    /// cache can go stale (the interacting player disconnects, dies/respawns, or is otherwise
    /// interrupted before pressing Back/Yes) while the visible/blocking side effects it opened
    /// (the bed Cinemachine camera, the local player's suspect-cam lock, cursor/back button) are
    /// left switched on. Left alone, that surfaces one day-transition later: the fade-in for the
    /// new day reveals a player still parked on the bed camera, unable to move, on a day they
    /// never even interacted with the bed for. This checks the actual switched-on state instead of
    /// trusting the cache, and restores the local player directly if the cache has nothing to
    /// offer, so a new day can never start with anyone stuck behind this view.
    /// </summary>
    private void ForceCloseBedViewIfStuck()
    {
        bool bedCameraStuckOn = _bedCamera != null && _bedCamera.gameObject.activeSelf;
        if (!bedCameraStuckOn && _interactingPlayer == null) return;

        Debug.LogWarning("[BunkBedInteractable] ForceCloseBedViewIfStuck — bed view was still open at " +
                          "shift/day start; forcing it closed so the new day doesn't start with a player stuck on it.");

        if (_interactingPlayer != null)
        {
            CloseBedView();
            return;
        }

        // No cached interacting player for this cycle, but the camera/UI were still left on —
        // restore whatever they were locking out directly instead of leaving them stranded.
        UIController.Instance.CloseEndDayPopup();
        UIController.Instance.HideBackButton();
        UIController.Instance.HideCursor();

        if (_bedCamera != null)
            _bedCamera.gameObject.SetActive(false);

        RestorePlayerVisibility();

        PlayerInteractionController localController = PlayerInstance.Instance?.PlayerInteractionController;
        if (localController != null)
        {
            localController.SetSuspectCamMode(false);
            localController.playerMovementController.SetCanControl(true);
        }
    }

    /// <summary>
    /// Resolves the active day from campaign state, with ShiftManager as a fallback while the
    /// campaign manager is still being initialized.
    /// </summary>
    private static bool IsDayOne()
    {
        if (CampaignManager.Instance != null)
            return CampaignManager.Instance.CurrentDay == 1;

        return ShiftManager.Instance != null && ShiftManager.Instance.CurrentDay == 1;
    }

    /// <summary>
    /// Syncs <see cref="Interactable.interactText"/> with the current <see cref="CanSleep"/> state,
    /// and — the first time <see cref="CanSleep"/> becomes true for the current cycle — adds the
    /// standard "go to bed" row on every day after Day 1. Called on shift-end, on spawn (so a
    /// late joiner resolves it from replicated state), whenever the replicated clock-out flag
    /// changes, and whenever <see cref="TaskRegistry"/> reports a state change.
    /// </summary>
    private void UpdateInteractText()
    {
        // The day is already over — don't re-offer it, and never hand out a fresh "go to bed" row
        // during the end-of-shift transition.
        if (_endDayConfirmed.Value)
        {
            interactText = InteractTextNotReady;
            return;
        }

        bool canSleep = CanSleep;
        interactText = canSleep ? InteractTextReady : InteractTextNotReady;

        if (canSleep && _goToBedObjective == null && !IsDayOne())
        {
            _goToBedObjective = TutorialObjectiveList.Instance?.AddObjective(_goToBedObjectiveText);
        }
    }

    // ─── IInteractable ───────────────────────────────────────────────────────

    protected override string DefaultInteractVerb => Loc.N("Sleep");

    /// <summary>Always opens the bed view. Popup content depends on whether sleeping is allowed.</summary>
    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);

        if (_interactingPlayer != null) return; // Already open.

        // The day is already over because the other player confirmed it — opening a second
        // "End the day?" popup here would let this player fire a duplicate end-of-shift report.
        if (_endDayConfirmed.Value) return;

        // Everything is done and the machine is waiting for the punch — tell the player exactly
        // that instead of the generic "Finish all tasks" bed view.
        if (!CanSleep && TimecardMachine.IsClockOutArmedNow)
        {
            UIController.Instance?.ShowErrorNotification(ClockOutFirstMessage);
            TimecardMachine.EnsureClockOutObjectiveShown();
            Debug.Log("[BunkBedInteractable] Sleep refused — clock-out is armed but nobody has punched out yet.");
            return;
        }

        _interactingPlayer = player;
        OpenBedView(player);
    }

    // ─── View management ─────────────────────────────────────────────────────

    private void OpenBedView(PlayerInteractionController player)
    {
        // Suppress movement, reticle, and interaction while the popup is up.
        player.playerMovementController.SetCanControl(false);
        player.SetSuspectCamMode(true);

        // Activate the bed Cinemachine camera so Cinemachine blends to it.
        if (_bedCamera != null)
            _bedCamera.gameObject.SetActive(true);

        // Make the player (and any other players) invisible locally, same as the tool locker view.
        HidePlayerVisibility(player);

        UIController.Instance.ShowCursor();
        UIController.Instance.ShowBackButton(OnCancelEndDay);

        bool canSleep = CanSleep;
        Debug.Log($"[BunkBedInteractable] OpenBedView — CanSleep={canSleep}, ForceAllowSleep={ForceAllowSleep}, " +
                   $"HasClockedOutThisCycle={TimecardMachine.HasClockedOutThisCycle}.");

        if (canSleep)
            UIController.Instance.OpenEndDayPopup(OnConfirmEndDay, OnCancelEndDay);
        else
        {
            UIController.Instance.OpenEndDayBlockedPopup(OnCancelEndDay);
            LogBlockedSleep();
        }
    }

    /// <summary>
    /// Records why the bed refused to end the day. The clock-out gate is server-only state, so a
    /// client asks the host to log it too — the host's Player.log then names the exact blocker.
    /// </summary>
    private void LogBlockedSleep()
    {
        Debug.LogWarning($"[BunkBedInteractable] Sleep blocked — timecardArmed={TimecardMachine.IsClockOutArmedNow} " +
                         $"(armed means the team just hasn't punched out yet), clockedOut={TimecardMachine.HasClockedOutThisCycle}.");

        if (!IsSpawned) return;
        if (IsServer)
            Debug.LogWarning($"[BunkBedInteractable] Clock-out gate: {ShiftManager.Instance?.DescribeClockOutGate()}");
        else
            LogBlockedSleepServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void LogBlockedSleepServerRpc(RpcParams rpcParams = default)
    {
        Debug.LogWarning($"[BunkBedInteractable] Client {rpcParams.Receive.SenderClientId} blocked at bed. " +
                         $"Clock-out gate: {ShiftManager.Instance?.DescribeClockOutGate()}");
    }

    private void CloseBedView()
    {
        UIController.Instance.CloseEndDayPopup();
        UIController.Instance.HideBackButton();
        UIController.Instance.HideCursor();

        if (_bedCamera != null)
            _bedCamera.gameObject.SetActive(false);

        RestorePlayerVisibility(_interactingPlayer);

        if (_interactingPlayer != null)
        {
            _interactingPlayer.SetSuspectCamMode(false);
            _interactingPlayer.playerMovementController.SetCanControl(true);
            _interactingPlayer = null;
        }
    }

    /// <summary>
    /// Hides the local player's arms and body ("Art") plus every other connected player's body,
    /// using the same hierarchy paths as <see cref="DiegeticViewController"/>. Local-only toggle.
    /// </summary>
    private void HidePlayerVisibility(PlayerInteractionController player)
    {
        RestorePlayerVisibility();

        HideIfActive(player.transform.Find("CinemachineCamera/Arms_Socket/Player_Arms"));
        HideIfActive(player.transform.Find("Art"));

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null) return;

        NetworkObject localPlayerObject = player.GetComponent<NetworkObject>();
        foreach (var client in networkManager.ConnectedClientsList)
        {
            NetworkObject playerObject = client.PlayerObject;
            if (playerObject == null || playerObject == localPlayerObject) continue;
            HideIfActive(playerObject.transform.Find("Art"));
        }
    }

    private void HideIfActive(Transform target)
    {
        if (target == null || !target.gameObject.activeSelf) return;
        target.gameObject.SetActive(false);
        _hiddenPlayerObjects.Add(target.gameObject);
    }

    /// <summary>
    /// Restores everything hidden by <see cref="HidePlayerVisibility"/>. When arms were re-enabled,
    /// re-applies the held item's arm animator bool (Unity resets Animator params on re-activation).
    /// </summary>
    private void RestorePlayerVisibility(PlayerInteractionController player = null)
    {
        if (_hiddenPlayerObjects.Count == 0) return;

        foreach (GameObject obj in _hiddenPlayerObjects)
            if (obj != null)
                obj.SetActive(true);

        _hiddenPlayerObjects.Clear();

        DiegeticViewController.ReapplyHeldItemAnimatorState(
            player != null ? player : PlayerInstance.Instance?.PlayerInteractionController);
    }

    // ─── Popup callbacks ─────────────────────────────────────────────────────

    /// <summary>
    /// The local player pressed "Yes". Closes this player's view immediately for responsiveness,
    /// then routes the decision through the server so it becomes the whole team's decision —
    /// <see cref="ApplyEndDayConfirmed"/> then runs on every peer, including the other player who
    /// may be sitting in their own bed view right now.
    /// </summary>
    private void OnConfirmEndDay()
    {
        if (_endDayConfirmed.Value) return;

        // Immediate local response — don't make the confirming player wait out a server
        // round-trip staring at their own popup. The replicated apply below is idempotent.
        CloseBedView();

        // Analytics: track when a player uses the bunk bed to end the day, e.g. "BunkBed:Sleep:3".
        // Logged only here, on the client that actually pressed the button, so a two-player
        // session doesn't double-count a single end-of-day.
        int day = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : -1;
        GameAnalyticsSDK.GameAnalytics.NewDesignEvent($"BunkBed:Sleep:{day}");
        GameAnalyticsSDK.GameAnalytics.NewProgressionEvent(GameAnalyticsSDK.GAProgressionStatus.Complete, $"Day{day}");

        if (IsServer)
            ConfirmEndDayServer();
        else
            RequestConfirmEndDayServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestConfirmEndDayServerRpc() => ConfirmEndDayServer();

    /// <summary>
    /// Single server-side resolution point for ending the day, whichever player asked for it.
    /// The latch is set before the report is triggered, so if both players confirm on the same
    /// frame the second request is dropped and only one end-of-shift report is broadcast.
    /// </summary>
    private void ConfirmEndDayServer()
    {
        if (!IsServer || _endDayConfirmed.Value) return;

        _endDayConfirmed.Value = true;

        // Route through the server so the end-of-shift report is shown on ALL clients.
        ShiftManager.Instance.TriggerEndOfShiftReportServerRpc();
    }

    /// <summary>
    /// Replicated confirmation arriving on every peer — this is what makes the end of day sync
    /// regardless of who initiated it.
    /// </summary>
    private void HandleEndDayConfirmedChanged(bool previous, bool current)
    {
        if (previous == current || !current) return;
        ApplyEndDayConfirmed();
    }

    /// <summary>
    /// Runs on EVERY peer the moment the day is confirmed ended. Idempotent and safe on a client
    /// that was nowhere near the bed.
    /// </summary>
    private void ApplyEndDayConfirmed()
    {
        Debug.Log($"[BunkBedInteractable] ApplyEndDayConfirmed — inBedView={_interactingPlayer != null}.");

        // The other player may be sitting in the bed view right now, on either the "End the day?"
        // or "Can't sleep yet" popup. Tear it down and hand their controls back, otherwise they
        // stay frozen behind a stale popup while the end-of-shift report fades in underneath it.
        // Guarded on actually being in the view so this never yanks the cursor/back button away
        // from a player who has some other UI open.
        if (_interactingPlayer != null)
            CloseBedView();

        if (_goToBedObjective != null)
        {
            TutorialObjectiveList.Instance?.CompleteAndRemoveObjective(_goToBedObjective, _objectiveCompletedLingerDuration);
            _goToBedObjective = null;
        }

        // Per-client presentation cleanup (Day 1's bunk-bed marker/highlight) now runs for both
        // players rather than only the one who pressed Yes.
        OnSleepConfirmed?.Invoke();

        if (SFXController.Instance != null && _endDaySFX != null)
            SFXController.Instance.Play(_endDaySFX);
    }

    private void OnCancelEndDay()
    {
        CloseBedView();
    }
}
