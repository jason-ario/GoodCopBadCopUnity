using GoodCopBadCop.Ambient;
using GoodCopBadCop.Effects;
using GoodCopBadCop.Residents;
using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using FIMSpace.FLook;
using FIMSpace.FProceduralAnimation;
using Unity.Netcode;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.AI;
using Random = System.Random;


public partial class SuspectCharacter : Interactable
{
    [Header("Suspect Data")] [SerializeField]
    private SuspectData suspectData;

    public SuspectData Data => suspectData;

    // Only the server resolves verdicts. A new visit starts with a fresh character.
    internal bool BribeCollectedThisVisit { get; set; }

    public string ExpirationDate => suspectData.EntryPermitExpiryDate;

    [Header("Suspect State")] public int InfectionScore;

    [Header("Suspect Set Up")] public FLookAnimator lookAnimator;
    public Animator animator;
    public AudioSource audioSource;
    [SerializeField] private SpeakingInteraction speaking;

    /// <summary>
    /// At runtime, returns the replacement face photo when this suspect has been initialized
    /// as a replacement. For normal suspects, SuspectData is the source of truth.
    /// </summary>
    public Texture2D IDPhoto => IsReplacement && suspectData != null && suspectData.replacementIDPhoto != null
        ? suspectData.replacementIDPhoto
        : suspectData != null ? suspectData.IDPhoto : null;

    /// <summary>True when this character has been spawned as an uncanny replacement of a killed suspect.</summary>
    public bool IsReplacement => _generation.Value > 0;
    private readonly NetworkVariable<int> _generation = new NetworkVariable<int>();
    private RenderTexture _replacementFace;
    [SerializeField] Collider interactionCollider;

    [Tooltip("When assigned, direct interaction (Interact key) opens a simple 3-choice world " +
             "conversation instead of the no-op fallthrough below. Used for scene-placed " +
             "suspects that are talked to directly rather than through the booth/interrogation " +
             "flow (e.g. the Day 1 Suspect_Soldier). Leave null for normal booth suspects.")]
    [SerializeField] private SuspectWorldDialogue worldDialogue;

    /// <summary>
    /// Assigns the <see cref="SuspectWorldDialogue"/> used by direct interaction. Used by scripted
    /// sequences that dynamically attach a world dialogue conversation to a runtime-spawned
    /// suspect (e.g. Day_02's yard hand-off) once their scripted task is complete.
    /// </summary>
    public void SetWorldDialogue(SuspectWorldDialogue dialogue) => worldDialogue = dialogue;

    [Tooltip("When true, direct interaction (Interact key) is consumed as a no-op — no intro dialogue " +
             "request and no SuspectWorldDialogue question conversation are started. Junk collection " +
             "and rejoining an already-active scripted dialogue still work; only the intro/question " +
             "dialogue paths below are skipped. Check this in the Inspector for suspects that should " +
             "never speak on click, or leave it unchecked and drive it at runtime with " +
             "SetDialogueInteractionDisabled()/SetDialogueInteractionDisabledNetworked() for suspects " +
             "who are only silent during a scripted sequence (e.g. Vlad while Day 1's tutorial " +
             "sequence owns his conversation).")]
    [SerializeField] private bool _dialogueInteractionDisabled;
    private float _dialogueInteractionBlockedUntil;

    /// <summary>True while direct interaction is suppressed — see <see cref="_dialogueInteractionDisabled"/>.</summary>
    public bool DialogueInteractionDisabled => _dialogueInteractionDisabled;

    /// <summary>
    /// Prevents this suspect's dialogue from being reopened immediately after the player exits
    /// a conversation, avoiding the exit input from also opening the choice menu.
    /// </summary>
    public void BlockDialogueInteractionForOneSecond()
    {
        _dialogueInteractionBlockedUntil = Time.unscaledTime + 1f;
    }

    /// <summary>
    /// Local-only toggle for whether direct interaction with this suspect starts any dialogue.
    /// Safe to call from either server or client scripts that only need the local result (e.g. a
    /// server-only scripted sequence that also disables input for other reasons). For state that
    /// must read the same on every client, use <see cref="SetDialogueInteractionDisabledNetworked"/>.
    /// </summary>
    public void SetDialogueInteractionDisabled(bool disabled) => _dialogueInteractionDisabled = disabled;

    /// <summary>
    /// Networked wrapper for <see cref="SetDialogueInteractionDisabled"/> — broadcasts to every
    /// client so a suspect who shouldn't currently talk (e.g. Vlad mid-tutorial) reads that way in
    /// everyone's game, not just the caller's. Call from server-side code only.
    /// </summary>
    public void SetDialogueInteractionDisabledNetworked(bool disabled)
    {
        SetDialogueInteractionDisabledClientRpc(disabled);
    }

    [ClientRpc]
    private void SetDialogueInteractionDisabledClientRpc(bool disabled)
    {
        SetDialogueInteractionDisabled(disabled);
    }

    /// <summary>
    /// Server-written hard lock on ALL direct interaction with this living suspect: the reticle
    /// can't target them, no highlight, and Interact is a no-op (no intro, no
    /// question choices, no scripted-dialogue rejoin). Stronger than
    /// <see cref="_dialogueInteractionDisabled"/>. Junk collection after death is unaffected.
    /// Networked so late joiners read the same state. Used for Day 1's tutorial Vlad.
    /// </summary>
    private readonly NetworkVariable<bool> _interactionLocked = new NetworkVariable<bool>(false);

    /// <summary>True while <see cref="_interactionLocked"/> is set.</summary>
    public bool InteractionLocked => _interactionLocked.Value;

    /// <summary>Server-only. Locks or unlocks all direct interaction — see <see cref="_interactionLocked"/>.</summary>
    public void SetInteractionLockedServer(bool locked)
    {
        if (!IsServer) return;
        _interactionLocked.Value = locked;
    }

    /// <summary>
    /// Server-written, permanent close-out set the moment a verdict (Pass/Quarantine/Kill) is
    /// executed for this suspect. Once set, no player can start or rejoin any dialogue with them
    /// (intro, question conversation, scripted rejoin) and the reticle can't target them — only
    /// junk collection after death remains. Networked so late joiners read the same state and so
    /// nothing that later re-enables <see cref="interactionCollider"/> can reopen interaction.
    /// </summary>
    private readonly NetworkVariable<bool> _verdictClosed = new NetworkVariable<bool>(false);

    /// <summary>True once a verdict has been delivered for this suspect — see <see cref="_verdictClosed"/>.</summary>
    public bool IsVerdictClosed => _verdictClosed.Value;

    /// <summary>Server-only. Permanently closes this suspect out from further interaction/dialogue.</summary>
    public void CloseForVerdictServer()
    {
        if (!IsServer) return;
        _verdictClosed.Value = true;
    }

    /// <summary>
    /// Server-written, permanent close-out set the moment this suspect's full-mutant form is
    /// activated (<see cref="ActivateFullMutantForm"/> — before walk-in, the settle beat and the
    /// mutant speech), and again on hand-off to mutant behaviour. A full mutant is a hostile threat,
    /// not a suspect — no player can start or rejoin any dialogue with them (intro, question
    /// choices, scripted rejoin) and the reticle can't target them. Only junk collection after
    /// death remains. Networked because <see cref="_isMutant"/> is server-only.
    /// </summary>
    private readonly NetworkVariable<bool> _mutantInteractionClosed = new NetworkVariable<bool>(false);

    /// <summary>True once this suspect has become an active full mutant — see <see cref="_mutantInteractionClosed"/>.</summary>
    public bool IsMutantInteractionClosed => _mutantInteractionClosed.Value;

    /// <summary>
    /// Server-only. Permanently closes this suspect out from dialogue once they turn full mutant,
    /// and tears down any conversation a client currently has open with them.
    /// </summary>
    private void CloseForMutantServer()
    {
        if (!IsServer) return;
        _mutantInteractionClosed.Value = true;
        ForceEndDialogueForMutantClientRpc();
    }

    [ClientRpc]
    private void ForceEndDialogueForMutantClientRpc()
    {
        ForceEndDialogueForVerdictLocal();
    }

    /// <summary>
    /// Local, per-client teardown of any dialogue this client is presenting for this suspect:
    /// ends the local player's question conversation (leaving the engagement, hiding the choice
    /// panel, back button, and world subtitle) and clears this suspect's dialogue subtitles.
    /// Called on every client when a verdict closes the suspect out.
    /// </summary>
    public void ForceEndDialogueForVerdictLocal()
    {
        if (worldDialogue != null && worldDialogue.InConversation)
            worldDialogue.EndConversation();

        GetComponent<InWorldSubtitleAnchor>()?.Subtitle?.Hide();
    }

    /// <summary>
    /// Server-written, networked. True while <see cref="SuspectController"/> is walking this
    /// suspect in to the booth window (set in InitiateSuspect, cleared in ArrivedAtPosition).
    /// While true the suspect can't be targeted, talked to, or used with items — interaction
    /// only opens once they've reached the booth. Suspects never walked in by the controller
    /// (scripted/world NPCs) keep this false and are unaffected.
    /// </summary>
    private readonly NetworkVariable<bool> _walkingToBooth = new NetworkVariable<bool>(false);

    /// <summary>True while this suspect is still walking in to the booth window.</summary>
    public bool IsWalkingToBooth => _walkingToBooth.Value;

    /// <summary>Server-only. Marks whether this suspect is currently walking in to the booth.</summary>
    public void SetWalkingToBoothServer(bool walking)
    {
        if (!IsServer) return;
        _walkingToBooth.Value = walking;
    }

    private bool IsJunkCollectible => _junkItem != null && _junkItem.IsCollectible.Value;

    /// <summary>Booth forced-intro gate, see <see cref="_forcedIntroState"/>.</summary>
    public enum ForcedIntroState : byte
    {
        /// <summary>No forced intro gating — normal talk rules (running intros are covered by IsActiveScriptedSpeaker).</summary>
        None = 0,
        /// <summary>A forced intro will start on its own (walking in / waiting for the booth / settle beat): no talk prompt, Interact is a no-op.</summary>
        Pending = 1,
    }

    /// <summary>
    /// Server-written by <see cref="SuspectController"/> / <see cref="SuspectEncounterManager"/>.
    /// Keeps a booth suspect with an unplayed forced intro from opening the question
    /// conversation before that intro has been completed.
    /// </summary>
    private readonly NetworkVariable<ForcedIntroState> _forcedIntroState = new NetworkVariable<ForcedIntroState>(ForcedIntroState.None);

    public ForcedIntroState CurrentForcedIntroState => _forcedIntroState.Value;

    /// <summary>Server-only. See <see cref="_forcedIntroState"/>.</summary>
    public void SetForcedIntroStateServer(ForcedIntroState state)
    {
        if (!IsServer) return;
        _forcedIntroState.Value = state;
    }

    /// <summary>
    /// True on any machine while this character is the speaker of an active scripted dialogue
    /// (any session slot — several conversations with different NPCs can run in parallel).
    /// A player not in that conversation joins it by interacting with the speaker (no proximity
    /// pull-in mid-conversation), so this bypasses <see cref="_interactionLocked"/> — e.g. Day 1's
    /// hard-locked tutorial Vlad — for the join only. Verdict/mutant/walk-in gates still apply.
    /// </summary>
    private bool IsActiveScriptedSpeaker =>
        IsSpawned && ScriptedDialogueRunner.IsSpeakerInActiveDialogue(NetworkObjectId);

    public override bool IsInteractable => base.IsInteractable
        && (((!_interactionLocked.Value || IsActiveScriptedSpeaker) && !_verdictClosed.Value && !_mutantInteractionClosed.Value && !_walkingToBooth.Value) || IsJunkCollectible);

    [SerializeField] private GameObject bloodExplosion;
    public Transform lookPos;
    public Vector3 standPosOffset;
    public bool attackImmediately;
    [SerializeField] private ParticleSystem[] vomitParticles;
    SuspectRecordViewer suspectRecordViewer;


    #region Folder

    public enum FolderGivingAnimation
    {
        HandOver,
        Throw
    }

    [System.Serializable]
    public struct FolderGivingAnimationData
    {
        public FolderGivingAnimation animation;
        public string animationTriggerName;
    }

    [SerializeField] private FolderGivingAnimationData[] folderGivingAnimationDatas;
    [SerializeField] private FolderGivingAnimation _folderGivingAnimation = FolderGivingAnimation.HandOver;
    private FolderGivingAnimationData _folderGivingAnimationData;
    [SerializeField] private Transform handSpawnPos;

    #endregion

    [Header("Full Mutant Form")]
    [Tooltip("The 'Base Version' container GameObject — the entire civilian mesh and its child hierarchy. " +
             "Assign the direct child named 'Base Version'. Disabled when the fully-mutated form activates.")]
    [SerializeField] private GameObject _baseVersion;

    [Tooltip("The 'Mutated Version' container GameObject — the mutated mesh and its child hierarchy. " +
             "Assign the direct child named 'Mutated Version'. Enabled when the fully-mutated form activates. " +
             "Keep this GameObject disabled in the prefab.")]
    [SerializeField] private GameObject _mutatedVersion;

    [Tooltip("The MutantEnemy component on this prefab. Assign in the Inspector; falls back to " +
             "GetComponent at runtime. Kept disabled until BeginMutantBehavior() fires after the booth cutscene.")]
    [SerializeField] private MutantEnemy _mutantEnemy;

    [Tooltip("The MutantSuspectBehaviour component on this prefab. When assigned, BeginMutantBehavior() " +
             "hands off to this component for the window-breach sequence (climb-through or shutter bang) " +
             "instead of enabling MutantEnemy directly. Assign in the Inspector; falls back to GetComponent.")]
    [SerializeField] private MutantSuspectBehaviour _mutantSuspectBehaviour;

    [Tooltip("MutantIntruderData config used for the booth window-breach phase after the full-mutant " +
             "cutscene. Controls walk, climb, and shutter-bang timings. Assign a MutantIntruderData asset.")]
    [SerializeField] private MutantIntruderData _fullMutantIntruderData;

    [Tooltip("The SetOnFire component on this prefab. Assign in the Inspector; falls back to " +
             "GetComponent at runtime. Re-targeted to the Mutated Version's Animator whenever the " +
             "full-mutant form activates, so flamethrower fire spawns on the correct skeleton — " +
             "burning to death is the only way to permanently kill a fully-mutated resident.")]
    [SerializeField] private SetOnFire _setOnFire;

    /// <summary>
    /// The <see cref="NetworkAnimator"/> that syncs the Base Version's <see cref="Animator"/>. Cached on
    /// first use via <see cref="GetComponent{T}"/> on this root GameObject. Disabled whenever the
    /// Mutated Version's own <see cref="NetworkAnimator"/> takes over, so only one NetworkAnimator is
    /// ever actively replicating state for this suspect at a time.
    /// </summary>
    private Unity.Netcode.Components.NetworkAnimator _baseNetworkAnimator;

    /// <summary>
    /// The <see cref="NetworkAnimator"/> that syncs the Mutated Version's <see cref="Animator"/>. Found
    /// inside <see cref="_mutatedVersion"/> the first time <see cref="AssignMutatedAnimator"/> runs.
    /// </summary>
    private Unity.Netcode.Components.NetworkAnimator _mutantNetworkAnimator;

    // Booth references injected by SuspectController at spawn time for the window-breach phase.
    private Transform _fullMutantStandPos;
    private Transform _fullMutantDespawnPos;
    private Transform _fullMutantClimbTargetPos;
    private ShutterController _fullMutantShutterController;
    private SuspectController _fullMutantController;

    /// <summary>True when a mutated version container is configured on this prefab.</summary>
    public bool HasFullMutantForm => _mutatedVersion != null;

    /// <summary>
    /// Switches this suspect to their full-mutant visual form on the server and replicates to all clients.
    /// Disables the Base Version container, enables the Mutated Version container, dynamically
    /// re-assigns the <see cref="animator"/> field (and related components) to the mutated mesh's Animator,
    /// and ensures <see cref="MutantEnemy"/> is disabled so <see cref="SuspectCharacter"/> stays in control
    /// until the booth cutscene completes.
    /// Must be called on the server.
    /// </summary>
    public void ActivateFullMutantForm()
    {
        _fullMutantFormActive = true;

        // A full mutant only delivers its mutant speech and then attacks — it is never talkable,
        // not even between arriving at the window and the speech starting (settle beat), or by
        // rejoining the speech. Close it out now rather than waiting for BeginMutantBehavior.
        if (IsServer || !IsSpawned)
            _mutantInteractionClosed.Value = true;

        if (_baseVersion != null) _baseVersion.SetActive(false);
        if (_mutatedVersion != null) _mutatedVersion.SetActive(true);

        // Disable MutantEnemy before AssignMutatedAnimator so any exception inside
        // AssignMutatedAnimator cannot leave it in an active state.
        // NOTE: MutantEnemy's own Unity 'enabled' flag is never toggled anymore (it stays
        // permanently true) — dormancy is tracked by MutantEnemy's internal _isActive
        // NetworkVariable instead, which InitialiseServer() sets. It already defaults to
        // false, so there is nothing to reset here before InitialiseServer() runs.

        // Full mutants start with boosted health (see MutantEnemy._fullMutantHealthMultiplier).
        _mutantEnemy?.MarkAsFullMutant(suspectData);

        AssignMutatedAnimator();
        ActivateFullMutantFormClientRpc();
    }

