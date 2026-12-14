using System;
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
            controller.HandleStimulus(stimulus);
        else
            controller.ReportStimulusServerRpc((int)stimulus);
    }

    [ServerRpc(RequireOwnership = false)]
    private void ReportStimulusServerRpc(int stimulus)
    {
        if (!Enum.IsDefined(typeof(SuspectStimulus), stimulus)) return;
        HandleStimulus((SuspectStimulus)stimulus);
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
        _active = true;
        _boothStartTime = Time.time;
        // Treat the entry dialogue as the first "reaction" so nothing fires on top of it.
        _lastReactionTime = Time.time;
        _lastStimulusTime.Clear();
        _profileTypeName = ResolveProfileTypeName();

        _idleRoutine = StartCoroutine(IdleRoutine());
        _impatienceRoutine = StartCoroutine(ImpatienceRoutine());

        SuspectReactionLibrary.BehaviorReactionProfile profile = library.GetProfile(_profileTypeName);
        if (profile != null && profile.HasOutbursts)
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

    private bool HandleStimulusInternal(SuspectStimulus stimulus, bool isOutburst)
    {
        if (!IsServer || !_active) return false;
        if (!ValidateReferences()) return false;
        if (suspect == null || !suspect.IsAtBooth || suspect.IsDead || suspect.HasFled) return false;
        if (suspect.IsFullMutantInPlay) return false;

        ScriptedDialogueRunner runner = ScriptedDialogueRunner.Instance;
        if (runner != null && !runner.CanStartSpeakerSequenceNow(suspect)) return false;

        float now = Time.time;
        if (now - _lastReactionTime < library.globalCooldown) return false;

        bool isDrunk = _drunk != null && _drunk.IsDrunk;
        string profileName = isDrunk ? null : _profileTypeName;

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
