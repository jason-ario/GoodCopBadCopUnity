using System;
using GoodCopBadCop.Booth;
using System.Collections;
using System.Collections.Generic;
using GoodCopBadCop.SuspectBehaviorAnimation;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Server-authoritative booth reactions for a suspect: comments and one-shot animations in response to
/// tool use, window hits, impatience and idle fidgets.
///
/// Inputs (stimuli): tools call <see cref="Report"/> on the client that used them (ServerRpc without
/// ownership); server-side systems call <see cref="HandleStimulus"/> directly; internal routines emit
/// <see cref="SuspectStimulus.Idle"/>, <see cref="SuspectStimulus.TakingTooLong"/> and outbursts.
///
/// Mode: if the suspect has an active <see cref="BehaviorAnomaly"/> with a profile in the
/// <see cref="SuspectReactionLibrary"/>, intense profile reactions are used (with a benign blend);
/// otherwise benign reactions only.
///
/// Outputs: lines via the networked <see cref="SpeakingInteraction.Say"/>; one-shot animations via a
/// ClientRpc into <see cref="SuspectBehaviorAnimationAdapter.PlayOneShot"/> (replicated by index);
/// Animator triggers (e.g. "BangOnShutters") via a ClientRpc that first suspends the adapter.
///
/// Late joiners: reactions are fire-and-forget one-shots, so there is no state to sync.
/// </summary>
[RequireComponent(typeof(SuspectCharacter))]
public class SuspectReactionController : NetworkBehaviour
{
    [Header("References")]
    [Tooltip("Shared reaction pool. Server and clients must reference the same asset.")]
    [SerializeField] private SuspectReactionLibrary library;

    [Tooltip("Suspect this controller drives. Auto-resolved from this GameObject when empty.")]
    [SerializeField] private SuspectCharacter suspect;

    [Tooltip("Behavior animation adapter used for one-shots. Auto-resolved when empty.")]
    [SerializeField] private SuspectBehaviorAnimationAdapter adapter;

    [Header("Tuning")]
    [Tooltip("Seconds to retry a time-based stimulus (impatience) when it was blocked by a gate.")]
    [SerializeField] private float blockedRetrySeconds = 3f;

    [Tooltip("Default line chance used when a SuspectData override exists but the library has no entry.")]
    [SerializeField] [Range(0f, 1f)] private float overrideOnlyLineChance = 0.4f;

    /// <summary>Server only. Fired after a reaction (line and/or animation) actually played.</summary>
    public static event Action<SuspectCharacter, SuspectStimulus> OnReactionPlayed;

    private readonly Dictionary<SuspectStimulus, float> _lastStimulusTime = new Dictionary<SuspectStimulus, float>();
    private bool _active;
    private float _boothStartTime;
    private float _lastReactionTime;
    private string _profileTypeName;
    private bool _warnedMissingRefs;
    private Coroutine _idleRoutine;
    private Coroutine _impatienceRoutine;
    private Coroutine _outburstRoutine;
    private DrunkBehaviour _drunk;
    private SuspectBarkController _bark;

    /// <summary>Server only. True between <see cref="BeginReactions"/> and <see cref="StopReactions"/>.</summary>
    public bool IsActive => _active;

    /// <summary>Server only. Class name of the behavior anomaly driving intense reactions, or null.</summary>
    public string ProfileTypeName => _profileTypeName;

    private void Awake()
    {
        if (suspect == null) suspect = GetComponent<SuspectCharacter>();
        if (adapter == null) adapter = GetComponentInChildren<SuspectBehaviorAnimationAdapter>(true);
        _drunk = GetComponentInChildren<DrunkBehaviour>(true);
        _bark = GetComponent<SuspectBarkController>();
    }

    // -------------------------------------------------------------------------
    // Public API
    // -------------------------------------------------------------------------