    /// <summary>
    /// Suspects are always moved on the root (DOTween / NavMeshAgent / NetworkTransform), and their
    /// Animators usually live on child models. Root motion would only slide the mesh away from its
    /// collider, e.g. the Vomit clip drifts down and forward each play and sank suspects into the
    /// booth. Covers base, per-variant and mutated models, including inactive ones.
    /// </summary>
    private void DisableRootMotionOnAllAnimators()
    {
        foreach (Animator anim in GetComponentsInChildren<Animator>(true))
            anim.applyRootMotion = false;
    }

    /// <summary>
    /// Finds the Animator inside the active mutated version and assigns it to all animator-consuming
    /// components on this GameObject. Also remaps the <see cref="FLookAnimator"/> bone chain to the
    /// mutant skeleton and re-initializes it so look-at tracking follows the mutant head.
    /// Called locally on both server and clients.
    /// </summary>
    private void AssignMutatedAnimator()
    {
        if (_mutatedVersion == null) return;

        Animator mutantAnim = _mutatedVersion.GetComponentInChildren<Animator>(true);
        if (mutantAnim == null)
        {
            Debug.LogWarning($"[SuspectCharacter] '{name}' Mutated Version has no Animator in its hierarchy — cannot reassign.", this);
            return;
        }

        animator = mutantAnim;
        animator.applyRootMotion = false;

        var adapter = GetComponent<GoodCopBadCop.SuspectBehaviorAnimation.SuspectBehaviorAnimationAdapter>();
        adapter?.UpdateAnimatorReference(mutantAnim);

        _mutantEnemy?.SetAnimator(mutantAnim, suspectData);
        _mutantSuspectBehaviour?.SetAnimator(mutantAnim);
        _setOnFire?.SetAnimator(mutantAnim);

        // Hand NetworkAnimator authority over to the mutant mesh's own NetworkAnimator (added
        // to the Mutated Version's Animator GameObject) and disable the Base Version's, so only
        // one NetworkAnimator ever replicates state for this suspect at a time. Each version's
        // Animator lives on a different GameObject/mesh, and NetworkAnimator caches its target
        // Animator at spawn — it cannot be retargeted onto a different Animator instance at
        // runtime, so each version needs (and already has, per-prefab) its own NetworkAnimator.
        _baseNetworkAnimator ??= GetComponent<Unity.Netcode.Components.NetworkAnimator>();
        _mutantNetworkAnimator ??= _mutatedVersion.GetComponentInChildren<Unity.Netcode.Components.NetworkAnimator>(true);

        if (_baseNetworkAnimator != null) _baseNetworkAnimator.enabled = false;
        if (_mutantNetworkAnimator != null) _mutantNetworkAnimator.enabled = true;
        else Debug.LogWarning($"[SuspectCharacter] '{name}' Mutated Version has no NetworkAnimator — mutant animation state will not replicate over the network.", this);

        // Remap the FLookAnimator bone chain to the mutant skeleton so look-at tracking
        // follows the mutant head instead of the now-disabled civilian bones.
        RemapLookAnimatorToSkeleton(_mutatedVersion);
    }

    /// <summary>
    /// Local, run on every peer. Shows one child of <see cref="_baseVersion"/> (by sibling index,
    /// clamped) and hides the others, for characters whose civilian look changes over time
    /// (e.g. the postman's per-day models). Re-targets <see cref="animator"/>, the behaviour
    /// animation adapter and the look-at bones to the shown model, and leaves only the
    /// <see cref="Unity.Netcode.Components.NetworkAnimator"/> driving that model's Animator enabled.
    /// Each variant needs its own Animator (and, beyond the one on the root, its own NetworkAnimator).
    /// No-op once the full-mutant form is showing.
    /// </summary>
    public void ShowBaseVariantLocal(int index)
    {
        if (_baseVersion == null || _baseVersion.transform.childCount == 0) return;

        // Coming back from ShowMutatedVisualsLocal (e.g. a debug day jump): restore the civilian form.
        if (_mutatedVersion != null && _mutatedVersion.activeSelf)
        {
            if (_isMutant) return; // a real full mutant never reverts
            _fullMutantFormActive = false;
            _mutatedVersion.SetActive(false);
            _baseVersion.SetActive(true);
            _mutantNetworkAnimator ??= _mutatedVersion.GetComponentInChildren<Unity.Netcode.Components.NetworkAnimator>(true);
            if (_mutantNetworkAnimator != null) _mutantNetworkAnimator.enabled = false;
        }

        Transform container = _baseVersion.transform;
        index = Mathf.Clamp(index, 0, container.childCount - 1);
        GameObject selected = container.GetChild(index).gameObject;

        for (int i = 0; i < container.childCount; i++)
            container.GetChild(i).gameObject.SetActive(i == index);

        Animator variantAnim = selected.GetComponentInChildren<Animator>(true);
        if (variantAnim == null)
        {
            Debug.LogWarning($"[SuspectCharacter] '{name}' base variant '{selected.name}' has no Animator.", this);
            return;
        }

        animator = variantAnim;
        animator.applyRootMotion = false;
        animator.enabled = !_visualsHidden;
        GetComponent<GoodCopBadCop.SuspectBehaviorAnimation.SuspectBehaviorAnimationAdapter>()?.UpdateAnimatorReference(variantAnim);

        _baseNetworkAnimator ??= GetComponent<Unity.Netcode.Components.NetworkAnimator>();
        if (_baseNetworkAnimator != null)
            _baseNetworkAnimator.enabled = _baseNetworkAnimator.Animator == variantAnim;
        foreach (var na in _baseVersion.GetComponentsInChildren<Unity.Netcode.Components.NetworkAnimator>(true))
            na.enabled = na.Animator == variantAnim;

        RemapLookAnimatorToSkeleton(selected);
    }

    /// <summary>
    /// Local, run on every peer. Shows the Mutated Version (and retargets the animator, look bones
    /// and NetworkAnimator to it) WITHOUT any mutant behaviour — the character keeps acting as a
    /// normal NPC. For characters who look fully mutated before they turn hostile (e.g. the postman
    /// on his last day). <see cref="ActivateAsLegacyMutant"/> / <see cref="ActivateFullMutantForm"/>
    /// still do the real handoff later.
    /// </summary>
    public void ShowMutatedVisualsLocal()
    {
        if (_mutatedVersion == null) return;

        if (_baseVersion != null) _baseVersion.SetActive(false);
        _mutatedVersion.SetActive(true);
        AssignMutatedAnimator();

        if (animator != null) animator.enabled = !_visualsHidden;
    }

    /// <summary>
    /// Server-only. Turns damage immunity on or off at runtime — e.g. a protected world NPC who
    /// becomes a fightable mutant.
    /// </summary>
    public void SetImmuneToDamage(bool immune) => isImmuneToDamage = immune;

    /// <summary>
    /// Builds a name-keyed lookup of every Transform inside <paramref name="skeletonRoot"/>,
    /// then replaces each <see cref="FLookAnimator.LookBones"/> Transform reference and
    /// <see cref="FLookAnimator.LeadBone"/> with the matching bone (same Mixamo bone name).
    /// Finally calls <see cref="FLookAnimator.InitializeBaseVariables"/> so all internal
    /// rotation correction data is recalculated for the new skeleton.
    /// </summary>
    private void RemapLookAnimatorToSkeleton(GameObject skeletonRoot)
    {
        if (lookAnimator == null || skeletonRoot == null) return;

        // Index every bone in the target hierarchy by name for O(1) matching.
        var mutantBones = new Dictionary<string, Transform>();
        foreach (Transform t in skeletonRoot.GetComponentsInChildren<Transform>(true))
        {
            if (!mutantBones.ContainsKey(t.name))
                mutantBones[t.name] = t;
        }

        // Swap each LookBone Transform to its mutant counterpart (same Mixamo bone name).
        foreach (FLookAnimator.LookBone lookBone in lookAnimator.LookBones)
        {
            if (lookBone.Transform != null && mutantBones.TryGetValue(lookBone.Transform.name, out Transform mutantBone))
                lookBone.Transform = mutantBone;
        }

        // Reassign LeadBone (the primary head bone driven by look rotation).
        if (lookAnimator.LeadBone != null && mutantBones.TryGetValue(lookAnimator.LeadBone.name, out Transform mutantLeadBone))
        {
            lookAnimator.LeadBone = mutantLeadBone;
        }
        else
        {
            // LeadBone was null or its name wasn't found — fall back to Humanoid head bone.
            Transform fallback = animator.GetBoneTransform(HumanBodyBones.Head);
            if (fallback != null)
                lookAnimator.LeadBone = fallback;
            else
                Debug.LogWarning($"[SuspectCharacter] '{name}' could not find a mutant LeadBone by name or HumanBodyBones.Head — FLookAnimator LeadBone not updated.", this);
        }

        // Recalculate internal bone-direction correction data for the new skeleton.
        if (lookAnimator.LeadBone != null)
        {
            try
            {
                lookAnimator.InitializeBaseVariables();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[SuspectCharacter] '{name}' FLookAnimator.InitializeBaseVariables threw after mutant bone remap — look-at may be miscalibrated but spawn will continue. ({e.GetType().Name}: {e.Message})", this);
            }
        }
    }

    [ClientRpc]
    private void ActivateFullMutantFormClientRpc()
    {
        if (IsServer) return;
        ApplyFullMutantFormLocal();
    }

    /// <summary>Client-side visual half of <see cref="ActivateFullMutantForm"/>.</summary>
    private void ApplyFullMutantFormLocal()
    {
        _fullMutantFormActive = true;
        if (_baseVersion != null) _baseVersion.SetActive(false);
        if (_mutatedVersion != null) _mutatedVersion.SetActive(true);
        AssignMutatedAnimator();
        // See ActivateFullMutantForm above — MutantEnemy's 'enabled' flag is never toggled.
    }

    /// <summary>
    /// Plays the fully-mutated booth cutscene for this suspect via <see cref="ScriptedDialogueRunner"/>.
    /// Mirrors the intro-dialogue pattern from <see cref="SuspectEncounterManager"/>: starts a
    /// coroutine on this component, waits one second for the character to settle at the window,
    /// then calls <see cref="ScriptedDialogueRunner.PlayDialogue"/> with
    /// <see cref="SuspectData.FullMutantConfig.boothCutscene"/> from this character's own data.
    /// <see cref="BeginMutantBehavior"/> fires automatically as the <c>onComplete</c> callback.
    /// Must be called on the server from <see cref="SuspectController"/> when the suspect arrives
    /// at the booth window.
    /// </summary>
    public void StartFullMutantCutscene()
    {
        if (!IsServer) return;
        StartCoroutine(PlayFullMutantCutsceneRoutine());
    }

    private IEnumerator PlayFullMutantCutsceneRoutine()
    {
        ScriptedDialogue cutscene = suspectData?.fullMutantDialogue;

        if (cutscene == null)
        {
            Debug.LogWarning($"[SuspectCharacter] '{name}': fullMutantDialogue is not assigned on '{suspectData?.name}' — skipping cutscene and going straight to mutant behaviour.", this);
            BeginMutantBehavior();
            yield break;
        }

        if (ScriptedDialogueRunner.Instance == null)
        {
            Debug.LogWarning($"[SuspectCharacter] '{name}': ScriptedDialogueRunner.Instance is null — cannot play full-mutant cutscene.", this);
            BeginMutantBehavior();
            yield break;
        }

        // Settle beat — character finishes facing the player before the first line plays.
        // Matches the 1-second wait used by SuspectEncounterManager.PlayIntroDialogue.
        // The window may be closed (or the booth emptied) during the beat, so re-check after it;
        // if not ready, wait until it is and give a fresh settle beat before starting.
        while (true)
        {
            yield return new WaitForSeconds(1f);
            if (!IsSpawned) yield break;
            if (SuspectController.IsBoothReadyForDialogue()) break;

            yield return new WaitUntil(() => !IsSpawned || SuspectController.IsBoothReadyForDialogue());
            if (!IsSpawned) yield break;
        }

        Debug.Log($"[SuspectCharacter] '{name}': starting full-mutant cutscene '{cutscene.name}'.");
        ScriptedDialogueRunner.Instance.PlayDialogue(this, cutscene, onComplete: BeginMutantBehavior);
    }

    /// <summary>
    /// Stores the booth references needed by <see cref="MutantSuspectBehaviour.BeginAtStandPos"/>
    /// so <see cref="BeginMutantBehavior"/> can start the window-breach sequence without
    /// reaching back into <see cref="SuspectController"/>.
    /// Must be called on the server from <see cref="SuspectController"/> immediately after
    /// <see cref="ActivateFullMutantForm"/> when spawning a full-mutant slot.
    /// </summary>
    public void SetupFullMutantWindowBreach(
        Transform standPos,
        Transform despawnPos,
        Transform climbTargetPos,
        ShutterController shutterController,
        SuspectController controller)
    {
        _fullMutantStandPos         = standPos;
        _fullMutantDespawnPos       = despawnPos;
        _fullMutantClimbTargetPos   = climbTargetPos;
        _fullMutantShutterController = shutterController;
        _fullMutantController       = controller;
    }

    /// <summary>
    /// Hands control from <see cref="SuspectCharacter"/> to the window-breach phase after the
    /// booth cutscene completes.
    /// When <see cref="_mutantSuspectBehaviour"/> and <see cref="_fullMutantIntruderData"/> are
    /// both configured, delegates to <see cref="MutantSuspectBehaviour.BeginAtStandPos"/> which
    /// drives the rotate-to-window → climb-through-or-bang sequence and enables
    /// <see cref="MutantEnemy"/> itself after a successful breakthrough.
    /// Falls back to enabling <see cref="MutantEnemy"/> directly when no
    /// <see cref="MutantSuspectBehaviour"/> is present.
    /// Called automatically as the <c>onComplete</c> of <see cref="StartFullMutantCutscene"/>.
    /// </summary>
    public void BeginMutantBehavior()
    {
        if (!IsServer) return;

        _isMutant = true;
        StopNavigation();
        _suspectUpdateDisabled = true;
        CloseForMutantServer();
        TransitionToMutantBehaviorClientRpc(enableMutantEnemy: false);
        SetMutantVoiceClientRpc(true);

        // Track how this encounter resolves (permanently killed vs. beaten-and-fled) so the
        // legacy-mutant pool in SuspectRunRecords stays in sync. Subscribed once here regardless
        // of which path below actually enables MutantEnemy, since both fire the same event.
        if (_mutantEnemy != null)
            _mutantEnemy.OnRemovedFromPlay += HandleFullMutantResolved;
        _fullMutantResolutionPending = true;

        // Flag this character as having a live full-mutant instance so no second instance of the
        // same SuspectData can be spawned elsewhere (e.g. a MutantSpawner world spawn) while this
        // booth encounter is still in progress.
        SuspectRunRecords.Instance?.RegisterActiveFullMutant(suspectData);

        // The full-mutant reveal has now happened (cutscene finished, or skipped for a returning
        // mutant) — every later booth appearance goes straight to the window attack.
        SuspectRunRecords.Instance?.MarkFullMutantEncounterPlayed(suspectData);

        // Preferred path — MutantSuspectBehaviour drives the window-breach sequence and
        // calls MutantEnemy.InitialiseServer() itself after a successful climb-through.
        if (_mutantSuspectBehaviour != null && _fullMutantIntruderData != null
            && _fullMutantStandPos != null)
        {
            _mutantSuspectBehaviour.BeginAtStandPos(
                _fullMutantIntruderData,
                _fullMutantStandPos,
                _fullMutantDespawnPos,
                _fullMutantClimbTargetPos,
                _fullMutantShutterController,
                _fullMutantController);
            return;
        }

        // Fallback — no MutantSuspectBehaviour or intruder data: enable MutantEnemy directly.
        if (_mutantEnemy == null)
        {
            Debug.LogWarning($"[SuspectCharacter] '{name}' has no MutantEnemy — cannot begin mutant behaviour.", this);
            return;
        }

        _mutantEnemy.InitialiseServer();
        EnableMutantEnemyClientRpc();
    }

    [ClientRpc]
    private void EnableMutantEnemyClientRpc()
    {
        // No-op now that MutantEnemy's 'enabled' flag is never toggled — its InitialiseServer()
        // call already set its internal _isActive NetworkVariable, which replicates on its own.
        // Kept as a harmless RPC stub in case future callers still expect this hook to exist.
    }

    /// <summary>
    /// Fired once when this suspect's full-mutant encounter (booth or legacy world spawn) is
    /// resolved — either a permanent kill (<see cref="MutantEnemy.DiedPermanently"/>, which
    /// requires fire since these units have fleeInsteadOfDie enabled) or a beaten-and-fled
    /// escape. Updates <see cref="SuspectRunRecords"/> so this resident's legacy-mutant
    /// eligibility stays accurate for future <see cref="MutantSpawner"/> world spawns, and clears
    /// the active-instance flag so this character becomes spawnable again. Server-only.
    /// </summary>
    private void HandleFullMutantResolved()
    {
        _fullMutantResolutionPending = false;

        if (_mutantEnemy != null)
            _mutantEnemy.OnRemovedFromPlay -= HandleFullMutantResolved;

        SuspectRunRecords runRecords = SuspectRunRecords.Instance;
        if (runRecords == null || suspectData == null) return;

        runRecords.UnregisterActiveFullMutant(suspectData);

        if (_mutantEnemy != null && _mutantEnemy.DiedPermanently)
            runRecords.ClearLegacyMutant(suspectData);
        else
            runRecords.MarkAsLegacyMutant(suspectData);
    }

