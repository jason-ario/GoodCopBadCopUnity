using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Day 5 — Lamp Day.
///
/// <b>Morning</b>: when the day starts (players waking in the bunker), the new megaphone voice
/// introduced on Day 4 comes over the <i>bunker</i> speaker (routed with
/// <see cref="MegaphoneDialogueManager.SetSpeakerRouteSynced"/>, camera cut via the
/// "BunkerMegaphone" scripted camera) and orders the inspectors to deal with a crowd at the gate.
/// When it finishes, the <see cref="CultGateEvent"/> spawns the cultists, one keeps ringing the
/// gate bell, and the "Gate Disturbance" task blocks clock-out until someone hears them out.
///
/// <b>Dusk</b> (the instant the last suspect is processed): the <see cref="LampDayEvent"/> spawns
/// the lantern procession at the start of its spline and HQ phones the booth asking the
/// inspectors to chaperone it. Talking to any villager starts the march; mutants attack along the
/// way. The event is registered as a pending post-shift daily task, so clock-out/sleep stays
/// blocked until the procession reaches the bonfire; the villagers then hang out around the fire
/// and can each be talked to.
/// </summary>
public class Day_05 : DayBase
{
    public static Day_05 Instance { get; private set; }

    [Header("Day 5 — Lamp Day")]
    [Tooltip("Scene LampDayEvent. Falls back to LampDayEvent.Instance if unassigned.")]
    [SerializeField] private LampDayEvent _lampDayEvent;

    [Tooltip("Turn off to skip the Dusk procession entirely (e.g. while testing the shift).")]
    [SerializeField] private bool _enableLampDayProcession = true;

    [Header("Day 5 — Opening Announcement (bunker megaphone)")]
    [Tooltip("Scripted megaphone dialogue played over the bunker speaker when Day 5 starts. " +
             "Its nodes should use the 'BunkerMegaphone' cameraTrigger.")]
    [SerializeField] private ScriptedDialogue _openingAnnouncementDialogue;

    [Tooltip("MegaphoneDialogueManager alternate-speaker key the announcement is routed through.")]
    [SerializeField] private string _openingSpeakerRouteKey = "Bunker";

    [Tooltip("Seconds after the day starts (screen faded in) before the announcement begins.")]
    [SerializeField] private float _openingAnnouncementDelay = 2f;

    [Tooltip("Subtitle speaker name — the same anonymous voice that took over the megaphone on Day 4.")]
    [SerializeField, LocalizeField] private string _openingSpeakerName = "???";

    [Tooltip("Subtitle name colour — matches Day 4's new voice.")]
    [SerializeField] private Color _openingSpeakerColor = new Color(0.6f, 0.85f, 0.75f);

    [Header("Day 5 — Gate Disturbance")]
    [Tooltip("Scene CultGateEvent. Falls back to CultGateEvent.Instance if unassigned.")]
    [SerializeField] private CultGateEvent _cultGateEvent;

    [Tooltip("Turn off to skip the cultist crowd at the gate.")]
    [SerializeField] private bool _enableCultGateDisturbance = true;

    private LampDayEvent Event => _lampDayEvent != null ? _lampDayEvent : LampDayEvent.Instance;
    private CultGateEvent CultGate => _cultGateEvent != null ? _cultGateEvent : CultGateEvent.Instance;

    private bool _openingStartedThisDay;
    private Coroutine _openingRoutine;

