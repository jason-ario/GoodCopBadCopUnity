using System;
using GoodCopBadCop.Booth;
using System.Collections.Generic;
using GoodCopBadCop.SuspectBehaviorAnimation;
using UnityEngine;

/// <summary>
/// Shared pool of booth reactions (lines + one-shot animations) used by <see cref="SuspectReactionController"/>.
///
/// <see cref="benign"/> entries are used by normal suspects. <see cref="behaviorProfiles"/> hold the intense
/// reactions for suspects with an active behavior anomaly, keyed by the anomaly's concrete C# class name
/// (e.g. "ViolentAnomaly"), the same string convention as <see cref="AnomalyUnlockProgressionSO"/>.
///
/// Server and clients must load the same asset: one-shots are replicated by index, never by reference.
/// </summary>
[CreateAssetMenu(menuName = "Good Cop Bad Cop/Suspect Reaction Library", fileName = "SuspectReactionLibrary")]
public class SuspectReactionLibrary : ScriptableObject
{
    // -------------------------------------------------------------------------
    // Inner types
    // -------------------------------------------------------------------------

    [Serializable]
    public class ReactionEntry
    {
        [Tooltip("Stimulus this entry reacts to.")]
        public SuspectStimulus stimulus;

        [Tooltip("Chance (0-1) that a line is spoken when this entry fires.")]
        [Range(0f, 1f)] public float lineChance = 0.35f;

        [Tooltip("Plain English lines; one is picked at random. Translated at display time by source text.")]
        [LocalizeField] [TextArea(1, 3)] public string[] lines = new string[0];

        [Tooltip("One-shot animation presets; one is picked at random and layered over any looping anomaly preset.")]
        public BehaviorAnimationPreset[] oneShots = new BehaviorAnimationPreset[0];

        [Tooltip("Chance (0-1) that an animation (trigger or one-shot) plays when this entry fires.")]
        [Range(0f, 1f)] public float animChance = 0.5f;

        [Tooltip("Optional Animator trigger broadcast instead of a one-shot preset (e.g. 'BangOnShutters').")]
        public string animatorTrigger;

        [Tooltip("Approximate length (seconds) of the animatorTrigger clip; the behavior preset is suspended for this long.")]
        public float animatorTriggerDuration = 1.2f;

        [Tooltip("Minimum seconds between two firings of this stimulus for the same suspect.")]
        public float perStimulusCooldown = 8f;
    }

    [Serializable]
    public class BehaviorReactionProfile
    {
        [Tooltip("Concrete BehaviorAnomaly class name (e.g. 'ViolentAnomaly').")]
        public string anomalyTypeName;

        [Tooltip("Intense reactions used while this anomaly is active.")]
        public ReactionEntry[] entries = new ReactionEntry[0];

        [Tooltip("Seconds between unprompted outbursts (min, max). Zero disables outbursts.")]
        public Vector2 outburstInterval = new Vector2(30f, 45f);

        [Tooltip("Stimulus whose profile entry is used for outbursts.")]
        public SuspectStimulus outburstStimulus = SuspectStimulus.Idle;

        [Tooltip("Chance (0-1) to use the benign reaction anyway, so the tell is not constant.")]
        [Range(0f, 1f)] public float benignBlend = 0.25f;

        public bool HasOutbursts => outburstInterval.y > 0f;
    }

    // -------------------------------------------------------------------------
    // Inspector fields
    // -------------------------------------------------------------------------

    [Header("Theft gestures")]
    [SerializeField] private BehaviorAnimationPreset protest;
    [SerializeField] private BehaviorAnimationPreset recoil;
    [SerializeField] private BehaviorAnimationPreset wince;
    [SerializeField] private BehaviorAnimationPreset withdraw;
    [SerializeField] private BehaviorAnimationPreset lookAway;
    [SerializeField] private BehaviorAnimationPreset sigh;
    [SerializeField] private BehaviorAnimationPreset laugh;

    public BehaviorAnimationPreset TheftGesture(PersonalEffect item, EBoothTemperament temperament)
    {
        bool personal = item is PersonalEffect.FamilyPhoto or PersonalEffect.Wristwatch;
        bool essential = item is PersonalEffect.RadiationPills or PersonalEffect.HouseKeys
            or PersonalEffect.Wallet or PersonalEffect.Khinkali;

        return temperament switch
        {
            EBoothTemperament.Nervous => personal ? withdraw : essential ? recoil : wince,
            EBoothTemperament.Reserved => personal ? wince : essential ? withdraw : lookAway,
            EBoothTemperament.Impatient => personal ? recoil : essential ? protest : sigh,
            EBoothTemperament.Defiant => personal ? wince : protest,
            EBoothTemperament.Playful => personal ? lookAway : essential ? recoil : laugh,
            _ => personal ? wince : essential ? recoil : sigh
        };
    }