    /// <summary>
    /// Spawns this suspect directly in full-mutant form as a roaming world threat, bypassing the
    /// booth cutscene and window-breach sequence entirely. Used by <see cref="MutantSpawner"/> to
    /// re-introduce a resident who previously escaped a full-mutant encounter (tracked via
    /// <see cref="SuspectRecord.isLegacyMutant"/>) as a "legacy mutant". <see cref="MutantEnemy"/>
    /// is enabled immediately with all its normal chase/attack/flee behaviour active.
    /// Must be called on the server immediately after this instance's NetworkObject is spawned.
    /// </summary>
    /// <param name="initialAggroTarget">
    /// Optional target (e.g. the player or booth) the mutant heads toward on spawn, mirroring
    /// <see cref="MutantSpawner"/>'s aggroTarget. When non-null, forces aggro so the legacy
    /// mutant is immediately hostile. When null (the normal ambient-reintroduction case), the
    /// mutant spawns with no aggro target at all and starts non-aggroed, ignoring
    /// <see cref="MutantEnemyData.aggroChance"/> entirely.
    /// </param>
    public void ActivateAsLegacyMutant(Transform initialAggroTarget)
    {
        if (!IsServer) return;

        ActivateFullMutantForm();
        _isMutant = true;
        _suspectUpdateDisabled = true;
        CloseForMutantServer();
        TransitionToMutantBehaviorClientRpc(enableMutantEnemy: false);
        SetMutantVoiceClientRpc(true);

        if (_mutantEnemy == null)
        {
            Debug.LogWarning($"[SuspectCharacter] '{name}' has no MutantEnemy — cannot activate as a legacy mutant.", this);
            return;
        }

        _mutantEnemy.OnRemovedFromPlay += HandleFullMutantResolved;
        _fullMutantResolutionPending = true;

        // Flag this character as having a live full-mutant instance so no second instance of the
        // same SuspectData can be spawned elsewhere (booth or another MutantSpawner) while this
        // one is alive.
        SuspectRunRecords.Instance?.RegisterActiveFullMutant(suspectData);

        // Awake() disables the NavMeshAgent for booth walk-ins. The booth handoffs
        // (MutantSuspectBehaviour) re-enable it before InitialiseServer(); this world-spawn path
        // must do the same, otherwise InitialiseServer() throws on agent.isStopped before
        // ChaseLoop starts and the mutant stands idle, never chasing or attacking players.
        EnableAgentForFeralMutant();

        if (initialAggroTarget != null)
        {
            _mutantEnemy.SetAggroTarget(initialAggroTarget);
            _mutantEnemy.SetForceAggro(true);
        }
        _mutantEnemy.InitialiseServer();
        EnableMutantEnemyClientRpc();
    }

    /// <summary>
    /// Server-only. Enables this character's NavMeshAgent and snaps it onto the NavMesh so
    /// <see cref="MutantEnemy.InitialiseServer"/> can drive it as a normal feral mutant.
    /// </summary>
    private void EnableAgentForFeralMutant()
    {
        if (_navAgent == null) _navAgent = GetComponent<NavMeshAgent>();
        if (_navAgent == null) return;

        if (!_navAgent.enabled)
            _navAgent.enabled = true;

        if (!_navAgent.isOnNavMesh)
        {
            var filter = new NavMeshQueryFilter { agentTypeID = _navAgent.agentTypeID, areaMask = NavMesh.AllAreas };
            if (NavMesh.SamplePosition(transform.position, out NavMeshHit hit, 3f, filter))
                _navAgent.Warp(hit.position);
            else
                Debug.LogWarning($"[SuspectCharacter] '{name}' legacy mutant spawned off the NavMesh at {transform.position}.", this);
        }
    }

    /// <summary>
    /// Disables <see cref="SuspectCharacter"/>'s own Update() on all non-server clients.
    /// When <paramref name="enableMutantEnemy"/> is true, the fallback path expects
    /// <see cref="MutantEnemy"/>'s InitialiseServer()-driven _isActive NetworkVariable to have
    /// already replicated (no explicit action needed here). The preferred path lets
    /// <see cref="MutantSuspectBehaviour"/> hand off to <see cref="MutantEnemy"/> after breakthrough.
    /// </summary>
    [ClientRpc]
    private void TransitionToMutantBehaviorClientRpc(bool enableMutantEnemy)
    {
        _suspectUpdateDisabled = true;
    }

    [ClientRpc]
    private void SetMutantVoiceClientRpc(bool isMutant = true)
    {
        // Runs on the host too, so the server keeps an authoritative copy for late-join re-sync.
        _mutantVoiceActive = isMutant;
        speaking?.SetMutantVoice(isMutant);
    }

    /// <summary>
    /// Targeted late-join catch-up for the one-shot full-mutant RPCs
    /// (<see cref="ActivateFullMutantFormClientRpc"/>, <see cref="SetMutantVoiceClientRpc"/>,
    /// <see cref="TransitionToMutantBehaviorClientRpc"/>). Only applies "on" states: a suspect never
    /// reverts from full-mutant form, and a reply sent before the server mutated must not undo
    /// anything set locally by other paths (e.g. the postman's <see cref="ShowMutatedVisualsLocal"/>).
    /// </summary>
    [ClientRpc]
    private void SyncMutantStateClientRpc(bool fullMutantForm, bool mutantVoice, bool updateDisabled,
        ClientRpcParams rpcParams = default)
    {
        if (IsServer) return;

        if (fullMutantForm && !_fullMutantFormActive)
            ApplyFullMutantFormLocal();

        if (mutantVoice && !_mutantVoiceActive)
        {
            _mutantVoiceActive = true;
            speaking?.SetMutantVoice(true);
        }

        if (updateDisabled)
            _suspectUpdateDisabled = true;
    }

    /// <summary>True once the full-mutant visual form has been applied on this peer.</summary>
    private bool _fullMutantFormActive;

    /// <summary>Last mutant-voice state set through <see cref="SetMutantVoiceClientRpc"/> on this peer.</summary>
    private bool _mutantVoiceActive;

    [Header("Cameras")]
    [Tooltip("Per-character wide-shot camera used during dialogue. When assigned, this overrides the shared " +
             "scene-level 'At Booth Cam' for this specific character. Assign a child CinemachineCamera GameObject.")]
    [SerializeField] private GameObject _suspectCam;

    [Tooltip("Per-character close face camera. Referenced by the 'SuspectFaceCam' trigger key in " +
             "ScriptedDialogueRunner. Assign a child CinemachineCamera GameObject.")]
    [SerializeField] private GameObject _suspectFaceCam;

    [Tooltip("Optional wide-shot camera used when the mutated form is active. " +
             "When assigned and the Mutated Version mesh is visible, this replaces _suspectCam. " +
             "Leave empty to keep using _suspectCam for both forms. " +
             "Assign a child CinemachineCamera inside the 'Mutated Version' container.")]
    [SerializeField] private GameObject _mutantSuspectCam;

    [Tooltip("Optional close face camera used when the mutated form is active. " +
             "When assigned and the Mutated Version mesh is visible, this replaces _suspectFaceCam " +
             "for the 'SuspectFaceCam' trigger key. Leave empty to fall back to _suspectFaceCam. " +
             "Assign a child CinemachineCamera inside the 'Mutated Version' container.")]
    [SerializeField] private GameObject _mutantFaceCam;

    /// <summary>
    /// Per-character wide-shot camera. Returns the mutant version when the mutated form is active
    /// and <see cref="_mutantSuspectCam"/> is assigned; otherwise falls back to <see cref="_suspectCam"/>.
    /// Returns null when neither cam is assigned (SuspectController uses the shared scene-level cam as fallback).
    /// </summary>
    public GameObject SuspectCam =>
        (_mutatedVersion != null && _mutatedVersion.activeSelf && _mutantSuspectCam != null)
            ? _mutantSuspectCam
            : _suspectCam;

    /// <summary>
    /// Per-character close face camera. Returns the mutant version when the mutated form is active
    /// and <see cref="_mutantFaceCam"/> is assigned; otherwise falls back to <see cref="_suspectFaceCam"/>.
    /// Use camera trigger key 'SuspectFaceCam' in a ScriptedDialogueNode to cut to this camera.
    /// </summary>
    public GameObject SuspectFaceCam =>
        (_mutatedVersion != null && _mutatedVersion.activeSelf && _mutantFaceCam != null)
            ? _mutantFaceCam
            : _suspectFaceCam;


    // Navigation

    [Header("Navigation")]
    [Tooltip("Walk speed in units per second. Used to calculate DOTween movement duration " +
             "and also applied to the NavMeshAgent when InitNavigation() is called explicitly " +
             "for special cases (e.g. MutantSuspectBehaviour retreat pathfinding).")]
    [SerializeField] private float _walkSpeed = 1.5f;

    [Tooltip("Rotation speed (degrees/second) used when the NavMeshAgent is active for special cases.")]
    [SerializeField] private float _angularSpeed = 240f;

    [Tooltip("Stopping distance applied to the NavMeshAgent when it is explicitly enabled for special cases.")]
    [SerializeField] private float _stoppingDistance = 0.1f;

    [Tooltip("Speed threshold at or above which the 'Running' animator bool is set instead of 'Walking'.")]
    [SerializeField] private float _runThreshold = 2.5f;

    private NavMeshAgent _navAgent;
    private Coroutine _navMoveCoroutine;
    private Tween _activeTween;

    /// <summary>The cached NavMeshAgent, or null if no agent is attached.</summary>
    public NavMeshAgent NavAgent => _navAgent;

    /// <summary>
    /// Configures the NavMeshAgent properties (speed, angular speed, stopping distance) without
    /// enabling it. The agent stays disabled during normal DOTween-based movement and is only
    /// enabled explicitly by systems that require pathfinding (e.g. MutantSuspectBehaviour for
    /// retreat/climb-through sequences).
    /// No-op when no NavMeshAgent component is present.
    /// </summary>
    public void InitNavigation()
    {
        if (_navAgent == null) _navAgent = GetComponent<NavMeshAgent>();
        if (_navAgent == null) return;

        _navAgent.speed = _walkSpeed;
        _navAgent.angularSpeed = _angularSpeed;
        _navAgent.stoppingDistance = _stoppingDistance;
        _navAgent.updateRotation = false;
        // Agent stays disabled — MutantSuspectBehaviour enables it directly when pathfinding is needed.
    }

    /// <summary>
    /// Moves the character to <paramref name="destination"/> by pathfinding across the NavMesh
    /// with the <see cref="NavMeshAgent"/>, then invokes <paramref name="onArrived"/>. The agent
    /// is enabled for the duration of the move (restoring its previous enabled state afterward)
    /// so callers don't need to manage it manually. Cancels any in-progress movement before
    /// starting. Falls back to a direct DOTween move only if no NavMeshAgent is present or the
    /// character can't be linked onto the NavMesh (e.g. spawned off-mesh), so Vlad and other
    /// suspects walk around geometry instead of straight through it.
    /// </summary>
    /// <param name="destination">World-space destination.</param>
    /// <param name="onArrived">Optional callback invoked on arrival.</param>
    /// <param name="speedOverride">Optional walk speed for this leg only (units/second); &lt;= 0 uses <see cref="_walkSpeed"/>.</param>
    public void NavigateTo(Vector3 destination, Action onArrived = null, float speedOverride = -1f)
    {
        if (_navMoveCoroutine != null) StopCoroutine(_navMoveCoroutine);
        _activeTween?.Kill();
        _navMoveCoroutine = StartCoroutine(NavigateToCoroutine(destination, onArrived, speedOverride > 0f ? speedOverride : _walkSpeed));
    }

    /// <summary>
    /// Moves the character to <paramref name="destination"/> in a straight line via DOTween,
    /// bypassing the NavMeshAgent entirely. Use this instead of <see cref="NavigateTo"/> when
    /// NavMesh pathfinding is undesired (e.g. suspects walking up to the booth window), since
    /// the tween gives a consistent, predictable arrival every time regardless of NavMesh state.
    /// Cancels any in-progress movement before starting.
    /// </summary>
    /// <param name="destination">World-space destination.</param>
    /// <param name="onArrived">Optional callback invoked on arrival.</param>
    public void WalkTo(Vector3 destination, Action onArrived = null)
    {
        if (_navMoveCoroutine != null) StopCoroutine(_navMoveCoroutine);
        _activeTween?.Kill();

        if (_navAgent == null) _navAgent = GetComponent<NavMeshAgent>();
        if (_navAgent != null && _navAgent.enabled)
            _navAgent.enabled = false;

        _navMoveCoroutine = StartCoroutine(WalkToCoroutine(destination, onArrived));
    }

    /// <summary>Stops the current movement (NavMeshAgent path or DOTween) immediately.</summary>
    public void StopNavigation()
    {
        if (_navMoveCoroutine != null)
        {
            StopCoroutine(_navMoveCoroutine);
            _navMoveCoroutine = null;
        }

        if (_navAgent != null && _navAgent.enabled && _navAgent.isOnNavMesh)
            _navAgent.ResetPath();

        _activeTween?.Kill();
        _activeTween = null;
    }

    private IEnumerator NavigateToCoroutine(Vector3 destination, Action onArrived, float speed)
    {
        if (_navAgent == null) _navAgent = GetComponent<NavMeshAgent>();

        if (_navAgent == null)
        {
            // No NavMeshAgent on this character at all — legacy straight-line fallback.
            yield return StartCoroutine(WalkToCoroutine(destination, onArrived, speed));
            yield break;
        }

        bool wasEnabled = _navAgent.enabled;
        if (!_navAgent.enabled)
        {
            _navAgent.enabled = true;
            // Give the agent a frame to link onto the NavMesh after being re-enabled.
            yield return null;
        }

        if (!_navAgent.isOnNavMesh)
        {
            Debug.LogWarning($"[SuspectCharacter] {name}: NavMeshAgent is not on the NavMesh at " +
                              $"{transform.position} — falling back to a direct move for this leg.");
            yield return StartCoroutine(WalkToCoroutine(destination, onArrived, speed));
            _navAgent.enabled = wasEnabled;
            yield break;
        }

        _navAgent.speed = speed;
        _navAgent.angularSpeed = _angularSpeed;
        _navAgent.stoppingDistance = _stoppingDistance;

        bool previousUpdateRotation = _navAgent.updateRotation;
        _navAgent.updateRotation = true; // Turn along the path while actively pathfinding.
        _navAgent.isStopped = false;
        _navAgent.SetDestination(destination);

        while (_navAgent.pathPending)
            yield return null;

        while (_navAgent.enabled && _navAgent.isOnNavMesh &&
               (_navAgent.remainingDistance > _navAgent.stoppingDistance || _navAgent.velocity.sqrMagnitude > 0.01f))
        {
            yield return null;
        }

        if (_navAgent.enabled && _navAgent.isOnNavMesh)
            _navAgent.ResetPath();

        _navAgent.updateRotation = previousUpdateRotation;
        _navAgent.enabled = wasEnabled;

        _navMoveCoroutine = null;
        onArrived?.Invoke();
    }

    /// <summary>
    /// Legacy direct-line movement via DOTween. Used only as a fallback when a NavMeshAgent
    /// isn't available or the character can't be linked onto the NavMesh.
    /// </summary>
    private IEnumerator WalkToCoroutine(Vector3 destination, Action onArrived, float speed = -1f)
    {
        if (speed <= 0f) speed = _walkSpeed;

        // Snap to face the destination direction before moving.
        Vector3 dir = destination - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.LookRotation(dir.normalized);

        // Calculate flat-plane distance so vertical offsets don't inflate the duration.
        Vector3 flatStart = new Vector3(transform.position.x, 0f, transform.position.z);
        Vector3 flatEnd   = new Vector3(destination.x,        0f, destination.z);
        float distance    = Vector3.Distance(flatStart, flatEnd);
        float duration    = distance / Mathf.Max(0.01f, speed);

        bool done = false;
        _activeTween = transform
            .DOMove(destination, duration)
            .SetEase(Ease.Linear)
            .OnComplete(() => done = true);

        yield return new WaitUntil(() => done);

        _activeTween = null;
        _navMoveCoroutine = null;
        onArrived?.Invoke();
    }

    /// <summary>All currently active SuspectCharacter instances. Updated automatically via OnEnable/OnDisable.</summary>
    public static readonly List<SuspectCharacter> ActiveInstances = new List<SuspectCharacter>();

    private void OnEnable()  => ActiveInstances.Add(this);
    private void OnDisable() => ActiveInstances.Remove(this);


    // Networked Animation Helpers

    /// <summary>
    /// Sets the locomotion animation state and replicates to all clients.
    /// Compares <see cref="_walkSpeed"/> against <see cref="_runThreshold"/>:
    /// if moving and speed is at or above the threshold the 'Running' bool is set; otherwise 'Walking'.
    /// Both bools are cleared when <paramref name="moving"/> is false. <paramref name="forceRun"/>
    /// plays 'Running' regardless of speed (e.g. a leg driven by a NavigateTo speedOverride).
    /// <paramref name="humanRun"/> drives the non-mutant 'RunningHuman' bool instead of
    /// 'Running' (whose state plays the full-mutant zombie run).
    /// </summary>
    public void SetLocomotionState(bool moving, bool forceRun = false, bool humanRun = false)
    {
        bool shouldRun = moving && (forceRun || _walkSpeed >= _runThreshold);
        bool useHumanRun = shouldRun && humanRun;
        SetAnimatorBool("Walking", moving && !shouldRun);
        SetAnimatorBool("Running", shouldRun && !useHumanRun);

        // Only touch RunningHuman once it has been used, so characters on controllers without
        // that parameter never get "Parameter does not exist" warnings.
        if (useHumanRun || _humanRunActive)
        {
            SetAnimatorBool("RunningHuman", useHumanRun);
            _humanRunActive = useHumanRun;
        }
    }