    /// <summary>
    /// Client-safe. Reports a stimulus against <paramref name="target"/>. Call once per completed tool use
    /// on the client that used the tool; the server decides whether and how the suspect reacts.
    /// </summary>
    public static void Report(SuspectCharacter target, SuspectStimulus stimulus)
    {
        if (target == null) return;
        SuspectReactionController controller = target.GetComponent<SuspectReactionController>();
        if (controller == null || !controller.IsSpawned) return;

        if (controller.IsServer)
            controller.HandleStimulusInternal(stimulus, false, controller.NetworkManager.LocalClientId);
        else
            controller.ReportStimulusServerRpc((int)stimulus);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ReportStimulusServerRpc(int stimulus, RpcParams rpc = default)
    {
        // Only inspection tools originate on clients. Timers and window hits are server events.
        if (stimulus < (int)SuspectStimulus.TemperatureTaken || stimulus > (int)SuspectStimulus.UVLightInFace) return;
        HandleStimulusInternal((SuspectStimulus)stimulus, false, rpc.Receive.SenderClientId);
    }

    /// <summary>
    /// Server only. Starts the reaction schedule once the suspect is ready at the booth.
    /// Called from <c>SuspectController.SayEntryDialogue</c> next to the bark schedule.
    /// </summary>
    public void BeginReactions()
    {
        if (!IsServer) return;
        if (!ValidateReferences()) return;

        StopRoutines();
        if (IsSpawned) ResetGestureClientRpc();
        _active = true;
        _boothStartTime = Time.time;
        // Treat the entry dialogue as the first "reaction" so nothing fires on top of it.
        _lastReactionTime = Time.time;
        _lastStimulusTime.Clear();
        _profileTypeName = ResolveProfileTypeName();

        if (suspect.Data != null && !suspect.IsFullMutantInPlay
            && (_drunk == null || !_drunk.IsDrunk))
        {
            _visit = new BoothPressure(suspect.Data.boothVoice, _profileTypeName == nameof(FearfulAnomaly));
            _pressureRoutine = StartCoroutine(PressureRoutine());
        }

        _idleRoutine = StartCoroutine(IdleRoutine());
        _impatienceRoutine = StartCoroutine(ImpatienceRoutine());

        SuspectReactionLibrary.BehaviorReactionProfile profile = library.GetProfile(_profileTypeName);
        if (_visit?.Fearful != true && profile != null && profile.HasOutbursts)
            _outburstRoutine = StartCoroutine(OutburstRoutine(profile));
    }

    /// <summary>Server only. Stops every pending reaction. Call wherever barks are stopped.</summary>
    public void StopReactions()
    {
        if (!IsServer) return;
        _active = false;
        StopRoutines();
    }

    /// <summary>
    /// Server only. Processes a stimulus through every gate and plays a reaction if one resolves.
    /// Returns false when a gate blocked the stimulus (inactive, cooldown, scripted sequence, ...),
    /// true when it was processed (even if the chance rolls produced nothing).
    /// </summary>
    public bool HandleStimulus(SuspectStimulus stimulus) => HandleStimulusInternal(stimulus, false);

    // -------------------------------------------------------------------------
    // Server logic
    // -------------------------------------------------------------------------

    // Called only after the bench commits a theft. A visit may already be mid-fidget.
    private Coroutine _theftRoutine;

    public void ReactToTheft(PersonalEffect item)
    {
        if (!IsServer || !IsSpawned) return;
        // Address this resident directly. A joining peer may not have populated
        // SuspectController.CurrentSuspect when the theft arrives.
        TheftLineClientRpc(item);
        if (!CanReact() || !adapter || !library) return;
        if (_theftRoutine != null) StopCoroutine(_theftRoutine);
        _theftRoutine = StartCoroutine(PlayTheftWhenReady(item));
    }

    [ClientRpc]
    private void TheftLineClientRpc(PersonalEffect item) => InspectionBench.ShowTheftLine(suspect, item);

    private IEnumerator PlayTheftWhenReady(PersonalEffect item)
    {
        float deadline = Time.time + 2.5f;
        while (CanReact() && Time.time < deadline)
        {
            if (!adapter.IsPlayingOneShot && !adapter.IsSuspended && !ScriptedDialogueRunner.IsScriptedModeActive)
            {
                var voice = suspect.Data ? suspect.Data.boothVoice : null;
                var temperament = _visit?.Fearful == true ? EBoothTemperament.Nervous :
                    voice?.temperament ?? EBoothTemperament.Steady;
                var preset = library.TheftGesture(item, temperament);
                if (preset && preset.Clips is { Length: > 0 })
                {
                    _lastReactionTime = Time.time;
                    _pendingUntil = 0;
                    _bark?.MarkSpoke();
                    PlayTheftClientRpc(item, temperament, UnityEngine.Random.Range(0, preset.Clips.Length));
                }
                break;
            }
            yield return null;
        }
        _theftRoutine = null;
    }

    [ClientRpc]
    private void PlayTheftClientRpc(PersonalEffect item, EBoothTemperament temperament, int clipIndex)
    {
        if (!library || !adapter) return;
        var preset = library.TheftGesture(item, temperament);
        if (preset && clipIndex >= 0 && clipIndex < preset.Clips.Length)
            adapter.PlayOneShot(preset, clipIndex);
    }

    private bool HandleStimulusInternal(SuspectStimulus stimulus, bool isOutburst, ulong officer = 0)
    {
        if (!IsServer || !_active) return false;
        if (!ValidateReferences()) return false;
        if (suspect == null || !suspect.IsAtBooth || suspect.IsDead || suspect.HasFled) return false;
        if (suspect.IsFullMutantInPlay) return false;

        if (PressureActive && !isOutburst)
        {
            if (stimulus == SuspectStimulus.Idle)
            {
                if (!SuppressBarks && Time.time > _pendingUntil && Time.time - _visit.QuietSince > 5f)
                    QueueReaction(stimulus, null, false);
                return true;
            }
            _visit.Record(stimulus, Time.time, officer);
            bool otherScan = stimulus == SuspectStimulus.HeartRateScanned || stimulus == SuspectStimulus.RadiationScanned;
            // Preserve the library's authored anomaly blend on routine checks. Pressure
            // takes precedence on repeats. Fearful gets separate quiet-window clues.
            bool routineProfile = stimulus != SuspectStimulus.TakingTooLong && stimulus != SuspectStimulus.TakingWayTooLong &&
                                  !_visit.Fearful && library.GetProfile(_profileTypeName) != null &&
                                  !_visit.Repeat && _visit.Mood == EBoothMood.Comfortable;
            if (!routineProfile && stimulus != SuspectStimulus.DocumentsTaken && (!otherScan || _visit.Repeat))
            {
                // Capture the context now. A newer inspection supersedes an unsaid comment.
                bool casual = !_visit.Repeat && _visit.Mood == EBoothMood.Comfortable;
                string line = _visit.Line(stimulus);
                var custom = casual ? GetOverrideLines(stimulus) : null;
                if (custom != null) line = custom[UnityEngine.Random.Range(0, custom.Length)];
                QueueReaction(stimulus, line, casual && stimulus != SuspectStimulus.TakingTooLong);
                return true;
            }
        }

        ScriptedDialogueRunner runner = ScriptedDialogueRunner.Instance;
        if (runner != null && !runner.CanStartSpeakerSequenceNow(suspect)) return false;

        float now = Time.time;
        if (now - _lastReactionTime < library.globalCooldown) return false;

        bool isDrunk = _drunk != null && _drunk.IsDrunk;
        string profileName = isDrunk || _visit?.Fearful == true ? null : _profileTypeName;

        bool hasEntry = library.TryResolveEntry(stimulus, profileName, out SuspectReactionLibrary.ReactionEntry entry,
                                                out bool fromProfile, out int entryIndex, isOutburst);

        if (hasEntry && _lastStimulusTime.TryGetValue(stimulus, out float last) && now - last < entry.perStimulusCooldown)
            return false;

        string[] overrideLines = GetOverrideLines(stimulus);
        if (!hasEntry && overrideLines == null) return true;

        // --- Animation ---
        bool animPlayed = false;
        bool allowAnim = !isDrunk || stimulus == SuspectStimulus.Idle;
        if (hasEntry && allowAnim && (isOutburst || UnityEngine.Random.value < entry.animChance))
            animPlayed = TryPlayAnimation(entry, fromProfile, profileName, entryIndex, isDrunk);

        // --- Line ---
        bool linePlayed = false;
        string[] lines = overrideLines ?? (hasEntry ? entry.lines : null);
        float lineChance = hasEntry ? entry.lineChance : overrideOnlyLineChance;
        bool forceLine = isOutburst && !animPlayed;
        if (lines != null && lines.Length > 0 && (forceLine || UnityEngine.Random.value < lineChance))
            linePlayed = TrySay(lines[UnityEngine.Random.Range(0, lines.Length)]);

        if (animPlayed || linePlayed)
        {
            _lastReactionTime = now;
            _lastStimulusTime[stimulus] = now;
            OnReactionPlayed?.Invoke(suspect, stimulus);
        }

        return true;
    }

    private BoothPressure _visit;
    private Coroutine _pressureRoutine;
    private string _pendingLine;
    private SuspectStimulus _pendingAction;
    private float _pendingUntil;
    private bool PressureActive => _visit != null && (_drunk == null || !_drunk.IsDrunk);
    public bool SuppressBarks => PressureActive && (_visit.Mood != EBoothMood.Comfortable ||
        _pendingUntil > Time.time || _visit.ClueDue(Time.time));

    [ClientRpc]
    private void ResetGestureClientRpc()
    {
        if (adapter != null) adapter.CancelReaction();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void BeamSampleRpc()
    {
        if (!PressureActive || !CanReact()) return;
        var before = _visit.Mood;
        _visit.Beam(Time.time);
        if (before != _visit.Mood)
            QueueReaction(SuspectStimulus.FlashlightInFace, _visit.Line(SuspectStimulus.FlashlightInFace), false);
    }

    private bool CanReact() => _active && suspect != null && suspect.IsAtBooth &&
        !suspect.IsDead && !suspect.HasFled && !suspect.IsFullMutantInPlay;

    private void QueueReaction(SuspectStimulus action, string line, bool casual)
    {
        _pendingAction = action;
        _pendingLine = casual && UnityEngine.Random.value >= _visit.Voice.CommentChance ? null : line;
        _pendingUntil = Time.time + (casual || line == null ? 4.5f : 6.5f);
    }

    private IEnumerator PressureRoutine()
    {
        var delay = new WaitForSeconds(0.2f);
        bool open = ShutterController.Instance != null && ShutterController.Instance.IsOpen;
        while (_active)
        {
            yield return delay;
            if (!PressureActive || !CanReact()) continue;
            float now = Time.time;
            bool current = ShutterController.Instance != null && ShutterController.Instance.IsOpen;
            if (current != open)
            {
                open = current;
                _visit.Interrupt(now);
            }
            var before = _visit.Mood;
            _visit.Advance(now);
            if (before != _visit.Mood && _visit.Mood == EBoothMood.Comfortable && now > _pendingUntil)
                QueueReaction(SuspectStimulus.Idle, _visit.Voice.recovery, false);

            var runner = ScriptedDialogueRunner.Instance;
            if (runner != null && !runner.CanStartSpeakerSequenceNow(suspect))
            {
                _visit.Interrupt(now);
                continue;
            }
            if (now - _lastReactionTime < library.globalCooldown || DialogueManager.Instance == null ||
                DialogueManager.Instance.IsSpeaking || adapter.IsPlayingOneShot || adapter.IsSuspended) continue;

            bool clue = _visit.ClueDue(now);
            if (!clue && now >= _pendingUntil) continue;
            var action = clue ? SuspectStimulus.Idle : _pendingAction;
            string line = clue ? _visit.ClueLine() : _pendingLine;
            bool said = !_visit.HasSaid(line) && TrySay(line);
            if (said) _visit.MarkSaid(line);
            bool moved = PlayVisitGesture(action, clue);
            _pendingUntil = 0;
            if (!said && !moved) continue;
            if (clue) _visit.MarkClue(now);
            _lastReactionTime = now;
            OnReactionPlayed?.Invoke(suspect, action);
        }
    }

    private bool PlayVisitGesture(SuspectStimulus action, bool clue)
    {
        string profile = null;
        if (clue)
        {
            profile = nameof(FearfulAnomaly);
            action = SuspectStimulus.Idle;
        }
        else if (_visit.Mood != EBoothMood.Comfortable && action != SuspectStimulus.WindowHit)
        {
            // Reuse existing flinch and impatient presets without applying an anomaly.
            action = _visit.Voice.Gesture;
        }
        if (!library.TryResolveEntry(action, profile, out var entry, out bool fromProfile, out int index, true))
            return false;
        return TryPlayAnimation(entry, fromProfile, profile, index, false);
    }

    private bool TryPlayAnimation(SuspectReactionLibrary.ReactionEntry entry, bool fromProfile, string profileName,
                                  int entryIndex, bool isDrunk)
    {
        if (!isDrunk && !string.IsNullOrEmpty(entry.animatorTrigger))
        {
            PlayTriggerClientRpc(entry.animatorTrigger, Mathf.Max(0.1f, entry.animatorTriggerDuration));
            return true;
        }

        if (adapter == null || adapter.IsPlayingOneShot || adapter.IsSuspended) return false;
        if (entry.oneShots == null || entry.oneShots.Length == 0) return false;

        int presetIndex = UnityEngine.Random.Range(0, entry.oneShots.Length);
        BehaviorAnimationPreset preset = entry.oneShots[presetIndex];
        if (preset == null || preset.Clips == null || preset.Clips.Length == 0) return false;

        int clipIndex = UnityEngine.Random.Range(0, preset.Clips.Length);
        PlayOneShotClientRpc(profileName ?? string.Empty, fromProfile, entryIndex, presetIndex, clipIndex);
        return true;
    }

    private bool TrySay(string line)
    {
        if (string.IsNullOrEmpty(line) || suspect.Speaking == null) return false;
        if (DialogueManager.Instance == null || DialogueManager.Instance.IsSpeaking) return false;

        suspect.Speaking.Say(line);
        if (_bark != null) _bark.MarkSpoke();
        return true;
    }

    private string[] GetOverrideLines(SuspectStimulus stimulus)
    {
        SuspectData data = suspect != null ? suspect.Data : null;
        if (data == null || data.reactionLineOverrides == null) return null;

        foreach (SuspectData.ReactionLineOverride o in data.reactionLineOverrides)
        {
            if (o == null || o.stimulus != stimulus) continue;
            if (suspect.IsReplacement && o.uncannyLines != null && o.uncannyLines.Length > 0) return o.uncannyLines;
            if (o.lines != null && o.lines.Length > 0) return o.lines;
        }
        return null;
    }

    private string ResolveProfileTypeName()
    {
        AnomalyController anomalies = suspect != null ? suspect.AnomalyController : null;
        if (anomalies == null || anomalies.activeAnomalies == null) return null;

        string firstBehavior = null;
        foreach (Anomaly anomaly in anomalies.activeAnomalies)
        {
            if (!(anomaly is BehaviorAnomaly)) continue;
            string typeName = anomaly.GetType().Name;
            if (library.GetProfile(typeName) != null) return typeName;
            if (firstBehavior == null) firstBehavior = typeName;
        }
        return firstBehavior;
    }

    private bool ValidateReferences()
    {
        if (library != null && adapter != null && suspect != null) return true;
        if (!_warnedMissingRefs)
        {
            _warnedMissingRefs = true;
            Debug.LogWarning($"[SuspectReactionController] '{name}' is missing its library, adapter or suspect reference — reactions are disabled.");
        }
        return false;
    }

    // -------------------------------------------------------------------------
    // Routines (server)
    // -------------------------------------------------------------------------

    private IEnumerator IdleRoutine()
    {
        while (_active)
        {
            Vector2 range = library.idleFidgetInterval;
            yield return new WaitForSeconds(UnityEngine.Random.Range(range.x, Mathf.Max(range.x, range.y)));
            HandleStimulusInternal(SuspectStimulus.Idle, false);
        }
    }

    private IEnumerator ImpatienceRoutine()
    {
        yield return FireAt(SuspectStimulus.TakingTooLong, library.takingTooLongSeconds);
        yield return FireAt(SuspectStimulus.TakingWayTooLong, library.takingWayTooLongSeconds);
        _impatienceRoutine = null;
    }

    private IEnumerator FireAt(SuspectStimulus stimulus, float secondsSinceBoothReady)
    {
        float wait = _boothStartTime + secondsSinceBoothReady - Time.time;
        if (wait > 0f) yield return new WaitForSeconds(wait);

        while (_active && !HandleStimulusInternal(stimulus, false))
            yield return new WaitForSeconds(blockedRetrySeconds);
    }

    private IEnumerator OutburstRoutine(SuspectReactionLibrary.BehaviorReactionProfile profile)
    {
        while (_active)
        {
            Vector2 range = profile.outburstInterval;
            yield return new WaitForSeconds(UnityEngine.Random.Range(range.x, Mathf.Max(range.x, range.y)));

            while (_active && !HandleStimulusInternal(profile.outburstStimulus, true))
                yield return new WaitForSeconds(blockedRetrySeconds);
        }
    }

    private void StopRoutines()
    {
        if (_theftRoutine != null) { StopCoroutine(_theftRoutine); _theftRoutine = null; }
        if (_pressureRoutine != null) { StopCoroutine(_pressureRoutine); _pressureRoutine = null; }
        _visit = null;
        _pendingUntil = 0;
        _pendingLine = null;
        if (_idleRoutine != null) { StopCoroutine(_idleRoutine); _idleRoutine = null; }
        if (_impatienceRoutine != null) { StopCoroutine(_impatienceRoutine); _impatienceRoutine = null; }
        if (_outburstRoutine != null) { StopCoroutine(_outburstRoutine); _outburstRoutine = null; }
    }

    // -------------------------------------------------------------------------
    // Client playback
    // -------------------------------------------------------------------------

    [ClientRpc]
    private void PlayOneShotClientRpc(string profileTypeName, bool fromProfile, int entryIndex, int presetIndex, int clipIndex)
    {
        if (library == null || adapter == null) return;

        SuspectReactionLibrary.ReactionEntry entry = library.GetEntryByIndex(fromProfile, profileTypeName, entryIndex);
        if (entry == null || entry.oneShots == null) return;
        if (presetIndex < 0 || presetIndex >= entry.oneShots.Length) return;

        BehaviorAnimationPreset preset = entry.oneShots[presetIndex];
        if (preset == null || preset.Clips == null || clipIndex < 0 || clipIndex >= preset.Clips.Length) return;

        adapter.PlayOneShot(preset, clipIndex);
    }

    [ClientRpc]
    private void PlayTriggerClientRpc(string trigger, float duration)
    {
        if (string.IsNullOrEmpty(trigger) || suspect == null || suspect.animator == null) return;

        if (adapter != null) adapter.SuspendForTrigger(duration);
        suspect.animator.SetTrigger(trigger);
    }

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    public override void OnNetworkDespawn()
    {
        _active = false;
        StopRoutines();
        base.OnNetworkDespawn();
    }

    public override void OnDestroy()
    {
        _active = false;
        StopRoutines();
        base.OnDestroy();
    }
}
