using UnityEngine;

[CreateAssetMenu(menuName = "Scriptable Objects/Suspect Data")]
public class SuspectData : ScriptableObject
{
    [Header("Suspect Data")]
    public string FirstName;
    public string LastName;
    public string Nickname;
    public string Occupation;
    [TextArea(3, 10)]
    public string CharacterDescription;
    [TextArea(3, 10)]
    public string CharacterArc;
    public string DateOfBirth;
    public string Sex;
    public string EntryPermitExpiryDate;
    public bool IsResident = true;
    public bool GivesPaperwork = true;
    [Tooltip("Allow a bribe with this suspect's documents (10% chance). Also required for the force-bribe cheat.")]
    public bool CanOfferBribe;
    public TMPro.TMP_FontAsset handwritingFont;

    [Header("Infection")]
    [Range(0, 100)] public int startingInfectionScore = 0;
    [Tooltip("Min and max infection score added per day (noise range).")]
    public Vector2Int dailyInfectionProgression = new Vector2Int(8, 18);

    [Header("Uncanny Arc — Profile")]
    [Tooltip("Internal alter-ego name — not shown to the player.")]
    public string alterEgoName;
    [Tooltip("3–5 one-liners describing the suspect's normal presentation, shown on the terminal.")]
    public string[] basePersonalityDescriptors;
    [TextArea(3, 6)]
    [Tooltip("Authored note on expected behavior, shown on the terminal.")]
    public string normalBehaviorNotes;

    [Header("Full Mutant State")]
    [Tooltip("Scripted dialogue played when this suspect arrives at the booth window in their fully-mutated form. " +
             "Must be assigned for the full-mutant path to activate — mirrors introDialogue in structure and usage. " +
             "Leave null to disable the full-mutant booth encounter for this suspect.")]
    public ScriptedDialogue fullMutantDialogue;
    public GoodCopBadCop.Enemies.FullMutantStyle fullMutantStyle;
    [Tooltip("Optional delayed strike using the same base controller as the mutant's usual attack.")]
    public AnimatorOverrideController delayedAttackController;
    [Tooltip("Optional advancing strike for the parking attendant's barrier attack.")]
    public AnimatorOverrideController forwardAttackController;
    public AnimatorOverrideController drawAttackController;

    [Header("Replacement System")]
    [Tooltip("Face photo used when this suspect returns as an uncanny replacement after being killed. " +
             "Leave null to keep the original ID photo.")]
    public Texture2D replacementIDPhoto;

    public Texture2D IDPhoto;
    public SuspectCharacter CharacterPrefab;

    [Header("Paperwork")]
    [Tooltip("Entry reasons shown on the application form.")]
    public string[] entryReasons;
    [Tooltip("Entry reasons used when InvalidEntryReasonAnomaly is active.")]
    public string[] invalidEntryReasons;

    public enum Verdict
    {
        None = 0,
        Passed = 1,
        Quarantined = 2,
        Killed = 3,
    }

    [Header("Booth Dialogue")]
    public string[] entryDialogues;
    [Tooltip("Entry dialogues used at infection stage 3+. Falls back to entryDialogues if empty.")]
    public string[] uncannyEntryDialogues;
    public string[] exitDialoguesPassed;
    public string[] exitDialoguesQuarantined;
    public string[] exitDialoguesKilled;

    [Header("Exit Lines — Random Pool")]
    [TextArea(1, 3)]
    public string[] quarantineExitLines;
    [TextArea(1, 3)]
    public string[] killExitLines;

    public AudioClip[] voiceAudioClips;

    [Header("First Encounter")]
    [Tooltip("Scripted dialogue played automatically the very first time this suspect arrives at the booth window. " +
             "Leave null for suspects with no special first-meeting cutscene. " +
             "Encounter state is persisted via PlayerPrefs so this plays exactly once across all sessions.")]
    public ScriptedDialogue introDialogue;

    [Tooltip("Optional forced intro on a replacement visit. Does not consume the original resident's first encounter.")]
    public ScriptedDialogue replacementIntroDialogue;

    [System.Serializable]
    public struct QuestionResponseSet
    {
        [TextArea(1, 3)] public string question;
        [TextArea(2, 6)] public string answer;

        [Tooltip("Served instead of the normal answer when StoryMismatchAnomaly is active.")]
        [TextArea(2, 6)] public string mismatchAnswer;

        [Tooltip("Served instead of the normal answer at infection stage 3+.")]
        [TextArea(2, 6)] public string uncannyAnswer;

        [Header("Camera")]
        [Tooltip("Optional camera cut while this answer plays. Same keys as ScriptedDialogueNode.cameraTrigger: " +
                 "'SuspectCam', 'SuspectFaceCam' / 'suspect face', or a ScriptedDialogueRunner registry key. " +
                 "Leave empty for the default dialogue camera.")]
        public string cameraTrigger;
    }

    public QuestionResponseSet[] questionResponses;

    [Header("Booth reactions")]
    public GoodCopBadCop.Booth.BoothVoice boothVoice = new();

    [Header("Idle Barks — Random ambient lines while at the booth")]
    [TextArea(1, 3)] public string[] idleBarks;
    [Tooltip("Barks used by uncanny replacements. Falls back to idleBarks if empty.")]
    [TextArea(1, 3)] public string[] uncannyIdleBarks;

    /// <summary>
    /// Per-suspect replacement lines for a booth stimulus (tool use, impatience, ...).
    /// Resolved by <see cref="SuspectReactionController"/> before the shared <see cref="SuspectReactionLibrary"/>.
    /// </summary>
    [System.Serializable]
    public class ReactionLineOverride
    {
        [Tooltip("Stimulus these lines replace.")]
        public SuspectStimulus stimulus;
        [Tooltip("Lines used instead of the shared library lines for this stimulus.")]
        [LocalizeField] [TextArea(1, 3)] public string[] lines;
        [Tooltip("Lines used by uncanny replacements. Falls back to lines if empty.")]
        [LocalizeField] [TextArea(1, 3)] public string[] uncannyLines;
    }

    [Header("Reaction Lines — Optional per-suspect overrides of the shared reaction library")]
    public ReactionLineOverride[] reactionLineOverrides;

    [Header("Lamp Day — Bonfire Chat")]
    [Tooltip("Lines this resident says, in order, when talked to at the Lamp Day bonfire (Day 5) once the " +
             "procession has arrived. Leave empty to use LampDayEvent's generic bonfire lines.")]
    [TextArea(1, 3)] public string[] lampDayBonfireLines;

    public string IDNumber;

    [ContextMenu("Set Random ID Number")]
    public void SetRandomIDNumber()
    {
        IDNumber = Random.Range(1000000, 9999999).ToString();
    }

}