    private bool _humanRunActive;

    /// <summary>
    /// Sets the movement speed and immediately re-evaluates the locomotion animation state.
    /// Also updates the NavMeshAgent speed if the agent is present, for special-case pathfinding.
    /// </summary>
    public void SetMovementSpeed(float speed)
    {
        _walkSpeed = speed;
        if (_navAgent != null) _navAgent.speed = speed;
        // Re-evaluate animation state only if a movement is currently in progress.
        bool isMoving = _activeTween != null && _activeTween.IsActive() && _activeTween.IsPlaying();
        if (isMoving) SetLocomotionState(true);
    }

    /// <summary>
    /// Sets an animator bool parameter on the server and replicates it to all clients.
    /// Use this instead of <c>animator.SetBool()</c> directly for any server-driven
    /// animation state that must be visible to all players. Must be called on the server.
    /// </summary>
    public void SetAnimatorBool(string paramName, bool value)
    {
        animator.SetBool(paramName, value);
        SyncAnimatorBoolClientRpc(paramName, value);
    }

    /// <summary>
    /// Fires an animator trigger on the server and replicates it to all clients.
    /// Use this instead of <c>animator.SetTrigger()</c> for server-driven one-shot
    /// animation events. Must be called on the server.
    /// </summary>
    public void FireAnimatorTrigger(string triggerName)
    {
        animator.SetTrigger(triggerName);
        SyncAnimatorTriggerClientRpc(triggerName);
    }

    [ClientRpc]
    private void SyncAnimatorBoolClientRpc(string paramName, bool value)
    {
        if (IsServer) return;
        animator.SetBool(paramName, value);
    }

    [ClientRpc]
    private void SyncAnimatorTriggerClientRpc(string triggerName)
    {
        if (IsServer) return;
        animator.SetTrigger(triggerName);
    }

    private bool _facingPlayer;

    /// <summary>
    /// Gates Update() once this suspect hands off control to MutantEnemy. Previously this was
    /// done by setting this NetworkBehaviour's own Unity 'enabled' flag to false — but doing so
    /// at runtime made this component's inclusion in Netcode's scene-object synchronization
    /// stream diverge between the server (component disabled) and any client that joins later
    /// (freshly-loaded, still enabled), corrupting that client's sync buffer and crashing it.
    /// This flag is purely local/cosmetic (it only suppresses a look-at-player rotation in
    /// Update()), so it never needs to be perfectly synced to late joiners the way the actual
    /// networked mutant-transition state does.
    /// </summary>
    private bool _suspectUpdateDisabled;

    [Header("Combat")]
    [Tooltip("When enabled, this suspect takes no damage from players: no gore, no flee, no death — " +
             "it only plays a harmless flinch when struck or shot. Use for background NPCs (e.g. guard " +
             "soldiers, non-interactive story characters) that should never be hurt by player weapons.")]
    [SerializeField] private bool isImmuneToDamage;

    [Tooltip("Maximum health points. Reaching zero triggers the death animation.")]
    [SerializeField] private float maxHealth = 100f;

    [Tooltip("Particle prefab spawned at the world-space hit point on all clients when the suspect is struck.")]
    [SerializeField] private GameObject hitParticlePrefab;

    [Tooltip("Animator trigger name to play on hit. Must exist in the suspect's Animator Controller.")]
    [SerializeField] private string hitAnimTrigger = "Hit";

    [Header("Wounded Flee (pre-mutation)")]
    [Tooltip("Damage a non-mutant suspect can absorb at the window before fleeing instead of dying. " +
             "Intentionally high (default 150, ~6 melee hits at 25 dmg/hit) so this only fires from " +
             "sustained, clearly intentional attacks — not an accidental stray hit.")]
    [SerializeField] private float woundedFleeHealth = 150f;

    [Tooltip("Animator trigger name to play when a non-mutant suspect flees after being beaten past " +
             "woundedFleeHealth. Must exist in the suspect's Animator Controller.")]
    [SerializeField] private string fleeAnimTrigger = "Flee";

    private float _health;
    private float _woundedHealth;
    private bool _isDead;
    private bool _isMutant;
    private bool _hasFled;

    /// <summary>
    /// Server-only. True between this suspect turning into a full mutant (booth encounter or legacy
    /// world spawn) and that encounter being resolved via <see cref="HandleFullMutantResolved"/>.
    /// </summary>
    private bool _fullMutantResolutionPending;

    /// <summary>
    /// Server-only. True while this suspect is a full mutant whose encounter has not been resolved
    /// yet, i.e. a live mutant threat rather than an ordinary suspect. Read by
    /// <see cref="MutantEnemy.DespawnAllForDayTransitionServer"/>.
    /// </summary>
    public bool IsFullMutantInPlay => _isMutant && _fullMutantResolutionPending;

    [SerializeField, LocalizeField] private string[] fullMutantEscapeLines =
    {
        "I remember your face!",
        "Don't follow me!",
        "I'll find another way in!",
        "You can't stay in there forever!"
    };

    internal bool TrySayFullMutantEscapeLine()
    {
        if (!IsServer || !_fullMutantFormActive || speaking == null || !speaking.IsSpawned ||
            DialogueManager.Instance == null || DialogueManager.Instance.IsSpeaking ||
            ScriptedDialogueRunner.IsMegaphoneBarkActive || fullMutantEscapeLines == null ||
            fullMutantEscapeLines.Length == 0) return false;

        speaking.Say(fullMutantEscapeLines[UnityEngine.Random.Range(0, fullMutantEscapeLines.Length)]);
        return true;
    }

    /// <summary>
    /// Server-only. Resolves a still-pending full-mutant encounter as an escape (the resident is
    /// marked as a legacy mutant and its active-instance flag is cleared) without going through
    /// <see cref="MutantEnemy.OnRemovedFromPlay"/>. Used when the mutant is despawned between days.
    /// No-op if the encounter has already been resolved.
    /// </summary>
    public void ResolveFullMutantAsEscapedServer()
    {
        if (!IsServer || !_fullMutantResolutionPending) return;
        HandleFullMutantResolved();
    }

    /// <summary>
    /// A full mutant that gives up at the booth window retreats and is despawned directly by
    /// <see cref="SuspectController.OnMutantIntruderComplete"/> without
    /// <see cref="MutantEnemy.OnRemovedFromPlay"/> ever firing. Resolve it as an escape here so the
    /// active-instance flag is cleared and the resident joins the legacy pool — otherwise the stale
    /// flag stops the next shift from flagging their slot as a full mutant and they come back as an
    /// ordinary suspect who hands over paperwork.
    /// </summary>
    public override void OnNetworkDespawn()
    {
        if (IsServer && _fullMutantResolutionPending)
            HandleFullMutantResolved();

        _generation.OnValueChanged -= ApplyReplacementFace;
        if (_replacementFace) Destroy(_replacementFace);
        _replacementFace = null;
        _departureEnd.OnValueChanged -= ApplyDeparture;
        _escort.OnValueChanged -= EscortChanged;
        StopEscortVisuals();
        _wardAdmissionDay.OnValueChanged -= WardAdmissionChanged;
        base.OnNetworkDespawn();
    }

    /// <summary>
    /// True only while this suspect is the current one standing at the booth window
    /// (set by <see cref="SuspectController"/> once its arrival sequence completes).
    /// Server-authoritative and intentionally not networked — combat is only ever
    /// resolved server-side (see <see cref="TakeDamage"/> and <see cref="GetShotServerRpc"/>),
    /// so clients never need to read it. Suspects that are merely standing/walking around the
    /// scene (e.g. a scripted intro NPC before it reaches the window) are not shootable.
    /// </summary>
    private bool _isAtBooth;

    /// <summary>True once this suspect has died, regardless of visual state.</summary>
    public bool IsDead => _isDead;

    /// <summary>True once this suspect has fled the booth after being wounded past woundedFleeHealth.</summary>
    public bool HasFled => _hasFled;

    /// <summary>True while this suspect is standing at the booth window and can be shot or wounded.</summary>
    public bool IsAtBooth => _isAtBooth;

    /// <summary>
    /// Server-only. Marks whether this suspect is currently standing at the booth window.
    /// Called by <see cref="SuspectController"/> when the suspect arrives (true) and when it
    /// stops being the current suspect — despawned, replaced, or otherwise removed (false).
    /// </summary>
    public void SetIsAtBooth(bool isAtBooth)
    {
        if (!IsServer) return;
        _isAtBooth = isAtBooth;
    }

    /// <summary>Fired on the server whenever this suspect takes damage (before death check).</summary>
    public event Action OnHit;


    // Junk pickup (dead-body interaction)

    /// <summary>
    /// Optional JunkItem component on this GameObject. When present and the suspect
    /// is killed, this is activated so the body can be collected as trash. Keep it
    /// disabled by default in the Inspector - EnableJunkPickup() activates it on all clients.
    /// </summary>
    private JunkItem _junkItem;

    /// <summary>The optional JunkItem on this GameObject, if any — see <see cref="_junkItem"/>.</summary>
    public JunkItem JunkItem => _junkItem;

    /// <summary>Raised on the server when the suspect is killed by a player melee hit.</summary>
    public static event Action<SuspectCharacter> OnSuspectKilledByPlayer;

    /// <summary>
    /// Raised on the server when a non-mutant suspect flees the booth after absorbing damage past
    /// woundedFleeHealth without ever being stamped. They survive the encounter, but
    /// <see cref="FleeFromWounds"/> forces their persistent infection score to the fully-mutated
    /// threshold, guaranteeing their next appearance in the shift pool spawns as a full mutant.
    /// </summary>
    public static event Action<SuspectCharacter> OnSuspectFledFromWounds;

    [Header("Anomalies")] [SerializeField] private AnomalyController anomalyController;
    public AnomalyController AnomalyController => anomalyController;

    [Header("Drunk Behaviour")] [SerializeField] private DrunkBehaviour drunkBehaviour;

    /// <summary>Returns true if this suspect has at least one active anomaly.</summary>
    public bool IsInfected => anomalyController != null && anomalyController.activeAnomalies.Count > 0;

    //Responses
    public int ChosenEntryReasonIndex = -1;
    public int ChosenSymptomResponseIndex = -1;
    public int ChosenWhoDoYouLiveWithIndex = -1;

    public int radiationAmount = 10;
    public int heartRateBpm = 72;
    private Vector2 radiationNormal = new Vector2(0, 30);
    private Vector2 radiationSuspicious = new Vector2(31, 70);
    private Vector2 radiationInfected = new Vector2(71, 100);

    /// <summary>The SpeakingInteraction component that handles networked speech and dialogue choices.</summary>
    public SpeakingInteraction Speaking => speaking;


    protected override void Awake()
    {
        GoodCopBadCop.Effects.ActorRimRenderer.Register(this);
        base.Awake();
        DisableRootMotionOnAllAnimators();
        handSpawnPos = animator.GetBoneTransform(HumanBodyBones.RightHand);
        suspectRecordViewer = GetComponent<SuspectRecordViewer>();

        if (folderGivingAnimationDatas != null && folderGivingAnimationDatas.Length > 0)
        {
            _folderGivingAnimationData = folderGivingAnimationDatas[0];
        }

        if (suspectData != null)
            interactText = $"{suspectData.FirstName}";

        _health = maxHealth;
        _woundedHealth = woundedFleeHealth;

        _junkItem = GetComponent<JunkItem>();

        // Cache MutantEnemy — it lives on the same GameObject (same prefab root).
        // The Inspector field is preferred; fall back to GetComponent so the prefab
        // works even if it was not wired up manually.
        if (_mutantEnemy == null)
            _mutantEnemy = GetComponent<MutantEnemy>();

        if (_mutantSuspectBehaviour == null)
            _mutantSuspectBehaviour = GetComponent<MutantSuspectBehaviour>();

        // MutantEnemy must stay fully dormant until BeginMutantBehavior() fires after the booth
        // cutscene. DisableAutoInit() prevents InitialiseServer() from firing automatically on
        // spawn — MutantEnemy's own internal _isActive flag (a NetworkVariable, defaulting to
        // false) tracks dormancy from here on, not this component's Unity 'enabled' flag, which
        // MutantEnemy now keeps permanently true from its own Awake(). Toggling 'enabled' at
        // runtime made a live mutant's component-inclusion state diverge from a late-joining
        // client's freshly-loaded default state, corrupting that client's scene synchronization
        // buffer and crashing it outright — see MutantEnemy._isActive for the full explanation.
        if (_mutantEnemy != null)
        {
            _mutantEnemy.DisableAutoInit();
        }

        // Cache and disable NavMeshAgent by default; server enables it via InitNavigation().
        _navAgent = GetComponent<NavMeshAgent>();
        if (_navAgent != null)
            _navAgent.enabled = false;

        _bodyCollider = GetComponent<CapsuleCollider>();

        // Scene-placed characters that must stay active for NGO registration (e.g. the Soldier)
        // hide their renderers/collider until RevealVisuals() is called. This runs identically on
        // every client since it only reads local scene state, so no networking is required here.
        if (_hiddenUntilRevealed)
            SetVisualsHidden(true);

        // Zero out procedural leg IK from the moment this suspect exists. The walk-in (and, for
        // full mutants, the later window climb-through) is driven by transform.DOMove tweens, not
        // real grounded locomotion — LegsAnimator's foot-planting logic fights that tweened motion
        // and produces broken-looking walk/climb poses. Leg IK stays disabled for the rest of a
        // normal suspect's time at the booth window — it is only ever blended back in for a full
        // mutant's window climb-through, once that climb-through completes (see
        // MutantSuspectBehaviour.ClimbThroughSequence). Setting the Blend field (rather than
        // toggling 'enabled') is deliberate: LegsAnimator only calls its own Initialize() from
        // Start()/OnEnable(), and disabling the component before its first Start() ever runs
        // would permanently skip that initialization — Blend has no such lifecycle pitfall. This
        // runs identically and locally on every peer, so no RPC is needed.
        foreach (var legs in GetComponentsInChildren<LegsAnimator>(true))
        {
            legs.LegsAnimatorBlend = 0f;
            // Some variants inherit an empty rig. Bind each version to its own skeleton
            // before LegsAnimator.Start, including mutants that are activated later.
            if (legs.Hips && legs.Legs.Count > 0 && !legs.CheckIfSomeOfTheLegsHasNullBone()) continue;
            var rig = legs.GetComponentInChildren<Animator>(true);
            if (rig && rig.isHuman)
            {
                legs.Mecanim = rig;
                if (!legs.Hips) legs.Hips = rig.GetBoneTransform(HumanBodyBones.Hips);
                legs.Finder_AutoFindLegsIfHuman(rig);
            }
            if (!legs.Hips || legs.Legs.Count == 0 || legs.CheckIfSomeOfTheLegsHasNullBone())
                legs.enabled = false;
        }

        // Booth suspects with authored SuspectData.questionResponses get a SuspectWorldDialogue
        // created automatically, sourced from that data, so direct interaction opens the same
        // voting/timer/subtitle-driven question conversation used for scene-placed NPCs (see
        // Interact() below and SuspectWorldDialogue.ResolveOptionsForConversation). The
        // inspector-assignable worldDialogue field takes priority and is left untouched — it's
        // reserved for suspects talked to directly with hand-authored per-day dialogue (e.g. the
        // Day 1 Soldier).
        if (worldDialogue == null && suspectData != null &&
            suspectData.questionResponses != null && suspectData.questionResponses.Length > 0)
        {
            worldDialogue = gameObject.AddComponent<SuspectWorldDialogue>();
            worldDialogue.Configure(speaking, animator, null, startSittingNow: false, lookAnimatorRef: lookAnimator, suspectDataRef: suspectData);
        }
    }

    /// <summary>
    /// Sets <see cref="LegsAnimator.LegsAnimatorBlend"/> to <paramref name="blend"/> on every
    /// LegsAnimator found on this suspect (and its children). Used instead of toggling the
    /// component's 'enabled' flag so LegsAnimator's own Start()/Initialize() lifecycle is never
    /// disrupted — see the call site in Awake() for the full explanation.
    /// </summary>
    private void SetLegsAnimatorsBlend(float blend)
    {
        foreach (LegsAnimator legsAnimator in GetComponentsInChildren<LegsAnimator>(true))
        {
            legsAnimator.LegsAnimatorBlend = blend;
        }
    }

    /// <summary>
    /// Restores full procedural leg IK on all clients. Not called for a normal suspect's booth
    /// arrival (their leg IK stays disabled for the whole encounter — see the note in Awake()).
    /// Available for scripted/special cases that explicitly need leg IK back (mutants restore it
    /// themselves after their window climb-through instead — see <see cref="MutantSuspectBehaviour"/>).
    /// Must be called on the server.
    /// </summary>
    public void RestoreLegsAnimators()
    {
        SetLegsAnimatorsBlend(1f);
        RestoreLegsAnimatorsClientRpc();
    }

    [ClientRpc]
    private void RestoreLegsAnimatorsClientRpc()
    {
        if (IsServer) return;
        SetLegsAnimatorsBlend(1f);
    }

    /// <summary>Signals an explicitly scripted scare.</summary>
    public static event Action<SuspectCharacter, int> OnSuspectPresentingUncanny;