    [Header("Toggles")]
    [Tooltip("When false, suspects without a behavior anomaly do not react at all (QA / demo toggle).")]
    public bool enableBenignReactions = true;

    [Header("Benign")]
    [Tooltip("Reactions for normal suspects (and the benignBlend fallback for anomalous ones).")]
    public ReactionEntry[] benign = new ReactionEntry[0];

    [Header("Behavior Anomalies")]
    [Tooltip("Intense reaction profiles keyed by behavior anomaly class name.")]
    public BehaviorReactionProfile[] behaviorProfiles = new BehaviorReactionProfile[0];

    [Header("Timing")]
    [Tooltip("Minimum seconds between any two reactions of the same suspect.")]
    public float globalCooldown = 6f;

    [Tooltip("Seconds between idle fidgets (min, max).")]
    public Vector2 idleFidgetInterval = new Vector2(12f, 25f);

    [Tooltip("Seconds at the booth before the TakingTooLong stimulus fires.")]
    public float takingTooLongSeconds = 75f;

    [Tooltip("Seconds at the booth before the TakingWayTooLong stimulus fires.")]
    public float takingWayTooLongSeconds = 150f;

    // -------------------------------------------------------------------------
    // Public API
    // -------------------------------------------------------------------------

    private static readonly List<int> s_candidates = new List<int>();

    /// <summary>Returns the profile for the given anomaly class name, or null.</summary>
    public BehaviorReactionProfile GetProfile(string anomalyTypeName)
    {
        if (string.IsNullOrEmpty(anomalyTypeName) || behaviorProfiles == null) return null;
        foreach (BehaviorReactionProfile profile in behaviorProfiles)
            if (profile != null && profile.anomalyTypeName == anomalyTypeName) return profile;
        return null;
    }

    /// <summary>
    /// Resolves an entry for a stimulus. Looks in the anomaly profile first; falls back to benign when the
    /// <see cref="BehaviorReactionProfile.benignBlend"/> roll passes or the profile has no entry.
    /// </summary>
    public bool TryGetEntry(SuspectStimulus s, string anomalyTypeName, out ReactionEntry entry)
    {
        return TryResolveEntry(s, anomalyTypeName, out entry, out _, out _);
    }

    /// <summary>
    /// Same as <see cref="TryGetEntry"/> but also returns where the entry lives so it can be
    /// replicated by index (<see cref="GetEntryByIndex"/>). <paramref name="ignoreBenignBlend"/> skips the
    /// benign roll (used for unprompted outbursts, which must read as a tell).
    /// </summary>
    public bool TryResolveEntry(SuspectStimulus s, string anomalyTypeName, out ReactionEntry entry,
                                out bool fromProfile, out int entryIndex, bool ignoreBenignBlend = false)
    {
        BehaviorReactionProfile profile = GetProfile(anomalyTypeName);
        if (profile != null)
        {
            bool blendToBenign = !ignoreBenignBlend && UnityEngine.Random.value < profile.benignBlend;
            if (!blendToBenign && TryPick(profile.entries, s, out entryIndex))
            {
                entry = profile.entries[entryIndex];
                fromProfile = true;
                return true;
            }
        }

        fromProfile = false;
        if (enableBenignReactions && TryPick(benign, s, out entryIndex))
        {
            entry = benign[entryIndex];
            return true;
        }

        entry = null;
        entryIndex = -1;
        return false;
    }

    /// <summary>Returns an entry by replicated index, or null when out of range.</summary>
    public ReactionEntry GetEntryByIndex(bool fromProfile, string anomalyTypeName, int entryIndex)
    {
        ReactionEntry[] source = fromProfile ? GetProfile(anomalyTypeName)?.entries : benign;
        if (source == null || entryIndex < 0 || entryIndex >= source.Length) return null;
        return source[entryIndex];
    }

    private static bool TryPick(ReactionEntry[] entries, SuspectStimulus s, out int index)
    {
        index = -1;
        if (entries == null) return false;

        s_candidates.Clear();
        for (int i = 0; i < entries.Length; i++)
            if (entries[i] != null && entries[i].stimulus == s) s_candidates.Add(i);

        if (s_candidates.Count == 0) return false;
        index = s_candidates[UnityEngine.Random.Range(0, s_candidates.Count)];
        return true;
    }
}