    private void Awake() => Instance = this;

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart -= OnDayStart_Day5;
    }

    public override void DayActivated()
    {
        base.DayActivated();

        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;
        ShiftManager.OnLastSuspectProcessed += OnAllSuspectsProcessed_Day5;

        _openingStartedThisDay = false;
        if (ShiftManager.Instance != null)
        {
            ShiftManager.Instance.OnDayStart -= OnDayStart_Day5;
            ShiftManager.Instance.OnDayStart += OnDayStart_Day5;
        }
    }

    public override void DayDeactivated()
    {
        base.DayDeactivated();

        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart -= OnDayStart_Day5;

        if (_openingRoutine != null)
        {
            StopCoroutine(_openingRoutine);
            _openingRoutine = null;
        }

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
        {
            // Scripted calls never time out, so drop any queued/ringing HQ call from this day.
            Telephone.Instance?.CancelScriptedCall();
            Event?.ResetEventServer();
            CultGate?.ResetEventServer();
            MegaphoneDialogueManager.Instance?.ClearSpeakerRouteSynced();
        }
    }

    public override void ShiftEnded()
    {
        base.ShiftEnded();

        // The crowd has said its piece; clear the gate for the night.
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
            CultGate?.ResetEventServer();
    }

    public override void NightPhaseStarted() => base.NightPhaseStarted();
    public override void DayCompleted() => base.DayCompleted();

    // -------------------------------------------------------------------------
    // Morning — bunker announcement → gate disturbance (server-only)
    // -------------------------------------------------------------------------

    /// <summary>Fired on every peer by <see cref="ShiftManager.OnDayStart"/>; only the server reacts. One-shot per day.</summary>
    private void OnDayStart_Day5()
    {
        if (this == null) return;
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
        if (_openingStartedThisDay) return;

        _openingStartedThisDay = true;
        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart -= OnDayStart_Day5;

        // A restored save may already have the disturbance running — don't replay the announcement.
        CultGateEvent gate = CultGate;
        if (gate != null && gate.IsActive) return;

        _openingRoutine = StartCoroutine(OpeningAnnouncementRoutine());
    }

    private IEnumerator OpeningAnnouncementRoutine()
    {
        if (_openingAnnouncementDelay > 0f)
            yield return new WaitForSeconds(_openingAnnouncementDelay);

        _openingRoutine = null;

        ScriptedDialogueRunner runner = ScriptedDialogueRunner.Instance;
        if (_openingAnnouncementDialogue == null || runner == null)
        {
            Debug.LogWarning("[Day_05] No opening announcement dialogue or ScriptedDialogueRunner — starting the gate disturbance directly.");
            StartCultGateDisturbance();
            yield break;
        }

        MegaphoneDialogueManager.Instance?.SetSpeakerRouteSynced(_openingSpeakerRouteKey);

        runner.PlayMegaphoneDialogue(
            _openingAnnouncementDialogue,
            onComplete: OnOpeningAnnouncementComplete,
            speakerNameOverride: _openingSpeakerName,
            speakerColorOverride: _openingSpeakerColor,
            useAlternateVoice: true);

        Debug.Log("[Day_05] Opening announcement started over the bunker megaphone.");
    }

    private void OnOpeningAnnouncementComplete()
    {
        MegaphoneDialogueManager.Instance?.ClearSpeakerRouteSynced();
        StartCultGateDisturbance();
    }

    private void StartCultGateDisturbance()
    {
        if (!_enableCultGateDisturbance) return;
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        CultGateEvent gate = CultGate;
        if (gate == null)
        {
            Debug.LogWarning("[Day_05] No CultGateEvent in the scene — skipping the gate disturbance.");
            return;
        }
        if (gate.IsActive) return;

        ShiftManager.Instance?.RegisterPendingDailyTask(gate);
        ((IDailyTask)gate).TriggerDailyTask();
    }

    // -------------------------------------------------------------------------
    // Dusk — Lamp Day procession (server-only)
    // -------------------------------------------------------------------------

    /// <summary>Server-only (<see cref="ShiftManager.OnLastSuspectProcessed"/>). One-shot per shift.</summary>
    private void OnAllSuspectsProcessed_Day5()
    {
        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;

        if (!_enableLampDayProcession) return;
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        LampDayEvent lampDay = Event;
        if (lampDay == null)
        {
            Debug.LogWarning("[Day_05] No LampDayEvent in the scene — skipping the Dusk procession.");
            return;
        }

        ShiftManager.Instance?.RegisterPendingDailyTask(lampDay);
        ((IDailyTask)lampDay).TriggerDailyTask();
    }

    // -------------------------------------------------------------------------
    // Debug
    // -------------------------------------------------------------------------

    /// <summary>Debug (F12): start the procession now, bypassing the last-suspect gate. Server-only.</summary>
    public void DebugTriggerProcession()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
        {
            Debug.LogWarning("[Day_05] DebugTriggerProcession: server-only — run this on the host.");
            return;
        }

        ShiftManager.OnLastSuspectProcessed -= OnAllSuspectsProcessed_Day5;
        Event?.DebugStartProcession();
    }

    /// <summary>
    /// Debug skips that jump straight to Dusk: suppress the morning beats (bunker megaphone
    /// announcement → cult gate disturbance). Must be called right after
    /// <see cref="CampaignManager.JumpToDay"/> activates Day 5 and before
    /// <see cref="ShiftManager.OnDayStart"/> fires (SkipToBoothReady raises it at the end of the
    /// same frame). Server-only.
    /// </summary>
    public void DebugSkipMorningEvents()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart -= OnDayStart_Day5;
        _openingStartedThisDay = true;

        if (_openingRoutine != null)
        {
            StopCoroutine(_openingRoutine);
            _openingRoutine = null;
        }

        MegaphoneDialogueManager.Instance?.ClearSpeakerRouteSynced();
        CultGate?.ResetEventServer();
    }

    /// <summary>Debug: play the bunker announcement now (it starts the gate disturbance when done). Server-only.</summary>
    public void DebugTriggerOpeningAnnouncement()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        if (ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart -= OnDayStart_Day5;
        _openingStartedThisDay = true;
        if (_openingRoutine != null) StopCoroutine(_openingRoutine);
        _openingRoutine = StartCoroutine(OpeningAnnouncementRoutine());
    }

    /// <summary>Debug: (re)start the gate disturbance immediately, skipping the announcement. Server-only.</summary>
    public void DebugTriggerCultGate()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

        CultGateEvent gate = CultGate;
        if (gate == null) return;
        gate.ResetEventServer();
        StartCultGateDisturbance();
    }
}