    /// <summary>
    /// Drives <see cref="GlitchController"/>'s screen glitch/film-grain effect. Use this for
    /// scripted encounters that need that same glitch beat without touching InfectionScore or
    /// spawning an actual mutant form (e.g. Ocho's booth jumpscare in <c>OchoBoothEncounter</c>).
    /// The effect clears on <see cref="ClearUncannyGlitchPresence"/> or the next time
    /// <see cref="SuspectController.OnCurrentSuspectDespawned"/> fires, whichever comes first.
    /// Server-only, matching every other call site of this event.
    /// </summary>
    public void TriggerUncannyGlitchPresence()
    {
        if (!IsServer) return;
        TriggerUncannyGlitchPresenceLocal();
    }

    /// <summary>
    /// Peer-local variant of <see cref="TriggerUncannyGlitchPresence"/> with no server gate.
    /// <see cref="GlitchController"/> is a purely local visual, so scripted encounters whose
    /// trigger already runs on every peer (e.g. Ocho's paperwork beat, raised via a ClientRpc)
    /// call this so non-host clients get the glitch too. Pair with
    /// <see cref="ClearUncannyGlitchPresenceLocal"/> on every peer — the server-only
    /// <see cref="SuspectController.OnCurrentSuspectDespawned"/> never reaches clients.
    /// </summary>
    public void TriggerUncannyGlitchPresenceLocal()
    {
        OnSuspectPresentingUncanny?.Invoke(this, 100);
    }

    /// <summary>Fired on the server when a suspect's scripted uncanny presence should end before it despawns.</summary>
    public static event Action<SuspectCharacter> OnSuspectUncannyPresenceCleared;

    /// <summary>
    /// Counterpart to <see cref="TriggerUncannyGlitchPresence"/> for scripted encounters where the
    /// suspect "leaves" (vanishes) well before it actually despawns — e.g. Ocho stays alive but
    /// invisible through the power-outage beat. Ends the glitch immediately instead of waiting for
    /// <see cref="SuspectController.OnCurrentSuspectDespawned"/>. Server-only.
    /// </summary>
    public void ClearUncannyGlitchPresence()
    {
        if (!IsServer) return;
        ClearUncannyGlitchPresenceLocal();
    }

    /// <summary>Peer-local variant of <see cref="ClearUncannyGlitchPresence"/> with no server gate.</summary>
    public void ClearUncannyGlitchPresenceLocal()
    {
        OnSuspectUncannyPresenceCleared?.Invoke(this);
    }

    /// <summary>
    /// Primary initialization path for regular suspects.
    /// Reads the persistent infection score and activates the proportional anomaly set.
    /// <paramref name="forcedInfectionScore"/> (server, ≥ 0) overwrites the persistent score first
    /// and spends the anomaly budget exactly — used for guaranteed kill-verdict suspects
    /// (<see cref="DayBase.GuaranteedKillVerdictSuspects"/>). The new score persists, so a
    /// kill-band suspect who is passed turns overnight like any naturally scored one.
    /// </summary>
    public void InitializeByInfectionStage(int forcedInfectionScore = -1)
    {
        SuspectRecord record = SuspectRunRecords.Instance.GetRecord(suspectData);

        if (record == null)
        {
            Debug.LogWarning($"[SuspectCharacter] No record found for '{suspectData.name}' - falling back to clean initialization.");
            InitializeClean();
            return;
        }

        // Mark shown BEFORE rolling anomalies so the never-seen tiered starting score
        // (applied on first appearance) actually drives this spawn's anomaly budget.
        MarkSuspectShown(record);

        bool forced = forcedInfectionScore >= 0 && !record.IsFullyMutated;
        if (forced)
        {
            Debug.Log($"[SuspectCharacter] '{suspectData.name}' is a guaranteed kill-verdict suspect — infection {record.infectionScore} -> {forcedInfectionScore}.");
            record.infectionScore = forcedInfectionScore;
            if (SaveDataManager.Instance != null)
                SuspectRunRecords.Instance.SaveRecords();
        }

        anomalyController.InitializeByInfectionScore(record.infectionScore, spendExactBudget: forced);
        suspectRecordViewer.SetRecord(record);

        ChosenEntryReasonIndex = UnityEngine.Random.Range(0, 2);
        ChosenSymptomResponseIndex = UnityEngine.Random.Range(0, 2);
        ChosenWhoDoYouLiveWithIndex = UnityEngine.Random.Range(0, 2);

        SyncAnomalySnapshot();

        drunkBehaviour?.TryActivate();

        if (record.IsFullyMutated)
        {
            ActivateFullMutantForm();
            SetMutantVoiceClientRpc(true);
        }
        else
        {
            if (_baseVersion != null) _baseVersion.SetActive(true);
            if (_mutatedVersion != null) _mutatedVersion.SetActive(false);
            SetMutantVoiceClientRpc(false);
        }
    }

    /// <summary>
    /// Initializes the suspect using the legacy random anomaly pool. Prefer <see cref="InitializeByInfectionStage"/> for campaign spawns.
    /// </summary>
    public void Initialize()
    {
        anomalyController.Initialize();
        SuspectRecord record = SuspectRunRecords.Instance.GetRecord(suspectData);
        if (record != null)
        {
            MarkSuspectShown(record);
            suspectRecordViewer.SetRecord(record);
        }
        else
        {
            Debug.Log("No record found for " + suspectData.name);
        }
        ChosenEntryReasonIndex = UnityEngine.Random.Range(0, 2);
        ChosenSymptomResponseIndex = UnityEngine.Random.Range(0, 2);
        ChosenWhoDoYouLiveWithIndex = UnityEngine.Random.Range(0, 2);

        SyncAnomalySnapshot();

        drunkBehaviour?.TryActivate();
    }

    /// <summary>
    /// Initializes this suspect with documentation-only anomalies.
    /// All other anomaly categories are disabled. Used for scripted tutorial suspects
    /// (e.g. the Day 1 quarantine tutorial suspect) that must exhibit paperwork discrepancies and nothing else.
    /// Syncs disabled anomaly states to all clients.
    /// </summary>
    public void InitializeWithDocumentationAnomalies(int count)
    {
        anomalyController.InitializeWithDocumentationAnomalies(count);

        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        if (record != null)
        {
            MarkSuspectShown(record);
            suspectRecordViewer.SetRecord(record);
        }

        SyncAnomalySnapshot();

    }

    /// <summary>
    /// Initializes this suspect with anomalies drawn only from the documentation and mutation
    /// (physical) pools. All other anomaly categories are disabled. Used for scripted tutorial
    /// suspects (e.g. the Day 2 kill tutorial suspect) that must exhibit exactly a specific number
    /// of paperwork and physical symptoms, and nothing from any other category.
    /// Syncs disabled anomaly states to all clients.
    /// </summary>
    public void InitializeWithDocumentationAndPhysicalAnomalies(int count)
    {
        anomalyController.InitializeWithDocumentationAndPhysicalAnomalies(count);

        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        if (record != null)
        {
            MarkSuspectShown(record);
            suspectRecordViewer.SetRecord(record);
        }

        SyncAnomalySnapshot();
    }

    /// <summary>
    /// Initializes this suspect with exactly the anomaly types named in <paramref name="typeNames"/>,
    /// bypassing <see cref="AnomalyUnlockManager"/> entirely. Every other anomaly is disabled.
    /// Used for scripted "too far gone" tutorial suspects that must exhibit anomalies not yet
    /// unlocked for normal gameplay. Syncs the forced anomaly state to all clients.
    /// </summary>
    public void InitializeWithForcedAnomalyTypes(IEnumerable<string> typeNames)
    {
        anomalyController.InitializeWithForcedAnomalyTypes(typeNames);

        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        if (record != null)
        {
            MarkSuspectShown(record);
            suspectRecordViewer.SetRecord(record);
        }

        ChosenEntryReasonIndex = UnityEngine.Random.Range(0, 2);
        ChosenSymptomResponseIndex = UnityEngine.Random.Range(0, 2);
        ChosenWhoDoYouLiveWithIndex = UnityEngine.Random.Range(0, 2);

        SyncAnomalySnapshot();

        drunkBehaviour?.TryActivate();
    }

    /// <summary>
    /// Initializes this suspect with exactly <paramref name="count"/> anomalies chosen from the
    /// currently unlocked pool. The clean-chance roll is bypassed. Used for tutorial suspects
    /// that must always exhibit a specific number of anomalies.
    /// </summary>
    /// <param name="count">Exact number of anomalies to force.</param>
    public void InitializeWithExactAnomalyCount(int count)
    {
        anomalyController.InitializeWithExactAnomalyCount(count);

        SuspectRecord record = SuspectRunRecords.Instance.GetRecord(suspectData);
        if (record != null)
        {
            MarkSuspectShown(record);
            suspectRecordViewer.SetRecord(record);
        }
        else
            Debug.Log("No record found for " + suspectData.name);

        ChosenEntryReasonIndex = UnityEngine.Random.Range(0, 2);
        ChosenSymptomResponseIndex = UnityEngine.Random.Range(0, 2);
        ChosenWhoDoYouLiveWithIndex = UnityEngine.Random.Range(0, 2);

        SyncAnomalySnapshot();

        drunkBehaviour?.TryActivate();
    }

    /// <summary>
    /// Initializes this suspect as a doppelganger using the provided configuration.
    /// Anomaly activation follows the same score-based rules as a normal suspect —
    /// the doppelganger's accrued infection score drives which anomalies are shown.
    /// Replicates visual modifiers (skin desaturation, idle suppression) to clients.
    /// </summary>
    /// <param name="data">The DoppelgangerData driving visual overrides.</param>
    public void InitializeAsDoppelganger(DoppelgangerData data)
    {
        SuspectRecord record = SuspectRunRecords.Instance.GetRecord(suspectData);

        if (record != null)
            MarkSuspectShown(record);

        int score = record?.infectionScore ?? 0;
        anomalyController.InitializeByInfectionScore(score);
        if (record != null)
        {
            suspectRecordViewer.SetRecord(record);
        }
        else
            Debug.Log($"[SuspectCharacter] No record found for doppelganger target '{suspectData.name}'.");

        ChosenEntryReasonIndex = UnityEngine.Random.Range(0, 2);
        ChosenSymptomResponseIndex = UnityEngine.Random.Range(0, 2);
        ChosenWhoDoYouLiveWithIndex = UnityEngine.Random.Range(0, 2);

        SyncAnomalySnapshot();

        drunkBehaviour?.TryActivate();

        Debug.Log($"[SuspectCharacter] '{suspectData.name}' initialized as doppelganger " +
                  $"(overlapping: {data.overlappingAnomalyCount}, desaturation: {data.skinDesaturationAmount:F2}, " +
                  $"removeIdle: {data.removeIdleMicroMovements}).");
    }

    // Outdoor residents share the inspection budget and replication without consuming a booth visit.
    public void SetFieldInfection(int score, int seed)
    {
        if (!IsServer) return;
        InfectionScore = score;
        var previous = UnityEngine.Random.state;
        try
        {
            UnityEngine.Random.InitState(seed);
            anomalyController.InitializeByInfectionScore(score, fieldVisit: true);
        }
        finally { UnityEngine.Random.state = previous; }
        SyncAnomalySnapshot();
    }

    // A service is not an inspection. Don't consume a resident's visit, roll
    // responses or activate drunk behaviour just because they're in the pews.
    public void InitializeForChurchService()
    {
        if (!IsServer) return;
        SetInteractionLockedServer(true);
        anomalyController.InitializeClean();
        SyncAnomalySnapshot();
    }

    /// <summary>
    /// Initializes the suspect with no anomalies. Used for tutorial suspects that must
    /// be clean regardless of the anomaly distribution settings.
    /// </summary>
    public void InitializeClean()
    {
        anomalyController.InitializeClean();
        SuspectRecord record = SuspectRunRecords.Instance.GetRecord(suspectData);
        if (record != null)
        {
            MarkSuspectShown(record);
            suspectRecordViewer.SetRecord(record);
        }
        else
            Debug.Log("No record found for " + suspectData.name);

        ChosenEntryReasonIndex = UnityEngine.Random.Range(0, 2);
        ChosenSymptomResponseIndex = UnityEngine.Random.Range(0, 2);
        ChosenWhoDoYouLiveWithIndex = UnityEngine.Random.Range(0, 2);
        SyncAnomalySnapshot();

        drunkBehaviour?.TryActivate();
    }

    public void InitializeAsReplacement()
    {
        // Scripted visitors such as Vlad have no persistent resident record.
        // Replicate their replacement identity without adding them to the random pool.
        if (SuspectRunRecords.Instance.GetRecord(suspectData) == null)
        {
            _generation.Value = 1;
            InitializeClean();
        }
        else
            InitializeByInfectionStage();
    }

    private void ApplyReplacementFace(int previous, int generation)
    {
        if (generation <= 0 || !suspectData || _replacementFace) return;
        // Vlad has his art beside Base Version. Keep the search scoped for other residents.
        var model = _baseVersion && suspectData.name != "Vlad" ? _baseVersion : gameObject;
        _replacementFace = ReplacementFace.Apply(suspectData.name, model, generation);
    }

    private void MarkSuspectShown(SuspectRecord record)
    {
        if (record == null)
            return;

        int currentDay = ShiftManager.Instance != null
            ? ShiftManager.Instance.CurrentDay
            : CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : -1;

        if (currentDay > 0 && record.lastDayShown == currentDay)
            return;

        bool isFirstAppearance = record.daysShown == 0;

        record.daysShown++;
        if (currentDay > 0)
            record.lastDayShown = currentDay;

        // First time this suspect is ever shown: if the campaign has already advanced past day 1,
        // bump their starting mutation score up to reflect the "unseen backlog" of days that passed
        // while the player wasn't looking — without making them as advanced as a suspect who was
        // actually seen and progressed day over day (that path never hits this branch again since
        // isFirstAppearance is only true once).
        if (!IsReplacement && isFirstAppearance && currentDay > 0 && AnomalyManager.Instance != null && !record.IsFullyMutated)
        {
            int tieredStartingScore = AnomalyManager.Instance.GetNeverSeenStartingScore(currentDay);
            if (tieredStartingScore > record.infectionScore)
            {
                Debug.Log($"[SuspectCharacter] '{record.SuspectData?.name}' first seen on day {currentDay} — " +
                          $"tiered starting score {record.infectionScore} -> {tieredStartingScore}.");
                record.infectionScore = tieredStartingScore;
            }
        }

        if (SuspectRunRecords.Instance != null && SaveDataManager.Instance != null)
            SuspectRunRecords.Instance.SaveRecords();
    }

    /// <summary>
    /// Server-only. True once this suspect's anomalies have been selected and broadcast at least
    /// once. Late-join snapshot requests are ignored before this so a client never applies an
    /// uninitialized (empty) state ahead of the real one.
    /// </summary>
    private bool _anomalySnapshotInitialized;

    /// <summary>
    /// Anomaly selection reaches clients only through the one-shot <see cref="SyncAnomalySnapshotClientRpc"/>
    /// broadcast at initialization. A client that (re)connects after that sees a freshly spawned
    /// copy of this suspect with no visual symptoms, so it asks the server for the current snapshot.
    /// </summary>
    // Zero while at the checkpoint, negative on departure, then a shared fade deadline.
    private readonly NetworkVariable<double> _departureEnd = new();
    public const float DepartureFadeSeconds = 2f;

    public void BeginDeparture() => _departureEnd.Value = -1;

    public void FadeDeparture()
    {
        _departureEnd.Value = NetworkManager.ServerTime.Time + DepartureFadeSeconds;
    }

    private void ApplyDeparture(double previous, double end)
    {
        if (end == 0) return;
        if (lookAnimator) lookAnimator.SetLookTarget(null);
        if (end < 0) return;
        float left = Mathf.Max(0, (float)(end - NetworkManager.ServerTime.Time));
        var fade = GetComponent<GoodCopBadCop.Visuals.CharacterDitherFade>();
        if (!fade) fade = gameObject.AddComponent<GoodCopBadCop.Visuals.CharacterDitherFade>();
        fade.IncludeOpaqueAccessories();
        fade.SetFade(Mathf.Clamp01(left / DepartureFadeSeconds));
        fade.FadeTo(0, left);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _departureEnd.OnValueChanged += ApplyDeparture;
        ApplyDeparture(0, _departureEnd.Value);
        _wardAdmissionDay.OnValueChanged += WardAdmissionChanged;
        WardAdmissionChanged(-1, _wardAdmissionDay.Value);
        _escort.OnValueChanged += EscortChanged;
        EscortChanged(default, _escort.Value);

        // Identity follows the resident through scripted visits and late joins too.
        if (IsServer)
        {
            var record = SuspectRunRecords.Instance?.GetRecord(suspectData);
            _generation.Value = record != null && record.isReplacement ? Mathf.Max(1, record.replacementGeneration) : 0;
        }
        _generation.OnValueChanged += ApplyReplacementFace;
        ApplyReplacementFace(0, _generation.Value);

        if (!IsServer)
            RequestAnomalySnapshotServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestAnomalySnapshotServerRpc(RpcParams rpcParams = default)
    {
        ClientRpcParams target = new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { rpcParams.Receive.SenderClientId } }
        };

        // Legacy world mutants (ActivateAsLegacyMutant) never run an Initialize* method, so the
        // anomaly gate below must not block the mutant-state catch-up.
        if (_anomalySnapshotInitialized)
            SyncAnomalySnapshot(target);

        // Sent after the anomaly snapshot so the mutated form (which hides symptoms) wins.
        if (_fullMutantFormActive || _mutantVoiceActive || _suspectUpdateDisabled)
            SyncMutantStateClientRpc(_fullMutantFormActive, _mutantVoiceActive, _suspectUpdateDisabled, target);
    }

    private void SyncAnomalySnapshot(ClientRpcParams rpcParams = default)
    {
        if (anomalyController == null)
            return;

        _anomalySnapshotInitialized = true;

        anomalyController.BuildSnapshot(
            out int[] activeAnomalyIds,
            out int[] disabledAnomalyIds,
            out int[] tentacleAnomalyIds,
            out int[] tentacleCounts,
            out int[] tentacleFlatIndices,
            out int[] tumorAnomalyIds,
            out int[] tumorCounts,
            out int[] tumorFlatIndices,
            out int[] seededAnomalyIds,
            out int[] anomalySeeds);

        SyncAnomalySnapshotClientRpc(
            activeAnomalyIds,
            disabledAnomalyIds,
            tentacleAnomalyIds,
            tentacleCounts,
            tentacleFlatIndices,
            tumorAnomalyIds,
            tumorCounts,
            tumorFlatIndices,
            seededAnomalyIds,
            anomalySeeds,
            rpcParams);
    }

    [ClientRpc]
    private void SyncAnomalySnapshotClientRpc(
        int[] activeAnomalyIds,
        int[] disabledAnomalyIds,
        int[] tentacleAnomalyIds,
        int[] tentacleCounts,
        int[] tentacleFlatIndices,
        int[] tumorAnomalyIds,
        int[] tumorCounts,
        int[] tumorFlatIndices,
        int[] seededAnomalyIds,
        int[] anomalySeeds,
        ClientRpcParams rpcParams = default)
    {
        if (IsServer)
            return;

        StartCoroutine(ApplyAnomalySnapshotWhenReady(
            activeAnomalyIds,
            disabledAnomalyIds,
            tentacleAnomalyIds,
            tentacleCounts,
            tentacleFlatIndices,
            tumorAnomalyIds,
            tumorCounts,
            tumorFlatIndices,
            seededAnomalyIds,
            anomalySeeds));
    }

    private IEnumerator ApplyAnomalySnapshotWhenReady(
        int[] activeAnomalyIds,
        int[] disabledAnomalyIds,
        int[] tentacleAnomalyIds,
        int[] tentacleCounts,
        int[] tentacleFlatIndices,
        int[] tumorAnomalyIds,
        int[] tumorCounts,
        int[] tumorFlatIndices,
        int[] seededAnomalyIds,
        int[] anomalySeeds)
    {
        const int maxFramesToWait = 60;
        int framesWaited = 0;

        while (SuspectController.Instance == null && framesWaited < maxFramesToWait)
        {
            framesWaited++;
            yield return null;
        }

        if (SuspectController.Instance != null)
        {
            SuspectController.Instance.InjectLegacyDependencies(gameObject);
        }
        else
        {
            Debug.LogWarning($"[SuspectCharacter] Could not inject anomaly dependencies before snapshot apply on '{gameObject.name}'.", this);
        }

        anomalyController?.ApplySnapshot(
            activeAnomalyIds,
            disabledAnomalyIds,
            tentacleAnomalyIds,
            tentacleCounts,
            tentacleFlatIndices,
            tumorAnomalyIds,
            tumorCounts,
            tumorFlatIndices,
            seededAnomalyIds,
            anomalySeeds);
    }


    /// <summary>
    /// Calls InitializeDisabled on all non-active anomalies across every category and
    /// replicates the call to clients. Invoke this when the suspect arrives at the booth
    /// to ensure locked-category anomalies (excluded from the initial activation pass)
    /// also have their shader state cleaned up.
    /// </summary>
    public void InitializeDisabledOnArrival()
    {
        anomalyController.InitializeDisabledOnArrival();
        InitializeDisabledOnArrivalClientRpc();
    }

    /// <summary>Mirrors the server-side InitializeDisabledOnArrival call to all clients.</summary>
    [ClientRpc]
    private void InitializeDisabledOnArrivalClientRpc()
    {
        if (IsServer) return;
        anomalyController.InitializeDisabledOnArrival();
    }

    /// <summary>
    /// Only highlight when the suspect is dead and collectible as junk.
    /// Suppresses the standard highlight effect while the suspect is alive.
    /// </summary>
    public override void Highlight(bool highlight)
    {
        if (_junkItem == null || !_junkItem.IsCollectible.Value)
            return;

        base.Highlight(highlight);
    }

    /// <summary>
    /// A collectible body is junk: Interact-key prompt only while holding a trash bag (E bags it).
    /// A living suspect only offers "[E] Talk" when pressing Interact would actually start or
    /// rejoin a conversation — see <see cref="CanStartTalk"/>.
    /// </summary>
    public override bool ShowsInteractPrompt(PlayerInteractionController player) =>
        IsJunkCollectible ? _junkItem.ShowsInteractPrompt(player) : CanStartTalk();

    /// <summary>
    /// Local mirror of <see cref="Interact"/>'s gates: true when an Interact press would start the
    /// intro, rejoin this suspect's active scripted dialogue, hand off to an
    /// <see cref="ISuspectTalkOverride"/>, or open the world question conversation. False while
    /// walking to the booth, locked/closed, dialogue-disabled, inside the post-exit block window,
    /// or when there is simply nothing to talk about (e.g. Vlad waiting to trigger a queued
    /// scripted dialogue with no world dialogue attached). Keep in sync with <see cref="Interact"/>.
    /// </summary>
    private bool CanStartTalk()
    {
        if (_interactionLocked.Value && !IsActiveScriptedSpeaker) return false;
        if (_verdictClosed.Value || _mutantInteractionClosed.Value) return false;
        if (_walkingToBooth.Value) return false;
        if (Time.unscaledTime < _dialogueInteractionBlockedUntil) return false;

        // Joining/rejoining this suspect's in-progress scripted dialogue.
        if (IsActiveScriptedSpeaker)
            return true;

        if (_dialogueInteractionDisabled) return false;

        // Forced intro still to come — no prompt until it is running (then IsActiveScriptedSpeaker).
        if (_forcedIntroState.Value == ForcedIntroState.Pending) return false;

        if (IsIntroCandidate() && (IsServer ? !SuspectEncounterManager.HasEncountered(Data) : !_clientKnowsIntroPlayed))
            return true;

        if (TryGetComponent(out ISuspectTalkOverride _)) return true;

        return worldDialogue != null && worldDialogue.CanBeginConversation;
    }

    /// <summary>
    /// Bagging a body is a world interaction (E, like any junk). Vaccinating / shooting a living
    /// suspect is the item's tool function (LMB / RT).
    /// </summary>
    public override HeldItemTargetKey GetItemTargetKey(PlayerInteractionController player, PickableObject item) =>
        IsJunkCollectible ? HeldItemTargetKey.Interact : HeldItemTargetKey.UseItem;

    readonly NetworkVariable<int> _wardAdmissionDay = new(-1);

    public void AdmitToWard(int day)
    {
        if (!IsServer) return;
        _verdictClosed.Value = false;
        _wardAdmissionDay.Value = day;
    }

    void WardAdmissionChanged(int previous, int next)
    {
        if (next >= 0) QuarantineWard.Seat(this, next, false);
    }

    public override string GetInteractVerb(PlayerInteractionController player)
    {
        if (TryGetComponent<LampDayWitness>(out var witness))
        {
            if (witness.Examining) return Loc.N("Decide fate");
            if (witness.Leading) return player && QuarantineWard.Instance && QuarantineWard.Instance.AtIntake(player.transform.position)
                && QuarantineWard.Instance.AtIntake(transform.position) ? Loc.N("Admit to quarantine") : Loc.N("Lead prisoner");
        }
        if (TryGetComponent<FarmerEvacuation>(out var farmer) && farmer.IsEscort)
            return player && farmer.CanAdmitFrom(player.transform.position) ? Loc.N("Admit to quarantine") : Loc.N("Lead farmer");
        return base.GetInteractVerb(player);
    }

    public override bool AcceptsHeldItems => base.AcceptsHeldItems ||
        (TryGetComponent<LampDayWitness>(out var witness) && witness.Examining) ||
        (TryGetComponent<FarmerEvacuation>(out var farm) && farm.Status == FarmStatus.AwaitingCuffs);

    public override bool CanInteractWithItem(PickableObject item) =>
        (TryGetComponent<LampDayWitness>(out var witness) && witness.CanCuff(item)) ||
        (TryGetComponent<FarmerEvacuation>(out var farm) && farm.CanCuff(item)) || base.CanInteractWithItem(item);

    protected override string DefaultInteractVerb => Loc.N("Talk");

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item)
    {
        if (_junkItem != null && _junkItem.IsCollectible.Value) return Loc.N("Collect");
        if (TryGetComponent<LampDayWitness>(out var witness) && witness.CanCuff(item)) return Loc.N("Handcuff");
        if (TryGetComponent<FarmerEvacuation>(out var farm) && farm.CanCuff(item)) return Loc.N("Handcuff");
        if (item is Vaccine) return Loc.N("Vaccinate");
        if (item != null && item.ItemData != null && item.ItemData.name == "Shotgun") return Loc.N("Shoot");
        return Loc.N("Use");
    }

    public override void Interact(PlayerInteractionController player)
    {
        // A collectible body is junk — the Interact key bags it when holding a trash bag (the
        // controller normally routes that press to InteractWithItem); otherwise it does nothing.
        if (_junkItem != null && _junkItem.IsCollectible.Value)
        {
            _junkItem.Interact(player);
            return;
        }

        // Hard-locked suspects (e.g. Day 1 tutorial Vlad) ignore every direct interaction path,
        // except joining their own in-progress scripted dialogue (see IsActiveScriptedSpeaker).
        if (_interactionLocked.Value && !IsActiveScriptedSpeaker)
            return;

        // A delivered verdict permanently closes this suspect out from every dialogue path.
        if (_verdictClosed.Value)
            return;

        // An active full mutant (window attack, post-hit hostile AI, legacy spawn) is never talkable.
        if (_mutantInteractionClosed.Value)
            return;

        // Still walking in to the booth — interaction only opens once they've arrived.
        if (_walkingToBooth.Value)
            return;

        // The input that ends a dialogue can also reach world interaction on the same frame.
        // Keep this suspect's dialogue entry paths closed briefly after control is restored.
        if (Time.unscaledTime < _dialogueInteractionBlockedUntil)
            return;

        // A megaphone bark is playing — conversations can't start until it finishes.
        if (ScriptedDialogueRunner.IsMegaphoneBarkActive)
            return;

        // A player who backed out of (or never joined) an active scripted dialogue with this
        // suspect joins by interacting with them — resumes wherever the dialogue presently is,
        // rather than restarting it. Mid-conversation arrivals are never pulled in by proximity.
        // The join goes to the session slot running THIS suspect's conversation.
        if (IsActiveScriptedSpeaker)
        {
            ScriptedDialogueRunner.FindSlotForSpeaker(NetworkObjectId)?.RequestRejoinScriptedDialogueServerRpc();
            return;
        }

        // Suspects flagged silent (see _dialogueInteractionDisabled) consume the click as a
        // no-op — used for suspects whose entire conversation is driven by an external scripted
        // sequence instead of this component's own intro/question dialogue (e.g. Vlad during
        // Day 1's tutorial, where Day_01 plays his dialogue directly).
        if (_dialogueInteractionDisabled)
            return;

        // Forced booth intro still to come — it starts on its own; nothing to do yet.
        if (_forcedIntroState.Value == ForcedIntroState.Pending)
            return;

        // Booth suspects with an unplayed, non-forced authored intro start that conversation
        // only when a player deliberately interacts with them. Forced intros already started
        // automatically on arrival (see SuspectController.SayEntryDialogue) and are not
        // re-triggerable here.
        //
        // Encounter history lives in the HOST's save slot (SaveDataManager is local, not
        // networked), so only the server can answer "has this intro played?". A non-host
        // client's local check always reads "not encountered", so it asks the server instead;
        // the server either starts the intro or replies with IntroUnavailableClientRpc, which
        // opens the question conversation on that client. (Previously the client re-requested
        // the intro forever and the server silently rejected it, so clients could never talk to
        // a suspect again once the intro had played and its paperwork had been taken.)
        if (IsIntroCandidate())
        {
            if (IsServer)
            {
                if (!SuspectEncounterManager.HasEncountered(Data))
                {
                    RequestIntroDialogue(player);
                    return;
                }
            }
            else if (!_clientKnowsIntroPlayed)
            {
                RequestIntroDialogue(player);
                return;
            }
        }

        OpenWorldDialogue();
    }

    /// <summary>
    /// True when this is the booth's current suspect and has an authored, non-forced intro, so
    /// a direct interaction might need to start the intro instead of the question conversation.
    /// Whether that intro has already played is server-only knowledge.
    /// </summary>
    private bool IsIntroCandidate() =>
        SuspectController.Instance?.CurrentSuspect == this &&
        Data?.introDialogue != null && !Data.introDialogue.isForced;

    /// <summary>
    /// Scene-placed suspects that are talked to directly (not through the booth) can be
    /// configured with a SuspectWorldDialogue for a simple 3-choice conversation. Booth suspects
    /// with authored SuspectData.questionResponses are lazily given one of their own (see Awake),
    /// sourced from that data, so the player can ask questions independent of the linear scripted
    /// intro/cutscene sequence — including checking for story mismatches via
    /// SuspectCharacter.GetQuestionResponse / StoryMismatchAnomaly.
    /// </summary>
    private void OpenWorldDialogue()
    {
        // A component can take over the talk interaction entirely (e.g. the postman's daily
        // scripted conversation — see ISuspectTalkOverride).
        if (TryGetComponent(out ISuspectTalkOverride talkOverride) && talkOverride.TryHandleTalk(this))
            return;

        if (worldDialogue != null)
            worldDialogue.BeginConversation();
    }

    // Client-only cache: set once the server has told this client the intro already played, so
    // later interactions open the question conversation immediately without a round trip.
    private bool _clientKnowsIntroPlayed;

    private void RequestIntroDialogue(PlayerInteractionController player)
    {
        if (player == null) return;

        if (IsServer)
        {
            // Mirror the client path (IntroUnavailableClientRpc): if the intro can't start right
            // now (e.g. another scripted sequence is running), open the question conversation.
            if (SuspectEncounterManager.Instance != null &&
                SuspectEncounterManager.Instance.TryStartIntroDialogue(this, player.OwnerClientId))
                return;
            if (!DialogueChoiceSystem.IsInDialogueMode)
                OpenWorldDialogue();
            return;
        }

        RequestIntroDialogueServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestIntroDialogueServerRpc(RpcParams rpcParams = default)
    {
        if (_verdictClosed.Value || _mutantInteractionClosed.Value) return;

        ulong senderClientId = rpcParams.Receive.SenderClientId;
        if (SuspectEncounterManager.Instance != null &&
            SuspectEncounterManager.Instance.TryStartIntroDialogue(this, senderClientId))
            return;

        // No intro to start (already played, no longer the current suspect, ...). Hand the
        // interaction back to the requesting client so it falls through to the question
        // conversation, exactly as the host's own Interact() does.
        IntroUnavailableClientRpc(SuspectEncounterManager.HasEncountered(Data), new ClientRpcParams
        {
            Send = new ClientRpcSendParams { TargetClientIds = new[] { senderClientId } }
        });
    }

    [ClientRpc]
    private void IntroUnavailableClientRpc(bool introPlayed, ClientRpcParams rpcParams = default)
    {
        if (introPlayed)
            _clientKnowsIntroPlayed = true;

        // State may have changed during the round trip — re-apply Interact()'s gates.
        if (_junkItem != null && _junkItem.IsCollectible.Value) return;
        if (_interactionLocked.Value || _verdictClosed.Value || _mutantInteractionClosed.Value) return;
        if (_walkingToBooth.Value || _dialogueInteractionDisabled) return;
        if (Time.unscaledTime < _dialogueInteractionBlockedUntil) return;
        // A locking dialogue/cutscene may have started while the request was in flight.
        if (DialogueChoiceSystem.IsInDialogueMode) return;

        OpenWorldDialogue();
    }

    public void SetCanInteract(bool canInteract)
    {
        if (interactionCollider != null)
            interactionCollider.enabled = canInteract;
    }

    /// <summary>
    /// Networked wrapper for <see cref="SetCanInteract"/> — broadcasts to every client so a
    /// suspect that shouldn't currently be interactable (e.g. Vlad walking between waypoints
    /// in Day 2's opening/out-back sequences) reads as non-interactable in everyone's game, not
    /// just the server's. Call from server-side code only.
    /// </summary>
    public void SetCanInteractNetworked(bool canInteract)
    {
        SetCanInteractClientRpc(canInteract);
    }

    [ClientRpc]
    private void SetCanInteractClientRpc(bool canInteract)
    {
        SetCanInteract(canInteract);
    }

    [Header("Scene-Placed Visibility")]
    [Tooltip("When true, this character's renderers, interaction collider, physical body collider, " +
             "Animator, and NavMeshAgent all start disabled even though the GameObject itself stays " +
             "active. Used for scripted, scene-placed characters (e.g. the Soldier on Day 1) that " +
             "must remain active at scene load so NGO registers their in-scene NetworkObject for " +
             "every client, but shouldn't be visible, interactable, animating, colliding, or moving " +
             "until their sequence begins. Call RevealVisuals() on the server to show the character " +
             "(e.g. from SuspectController.IntroduceSceneSuspect).")]
    [SerializeField] private bool _hiddenUntilRevealed = false;

    private Renderer[] _cachedRenderers;
    private bool _visualsHidden;
    private CapsuleCollider _bodyCollider;

    /// <summary>
    /// Enables or disables everything a hidden-until-revealed character shouldn't be doing while
    /// dormant: renderers, the interaction collider, the physical body collider, the Animator, and
    /// the NavMeshAgent. Runs identically on every client since it is called from deterministic
    /// startup state (Awake) or from a replicated RPC — it never needs to touch networked state
    /// itself.
    /// The GameObject and its NetworkObject/NetworkBehaviours are deliberately left active/enabled
    /// throughout — deactivating the whole GameObject at runtime is unsafe for an already-spawned
    /// NetworkObject (it stops receiving RPCs and NetworkVariable updates), and would also prevent
    /// NGO from ever registering this in-scene NetworkObject for clients in the first place.
    /// MutantEnemy/MutantSuspectBehaviour are intentionally NOT touched here — they're kept
    /// permanently disabled from Awake() and only turned on later by BeginMutantBehavior(), and
    /// NavMeshAgent is intentionally left disabled on reveal — InitNavigation() turns it on when
    /// the walk-in sequence actually begins.
    /// </summary>
    private void SetVisualsHidden(bool hidden)
    {
        _visualsHidden = hidden;

        if (_cachedRenderers == null)
            _cachedRenderers = GetComponentsInChildren<Renderer>(true);

        foreach (Renderer r in _cachedRenderers)
            if (r != null) r.enabled = !hidden;

        SetCanInteract(!hidden);

        if (_bodyCollider != null) _bodyCollider.enabled = !hidden;
        if (animator != null) animator.enabled = !hidden;

        if (hidden)
        {
            if (_navAgent == null) _navAgent = GetComponent<NavMeshAgent>();
            if (_navAgent != null) _navAgent.enabled = false;
        }
    }

    /// <summary>
    /// Server-only. Makes a scene-placed character that started with <see cref="_hiddenUntilRevealed"/>
    /// visible and interactable again, and replicates the change to all clients. No-op if the
    /// character was never hidden.
    /// </summary>
    public void RevealVisuals()
    {
        if (!IsServer) return;
        if (!_visualsHidden) return;

        SetVisualsHidden(false);
        RevealVisualsClientRpc();
    }

    [ClientRpc]
    private void RevealVisualsClientRpc()
    {
        if (IsServer) return; // already applied above
        SetVisualsHidden(false);
    }

    /// <summary>
    /// Local-only hide/show of the same renderers, colliders, Animator and NavMeshAgent that
    /// <see cref="_hiddenUntilRevealed"/> controls, for recurring scene-placed NPCs that come and
    /// go (e.g. <c>GoodCopBadCop.Postman.PostmanVisitController</c>). The caller is responsible
    /// for running it on every peer, typically from a replicated NetworkVariable.
    /// </summary>
    public void SetVisualsHiddenLocal(bool hidden) => SetVisualsHidden(hidden);

    /// <summary>True while this character's visuals are hidden (see <see cref="SetVisualsHiddenLocal"/>).</summary>
    public bool AreVisualsHidden => _visualsHidden;

    /// <summary>
    /// Server-only. Rebuilds a body whose death was purely scripted presentation and therefore
    /// cannot survive a scene reload — e.g. the Day 1 Soldier, ragdolled by a Timeline signal in
    /// the Alexei murder cutscene. Reveals the character, places it at <paramref name="position"/>,
    /// ragdolls it on every peer, and re-enables it as collectible junk. Used by Day 1's Dusk
    /// checkpoint resume.
    /// </summary>
    public void RestoreScriptedCorpse(Vector3 position, Quaternion rotation)
    {
        if (!IsServer || !IsSpawned) return;

        ApplyScriptedCorpse(position, rotation);
        RestoreScriptedCorpseClientRpc(position, rotation);

        if (_junkItem != null)
            EnableJunkPickup();
    }

    [ClientRpc]
    private void RestoreScriptedCorpseClientRpc(Vector3 position, Quaternion rotation)
    {
        if (IsServer) return; // already applied above
        ApplyScriptedCorpse(position, rotation);
    }

    private void ApplyScriptedCorpse(Vector3 position, Quaternion rotation)
    {
        SetVisualsHidden(false);

        if (_navAgent == null) _navAgent = GetComponent<NavMeshAgent>();
        if (_navAgent != null) _navAgent.enabled = false;

        // Each peer places its own copy (the ragdoll is local physics, exactly like the cutscene's
        // signal), so stop NetworkTransform from dragging the body back to a stale synced pose.
        var networkTransform = GetComponent<Unity.Netcode.Components.NetworkTransform>();
        if (networkTransform != null) networkTransform.enabled = false;

        transform.SetPositionAndRotation(position, rotation);
        StartCoroutine(ActivateScriptedCorpseRagdollNextFrame());
    }

    private IEnumerator ActivateScriptedCorpseRagdollNextFrame()
    {
        // One Animator evaluation first so the ragdoll drops from a standing pose, not the bind pose.
        yield return null;
        RagdollController ragdoll = GetComponent<RagdollController>();
        if (ragdoll != null)
            ragdoll.ActivateRagdoll();
        else
            Debug.LogWarning($"[SuspectCharacter] '{name}' has no RagdollController — scripted corpse left standing.", this);
    }

    /// <summary>
    /// Activates the body as a collectible JunkItem on all clients. Call server-side when
    /// the suspect dies and has a JunkItem component. Re-enables the interaction collider
    /// so the body is raycasted, enables the JunkItem, and updates the interact label.
    /// </summary>
    public void EnableJunkPickup()
    {
        if (!IsServer) return;
        if (_junkItem == null) return;

        // Apply immediately on the server so TriggerTask's FindObjectsByType scan
        // counts this body as a pre-existing JunkItem before spawning trash.
        _junkItem.SetCollectible(true);
        ApplyJunkPickupState();
        EnableJunkPickupClientRpc();
    }

    [ClientRpc]
    private void EnableJunkPickupClientRpc()
    {
        if (IsServer) return; // already applied above
        if (_junkItem == null)
        {
            Debug.LogWarning($"[SuspectCharacter] EnableJunkPickupClientRpc: no JunkItem on {gameObject.name}.");
            return;
        }

        ApplyJunkPickupState();
    }

    private void ApplyJunkPickupState()
    {
        // Remember the living-character interaction setup (first time only) so a reusable body
        // (a guard soldier slot) can be restored by ResetDeathStateForReuse.
        if (!_hasPreJunkInteraction)
        {
            _hasPreJunkInteraction = true;
            _preJunkInteractText = interactText;
            _preJunkItemsThatCanInteractWith = itemsThatCanInteractWith;
        }

        SetCanInteract(true);
        interactText = JunkItem.DefaultInteractText;

        // Mirror the JunkItem's compatible items onto SuspectCharacter so
        // PlayerInteractionController.TryItemUse routes InteractWithItem correctly.
        itemsThatCanInteractWith = _junkItem.itemsThatCanInteractWith;
    }

    public override void InteractWithItem(PlayerInteractionController playerInteractionController, PickableObject item)
    {
        if (TryGetComponent<LampDayWitness>(out var witness) && witness.CanCuff(item))
        {
            witness.Arrest(item);
            return;
        }
        if (TryGetComponent<FarmerEvacuation>(out var farm) && farm.CanCuff(item))
        {
            farm.ApplyCuffs(item);
            return;
        }
        // Route to junk collection when the body is collectible (JunkItem enabled on death).
        if (_junkItem != null && _junkItem.IsCollectible.Value)
        {
            _junkItem.InteractWithItem(playerInteractionController, item);
            return;
        }

        if (item == null)
        {
            // Empty-hand interaction no longer opens the dialogue view.
            return;
        }

        if (item is Vaccine vaccine)
        {
            vaccine.UseSyringe(this);
            return;
        }

        if (item.ItemData.name == "Shotgun")
        {
            base.InteractWithItem(playerInteractionController, item);
            GetShot();
        }
    }

    /// <summary>Routes a vaccine application to the server so anomaly removal is authoritative.</summary>
    public void ReceiveVaccine()
    {
        ReceiveVaccineServerRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ReceiveVaccineServerRpc()
    {
        int anomalyId = anomalyController.RemoveRandomActiveAnomaly();
        if (anomalyId >= 0)
            ReceiveVaccineClientRpc(anomalyId);
    }

    /// <summary>Replicates the server's anomaly removal choice to all non-server clients.</summary>
    [ClientRpc]
    private void ReceiveVaccineClientRpc(int anomalyId)
    {
        if (IsServer) return;
        anomalyController.RemoveAnomalyById(anomalyId);
    }


    // Combat

    /// <summary>
    /// Applies a melee hit to this suspect. Server-only. Always plays the cosmetic hit
    /// reaction (hit particle + <see cref="hitAnimTrigger"/> on the animator) on all clients so
    /// a swing that visibly connects always feels like it connected. Gameplay consequences —
    /// actual health loss, <see cref="OnHit"/> (used e.g. to make Ocho flee), and death — only
    /// apply once this suspect has transitioned into a full mutant (<see cref="_isMutant"/>
    /// true). Hitting a regular, non-mutant suspect is purely cosmetic: no damage, no flee, no
    /// death. The previous "wounded flee" hit registry for pre-mutation suspects has been
    /// removed.
    /// </summary>
    /// <param name="amount">Damage points to subtract.</param>
    /// <param name="hitPoint">World-space impact point used to position the blood particle.</param>
    public void TakeDamage(float amount, Vector3 hitPoint)
    {
        if (!IsServer || _isDead || _hasFled)
            return;

        if (amount > 0 && CultGateEvent.Instance && CultGateEvent.Instance.HitSentry(this, amount, hitPoint)) return;
        if (amount > 0 && LampDayEvent.Instance && LampDayEvent.Instance.TryStrikeWitness(this)) return;

        // World NPCs (Day 1 Soldier, Vlad, guards, scripted walkers) and immune characters still
        // react to being struck, but take no damage and show no gore.
        if (isImmuneToDamage || !_isAtBooth)
        {
            PlayFlinchClientRpc();
            return;
        }

        // Cosmetic hit reaction plays for every strike, mutant or not.
        SpawnHitParticleClientRpc(hitPoint);

        if (!_isMutant)
            return;

        OnHit?.Invoke();

        _health -= amount;

        if (_health <= 0f)
            KillSuspect();
    }

    /// <summary>Spawns the blood hit particle and plays the hit reaction animation on all clients.</summary>
    [ClientRpc]
    private void SpawnHitParticleClientRpc(Vector3 hitPoint)
    {
        if (hitParticlePrefab != null)
        {
            GameObject fx = Instantiate(hitParticlePrefab, hitPoint, Quaternion.identity);
            if (fx.GetComponentInChildren<AutoDestroy>() == null)
                fx.AddComponent<AutoDestroy>();
        }

        if (animator != null && !string.IsNullOrEmpty(hitAnimTrigger))
            animator.SetTrigger(hitAnimTrigger);
    }

    /// <summary>
    /// SERVER ONLY. Cosmetic blood spray when a player weapon strikes this character's corpse —
    /// the same hit particle a living subject bleeds, without the hit-reaction animation. No-op
    /// while alive.
    /// </summary>
    public void PlayCorpseHitEffect(Vector3 hitPoint)
    {
        if (!IsServer || !_isDead || hitParticlePrefab == null)
            return;

        SpawnCorpseHitParticleClientRpc(hitPoint);
    }

    [ClientRpc]
    private void SpawnCorpseHitParticleClientRpc(Vector3 hitPoint)
    {
        if (hitParticlePrefab == null)
            return;

        GameObject fx = Instantiate(hitParticlePrefab, hitPoint, Quaternion.identity);
        if (fx.GetComponentInChildren<AutoDestroy>() == null)
            fx.AddComponent<AutoDestroy>();
    }

    /// <summary>
    /// Purely cosmetic flinch: plays <see cref="hitAnimTrigger"/> on all clients with no damage,
    /// no hit particle / gore, and no <see cref="OnHit"/>. Used by non-violent contact such as
    /// poking a suspect with the <see cref="Mop"/>. Server-only.
    /// </summary>
    public void PlayFlinch()
    {
        if (!IsServer || _isDead || _hasFled)
            return;

        PlayFlinchClientRpc();
    }

    /// <summary>
    /// Only the bell ringer awaiting judgment can be executed by an ordinary weapon hit.
    /// </summary>
    public void ReceiveWeaponHit(Vector3 point, float damage = 25f)
    {
        if (!IsServer || _isDead || _hasFled) return;
        if (CultGateEvent.Instance && CultGateEvent.Instance.HitSentry(this, damage, point)) return;
        if (LampDayEvent.Instance && LampDayEvent.Instance.TryStrikeWitness(this)) return;
        PlayHarmlessHitReaction(point);
    }

    /// <summary>
    /// Harmless weapon hit: never damages, never fires <see cref="OnHit"/>,
    /// never kills. A subject at the booth gets the same visual reaction as a melee strike (hit
    /// particle + <see cref="hitAnimTrigger"/>); world NPCs and immune characters just flinch.
    /// Server-only.
    /// </summary>
    public void PlayHarmlessHitReaction(Vector3 hitPoint)
    {
        if (!IsServer || _isDead || _hasFled)
            return;

        if (_isAtBooth && !isImmuneToDamage)
            SpawnHitParticleClientRpc(hitPoint);
        else
            PlayFlinchClientRpc();
    }

    [ClientRpc]
    private void PlayFlinchClientRpc()
    {
        if (animator != null && !string.IsNullOrEmpty(hitAnimTrigger))
            animator.SetTrigger(hitAnimTrigger);
    }

    /// <summary>Marks this suspect as dead and triggers death visuals on all clients.</summary>
    private void KillSuspect()
    {
        _isDead = true;
        OnSuspectKilledByPlayer?.Invoke(this);
        DisableInteractionClientRpc();
        // Reuse the existing networked death visuals (blood explosion + Die trigger).
        GetShotClientRpc();

        // If this suspect has a JunkItem, re-enable the body as collectible trash.
        if (_junkItem != null)
            EnableJunkPickup();
    }

    /// <summary>
    /// Kills this suspect immediately, bypassing the booth/interrogation-flow gate that
    /// <see cref="TakeDamage"/> enforces via <c>_isAtBooth</c>. Used when a guard soldier
    /// standing post (not part of the booth interrogation flow) is killed by a mutant —
    /// see <c>SoldierMutantResponder</c>. Reuses the same death visuals as a normal kill
    /// (blood explosion + Die animation) but does not fire <see cref="OnSuspectKilledByPlayer"/>,
    /// since this isn't a player-scored kill. Server-only.
    /// </summary>
    public void KillAsGuard()
    {
        if (!IsServer || _isDead)
            return;

        _isDead = true;
        DisableInteractionClientRpc();
        GetShotClientRpc();
    }

    /// <summary>Disables the interaction collider on all clients so the corpse cannot be interacted with.</summary>
    [ClientRpc]
    private void DisableInteractionClientRpc()
    {
        SetCanInteract(false);
    }

    /// <summary>
    /// Local only — run it on every peer (driven by replicated state, see
    /// <c>SoldierMutantResponder._isRagdollCorpse</c>). Turns a dead world NPC into a physics
    /// ragdoll lying where it fell, instead of a "Die" animation standing inside its upright root
    /// capsule. Disables the NavMeshAgent, the root body capsule (it stays upright and would block
    /// the interact ray and shove the bones), look/leg IK, then activates the
    /// <see cref="RagdollController"/>. Every ragdoll bone collider gets an
    /// <see cref="InteractableCollider"/> pointing back here, so aiming at any limb targets the
    /// corpse (bagging / burning), like mutant and player corpses. Returns false (body left as-is)
    /// when there is no RagdollController.
    /// </summary>
    public bool ApplyCorpseRagdoll()
    {
        RagdollController ragdoll = GetComponent<RagdollController>();
        if (ragdoll == null)
        {
            Debug.LogWarning($"[SuspectCharacter] '{name}' has no RagdollController — corpse left in its death animation.", this);
            return false;
        }

        if (_navAgent == null) _navAgent = GetComponent<NavMeshAgent>();
        if (_navAgent != null) _navAgent.enabled = false;

        if (_bodyCollider == null) _bodyCollider = GetComponent<CapsuleCollider>();
        if (_bodyCollider != null) _bodyCollider.enabled = false;

        foreach (FLookAnimator look in GetComponentsInChildren<FLookAnimator>(true))
            look.enabled = false;

        DisableLegsAnimators();
        ragdoll.ActivateRagdoll();
        EnsureRagdollInteractableColliders(ragdoll);
        return true;
    }

    /// <summary>
    /// Makes sure every ragdoll bone collider resolves to this character for the interact ray.
    /// Prefab bones already carry an <see cref="InteractableCollider"/>; this covers instances
    /// that lost one or have an unassigned target.
    /// </summary>
    private void EnsureRagdollInteractableColliders(RagdollController ragdoll)
    {
        var colliders = ragdoll.RagdollColliders;
        if (colliders == null) return;

        foreach (Collider col in colliders)
        {
            if (col == null || col.gameObject == gameObject) continue;

            if (!col.TryGetComponent(out InteractableCollider marker))
                marker = col.gameObject.AddComponent<InteractableCollider>();

            if (marker.Interactable == null)
                marker.Interactable = this;
            marker.enabled = true;
        }
    }

    /// <summary>
    /// Marks this non-mutant suspect as having fled the booth after absorbing damage past
    /// woundedFleeHealth. Unlike <see cref="KillSuspect"/>, this does not despawn or kill the
    /// suspect record — it survives, but is forced onto the fully-mutated infection threshold so
    /// the next time it's drawn into a shift's lineup, it spawns as a full mutant automatically.
    /// Server-only.
    /// </summary>
    private void FleeFromWounds()
    {
        _hasFled = true;
        DisableInteractionClientRpc();
        FleeClientRpc();

        OnSuspectFledFromWounds?.Invoke(this);

        SuspectRunRecords.Instance?.ForceFullMutation(suspectData);
    }

    /// <summary>Plays the flee reaction animation on all clients.</summary>
    [ClientRpc]
    private void FleeClientRpc()
    {
        if (animator != null && !string.IsNullOrEmpty(fleeAnimTrigger))
            animator.SetTrigger(fleeAnimTrigger);
    }

    public void GetShot()
    {
        if (NetworkManager.Singleton.IsClient)
        {
            GetShotServerRpc();
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void GetShotServerRpc()
    {
        if (isImmuneToDamage || _isDead || !_isAtBooth)
            return;

        _isDead = true;
        GetShotClientRpc();
    }

    [ClientRpc]
    private void GetShotClientRpc()
    {
        if (bloodExplosion != null)
            bloodExplosion.SetActive(true);

        animator.SetTrigger("Die");

        DisableLegsAnimators();
    }

    /// <summary>
    /// Disables every <see cref="LegsAnimator"/> on this suspect (and its children) so
    /// procedural leg IK stops driving the rig once the death animation takes over.
    /// </summary>
    private void DisableLegsAnimators()
    {
        _deathVisualsApplied = true;
        GetComponentInChildren<TwitchingAnomaly>(true)?.StopForDeath();

        foreach (LegsAnimator legsAnimator in GetComponentsInChildren<LegsAnimator>(true))
        {
            if (legsAnimator.enabled)
                _legsAnimatorsDisabledOnDeath.Add(legsAnimator);

            legsAnimator.enabled = false;
        }
    }

    // Reuse after death (guard soldier slots)

    internal bool HasDeathPose => _isDead || _deathVisualsApplied;

    internal void RestoreFallenVillager()
    {
        if (HasDeathPose) return;
        SetCanInteract(false);
        animator.Play("Base Layer.Die", 0, 1f);
        DisableLegsAnimators();
    }

    private bool _deathVisualsApplied;
    private readonly System.Collections.Generic.List<LegsAnimator> _legsAnimatorsDisabledOnDeath =
        new System.Collections.Generic.List<LegsAnimator>();
    private bool _hasPreJunkInteraction;
    private string _preJunkInteractText;
    private PickableItemData[] _preJunkItemsThatCanInteractWith;

    /// <summary>
    /// Brings a dead body back to its living, idle state so the same GameObject can be reused —
    /// e.g. a <c>GuardPurchasePoint</c>'s soldier slot, whose single soldier object is reactivated
    /// for every newly purchased guard. Undoes everything a guard death changes: the dead flag,
    /// blood explosion, "Die" animator state, disabled leg IK, fire, and the "Collect Junk"
    /// interaction label/items. Local only: call it on every peer (driven by replicated state)
    /// while the GameObject is active. No-op on a body that never died on this peer.
    /// </summary>
    public void ResetDeathStateForReuse()
    {
        if (!_isDead && !_deathVisualsApplied && !_hasPreJunkInteraction)
            return;

        _isDead = false;
        _deathVisualsApplied = false;

        if (bloodExplosion != null)
            bloodExplosion.SetActive(false);

        if (animator != null && animator.isActiveAndEnabled)
        {
            animator.Rebind();
            animator.Update(0f);
        }

        foreach (LegsAnimator legsAnimator in _legsAnimatorsDisabledOnDeath)
        {
            if (legsAnimator != null)
                legsAnimator.enabled = true;
        }
        _legsAnimatorsDisabledOnDeath.Clear();

        if (_setOnFire != null)
            _setOnFire.Extinguish();

        if (_hasPreJunkInteraction)
        {
            interactText = _preJunkInteractText;
            itemsThatCanInteractWith = _preJunkItemsThatCanInteractWith;
            _hasPreJunkInteraction = false;
        }

        SetCanInteract(true);
    }

    public void AimAtPlayer()
    {
        StartCoroutine(StartFiring());
    }

    public void StartVomiting()
    {
        foreach (var vomitParticle in vomitParticles)
        {
            vomitParticle.Play();
        }
    }

    public void StopVomiting()
    {
        foreach (var vomitParticle in vomitParticles)
        {
            vomitParticle.Stop();
        }
    }

    IEnumerator StartFiring()
    {
        _facingPlayer = true;
        yield return new WaitForSeconds(1);
        animator.SetBool("Aiming Rifle", true);
        speaking.Say("You.. You're a traitor!!");
        yield return new WaitForSeconds(2);
        animator.SetBool("FiringRifle", true);

        while (true)
        {
            PlayerInstance.Instance.PlayerHealth.TakeDamage(1f, EffectKeys.ScriptedRifleDamage);
            yield return new WaitForSeconds(.5f);
        }
    }

    // Proximity Look (local, cosmetic)

    [Header("Proximity Look")]
    [Tooltip("When enabled, this character's head turns to look at the local player's camera " +
             "whenever it comes within Proximity Look Range, and stops looking while walking/running. " +
             "Purely local: each client sees characters look at their own camera.")]
    [SerializeField] private bool _proximityLookEnabled = true;

    [Tooltip("Distance (meters, flat XZ) at which the character starts looking at the player.")]
    [SerializeField, Min(0f)] private float _proximityLookRange = 4f;

    [Tooltip("Extra distance beyond the range before the character stops looking, so the look " +
             "doesn't flicker on/off at the edge.")]
    [SerializeField, Min(0f)] private float _proximityLookExitBuffer = 1f;

    [Tooltip("Horizontal speed (m/s) above which the character counts as walking, as well as " +
             "the Walking/Running animator bools.")]
    [SerializeField, Min(0f)] private float _proximityLookWalkSpeedThreshold = 0.35f;

    [Tooltip("How fast (amount per second) the look fades out when the character starts walking, " +
             "and back in when they stop.")]
    [SerializeField, Min(0.01f)] private float _proximityLookBlendSpeed = 3f;

    private FLookAnimator[] _proximityLookAnimators;
    private float[] _proximityLookBaseAmounts;
    private float _proximityLookBlend = 1f;
    private bool _proximityLookAssigned;
    private Transform _proximityLookTarget;
    private bool _proximityLookSuspended;
    private Vector3 _proximityLookLastPos;
    private bool _proximityLookHasLastPos;
    private float _proximityLookSpeed;
    private bool _proximityLookParamsCached;
    private bool _hasWalkingParam, _hasRunningParam, _hasRunningHumanParam;

    /// <summary>
    /// Local-only. Points <see cref="lookAnimator"/> at this client's camera while the player is
    /// within <see cref="_proximityLookRange"/>, and fades every FLookAnimator on the character out
    /// while it is walking or running. Never steals a look target another system assigned
    /// (dialogue, cutscenes, mutant chase). It only clears a target it set itself.
    /// </summary>
    private void UpdateProximityLook()
    {
        if (lookAnimator == null) return;

        if (_proximityLookAnimators == null)
        {
            _proximityLookAnimators = GetComponentsInChildren<FLookAnimator>(true);
            _proximityLookBaseAmounts = new float[_proximityLookAnimators.Length];
            for (int i = 0; i < _proximityLookAnimators.Length; i++)
                _proximityLookBaseAmounts[i] = _proximityLookAnimators[i].LookAnimatorAmount;
        }

        Camera cam = Camera.main;
        Transform camT = cam != null ? cam.transform : null;

        // Walking state: replicated locomotion bools plus measured speed, so any movement driver
        // (DOTween, NavMeshAgent, NetworkTransform on clients, scripted fallbacks) counts.
        Vector3 pos = transform.position;
        float dt = Time.deltaTime;
        if (_proximityLookHasLastPos && dt > 0f)
        {
            Vector3 delta = pos - _proximityLookLastPos;
            delta.y = 0f;
            float instSpeed = delta.magnitude / dt;
            _proximityLookSpeed = Mathf.Lerp(_proximityLookSpeed, instSpeed, 1f - Mathf.Exp(-10f * dt));
        }
        _proximityLookLastPos = pos;
        _proximityLookHasLastPos = true;

        bool walking = _proximityLookSpeed > _proximityLookWalkSpeedThreshold || AnimatorSaysMoving();

        // Fade look out while walking, but only when the current target is the player camera
        // (ours or SuspectController.EnableLook's). Scripted non-camera targets stay untouched.
        Transform current = lookAnimator.ObjectToFollow;
        bool targetIsPlayerCam = current == null || current == camT || current == _proximityLookTarget;
        float desiredBlend = walking && targetIsPlayerCam ? 0f : 1f;
        _proximityLookBlend = Mathf.MoveTowards(_proximityLookBlend, desiredBlend, _proximityLookBlendSpeed * dt);
        ApplyProximityLookBlend(_proximityLookBlend);

        // Someone else cleared the target: our claim is gone. If they merely overrode it
        // (e.g. a dialogue that saves and later restores the previous target), keep the claim so
        // we can release it once it comes back and the player is out of range.
        if (_proximityLookAssigned && current == null)
        {
            _proximityLookAssigned = false;
            _proximityLookTarget = null;
        }

        bool owned = _proximityLookAssigned && current == _proximityLookTarget;

        if (camT == null) return;

        Vector3 toCam = camT.position - pos;
        toCam.y = 0f;
        float dist = toCam.magnitude;

        float range = owned ? _proximityLookRange + _proximityLookExitBuffer : _proximityLookRange;
        bool inRange = dist <= range;

        if (inRange && !walking)
        {
            if (!_proximityLookAssigned && current == null)
            {
                lookAnimator.ObjectToFollow = camT;
                _proximityLookTarget = camT;
                _proximityLookAssigned = true;
            }
        }
        else if (owned && !inRange)
        {
            // Walking alone only fades the look (blend above). The target is released when the
            // player leaves range, so it resumes smoothly if they stop nearby.
            ReleaseProximityLook();
        }
    }

    private bool AnimatorSaysMoving()
    {
        if (animator == null || animator.runtimeAnimatorController == null) return false;

        if (!_proximityLookParamsCached)
        {
            _proximityLookParamsCached = true;
            foreach (AnimatorControllerParameter p in animator.parameters)
            {
                if (p.type != AnimatorControllerParameterType.Bool) continue;
                if (p.name == "Walking") _hasWalkingParam = true;
                else if (p.name == "Running") _hasRunningParam = true;
                else if (p.name == "RunningHuman") _hasRunningHumanParam = true;
            }
        }

        return (_hasWalkingParam && animator.GetBool("Walking"))
            || (_hasRunningParam && animator.GetBool("Running"))
            || (_hasRunningHumanParam && animator.GetBool("RunningHuman"));
    }

    private void ApplyProximityLookBlend(float blend)
    {
        if (_proximityLookAnimators == null) return;
        for (int i = 0; i < _proximityLookAnimators.Length; i++)
        {
            FLookAnimator look = _proximityLookAnimators[i];
            if (look != null) look.LookAnimatorAmount = _proximityLookBaseAmounts[i] * blend;
        }
    }

    private void ReleaseProximityLook()
    {
        if (_proximityLookAssigned && lookAnimator != null && lookAnimator.ObjectToFollow == _proximityLookTarget)
            lookAnimator.ObjectToFollow = null;
        _proximityLookAssigned = false;
        _proximityLookTarget = null;
    }

    /// <summary>
    /// Hands look control back to whoever owns it next (mutant chase, corpse, disabled feature):
    /// releases our target and restores the original look amounts once.
    /// </summary>
    private void SuspendProximityLook()
    {
        if (_proximityLookSuspended) return;
        _proximityLookSuspended = true;
        ReleaseProximityLook();
        _proximityLookBlend = 1f;
        ApplyProximityLookBlend(1f);
    }

    internal ScriptedDialogue ReplacementIntro => IsReplacement && suspectData ? suspectData.replacementIntroDialogue : null;
    internal bool ReplacementIntroStarted { get; set; }

    // Driven by the existing scripted expression broadcast. Release with the session
    // even if it was interrupted before another dialogue node reset the expression.
    private bool _tiltRequested;
    private float _tiltTime;
    internal void SetDialogueTilt(bool active) => _tiltRequested = active;

    private void LateUpdate()
    {
        if (InEscort) TickEscort();
        if (!_tiltRequested && _tiltTime <= 0f) return;
        if (_isDead || !animator || !animator.isActiveAndEnabled || !animator.isHuman)
        {
            _tiltRequested = false;
            _tiltTime = 0f;
            return;
        }
        if (!IsActiveScriptedSpeaker) _tiltRequested = false;
        _tiltTime = Mathf.MoveTowards(_tiltTime, _tiltRequested ? 1f : 0f,
            Time.deltaTime * (_tiltRequested ? .82f : 3.6f));
        float t = Mathf.SmoothStep(0f, 1f, _tiltTime);
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        var neck = animator.GetBoneTransform(HumanBodyBones.Neck);
        if (neck) neck.rotation = Quaternion.AngleAxis(5f * t, transform.forward) * neck.rotation;
        if (head) head.rotation = Quaternion.AngleAxis(11f * t, transform.forward)
            * Quaternion.AngleAxis(4f * t, transform.right) * head.rotation;
    }

    private void Update()
    {
        bool proximityLookActive = _proximityLookEnabled && !_suspectUpdateDisabled && !_isDead && !_deathVisualsApplied;
        if (proximityLookActive)
        {
            _proximityLookSuspended = false;
            UpdateProximityLook();
        }
        else
        {
            SuspendProximityLook();
        }

        if (_suspectUpdateDisabled) return;

        if (_facingPlayer)
        {
            Vector3 targetPosition = PlayerInstance.Instance.transform.position;
            targetPosition.y = transform.position.y;
            transform.LookAt(targetPosition);
        }
    }

    public void GivePaperwork()
    {
        StartCoroutine(GivePaperworkCoroutine());
    }

    IEnumerator GivePaperworkCoroutine()
    {
        string triggerName = _folderGivingAnimationData.animationTriggerName;
        if (!string.IsNullOrEmpty(triggerName))
            animator.SetTrigger(triggerName);
        yield return new WaitForSeconds(1f);
        SuspectController.Instance.SpawnPaperwork();
    }

    public void SetFolderGivingAnimation(FolderGivingAnimation folderGivingAnimation)
    {
        foreach (var folderGivingAnimationData in folderGivingAnimationDatas)
        {
            if (folderGivingAnimationData.animation == folderGivingAnimation)
            {
                _folderGivingAnimationData = folderGivingAnimationData;
                _folderGivingAnimation = folderGivingAnimation;
                return;
            }
        }
    }

    public string GetEntryDialogue()
    {
        if (drunkBehaviour != null && drunkBehaviour.IsDrunk)
        {
            string drunkLine = drunkBehaviour.GetDrunkEntryDialogue();
            if (drunkLine != null) return drunkLine;
        }

        // Uncanny override: fully-mutated suspects AND replacements use uncanny entry dialogues when authored.
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        if (IsReplacement || (record != null && record.IsFullyMutated))
        {
            string[] uncannyLines = suspectData.uncannyEntryDialogues;
            if (uncannyLines != null && uncannyLines.Length > 0)
                return uncannyLines[UnityEngine.Random.Range(0, uncannyLines.Length)];
        }

        // The host chooses the line once and DialogueManager broadcasts it to nearby players.
        if (IsServer && record != null && !record.IsFullyMutated &&
            record.TryRecallBrokenBribe())
        {
            SuspectRunRecords.Instance.SaveRecords();
            return Loc.N("Last time you took my money and sent me to quarantine anyway.");
        }

        // Normal entry dialogue
        string[] entryDialogues = suspectData.entryDialogues;
        if (entryDialogues == null || entryDialogues.Length == 0)
            return null;

        return entryDialogues[UnityEngine.Random.Range(0, entryDialogues.Length)];
    }

    /// <summary>
    /// Returns the response string for the given choice index.
    /// If StoryMismatchAnomaly is active on this suspect, the mismatch answer is served instead,
    /// provided one has been authored. Falls back to the normal answer if the mismatch field is empty.
    /// Returns null if the index is out of range or the resolved answer text is empty.
    /// </summary>
    public string GetQuestionResponse(int choiceIndex)
    {
        if (suspectData.questionResponses == null || choiceIndex >= suspectData.questionResponses.Length)
            return null;

        SuspectData.QuestionResponseSet set = suspectData.questionResponses[choiceIndex];

        string answer = set.answer;

        if (anomalyController != null && anomalyController.ActiveCountOfType<StoryMismatchAnomaly>() > 0
            && !string.IsNullOrEmpty(set.mismatchAnswer))
            return set.mismatchAnswer;

        // Uncanny override: fully-mutated suspects AND replacements serve the uncanny answer when authored.
        SuspectRecord record = SuspectRunRecords.Instance?.GetRecord(suspectData);
        if ((IsReplacement || (record != null && record.IsFullyMutated)) && !string.IsNullOrEmpty(set.uncannyAnswer))
            answer = set.uncannyAnswer;

        return string.IsNullOrEmpty(answer) ? null : answer;
    }
}
