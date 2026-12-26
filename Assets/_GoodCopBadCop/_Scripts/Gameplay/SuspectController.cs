using System;
using System.Collections;
using System.Collections.Generic;
using GoodCopBadCop.Infrastructure;
using GoodCopBadCop.Population;
using GoodCopBadCop.SuspectPaperwork;
using DG.Tweening;
using Unity.Netcode;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Playables;
using UnityEngine.Serialization;

public partial class SuspectController : NetworkBehaviour
{
    public static SuspectController Instance;

    /// <summary>Fired on the server immediately after a quarantine record is committed.</summary>
    public static event System.Action OnSuspectQuarantined;

    /// <summary>
    /// Fired on the server exactly once, the very first time the player ever kills a suspect
    /// on Day 2 or later (any suspect; Day 1 kills are ignored). Consumed by <see cref="CampaignManager"/> to arm Ocho's booth
    /// encounter as the next suspect. Guarded by <see cref="_hasEverKilled"/> so it can never
    /// fire more than once per run.
    /// </summary>
    public static event System.Action OnFirstKillEver;

    /// <summary>Set the first time <see cref="OnFirstKillEver"/> fires — guards it to a single shot.</summary>
    private static bool _hasEverKilled;

    /// <summary>
    /// Earliest campaign day on which a kill counts for <see cref="OnFirstKillEver"/>. Kills on
    /// earlier days are ignored so Ocho's booth encounter / power outage never starts on Day 1.
    /// </summary>
    private const int OchoEncounterMinDay = 2;

    /// <summary>
    /// Fired on every peer (server and clients) whenever <see cref="suspectIndex"/> changes,
    /// carrying the new lineup index and the total number of suspects for the current shift.
    /// Consumed by <see cref="GoodCopBadCop.EnvironmentSystem.EnvironmentSuspectProgressAdapter"/>
    /// to drive the day/night environment lerp as the lineup is processed.
    /// </summary>
    public static event System.Action<int, int> OnSuspectProgressChanged;

    /// <summary>
    /// Fired on the server immediately after the application form document is spawned and its
    /// paperwork state applied, carrying the spawned <see cref="ApplicationLetter"/> instance.
    /// Used by one-off scripted encounters (e.g. <see cref="OchoBoothEncounter"/>) that need to
    /// override the freshly-spawned form — e.g. swapping the entry-reason text for a drawing.
    /// </summary>
    public static event System.Action<ApplicationLetter> OnApplicationFormSpawned;

    [VContainer.Inject] private ILegacyGameObjectInjector legacyGameObjectInjector;
    [VContainer.Inject] private IPopulationService populationService;
    [VContainer.Inject] private ISuspectPaperworkService suspectPaperworkService;

    /// <summary>
    /// When true, the next suspect to spawn is initialized with no anomalies.
    /// The flag is consumed and reset automatically after use. Set by Day_01.
    /// </summary>
    public static bool ForceNextSuspectClean = false;

    /// <summary>
    /// When >= 0, the next suspect to spawn is initialized with exactly this many anomalies,
    /// bypassing the clean-chance roll. The flag is consumed and reset to -1 after use.
    /// Ignored when <see cref="ForceNextSuspectClean"/> is true. Set by Day_01.
    /// </summary>
    public static int ForceNextSuspectAnomalyCount = -1;

    /// <summary>
    /// When non-null and non-empty, the next suspect to spawn is initialized with exactly these
    /// anomaly type names (matched against each anomaly component's C# type name, e.g.
    /// "BlueVeinsAnomaly"), bypassing <see cref="AnomalyUnlockManager"/> entirely. Every other
    /// anomaly on the prefab is disabled. Takes priority over <see cref="ForceNextSuspectAnomalyCount"/>.
    /// The flag is consumed and reset to null after use. Set by Day_02 to guarantee the first
    /// Day 2 suspect exhibits Blue Veins for the UV flashlight tutorial.
    /// </summary>
    public static List<string> ForceNextSuspectAnomalyTypes = null;

    /// <summary>
    /// When true, the next suspect to spawn is forced drunk regardless of their drunkChance.
    /// The flag is consumed and reset automatically by DrunkBehaviour.TryActivate().
    /// </summary>
    public static bool ForceNextSuspectDrunk = false;

    /// <summary>
    /// When true, the next suspect slot spawns as a mutant intruder regardless of spawn chance.
    /// The flag is consumed and reset automatically after use. Set by DebugConsole (F3).
    /// </summary>
    public static bool ForceNextSuspectMutant = false;

    /// <summary>
    /// When true, the next suspect to spawn is treated as fully mutated regardless of whether
    /// their <see cref="SuspectData.FullMutantConfig.IsConfigured"/> returns true.
    /// Bypasses the <c>boothCutscene</c> null-check so the mesh toggle and
    /// <see cref="SuspectCharacter.BeginMutantBehavior"/> fire even without a wired cutscene.
    /// Consumed and reset to false after one use. Set by DebugConsole (B).
    /// </summary>
    public static bool ForceNextSuspectAsFullMutant = false;

    /// <summary>
    /// Debug/cheat, server-side. When set, the next lineup slot to spawn is overwritten with this
    /// suspect (see <see cref="DailySuspectManager.ForceSuspectIntoSlot"/>). Scripted intercepts
    /// (Alexei, Vlad, the Soldier) still take priority and leave this armed for the following
    /// slot. Consumed and reset to null after one use. Set by the F12 cheat console.
    /// </summary>
    public static SuspectData ForceNextSuspectData = null;

    /// <summary>
    /// Optional server-side intercept for the next suspect spawn. When set, this is invoked
    /// instead of spawning a normal or mutant suspect for that slot. Consumed and reset to null
    /// after one use. Set by day-specific controllers (e.g. Day_01 for the Alexei scripted event).
    /// </summary>
    public static System.Action InterceptNextSuspectSpawn;

    /// <summary>
    /// The intercept most recently armed through <see cref="ArmDay1OnlyIntercept"/> (Vlad, the
    /// Soldier). Tracked so a Day 1-only scripted character can never leak into a later day's
    /// lineup — the static <see cref="InterceptNextSuspectSpawn"/> otherwise survives day changes
    /// and scene reloads.
    /// </summary>
    private static System.Action _day1OnlyIntercept;

    /// <summary>
    /// Arms <see cref="InterceptNextSuspectSpawn"/> with a Day 1-only scripted spawn (Vlad, the
    /// Soldier). It is discarded automatically if it is still pending once any other day is active
    /// (see <see cref="ClearDay1OnlyIntercept"/> and the guard in WaitAndSpawnNextSuspect).
    /// </summary>
    public static void ArmDay1OnlyIntercept(System.Action intercept)
    {
        InterceptNextSuspectSpawn = intercept;
        _day1OnlyIntercept = intercept;
    }

    /// <summary>
    /// Clears a still-pending Day 1-only intercept without touching intercepts armed by other
    /// systems (e.g. Day 2's Ocho booth encounter, which may legitimately carry over a day).
    /// </summary>
    public static void ClearDay1OnlyIntercept()
    {
        if (_day1OnlyIntercept != null && InterceptNextSuspectSpawn == _day1OnlyIntercept)
        {
            InterceptNextSuspectSpawn = null;
            Debug.Log("[SuspectController] Cleared a pending Day 1-only scripted intercept (Vlad/Soldier) — not valid outside Day 1.");
        }
        _day1OnlyIntercept = null;
    }

    private static bool IsDay1Active()
    {
        int day = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 1;
        return day == 1;
    }

    /// <summary>
    /// When true, the next suspect's entry line and bark schedule are suppressed — useful for
    /// scripted arrivals where a <see cref="ScriptedDialogueRunner"/> takes over dialogue.
    /// Consumed and reset to false inside <see cref="SayEntryDialogue"/>.
    /// Set by Day_01 for Vlad's scripted Day 1 appearance.
    /// </summary>
    public static bool ForceNextSuspectSkipEntryDialogue = false;

    /// <summary>
    /// When true, the next suspect's entry dialogue will not trigger a paperwork hand-off,
    /// regardless of <see cref="SuspectData.GivesPaperwork"/>. Consumed and reset to false
    /// inside <see cref="SayEntryDialogue"/>. Set by Day_01 for Vlad's scripted Day 1 appearance.
    /// </summary>
    public static bool ForceNextSuspectNoPaperwork = false;

    /// <summary>
    /// When true, the current suspect's exit dialogue is suppressed — no line is spoken as
    /// they leave. Consumed and reset to false inside <see cref="PassSequence"/> immediately
    /// before the <see cref="SayExitDialogue"/> call. Set by Day_01 after Vlad's closing
    /// cutscene so his goodbye line does not play on top of the scripted sequence.
    /// </summary>
    public static bool ForceNextSuspectSkipExitDialogue = false;

    /// <summary>
    /// When set, the next suspect's walk-in destination and arrival rotation are taken from
    /// this Transform instead of the default <c>standPos</c>. Consumed and reset to null
    /// inside <see cref="InitiateSuspect"/> after one use. Set by Day_01 for the Soldier.
    /// </summary>
    public static Transform NextSuspectStandPosOverride;

    [Header("Booth")]
    [SerializeField] private ShutterController shutterController;

    [Header("Spawn Points")]
    [SerializeField] private Transform spawnPos;
    [SerializeField] private Transform standPos;
    [SerializeField] private Transform despawnPos;
    [Tooltip("Ordered pedestrian stops. First clears the booth, last ends the fade.")]
    [SerializeField] private Transform passedExitRoute;
    [SerializeField] private GateController pedestrianGate;
    [SerializeField] private Transform gateApproach;
    [SerializeField] private Transform gateClear;
    private readonly HashSet<SuspectCharacter> departing = new();
    [SerializeField] private Transform gatePos;

    // Cached per-suspect stand position — set from NextSuspectStandPosOverride in
    // InitiateSuspect so ArrivedAtPosition can still read it after the static is consumed.
    private Transform _activeStandPos;

    [Header("Suspects")] 
    private SuspectCharacter suspectCharacter;
    public SuspectCharacter CurrentSuspect => suspectCharacter;

    private MutantSuspectBehaviour _currentMutant;

    /// <summary>True when a regular suspect or a mutant intruder is currently at the booth window.</summary>
    public bool HasEntityAtWindow => suspectCharacter != null || _currentMutant != null;

    [Header("Paperwork")]
    [SerializeField] private List<PickableObject> spawnedDocuments = new List<PickableObject>();

    /// <summary>Read-only view of all documents currently on the desk for this suspect.</summary>
    public IReadOnlyList<PickableObject> SpawnedDocuments => spawnedDocuments;

    [SerializeField] private NetworkObject idCard;
    [SerializeField] private NetworkObject applicationForm;
    [SerializeField] private Transform documentSpawnStartPos;
    [SerializeField] private Transform documentSpawnEndPos;

    [SerializeField] private Envelope bribeEnvelope;
    private SuspectCharacter _lastBribeRoll;
    private bool _forceNextBribe;

    // Keep the override on this host session. Missing paperwork leaves it armed.
    public void ForceNextBribe()
    {
        if (IsServer) _forceNextBribe = true;
    }

    [Header("Quarantine")]
    [SerializeField] private PlayableDirector quarantineTimeline;
    [SerializeField] private Transform suspectQuarantineFollowPos;

    [Header("Suspect Arrival Cam")]
    [SerializeField] private GameObject suspectCam;
    private const float SuspectCamDuration = 3f;

    [Header("Mutant Intruder")]
    [Tooltip("Position on the player's side of the booth window. The mutant DOTweens here after a successful breakthrough.")]
    [SerializeField] private Transform climbThroughTargetPos;
    [Tooltip("Alternate booth-window stand position for mutant intruders, set further back from the window than " +
             "the regular suspect standPos so the mutant doesn't clip into the window while attacking the shutters. " +
             "Falls back to standPos if unassigned.")]
    [SerializeField] private Transform mutantBoothPos;

    /// <summary>Where lineup suspects spawn before walking to the window.</summary>
    public Transform SpawnPoint => spawnPos;

    /// <summary>The regular suspect stand position at the booth window.</summary>
    public Transform StandPoint => standPos;

    /// <summary>A point on the player's side of the booth window (the full-mutant climb-through target).</summary>
    public Transform BoothInteriorPoint => climbThroughTargetPos;

    /// <summary>
    /// Server-only. Same condition a normal suspect waits for before its entry dialogue: at least one
    /// player inside the booth and the window shutter open. Used by scripted booth visitors that
    /// don't go through <see cref="SayEntryDialogue"/> (e.g. <see cref="GiorgiPhantomEncounter"/>).
    /// </summary>
    public bool IsBoothReadyForSuspect() => IsAnyPlayerInsideBooth() && IsShutterOpen();

    public NetworkVariable<int> suspectIndex = new NetworkVariable<int>(-1); 
    public int SuspectIndex => suspectIndex.Value;

    [Header("Verdict Gate")]
    [Tooltip("Seconds after the current suspect hands over their paperwork before a stamped folder " +
             "placed at the window is accepted. Every handed-over document must also have been picked up.")]
    [SerializeField, Min(0f)] private float verdictDelayAfterPaperwork = 5f;

    // Server-written, replicated: true once the current suspect's paperwork was handed over at least
    // verdictDelayAfterPaperwork seconds ago and every handed-over document has been picked up.
    // HandOffPoint reads it on every machine so an early placement does nothing at all.
    private readonly NetworkVariable<bool> _verdictReady = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Server-only gate state. _paperworkGateSuspect ties the gate to the suspect that handed the
    // paperwork over, so a new suspect automatically starts closed.
    private SuspectCharacter _paperworkGateSuspect;
    private float _paperworkHandedOverTime;
    private readonly List<PickableObject> _paperworkAwaitingPickup = new List<PickableObject>();

    /// <summary>
    /// True when a stamped folder placed at the window may deliver a verdict: the current suspect
    /// handed over their paperwork at least <see cref="verdictDelayAfterPaperwork"/> seconds ago
    /// and players have picked up every document they put down. Replicated; valid on every machine.
    /// </summary>
    public bool IsReadyForVerdict => _verdictReady.Value;

    // Server-written mirror of HandOffPoint.BlockVerdict. The static is per-process and the
    // one-shot ClearBlockVerdictClientRpc never reaches a client that (re)joins later; that
    // client's DayActivated sets its own copy back to true, so every folder it hands off is
    // deferred and never delivered. Non-host clients read this replicated value instead.
    private readonly NetworkVariable<bool> _verdictBlocked = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>Replicated server value of <see cref="HandOffPoint.BlockVerdict"/>. Valid once spawned.</summary>
    public bool IsVerdictBlockedReplicated => _verdictBlocked.Value;

    /// <summary>Server-only. Mirrors the server's <see cref="HandOffPoint.BlockVerdict"/> to every client.</summary>
    public void PushVerdictBlockedServer(bool blocked)
    {
        if (!IsServer || !IsSpawned) return;
        if (_verdictBlocked.Value != blocked)
            _verdictBlocked.Value = blocked;
    }

    /// <summary>Server-only. Starts the verdict gate for the current suspect's paperwork hand-over.</summary>
    private void BeginVerdictGateServer(params PickableObject[] documents)
    {
        _paperworkGateSuspect = suspectCharacter;
        _paperworkHandedOverTime = Time.time;
        _documentsTakenReported = false;
        _paperworkAwaitingPickup.Clear();
        foreach (PickableObject doc in documents)
        {
            if (doc != null) _paperworkAwaitingPickup.Add(doc);
        }
    }

    // Server-only. True once the current suspect has reacted to their paperwork being taken.
    private bool _documentsTakenReported;

    /// <summary>Server-only. Evaluates the verdict gate directly (no replication lag).</summary>
    private bool EvaluateVerdictReadyServer()
    {
        if (suspectCharacter == null || _paperworkGateSuspect != suspectCharacter) return false;

        // A document counts as picked up once any player has held it (filing into a folder
        // requires holding it first). Despawned documents no longer block the verdict.
        for (int i = _paperworkAwaitingPickup.Count - 1; i >= 0; i--)
        {
            PickableObject doc = _paperworkAwaitingPickup[i];
            if (doc == null || !doc.IsSpawned || doc.IsHeld ||
                (doc is FolderItem filed && filed.insideThisFolder != null))
            {
                // First handed-over document taken by a player → booth reaction stimulus.
                if (!_documentsTakenReported && doc != null && doc.IsSpawned && doc.IsHeld)
                {
                    _documentsTakenReported = true;
                    suspectCharacter.GetComponent<SuspectReactionController>()?.HandleStimulus(SuspectStimulus.DocumentsTaken);
                }
                _paperworkAwaitingPickup.RemoveAt(i);
            }
        }

        return !(InspectionBench.Instance != null && InspectionBench.Instance.Pending)
               && _paperworkAwaitingPickup.Count == 0
               && Time.time - _paperworkHandedOverTime >= verdictDelayAfterPaperwork;
    }

    private void Update()
    {
        if (!IsServer) return;
        bool ready = EvaluateVerdictReadyServer();
        if (_verdictReady.Value != ready)
            _verdictReady.Value = ready;
    }

    private ulong _currentSuspectNetworkObjectId = ulong.MaxValue;
    private bool _currentSuspectInitialized = false;

    /// <summary>
    /// True when the current suspect slot was flagged as fully mutated by
    /// <see cref="DailySuspectManager.IsFullMutantSlot"/>. Read by <see cref="SayEntryDialogue"/>
    /// to replace the normal entry bark with the scripted full-mutant cutscene.
    /// Server-side only — set in <see cref="SpawnSuspectServer"/> and consumed in
    /// <see cref="SayEntryDialogue"/>.
    /// </summary>
    private bool _currentSuspectIsFullMutant = false;

    /// <summary>
    /// True while the current lineup slot is a full-mutant suspect whose booth encounter has not
    /// yet resolved. Unlike <see cref="_currentSuspectIsFullMutant"/> (consumed when the cutscene
    /// starts), this stays set until <see cref="OnMutantIntruderComplete"/>, so a full mutant is
    /// counted as processed exactly once. Mutant intruders never set it. Server-side only.
    /// </summary>
    private bool _fullMutantEncounterPending = false;

    /// <summary>
    /// True while a lineup mutant intruder's booth encounter has not yet resolved. Mutant
    /// intruders count toward <see cref="DailySuspectManager.TotalSuspectsThisShift"/>, so
    /// <see cref="OnMutantIntruderComplete"/> tallies them as processed exactly once.
    /// Server-side only.
    /// </summary>
    private bool _mutantIntruderEncounterPending = false;

    /// <summary>
    /// True when the current full-mutant suspect already had their full-mutant conversation on an
    /// earlier visit. On arrival they skip the booth-ready wait, entry dialogue and paperwork and
    /// attack the window immediately, like a regular mutant intruder. Server-side only.
    /// </summary>
    private bool _currentSuspectIsReturningFullMutant = false;
    FolderController spawnedFolder;

    public UnityAction OnTakeFolder;
    int accuracyOfLastSuspectFolder = 0;

    // Category-level scoring results — populated by CalculateCategoryScores, consumed by PayOutResults.
    private int _categoriesCorrect = 0;       // player checked the box AND the category has active anomalies
    private int _categoriesFalsePositive = 0; // player checked the box but NO anomalies in that category
    private int _categoriesMissed = 0;        // category has active anomalies but player did NOT check it
    private int _totalActiveCategories = 0;   // categories that have at least one active anomaly

    /// <summary>
    /// Type-name strings (e.g. "PhysicalAnomaly") for every category the player correctly identified.
    /// Populated by CalculateCategoryScores; used by PayOutResults to gate evidence bonuses.
    /// </summary>
    private readonly HashSet<string> _correctCategoryTypeNames = new HashSet<string>();

    /// <summary>
    /// Type-name strings for every category with at least one active anomaly on the suspect.
    /// Populated by CalculateCategoryScores; used by PayOutResults to detect false evidence.
    /// </summary>
    private readonly HashSet<string> _activeCategoryTypeNames = new HashSet<string>();

    // Individual symptom (anomaly instance) counts for the post-verdict popup — populated by
    // CalculateCategoryScores. Distinct from the category-level fields above: a single checked
    // category box can cover multiple active anomaly instances, and the popup should reflect
    // the actual number of symptoms present/found rather than the number of category checkboxes.
    private int _symptomsFound = 0;
    private int _symptomsTotal = 0;

    [Header("Coupon Payouts")]
    [Tooltip("Fixed coupons for a perfect inspection: every active category identified with no false claims (a clean suspect with nothing ticked also counts). Not scaled by the earnings multiplier.")]
    [SerializeField] int couponPerfectAnomaliesBonus = 5;
    [Tooltip("Coupons awarded at 100% checklist accuracy; the payout is accuracy x this x the earnings multiplier. Accuracy = correct / (active categories + falsely ticked categories), so false ticks lower it. There is no flat base reward.")]
    [SerializeField] int couponMaxPercentBonus = 8;
    [Tooltip("Coupons per evidence item filed for a correctly identified category, scaled by evidence accuracy (correct items / (correct + items for categories the suspect doesn't have)).")]
    [SerializeField] int couponPerEvidenceItem = 1;
    [Tooltip("Reward multiplier applied to the accuracy reward and evidence bonus (not the fixed perfect bonus). With a 10-coupon accuracy reward, 2.5 pays 25 at 100% accuracy (30 with the perfect bonus).")]
    [SerializeField, Min(0f)] float couponEarningsMultiplier = 2.5f;

    /// <summary>Rounds a coupon amount half away from zero.</summary>
    private static int RoundCoupons(float amount) =>
        (int)System.Math.Round(amount, System.MidpointRounding.AwayFromZero);
    
    private void Awake()
    {
        Instance = this;

        if (suspectCam != null)
            suspectCam.SetActive(false);
    }

    /// <summary>
    /// Points the current suspect's <see cref="FLookAnimator"/> at the main camera. Runs
    /// independently on every machine (see <see cref="NotifySuspectArrivedClientRpc"/>).
    /// </summary>
    public void EnableLook()
    {
        if (suspectCharacter == null) return;
        if (suspectCharacter.lookAnimator == null) return;

        Camera mainCamera = Camera.main;
        if (mainCamera == null) return;

        suspectCharacter.lookAnimator.ObjectToFollow = mainCamera.transform;
    }

    public void NextSuspect()
    {
        if (!IsServer) return;

        ShiftManager.NextSuspectReadyForBell = false;
        StartCoroutine(WaitAndSpawnNextSuspect());
    }

    IEnumerator WaitAndSpawnNextSuspect()
    {
        // No inter-suspect delay — next character spawns in the following frame.
        yield return null;
        suspectIndex.Value += 1;

        if (ForceNextSuspectMutant)
        {
            ForceNextSuspectMutant = false;
            if (dailySuspectManager.TryGetRandomMutant(out MutantSuspectBehaviour forcedPrefab, out MutantIntruderData forcedData))
            {
                if (SpawnMutantIntruderServer(spawnPos.position, spawnPos.rotation, forcedPrefab, forcedData))
                    yield break;

                Debug.LogWarning("[SuspectController] ForceNextSuspectMutant: forced mutant spawn failed — falling back to the normal retry loop below.");
            }
            else
            {
                Debug.LogWarning("[SuspectController] ForceNextSuspectMutant: no mutant available in pool — falling back to normal suspect.");
            }
        }

        // Day 1-only scripted characters (Vlad, the Soldier) must never take a slot on any other day.
        // Drop the stale intercept and fall through to the normal lineup spawn for this slot.
        if (InterceptNextSuspectSpawn != null && InterceptNextSuspectSpawn == _day1OnlyIntercept && !IsDay1Active())
            ClearDay1OnlyIntercept();

        // Check for a scripted event intercept (e.g. Alexei on Day 1).
        // Consumed before the mutant/regular spawn so no character spawns for this slot.
        if (InterceptNextSuspectSpawn != null)
        {
            var intercept = InterceptNextSuspectSpawn;
            InterceptNextSuspectSpawn = null;
            Debug.Log($"[SuspectController] Intercepting suspect spawn at index {suspectIndex.Value} — scripted event.");
            dailySuspectManager.PreserveGuaranteedSuspectFromIntercept(suspectIndex.Value);
            intercept.Invoke();
            yield break;
        }

        // The switch is armed the instant the shift is clocked in, but today's lineup is only
        // built ~3s later (DailySuspectManager.PopulateShiftCharacters on OnShiftStart). Wait for
        // it — otherwise an early press reads a stale/empty lineup, the spawn fails on the
        // "last" slot, and MarkSuspectsComplete fires Dusk (e.g. Day 2's out-back sequence) at
        // clock-in.
        if (!dailySuspectManager.IsLineupPopulated)
        {
            Debug.Log("[SuspectController] Next suspect requested before today's lineup was populated — waiting for it.");
            float timeoutAt = Time.time + 10f;
            yield return new WaitUntil(() => dailySuspectManager.IsLineupPopulated || Time.time >= timeoutAt);

            if (!dailySuspectManager.IsLineupPopulated)
            {
                Debug.LogError("[SuspectController] Lineup still not populated after 10s — re-arming the switch instead of ending the shift.");
                suspectIndex.Value -= 1;
                ShiftManager.Instance?.SetNextSuspectReady();
                yield break;
            }
        }

        // Cheat: overwrite this slot with a specific character (e.g. "Force Nona Next").
        if (ForceNextSuspectData != null)
        {
            SuspectData forced = ForceNextSuspectData;
            ForceNextSuspectData = null;
            if (!dailySuspectManager.ForceSuspectIntoSlot(suspectIndex.Value, forced))
                Debug.LogWarning($"[SuspectController] ForceNextSuspectData: lineup slot {suspectIndex.Value} is out of range — '{forced.name}' was not forced.");
        }

        // Keep trying subsequent lineup slots if a spawn attempt fails for any reason (bad data,
        // missing prefab/NetworkObject, etc.) instead of silently dead-ending the shift — the game
        // flow depends on suspects being processed, so a single bad slot must never permanently
        // block the booth. Bounded by the remaining lineup slots so we can't spin forever.
        int maxAttempts = Mathf.Max(1, dailySuspectManager.TotalLineupSlotsThisShift - suspectIndex.Value + 1);
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            bool spawned;
            if (dailySuspectManager.IsMutantSlot(suspectIndex.Value, out MutantSuspectBehaviour mutantPrefab, out MutantIntruderData mutantData))
                spawned = SpawnMutantIntruderServer(spawnPos.position, spawnPos.rotation, mutantPrefab, mutantData);
            else if (dailySuspectManager.IsDoppelgangerSlot(suspectIndex.Value, out DoppelgangerData doppelgangerData))
                spawned = SpawnDoppelgangerServer(suspectIndex.Value, spawnPos.position, spawnPos.rotation, doppelgangerData);
            else
                spawned = SpawnSuspectServer(suspectIndex.Value, spawnPos.position, spawnPos.rotation);

            if (spawned)
                yield break;

            if (suspectIndex.Value >= dailySuspectManager.TotalLineupSlotsThisShift - 1)
            {
                Debug.LogWarning("[SuspectController] Spawn attempt failed on the last lineup slot — treating the shift's suspects as processed instead of blocking the booth.");
                ShiftManager.Instance?.MarkSuspectsComplete();
                yield break;
            }

            Debug.LogWarning($"[SuspectController] Spawn attempt failed at lineup index {suspectIndex.Value} — retrying with the next suspect instead of blocking the booth.");
            suspectIndex.Value += 1;
        }

        Debug.LogError("[SuspectController] Exhausted all retry attempts without spawning a suspect — marking the shift's suspects as processed so the game can continue.");
        ShiftManager.Instance?.MarkSuspectsComplete();
    }

    [SerializeField] private DailySuspectManager dailySuspectManager;
    /// <summary>Returns true if a suspect was successfully spawned for this lineup slot.</summary>
    private bool SpawnSuspectServer(int lineupIndex, Vector3 position, Quaternion rotation)
    {
        if (!IsServer) return false;

        if (lineupIndex < 0 || lineupIndex >= dailySuspectManager.shiftSuspects.Count)
        {
            Debug.LogError($"[SuspectController] SpawnSuspectServer: lineupIndex {lineupIndex} is out of range " +
                            $"(shiftSuspects.Count = {dailySuspectManager.shiftSuspects.Count}).");
            return false;
        }

        SuspectData suspectData = dailySuspectManager.shiftSuspects[lineupIndex];
        if (suspectData == null)
        {
            Debug.LogError($"[SuspectController] Null SuspectData at lineup index {lineupIndex} — expected a mutant slot branch.");
            return false;
        }

        SuspectCharacter suspectPrefab = suspectData.CharacterPrefab;
        
        if (suspectPrefab == null)
        {
            Debug.LogError($"Could not resolve suspect prefab from SuspectRecord at lineup index {lineupIndex}.");
            return false;
        }

        GameObject spawnedSuspect = Instantiate(suspectPrefab.gameObject, position, rotation);
        InjectLegacyDependencies(spawnedSuspect);
        NetworkObject netObj = spawnedSuspect.GetComponent<NetworkObject>();

        if (netObj == null)
        {
            Debug.LogError($"Spawned suspect prefab '{spawnedSuspect.name}' is missing a NetworkObject.");
            Destroy(spawnedSuspect);
            return false;
        }

        // Pre-check full-mutant state BEFORE Spawn() so MutantEnemy.OnNetworkSpawn never
        // auto-calls InitialiseServer(). ForceNextSuspectAsFullMutant is intentionally only
        // peeked here — the existing block below is responsible for consuming it.
        bool preCheckFullMutant = dailySuspectManager.IsFullMutantSlot(lineupIndex, out _)
                                  || ForceNextSuspectAsFullMutant;
        if (preCheckFullMutant)
        {
            var preEnemy = spawnedSuspect.GetComponent<MutantEnemy>();
            preEnemy?.DisableAutoInit();
        }

        netObj.Spawn();

        suspectCharacter = spawnedSuspect.GetComponent<SuspectCharacter>();

        if (ForceNextSuspectClean)
        {
            ForceNextSuspectClean = false;
            suspectCharacter.InitializeClean();
        }
        else if (ForceNextSuspectAnomalyTypes != null && ForceNextSuspectAnomalyTypes.Count > 0)
        {
            List<string> types = ForceNextSuspectAnomalyTypes;
            ForceNextSuspectAnomalyTypes = null;
            suspectCharacter.InitializeWithForcedAnomalyTypes(types);
        }
        else if (ForceNextSuspectAnomalyCount >= 0)
        {
            int count = ForceNextSuspectAnomalyCount;
            ForceNextSuspectAnomalyCount = -1;
            suspectCharacter.InitializeWithExactAnomalyCount(count);
        }
        else if (dailySuspectManager.IsReplacementSlot(lineupIndex))
        {
            suspectCharacter.InitializeAsReplacement();
        }
        else
        {
            // DayBase.GuaranteedKillVerdictSuspects: promoted suspects spawn in the Eliminate band.
            int forcedScore = dailySuspectManager.IsGuaranteedKillVerdictSuspect(suspectData)
                ? DailySuspectManager.KillVerdictInfectionScore
                : -1;
            suspectCharacter.InitializeByInfectionStage(forcedScore);
        }

        // If this slot is fully mutated, swap to the mutant mesh on all clients.
        bool isFullMutant = dailySuspectManager.IsFullMutantSlot(lineupIndex, out _);

        // Debug override — bypasses the IsConfigured (boothCutscene != null) check.
        if (!isFullMutant && ForceNextSuspectAsFullMutant)
        {
            ForceNextSuspectAsFullMutant = false;
            isFullMutant = true;
        }

        _roofCandidate = !isFullMutant && !ForceNextSuspectSkipEntryDialogue ? suspectCharacter : null;
        _currentSuspectIsFullMutant = isFullMutant;
        _fullMutantEncounterPending = isFullMutant;
        _currentSuspectIsReturningFullMutant = isFullMutant && dailySuspectManager.IsReturningFullMutantSlot(lineupIndex);
        if (isFullMutant)
        {
            suspectCharacter.ActivateFullMutantForm();
            // Inject booth references so BeginMutantBehavior can hand off to
            // MutantSuspectBehaviour.BeginAtStandPos after the cutscene ends.
            suspectCharacter.SetupFullMutantWindowBreach(
                standPos, despawnPos, climbThroughTargetPos, shutterController, this);

            // Returning full mutants are pure threats: no conversation, questions or paperwork.
            if (_currentSuspectIsReturningFullMutant)
                suspectCharacter.SetInteractionLockedServer(true);
        }

        _currentSuspectNetworkObjectId = netObj.NetworkObjectId;
        _currentSuspectInitialized = false;

        TryInitializeCurrentSuspect();
        AssignReferencesClientRpc(netObj.NetworkObjectId);
        return true;
    }

    /// <summary>
    /// Introduces a scene-placed <see cref="SuspectCharacter"/> into the suspect flow.
    /// The character's GameObject must already be active at scene load — NGO only registers
    /// in-scene-placed NetworkObjects for GlobalObjectIdHash resolution when they are active at
    /// scene load, so an inactive scene object never receives its spawn message on clients that
    /// aren't the host. To keep the character hidden until now, enable
    /// <see cref="SuspectCharacter"/>'s <c>_hiddenUntilRevealed</c> flag instead of deactivating
    /// the GameObject; this method calls <see cref="SuspectCharacter.RevealVisuals"/> to show it
    /// (replicated to all clients) before teleporting it into place.
    /// The character is then teleported to the spawn point and runs the standard DOTween
    /// walk-in and arrival sequence, firing <see cref="OnSuspectArrived"/> exactly as a
    /// normally-spawned suspect would.
    /// Must only be called on the server, typically via <see cref="InterceptNextSuspectSpawn"/>.
    /// </summary>
    public void IntroduceSceneSuspect(SuspectCharacter character)
    {
        if (!IsServer) return;

        if (character == null)
        {
            Debug.LogError("[SuspectController] IntroduceSceneSuspect: character is null.");
            return;
        }

        InjectLegacyDependencies(character.gameObject);
        _fullMutantEncounterPending = false;
        _mutantIntruderEncounterPending = false;
        _currentSuspectIsReturningFullMutant = false;
        NetworkObject netObj = character.GetComponent<NetworkObject>();
        if (netObj == null)
        {
            Debug.LogError($"[SuspectController] IntroduceSceneSuspect: '{character.name}' is missing a NetworkObject component.");
            return;
        }

        // Activate as a fallback safety net — this should already be true. A scene-placed
        // NetworkObject that is inactive at scene load never registers with NGO's scene-object
        // table on non-host clients, so activating it here only fixes the host's own view.
        if (!character.gameObject.activeSelf)
        {
            Debug.LogWarning($"[SuspectController] IntroduceSceneSuspect: '{character.name}' was inactive at scene load. " +
                              "Its NetworkObject may not be registered on non-host clients — keep it active and use " +
                              "SuspectCharacter._hiddenUntilRevealed to hide it instead.");
            character.gameObject.SetActive(true);
        }

        if (!netObj.IsSpawned)
            netObj.Spawn();

        // Make the character visible/interactable again if it started hidden (see
        // SuspectCharacter._hiddenUntilRevealed) — replicated to all clients.
        character.RevealVisuals();

        // Teleport to spawn point. NetworkTransform syncs the new position to clients.
        character.transform.position = spawnPos.position;
        character.transform.rotation = spawnPos.rotation;

        suspectCharacter = character;
        _currentSuspectNetworkObjectId = netObj.NetworkObjectId;
        _currentSuspectInitialized = true;

        character.InitializeClean();

        // Tell clients which NetworkObject is the current suspect.
        AssignReferencesClientRpc(netObj.NetworkObjectId);

        // Run the standard walk-in (DOTween to standPos → ArrivedAtPosition → OnSuspectArrived).
        InitiateSuspect();

        Debug.Log($"[SuspectController] IntroduceSceneSuspect: '{character.name}' activated and walking to window.");
    }

    /// <summary>
    /// Forces <see cref="suspectIndex"/> to the given value.
    /// Debug use only — call from <see cref="DebugConsole"/> before <see cref="NextSuspect"/>
    /// to inject a specific slot index, bypassing the normal sequential spawn chain.
    /// </summary>
    public void DebugSetSuspectIndex(int index)
    {
        if (!IsServer) return;
        suspectIndex.Value = index;
        Debug.Log($"[SuspectController] Debug: suspectIndex forced to {index}.");
    }

    /// <summary>
    /// Spawns the given <see cref="SuspectCharacter"/> prefab as a scripted suspect,
    /// bypassing the <see cref="DailySuspectManager"/> lineup entirely. The character
    /// goes through the full walk-in and arrival flow exactly as a normally-scheduled
    /// suspect. The character is always initialized clean (no anomalies).
    /// Pair with <see cref="ForceNextSuspectNoPaperwork"/> to suppress document hand-off.
    /// Must only be called on the server, typically via <see cref="InterceptNextSuspectSpawn"/>.
    /// </summary>
    public void SpawnScriptedSuspect(SuspectCharacter prefab)
    {
        if (!IsServer) return;

        if (prefab == null)
        {
            Debug.LogError("[SuspectController] SpawnScriptedSuspect: prefab is null.");
            return;
        }

        GameObject spawnedSuspect = Instantiate(prefab.gameObject, spawnPos.position, spawnPos.rotation);
        InjectLegacyDependencies(spawnedSuspect);
        NetworkObject netObj = spawnedSuspect.GetComponent<NetworkObject>();

        if (netObj == null)
        {
            Debug.LogError($"[SuspectController] SpawnScriptedSuspect: prefab '{prefab.name}' is missing a NetworkObject component.");
            Destroy(spawnedSuspect);
            return;
        }

        // Scripted suspects use the normal SuspectCharacter flow. If the prefab also carries
        // dormant mutant components, they must not auto-initialize during NetworkObject.Spawn().
        spawnedSuspect.GetComponent<MutantEnemy>()?.DisableAutoInit();

        netObj.Spawn();

        suspectCharacter = spawnedSuspect.GetComponent<SuspectCharacter>();
        suspectCharacter.InitializeClean();

        _currentSuspectNetworkObjectId = netObj.NetworkObjectId;
        _currentSuspectInitialized = false;

        TryInitializeCurrentSuspect();
        AssignReferencesClientRpc(netObj.NetworkObjectId);
    }

    /// <summary>
    /// Spawns a doppelganger using the target suspect's prefab and flags it via
    /// <see cref="SuspectCharacter.InitializeAsDoppelganger"/>. The prefab is the same
    /// as a normal civilian — doppelganger identity is carried by the DoppelgangerData.
    /// </summary>
    private bool SpawnDoppelgangerServer(int lineupIndex, Vector3 position, Quaternion rotation, DoppelgangerData doppelgangerData)
    {
        if (!IsServer) return false;

        SuspectData targetData = doppelgangerData.targetSuspect;
        SuspectCharacter suspectPrefab = targetData.CharacterPrefab;

        if (suspectPrefab == null)
        {
            Debug.LogError($"[SuspectController] DoppelgangerData '{doppelgangerData.name}' targetSuspect has no CharacterPrefab — cannot spawn doppelganger at lineup index {lineupIndex}.");
            return false;
        }

        GameObject spawnedSuspect = Instantiate(suspectPrefab.gameObject, position, rotation);
        InjectLegacyDependencies(spawnedSuspect);
        NetworkObject netObj = spawnedSuspect.GetComponent<NetworkObject>();

        if (netObj == null)
        {
            Debug.LogError($"[SuspectController] Doppelganger prefab '{spawnedSuspect.name}' is missing a NetworkObject.");
            Destroy(spawnedSuspect);
            return false;
        }

        if (ForceNextSuspectAsFullMutant)
            spawnedSuspect.GetComponent<MutantEnemy>()?.DisableAutoInit();

        netObj.Spawn();

        suspectCharacter = spawnedSuspect.GetComponent<SuspectCharacter>();
        suspectCharacter.InitializeAsDoppelganger(doppelgangerData);
        _currentSuspectIsReturningFullMutant = false;

        if (ForceNextSuspectAsFullMutant)
        {
            ForceNextSuspectAsFullMutant = false;
            _currentSuspectIsFullMutant = true;
            _fullMutantEncounterPending = true;
            suspectCharacter.ActivateFullMutantForm();
            suspectCharacter.SetupFullMutantWindowBreach(
                standPos, despawnPos, climbThroughTargetPos, shutterController, this);
        }
        else
        {
            _currentSuspectIsFullMutant = false;
            _fullMutantEncounterPending = false;
        }

        _currentSuspectNetworkObjectId = netObj.NetworkObjectId;
        _currentSuspectInitialized = false;

        TryInitializeCurrentSuspect();
        AssignReferencesClientRpc(netObj.NetworkObjectId);
        return true;
    }

    public void InjectLegacyDependencies(GameObject root)
    {
        if (legacyGameObjectInjector == null)
        {
            Debug.LogWarning("[SuspectController] LegacyGameObjectInjector was not injected; spawned suspect services will be unavailable.", this);
            return;
        }

        legacyGameObjectInjector.Inject(root);
    }

    [ClientRpc]
    private void AssignReferencesClientRpc(ulong networkObjectId)
    {
        if (IsServer)
            return;

        StartCoroutine(WaitForSpawnAndAssign(networkObjectId));
    }

    private IEnumerator WaitForSpawnAndAssign(ulong networkObjectId)
    {
        while (NetworkManager.Singleton == null ||
               NetworkManager.Singleton.SpawnManager == null ||
               !NetworkManager.Singleton.SpawnManager.SpawnedObjects.ContainsKey(networkObjectId))
        {
            yield return null;
        }

        NetworkObject netObj = NetworkManager.Singleton.SpawnManager.SpawnedObjects[networkObjectId];
        suspectCharacter = netObj.GetComponent<SuspectCharacter>();
        _currentSuspectNetworkObjectId = networkObjectId;
    }

    private void TryInitializeCurrentSuspect()
    {
        if (!IsServer) return;
        if (suspectCharacter == null) return;

        NetworkObject netObj = suspectCharacter.GetComponent<NetworkObject>();
        if (netObj == null) return;

        if (_currentSuspectInitialized && netObj.NetworkObjectId == _currentSuspectNetworkObjectId)
            return;

        _currentSuspectNetworkObjectId = netObj.NetworkObjectId;
        _currentSuspectInitialized = true;

        InitiateSuspect();
    }

    private void InitiateSuspect()
    {
        if (suspectCharacter == null)
        {
            Debug.LogWarning("InitiateSuspect called with null suspectCharacter.");
            return;
        }

        // Consume the one-time override, falling back to the default stand position.
        _activeStandPos = NextSuspectStandPosOverride != null ? NextSuspectStandPosOverride : standPos;
        NextSuspectStandPosOverride = null;

        // Not shootable/woundable yet — only becomes true once ArrivedAtPosition fires below.
        suspectCharacter.SetIsAtBooth(false);
        // Not interactable (talk/item use/reticle) until they reach the booth.
        suspectCharacter.SetWalkingToBoothServer(true);
        // A suspect whose forced intro will start on arrival offers no "[E] Talk" (and can't open
        // the question conversation) until that intro is running. Cleared in SayEntryDialogue
        // when no forced intro ends up intercepting.
        suspectCharacter.SetForcedIntroStateServer(
            SuspectEncounterManager.HasUnplayedForcedIntro(suspectCharacter)
                ? SuspectCharacter.ForcedIntroState.Pending
                : SuspectCharacter.ForcedIntroState.None);

        suspectCharacter.SetLocomotionState(true);
        // Walk straight to the booth stand position via DOTween rather than NavMeshAgent
        // pathfinding — the tween arrival is consistent regardless of NavMesh state. The
        // entrance gate (a separate GateController from gatePos/despawnPos below, which are
        // the exit-leg waypoints used in PassSequence) auto-opens for an approaching suspect on
        // its own via its proximity check, so no explicit Open/CloseGate call is needed here.
        var bench = InspectionBench.Instance;
        if (bench != null && _activeStandPos == standPos && !_currentSuspectIsFullMutant &&
            !ForceNextSuspectNoPaperwork && suspectCharacter.Data.GivesPaperwork &&
            CampaignManager.Instance != null && InspectionBench.InForce(CampaignManager.Instance.CurrentDay))
        {
            var resident = suspectCharacter;
            resident.WalkTo(bench.approach.position, () =>
            {
                if (!resident || resident != suspectCharacter) return;
                resident.WalkTo(bench.dropPoint.position, () => StartCoroutine(LeaveBelongings(resident, bench)));
            });
            return;
        }
        WalkToWindow();
    }

    private IEnumerator LeaveBelongings(SuspectCharacter resident, InspectionBench bench)
    {
        if (!resident || resident != suspectCharacter) yield break;
        resident.SetLocomotionState(false);
        yield return resident.transform.DORotateQuaternion(bench.dropPoint.rotation, .35f).WaitForCompletion();
        if (!resident || resident != suspectCharacter) yield break;
        TriggerCurrentSuspectAnimationClientRpc("Give");
        // The Give clip reaches across the tabletop about a second in.
        yield return new WaitForSeconds(1.05f);
        if (!resident || resident != suspectCharacter) yield break;
        bench.DropOff(resident);
        yield return new WaitForSeconds(.75f);
        if (!resident || resident != suspectCharacter) yield break;
        Vector3 towardWindow = _activeStandPos.position - resident.transform.position;
        towardWindow.y = 0;
        yield return resident.transform.DORotateQuaternion(Quaternion.LookRotation(towardWindow), .45f).WaitForCompletion();
        if (!resident || resident != suspectCharacter) yield break;
        resident.SetLocomotionState(true);
        WalkToWindow();
    }

    private void WalkToWindow()
    {
        suspectCharacter.WalkTo(_activeStandPos.position + suspectCharacter.standPosOffset, ArrivedAtPosition);
    }

    /// <summary>
    /// Fires an animation trigger on the current suspect's Animator on all clients.
    /// Use for one-shot animation cues (e.g. "Give") that need to be visible to every player.
    /// </summary>
    [ClientRpc]
    public void TriggerCurrentSuspectAnimationClientRpc(string trigger)
    {
        if (suspectCharacter == null) return;
        if (suspectCharacter.animator == null) return;
        suspectCharacter.animator.SetTrigger(trigger);
    }

    /// <summary>
    /// Fired on all clients after paperwork lands on the desk.
    /// Carries the spawned IDCard and the application form PickableObject so tutorial
    /// systems can reference both documents without reading the server-only SpawnedDocuments list.
    /// </summary>
    public static event Action<IDCard, PickableObject> OnPaperworkSpawned;

    /// <summary>
    /// Fired on all clients when a suspect finishes walking to the booth window.
    /// Carries the suspect index so listeners can distinguish first vs. subsequent suspects.
    /// </summary>
    public static event Action<int> OnSuspectArrived;

    /// <summary>
    /// Fired on the server when a suspect is waiting at the booth but no player is inside.
    /// Used by <see cref="TableBell"/> to begin periodic ringing.
    /// </summary>
    public static event Action OnSuspectWaitingAtBooth;

    /// <summary>
    /// Fired on the server when the booth becomes ready — a player has entered and the
    /// suspect can begin their dialogue. Used by <see cref="TableBell"/> to stop ringing.
    /// </summary>
    public static event Action OnBoothBecameReady;

    /// <summary>
    /// Fired on the server when the current tracked suspect is despawned.
    /// Use this to clean up any effects that were started in response to
    /// <see cref="SuspectCharacter.OnSuspectPresentingUncanny"/>.
    /// </summary>
    public static event Action OnCurrentSuspectDespawned;

    private void ArrivedAtPosition()
    {
        if (suspectCharacter == null) return;

        // Now standing at the window — shootable/woundable from here on. Talk/interaction opens
        // once they've finished turning to face the window (OnRotationComplete).
        suspectCharacter.SetIsAtBooth(true);
        InspectionBench.Instance?.ArrivedAtWindow();

        // Leg animators (procedural IK) stay disabled here — they are only ever re-enabled for
        // a full-mutant's window climb-through (see MutantSuspectBehaviour), never for a normal
        // DOTween walk-in to the booth. See SuspectCharacter.Awake for why they start disabled.

        // Ensure all non-activated anomalies (including those from locked categories that
        // were skipped during the initial activation pass) have their shader state cleaned up.
        suspectCharacter.InitializeDisabledOnArrival();

        // Broadcast arrival to all clients so tutorial systems can react locally.
        NotifySuspectArrivedClientRpc(suspectIndex.Value);

        suspectCharacter.transform
            .DORotateQuaternion(_activeStandPos.rotation, 0.5f)
            .OnComplete(OnRotationComplete);

        suspectCharacter.SetLocomotionState(false);
    }

    /// <summary>
    /// Fires on every client (host included) when a suspect finishes walking to the booth
    /// window. Each machine calls <see cref="EnableLook"/> locally so the suspect's look
    /// animator targets that machine's own local player camera — a single server-side call
    /// would only ever point at the host's camera, leaving remote clients unset.
    /// </summary>
    [ClientRpc]
    private void NotifySuspectArrivedClientRpc(int index)
    {
        EnableLook();
        OnSuspectArrived?.Invoke(index);
    }

    private void OnRotationComplete()
    {
        if (suspectCharacter == null) return;

        // Walk-in (and the turn to face the window) finished — ready to be interacted with.
        suspectCharacter.SetWalkingToBoothServer(false);

        // Returning full mutant: attack the window straight away, whether or not anyone is in
        // the booth or the shutter is open — same as a regular mutant intruder.
        if (_currentSuspectIsReturningFullMutant)
        {
            suspectCharacter.SetForcedIntroStateServer(SuspectCharacter.ForcedIntroState.None);
            _currentSuspectIsReturningFullMutant = false;
            _currentSuspectIsFullMutant = false;
            ForceNextSuspectSkipEntryDialogue = false;
            ForceNextSuspectNoPaperwork = false;
            suspectCharacter.BeginMutantBehavior();
            return;
        }

        if (IsAnyPlayerInsideBooth() && IsShutterOpen())
            SayEntryDialogue();
        else
            StartCoroutine(WaitForBoothReady());
    }

    /// <summary>
    /// Returns true if at least one connected player is currently inside the booth.
    /// Runs on the server, reading the replicated IsOutside NetworkVariable.
    /// </summary>
    private bool IsAnyPlayerInsideBooth()
    {
        foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject == null) continue;

            var player = client.PlayerObject.GetComponent<PlayerInstance>();
            if (player != null && !player.IsOutside)
                return true;
        }

        return false;
    }

    /// <summary>Returns true while the booth window shutter is open.</summary>
    private bool IsShutterOpen()
    {
        return shutterController != null && shutterController.IsOpen;
    }
    /// <summary>
    /// Server-only. True when a player is inside the booth and the window shutter is open — the
    /// same condition <see cref="OnRotationComplete"/>/<see cref="WaitForBoothReady"/> require
    /// before the entry dialogue. Delayed auto-start sequences (forced intro, full-mutant
    /// cutscene) must re-check this after their settle beat, because the window can be closed
    /// during it. Returns true when no controller exists so non-booth flows are never blocked.
    /// </summary>
    public static bool IsBoothReadyForDialogue() => Instance == null || Instance.IsBoothReadyForSuspect();



    /// <summary>
    /// Polls every half-second until at least one player is inside the booth
    /// and the shutter is open, then triggers the entry dialogue.
    /// Fires <see cref="OnSuspectWaitingAtBooth"/> when no player is in the booth at the
    /// start of the wait, and <see cref="OnBoothBecameReady"/> when the condition is met.
    /// </summary>
    private IEnumerator WaitForBoothReady()
    {
        if (!IsAnyPlayerInsideBooth())
            OnSuspectWaitingAtBooth?.Invoke();

        while (!IsAnyPlayerInsideBooth() || !IsShutterOpen())
            yield return new WaitForSeconds(0.5f);

        OnBoothBecameReady?.Invoke();
        SayEntryDialogue();
    }

    private void SayEntryDialogue()
    {
        if (suspectCharacter == null) return;

        bool forceSkipEntry = ForceNextSuspectSkipEntryDialogue;
        ForceNextSuspectSkipEntryDialogue = false;

        // Full mutant path: SuspectCharacter owns the cutscene reference and the
        // BeginMutantBehavior callback — delegate entirely so no SuspectData is
        // reached from here. A full mutant never hands over paperwork; skipping the
        // entry dialogue just skips the cutscene and goes straight to the attack.
        if (_currentSuspectIsFullMutant)
        {
            _currentSuspectIsFullMutant = false;
            ForceNextSuspectNoPaperwork = false;
            if (forceSkipEntry)
                suspectCharacter.BeginMutantBehavior();
            else
                suspectCharacter.StartFullMutantCutscene();
            return;
        }

        // Suspects whose first-encounter intro is authored as "forced" pull every player into
        // it automatically on arrival — this suppresses the generic entry bark and paperwork
        // hand-off, mirroring the pre-interaction-based behaviour. Non-forced intros are left
        // for the player to start by interacting with the suspect (see SuspectCharacter.Interact).
        if (!forceSkipEntry &&
            SuspectEncounterManager.Instance != null &&
            SuspectEncounterManager.Instance.TryInterceptForcedIntroDialogue(suspectCharacter))
        {
            ForceNextSuspectNoPaperwork = false; // consumed by the intercept
            return;
        }

        // No forced intro this visit — release the Pending gate set in InitiateSuspect.
        suspectCharacter.SetForcedIntroStateServer(SuspectCharacter.ForcedIntroState.None);

        // Suspect cam is activated exclusively by ScriptedDialogueRunner for scripted sequences.

        if (!forceSkipEntry)
        {
            string entryDialogue = suspectCharacter.GetEntryDialogue();
            if (!string.IsNullOrEmpty(entryDialogue))
                DialogueManager.Instance.SayDialogue(suspectCharacter, entryDialogue);
            suspectCharacter.GetComponent<SuspectBarkController>()?.BeginBarkSchedule();
        }

        // Booth reactions run for every non-mutant suspect that reaches this point, including
        // forced-skip entries; they gate themselves on scripted sequences and IsAtBooth.
        suspectCharacter.GetComponent<SuspectReactionController>()?.BeginReactions();

        bool givesPaperwork = suspectCharacter.Data.GivesPaperwork && !ForceNextSuspectNoPaperwork;
        ForceNextSuspectNoPaperwork = false;

        if (givesPaperwork)
            suspectCharacter.GivePaperwork();
    }

    /// <summary>
    /// Activates the suspect arrival cam for <see cref="SuspectCamDuration"/> seconds on any client
    /// whose local player is currently inside the booth. Booth-inside players are also made
    /// invincible on the server for the duration so neither health nor radiation can change.
    /// Only runs on the server.
    /// </summary>
    private IEnumerator SuspectCamSequence()
    {
        var boothPlayers = GetBoothInsidePlayers();

        foreach (var player in boothPlayers)
        {
            if (player.PlayerHealth != null) player.PlayerHealth.IsInvincible = true;
            if (player.PlayerRadiation != null) player.PlayerRadiation.IsInvincible = true;
        }

        ToggleSuspectCamClientRpc(true);

        yield return new WaitForSeconds(SuspectCamDuration);

        ToggleSuspectCamClientRpc(false);

        foreach (var player in boothPlayers)
        {
            if (player.PlayerHealth != null) player.PlayerHealth.IsInvincible = false;
            if (player.PlayerRadiation != null) player.PlayerRadiation.IsInvincible = false;
        }
    }

    /// <summary>Returns all connected players currently inside the booth.</summary>
    private List<PlayerInstance> GetBoothInsidePlayers()
    {
        var result = new List<PlayerInstance>();

        if (NetworkManager.Singleton == null)
            return result;

        foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject == null) continue;

            var player = client.PlayerObject.GetComponent<PlayerInstance>();
            if (player != null && !player.IsOutside)
                result.Add(player);
        }

        return result;
    }

    /// <summary>Toggles the suspect arrival cam on clients where the local player is in the booth.</summary>
    [ClientRpc]
    private void ToggleSuspectCamClientRpc(bool active)
    {
        // Don't deactivate the cam if dialogue mode is currently holding it open.
        if (!active && DialogueChoiceSystem.IsInDialogueMode)
            return;

        var cam = GetActiveSuspectCam();

        if (active)
        {
            // Only show the suspect cam sequence for players currently in the booth.
            if (PlayerInstance.Instance == null || PlayerInstance.Instance.IsOutsideLocal)
                return;

            cam?.SetActive(true);
            PlayerTutorialUI.Instance?.ShowBarsOnly(SuspectCamDuration);
            PlayerInstance.Instance.GetComponent<PlayerInteractionController>()?.SetSuspectCamMode(true);
        }
        else
        {
            // Always clean up cam and bars — player may have moved outside during the sequence.
            cam?.SetActive(false);
            PlayerTutorialUI.Instance?.Dismiss();

            // Restore player-specific state only if still a valid local in-booth player.
            if (PlayerInstance.Instance != null && !PlayerInstance.Instance.IsOutsideLocal)
                PlayerInstance.Instance.GetComponent<PlayerInteractionController>()?.SetSuspectCamMode(false);
        }
    }

    /// <summary>
    /// Activates or deactivates the suspect cam for the local client.
    /// Called by <see cref="DialogueChoiceSystem"/> when entering or exiting dialogue mode.
    /// Resolves the camera in priority order:
    /// 1. Per-speaker cam from <see cref="ScriptedDialogueRunner.CurrentSpeakerNetId"/> (world NPCs).
    /// 2. Per-booth-suspect cam from <see cref="suspectCharacter"/> (booth window suspects).
    /// 3. Shared scene-level <see cref="suspectCam"/>.
    /// </summary>
    public void SetSuspectCamActive(bool active)
    {
        GameObject cam = ResolveCurrentDialogueSpeakerCam();
        if (cam != null)
            cam.SetActive(active);

        if (!active)
            PlayerTutorialUI.Instance?.Dismiss();
    }

    /// <summary>
    /// Resolves which suspect-cam to activate for the current dialogue session.
    /// Checks the scripted dialogue runner's current speaker first so world-NPC sequences
    /// (e.g. Vlad's Day 2 tour) use that character's per-prefab camera rather than the
    /// shared scene-level booth cam.
    /// </summary>
    private GameObject ResolveCurrentDialogueSpeakerCam()
    {
        // 1. Per-speaker cam from the active ScriptedDialogueRunner session.
        if (ScriptedDialogueRunner.Instance != null)
        {
            ulong speakerId = ScriptedDialogueRunner.Instance.CurrentSpeakerNetId;
            if (speakerId != 0 &&
                NetworkManager.Singleton?.SpawnManager?.SpawnedObjects
                    .TryGetValue(speakerId, out var netObj) == true)
            {
                var speakerChar = netObj.GetComponent<SuspectCharacter>();
                if (speakerChar?.SuspectCam != null)
                    return speakerChar.SuspectCam;
            }
        }

        // 2. Current booth suspect's own cam.
        if (suspectCharacter?.SuspectCam != null)
            return suspectCharacter.SuspectCam;

        // 3. Shared scene-level cam.
        return suspectCam;
    }

    /// <summary>Returns the best available suspect cam for the current booth suspect (no dialogue context).</summary>
    private GameObject GetActiveSuspectCam()
        => (suspectCharacter?.SuspectCam != null) ? suspectCharacter.SuspectCam : suspectCam;

    public void SpawnPaperwork()
    {
        if (!IsServer) return;
        if (suspectCharacter == null)
        {
            Debug.LogWarning("[SuspectController] SpawnPaperwork: aborting — suspectCharacter is null.");
            return;
        }
        if (!suspectCharacter.Data.GivesPaperwork)
        {
            Debug.LogWarning($"[SuspectController] SpawnPaperwork: aborting — '{suspectCharacter.Data.name}' Data.GivesPaperwork is false.");
            return;
        }

        SuspectPaperworkState paperworkState = BuildPaperworkState();
        // Clients rebuild the document text in their own language from this spec; paperworkState (English) is the fallback.
        PaperworkSpec paperworkSpec = SuspectPaperworkService.BuildSpec(suspectCharacter, ShiftManager.Instance.CurrentDay, suspectIndex.Value);
        if (!paperworkState.DocumentsVisible)
        {
            Debug.LogWarning($"[SuspectController] SpawnPaperwork: aborting — BuildPaperworkState() returned DocumentsVisible=false for '{suspectCharacter.Data.name}' (likely MissingDocumentAnomaly active).");
            // The hand-over still happened (with nothing in it) — start the verdict timer so the
            // missing-documents suspect can still be judged.
            BeginVerdictGateServer();
            return;
        }

        
        Vector3 randomPos = Vector3.Lerp(documentSpawnStartPos.position, documentSpawnEndPos.position, UnityEngine.Random.Range(0f, 1f));
        randomPos.y = documentSpawnEndPos.position.y;
        NetworkObject newIDCard = Instantiate(idCard, randomPos, Quaternion.identity) as NetworkObject;
        newIDCard.Spawn();
        newIDCard.transform.position = randomPos;
        Rigidbody idCardRb = newIDCard.GetComponent<Rigidbody>();
        if (idCardRb != null) idCardRb.isKinematic = true;
        IDCard newIDCardComponent = newIDCard.GetComponent<IDCard>();
        newIDCardComponent.SetPaperworkState(paperworkState, suspectCharacter, paperworkSpec);
        newIDCardComponent.SetPaperworkSuspectServer(suspectCharacter);
        spawnedDocuments.Add(newIDCard.GetComponent<PickableObject>());
            
        randomPos = Vector3.Lerp(documentSpawnStartPos.position, documentSpawnEndPos.position, UnityEngine.Random.Range(0f, 1f));
        randomPos.y = documentSpawnEndPos.position.y;
        NetworkObject newApplicationForm = Instantiate(applicationForm, randomPos, Quaternion.identity) as NetworkObject;
        newApplicationForm.Spawn();
        newApplicationForm.transform.position = randomPos;
        Rigidbody appFormRb = newApplicationForm.GetComponent<Rigidbody>();
        if (appFormRb != null) appFormRb.isKinematic = true;
        ApplicationLetter applicationLetter = newApplicationForm.GetComponent<ApplicationLetter>();
        applicationLetter.SetPaperworkState(paperworkState, suspectCharacter.Data, paperworkSpec);
        applicationLetter.SetPaperworkSuspectServer(suspectCharacter);
        spawnedDocuments.Add(newApplicationForm.GetComponent<PickableObject>());
        // Optional cash is never part of the folder or the verdict gate.
        // A broken bribe rules out both random and forced offers, even after the return greeting.
        if (suspectCharacter.Data.CanOfferBribe && _lastBribeRoll != suspectCharacter &&
            SuspectRunRecords.Instance?.GetRecord(suspectCharacter.Data)?.RemembersBrokenBribe != true)
        {
            _lastBribeRoll = suspectCharacter;
            if (bribeEnvelope != null && (_forceNextBribe || UnityEngine.Random.Range(0, 10) == 0))
            {
                _forceNextBribe = false;
                OfferBribe();
            }
        }
        OnApplicationFormSpawned?.Invoke(applicationLetter);

        TryScheduleRoofWatcher();
        BeginVerdictGateServer(newIDCard.GetComponent<PickableObject>(), newApplicationForm.GetComponent<PickableObject>());

        NotifyPaperworkSpawnedClientRpc(
            new NetworkObjectReference(newIDCard),
            new NetworkObjectReference(newApplicationForm));
    }

    private void OfferBribe()
    {
        // Slide onto the player-facing edge of the window ledge, clear of the paperwork.
        Vector3 center = (documentSpawnStartPos.position + documentSpawnEndPos.position) * .5f;
        center.y = documentSpawnEndPos.position.y;
        Vector3 across = Vector3.ProjectOnPlane(documentSpawnEndPos.position - center, Vector3.up).normalized;
        Vector3 towardPlayer = Vector3.Cross(Vector3.up, across);
        Quaternion flat = Quaternion.LookRotation(Vector3.up, -towardPlayer);
        Envelope offer = Instantiate(bribeEnvelope, center, flat);
        offer.NetworkObject.Spawn();
        offer.GetComponent<Rigidbody>().isKinematic = true;
        offer.OfferAtWindow(suspectCharacter, center + towardPlayer * .18f);
    }

    private SuspectPaperworkState BuildPaperworkState()
    {
        IEnumerable<Texture> idPhotoPool = dailySuspectManager != null
            ? dailySuspectManager.GetIdPhotoPool()
            : DailySuspectManager.Instance != null ? DailySuspectManager.Instance.GetIdPhotoPool() : null;

        if (suspectPaperworkService != null)
            return suspectPaperworkService.BuildForSuspect(suspectCharacter, ShiftManager.Instance.CurrentDay, suspectIndex.Value, idPhotoPool);

        SuspectPaperworkModel fallbackModel = new SuspectPaperworkModel();
        SuspectPaperworkService fallbackService = new SuspectPaperworkService(fallbackModel);
        SuspectPaperworkState state = fallbackService.BuildForSuspect(suspectCharacter, ShiftManager.Instance.CurrentDay, suspectIndex.Value, idPhotoPool);
        fallbackModel.Dispose();
        return state;
    }

    /// <summary>
    /// Broadcasts to all clients that paperwork has landed on the desk.
    /// Passes references to both documents so tutorial systems can lock/unlock them locally.
    /// </summary>
    [ClientRpc]
    private void NotifyPaperworkSpawnedClientRpc(NetworkObjectReference idCardRef, NetworkObjectReference appFormRef)
    {
        StartCoroutine(ResolvePaperworkSpawnedRpc(idCardRef, appFormRef));
    }

    /// <summary>
    /// Resolves the <see cref="NetworkObjectReference"/>s for the spawned paperwork and fires
    /// <see cref="OnPaperworkSpawned"/>. Retries for up to 3 frames because NGO may deliver
    /// the spawn-object message and the ClientRpc in the same transport batch; the client can
    /// process the RPC before it registers the spawned object, causing TryGet to return false
    /// on the first attempt.
    /// </summary>
    private IEnumerator ResolvePaperworkSpawnedRpc(NetworkObjectReference idCardRef, NetworkObjectReference appFormRef)
    {
        const int MaxAttempts = 4;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (idCardRef.TryGet(out NetworkObject idCardObj))
            {
                if (attempt > 0)
                    Debug.Log($"[SuspectController] NotifyPaperworkSpawnedClientRpc: resolved IDCard after {attempt} frame(s).");

                IDCard card = idCardObj.GetComponent<IDCard>();

                PickableObject appForm = null;
                if (appFormRef.TryGet(out NetworkObject appFormObj))
                    appForm = appFormObj.GetComponent<PickableObject>();

                OnPaperworkSpawned?.Invoke(card, appForm);
                yield break;
            }

            Debug.LogWarning($"[SuspectController] NotifyPaperworkSpawnedClientRpc: TryGet failed on attempt {attempt + 1}/{MaxAttempts} — waiting a frame.");
            yield return null;
        }

        Debug.LogError("[SuspectController] NotifyPaperworkSpawnedClientRpc: could not resolve IDCard NetworkObjectReference after max retries. OnPaperworkSpawned will NOT fire on this client.");
    }

    public void RespondToDialogueChoice(int choiceIndex)
    {
        if (suspectCharacter == null) return;
        // A question asked just before the verdict must not be answered after it.
        if (suspectCharacter.IsVerdictClosed) return;

        string response = suspectCharacter.GetQuestionResponse(choiceIndex);
        if (response == null) return;

        DialogueManager.Instance.SayDialogue(suspectCharacter, response);
    }
    
    public void Pass()
    {
        if (!IsServer) return;
        StartCoroutine(PassSequence());
    }

    /// <summary>
    /// Picks and speaks a randomised exit line for the given verdict.
    /// For Quarantined and Killed, pulls from the flat random-pool fields on SuspectData
    /// when they are populated, falling back to the per-verdict exit dialogue arrays otherwise.
    /// </summary>
    void SayExitDialogue(SuspectCharacter suspectCharacter, SuspectData.Verdict verdict)
    {
        SuspectData data = suspectCharacter.Data;
        string[] exitDialogues;

        if (verdict == SuspectData.Verdict.Quarantined && data.quarantineExitLines?.Length > 0)
            exitDialogues = data.quarantineExitLines;
        else if (verdict == SuspectData.Verdict.Killed && data.killExitLines?.Length > 0)
            exitDialogues = data.killExitLines;
        else if (verdict == SuspectData.Verdict.Quarantined)
            exitDialogues = data.exitDialoguesQuarantined;
        else if (verdict == SuspectData.Verdict.Killed)
            exitDialogues = data.exitDialoguesKilled;
        else
            exitDialogues = data.exitDialoguesPassed;

        if (exitDialogues == null || exitDialogues.Length == 0)
            exitDialogues = data.exitDialoguesPassed;
        if (exitDialogues == null || exitDialogues.Length == 0)
            return;

        string exitDialogue = exitDialogues[UnityEngine.Random.Range(0, exitDialogues.Length)];
        DialogueManager.Instance.SayDialogue(suspectCharacter, exitDialogue);
    }

    /// <summary>
    /// True when the suspect currently being processed is Vlad, the scripted Day 1 tutorial
    /// suspect (always suspect index 0 on Day 1 — see <see cref="Day_01.OnSubjectProcessed"/>,
    /// which applies the same exclusion to its own "Process N subjects" HUD counter). Vlad is
    /// not a real subject and must not count toward <see cref="ShiftManager.suspectsProcessed"/>
    /// or its correct/wrong tallies.
    /// </summary>
    private bool IsScriptedDay1TutorialSuspect =>
        CampaignManager.Instance != null && CampaignManager.Instance.CurrentDay == 1 && SuspectIndex < 1;

    /// <summary>The subject that already has an end-of-shift report entry (guards duplicate entries). Server only.</summary>
    private SuspectCharacter _reportRecordedFor;

    private IEnumerator PassSequence()
    {
        if (suspectCharacter == null)
            yield break;

        if (!IsScriptedDay1TutorialSuspect)
            ShiftManager.Instance.PassedSuspect(suspectCharacter);
        SuspectRecord passRecord = SuspectRunRecords.Instance?.GetRecord(suspectCharacter.Data);
        if (passRecord != null)
        {
            int activeAnomalyCount = suspectCharacter.AnomalyController != null
                ? suspectCharacter.AnomalyController.activeAnomalies.Count
                : 0;
            populationService?.RecordContactableResidentPassed(passRecord, activeAnomalyCount);
            SuspectRunRecords.Instance.SaveRecords();
        }

        SuspectCharacter thisCharacter = suspectCharacter;

        thisCharacter.SetIsAtBooth(false);
        thisCharacter.CloseForVerdictServer();
        thisCharacter.FireAnimatorTrigger("Give");
        yield return new WaitForSeconds(1f);
        if (!thisCharacter || !thisCharacter.IsSpawned) yield break;

        CleanupSpawnedFolder();
        bool skipExit = ForceNextSuspectSkipExitDialogue;
        ForceNextSuspectSkipExitDialogue = false;
        if (!skipExit) SayExitDialogue(thisCharacter, SuspectData.Verdict.Passed);

        yield return new WaitForSeconds(2f);
        if (!thisCharacter || !thisCharacter.IsSpawned) yield break;
        thisCharacter.BeginDeparture();
        var boothGate = GameManager.Instance.GateController;
        boothGate.OpenGate();
        yield return null;
        yield return null;
        if (!thisCharacter || !thisCharacter.IsSpawned) yield break;

        thisCharacter.SetLocomotionState(true);
        bool gateArrived = false;
        thisCharacter.NavigateTo(gatePos.position, () => gateArrived = true);
        yield return new WaitUntil(() => gateArrived || !thisCharacter || !thisCharacter.IsSpawned);
        if (!thisCharacter || !thisCharacter.IsSpawned) yield break;
        thisCharacter.SetLocomotionState(false);
        departing.Add(thisCharacter);
        ShiftManager.Instance.SetNextSuspectReady();
        yield return new WaitForSeconds(2f);
        if (thisCharacter && thisCharacter.IsSpawned)
            yield return WalkPassedExit(thisCharacter, boothGate);
        departing.Remove(thisCharacter);
    }

    // The fixed lane crosses an opening in the baked perimeter. Keep the walk on the
    // authored path, independent of other NPCs' NavMesh destinations and booth state.
    private IEnumerator WalkPassedExit(SuspectCharacter walker, GateController boothGate)
    {
        const float speed = 2.2f;
        walker.SetMovementSpeed(speed);
        walker.SetLocomotionState(true);
        bool crossing = false;
        int stops = passedExitRoute ? passedExitRoute.childCount : 0;
        try
        {
            for (int i = 0; i < Mathf.Max(1, stops); i++)
            {
                Transform stop = stops == 0 ? despawnPos : passedExitRoute.GetChild(i);
                float seconds = Vector3.Distance(walker.transform.position, stop.position) / speed;
                bool finalLeg = i == stops - 1 || stops == 0;
                float fadeAt = Time.time + seconds - SuspectCharacter.DepartureFadeSeconds;
                bool arrived = false;
                walker.WalkTo(stop.position, () => arrived = true);
                float deadline = Time.time + seconds + 4f;
                while (walker && walker.IsSpawned && !arrived && Time.time < deadline)
                {
                    if (finalLeg && Time.time >= fadeAt)
                    {
                        walker.FadeDeparture();
                        finalLeg = false;
                    }
                    yield return null;
                }
                if (!walker || !walker.IsSpawned) yield break;
                if (!arrived)
                {
                    Debug.LogWarning($"[SuspectController] Interrupted departure at {stop.name}.");
                    break;
                }

                if (i == 0)
                {
                    boothGate.CloseGate();
                    boothGate = null;
                    if (suspectCharacter == walker)
                    {
                        suspectCharacter = null;
                        _currentSuspectInitialized = false;
                        _currentSuspectNetworkObjectId = ulong.MaxValue;
                        OnCurrentSuspectDespawned?.Invoke();
                    }
                }
                if (stop == gateApproach && pedestrianGate)
                {
                    pedestrianGate.BeginPassage(walker.transform.position);
                    crossing = true;
                }
                if (stop == gateClear && crossing)
                {
                    pedestrianGate.EndPassage();
                    crossing = false;
                }
            }
        }
        finally
        {
            if (boothGate && boothGate.IsSpawned) boothGate.CloseGate();
            if (crossing && pedestrianGate && pedestrianGate.IsSpawned) pedestrianGate.EndPassage();
        }
        if (walker && walker.IsSpawned) DespawnSuspect(walker);
    }

    /// <summary>
    /// Evaluates which of the five anomaly categories the player correctly identified via the
    /// exam-page checkboxes and populates the category scoring fields used by PayOutResults.
    /// Returns an accuracy percentage (0–100) based on correct identifications vs active categories.
    /// Must only be called on the server.
    /// </summary>
    public int CalculateCategoryScores(FolderController folder, SuspectCharacter suspectCharacter)
    {
        _categoriesCorrect = 0;
        _categoriesFalsePositive = 0;
        _categoriesMissed = 0;
        _totalActiveCategories = 0;
        _correctCategoryTypeNames.Clear();
        _activeCategoryTypeNames.Clear();
        _symptomsFound = 0;
        _symptomsTotal = 0;

        if (suspectCharacter == null)
            return 100;

        AnomalyController ac = suspectCharacter.AnomalyController;
        HashSet<string> checkedCategories = folder.GetCheckedCategoryNames();

        // The category base-class names that map directly to the exam-notebook checklists.
        string[] knownCategories =
        {
            "DocumentationAnomaly",
            "VitalsAnomaly",
            "BehaviorAnomaly",
            "PhysicalAnomaly",
            "SupernaturalAnomaly",
            "InternalAnomaly"
        };

        foreach (string category in knownCategories)
        {
            bool hasAnomaly = ac.HasActiveAnomalyOfCategory(category);
            bool wasChecked = checkedCategories.Contains(category);

            if (hasAnomaly)
            {
                _totalActiveCategories++;
                _activeCategoryTypeNames.Add(category);
            }

            if (wasChecked && hasAnomaly)
            {
                _categoriesCorrect++;
                _correctCategoryTypeNames.Add(category);
            }
            else if (wasChecked && !hasAnomaly)  _categoriesFalsePositive++;
            else if (!wasChecked && hasAnomaly)  _categoriesMissed++;
        }

        // Individual symptom counts: total is every active anomaly instance on the suspect,
        // and found is how many of those instances belong to a category the player correctly
        // identified. This is what the post-verdict popup shows (e.g. "Found 1/2 symptoms"),
        // since a suspect can have several symptoms stacked inside a single checked category.
        _symptomsTotal = ac.activeAnomalies.Count;
        foreach (Anomaly anomaly in ac.activeAnomalies)
        {
            if (AnomalyBelongsToCorrectCategory(anomaly))
                _symptomsFound++;
        }

        return Mathf.RoundToInt(GetChecklistAccuracy() * 100f);
    }

    /// <summary>
    /// Checklist accuracy (0–1) that counts false claims:
    /// correct / (active categories + falsely ticked categories).
    /// Ticking every box no longer scores 100%. With 1 active category, ticking all 5 scores 20%.
    /// A clean suspect is 100% with no ticks and 0% with any tick.
    /// </summary>
    private float GetChecklistAccuracy()
    {
        int denominator = _totalActiveCategories + _categoriesFalsePositive;
        return denominator > 0 ? (float)_categoriesCorrect / denominator : 1f;
    }

    /// <summary>
    /// Walks <paramref name="anomaly"/>'s type hierarchy up to its category base class and
    /// returns true if that category name is in <see cref="_correctCategoryTypeNames"/>.
    /// </summary>
    private bool AnomalyBelongsToCorrectCategory(Anomaly anomaly)
    {
        System.Type t = anomaly.GetType();
        while (t != null && t != typeof(Anomaly))
        {
            if (_correctCategoryTypeNames.Contains(t.Name))
                return true;
            t = t.BaseType;
        }
        return false;
    }

    // Keep for backward compat with any external callers; routes to the new implementation.
    public int CalculatePercentAccuracy(FolderController folder, SuspectCharacter suspectCharacter)
        => CalculateCategoryScores(folder, suspectCharacter);


    /// <summary>
    /// Calculates coupons from the category scoring fields, spawns them at the ATM,
    /// and broadcasts popup notifications to every connected client.
    /// Must only be called on the server after CalculateCategoryScores has run.
    /// The payout is checklist accuracy x couponMaxPercentBonus x couponEarningsMultiplier, plus the
    /// perfect bonus and the evidence bonus. There is no flat base reward. Accuracy is
    /// correct / (active + falsely ticked), so false claims lower it.
    /// The evidence bonus is scaled by evidence accuracy in the same way.
    /// The perfect-identification bonus and the evidence bonus are sent separately so each popup
    /// can name the reason it was earned.
    /// Returns the total coupons issued so the verdict can be itemized on the end-of-shift report.
    /// </summary>
    private int PayOutResults()
    {
        if (!IsServer) return 0;

        // False claims never take coupons away. They only shrink what the player earns.
        // Each reward is computed twice: "full" (as if no false claims were made) and "earned"
        // (scaled by accuracy). The difference is shown as a single negative "False Claims" popup,
        // so the popups add up to the payout.

        // Checklist accuracy (0.0 – 1.0): correct / (active + falsely ticked). False ticks lower it.
        float percentCaught = GetChecklistAccuracy();

        // Share of active categories found, ignoring false ticks. A clean suspect counts as 100%.
        float percentFound = _totalActiveCategories > 0
            ? (float)_categoriesCorrect / _totalActiveCategories
            : 1f;

        int fullPercentReward = RoundCoupons(percentFound * couponMaxPercentBonus * couponEarningsMultiplier);
        int percentReward = RoundCoupons(percentCaught * couponMaxPercentBonus * couponEarningsMultiplier);

        // Evidence accuracy: proof filed for a correctly identified category is correct, proof for a
        // category the suspect doesn't have is false. Proof for a real but unticked category counts
        // as neither. The bonus is correct items x per-item value x evidence accuracy, so filing
        // extra proof for anomalies that aren't there reduces the bonus.
        int correctEvidence = 0;
        int falseEvidence = 0;
        if (spawnedFolder != null)
        {
            System.Collections.Generic.Dictionary<AnomalyCategory, int> evidenceCounts =
                spawnedFolder.GetEvidenceCountByCategory();

            foreach (var kvp in evidenceCounts)
            {
                string typeName = kvp.Key.ToTypeName();
                if (_correctCategoryTypeNames.Contains(typeName))
                    correctEvidence += kvp.Value;
                else if (!_activeCategoryTypeNames.Contains(typeName))
                    falseEvidence += kvp.Value;
            }
        }

        int evidenceTotal = correctEvidence + falseEvidence;
        float evidenceAccuracy = evidenceTotal > 0 ? (float)correctEvidence / evidenceTotal : 1f;
        int fullEvidenceBonus = RoundCoupons(correctEvidence * couponPerEvidenceItem * couponEarningsMultiplier);
        int evidenceBonus = RoundCoupons(correctEvidence * couponPerEvidenceItem * evidenceAccuracy * couponEarningsMultiplier);

        // Coupons forfeited to false claims (shown as a negative popup; never taken from the player).
        int falseClaimCount = _categoriesFalsePositive + falseEvidence;
        int falseClaimForfeit = Mathf.Max(0, fullPercentReward - percentReward)
                              + Mathf.Max(0, fullEvidenceBonus - evidenceBonus);

        // Perfect bonus (fixed, unscaled): every active category found, no false ticks, and no false
        // evidence. A clean suspect with nothing ticked and no false evidence also counts as perfect.
        int perfectBonusAmount = (_categoriesCorrect == _totalActiveCategories
                                  && _categoriesFalsePositive == 0
                                  && falseEvidence == 0)
            ? couponPerfectAnomaliesBonus
            : 0;

        // Payout = accuracy x reward x multiplier, plus the perfect bonus (and evidence bonus).
        // There is no flat base reward, and every component is non-negative.
        int totalCoupons = percentReward + perfectBonusAmount + evidenceBonus;

        int couponsDispensed = 0;
        if (ATM.Instance != null)
            couponsDispensed = ATM.Instance.SpawnCoupons(totalCoupons);
        else
            Debug.LogError("[SuspectController] ATM.Instance is null — verdict payout coupons not dispensed.");

        Debug.Log(
            $"Payout — Correct categories: {_categoriesCorrect}/{_totalActiveCategories}, " +
            $"Checklist accuracy: {percentCaught:P0}, False positives: {_categoriesFalsePositive}, " +
            $"Evidence: {correctEvidence} correct / {falseEvidence} false ({evidenceAccuracy:P0}), " +
            $"Earnings x{couponEarningsMultiplier:0.##}, " +
            $"Percent reward: +{percentReward} (of {fullPercentReward}), Perfect bonus: +{perfectBonusAmount}, " +
            $"Evidence bonus: +{evidenceBonus} (of {fullEvidenceBonus}), " +
            $"False claims: {falseClaimCount} (forfeited {falseClaimForfeit}), Total: {totalCoupons}");

        // Popups show the full rewards, then the forfeit, so they add up to the earned amounts.
        ShowScoringResultsClientRpc(
            fullPercentReward,
            _symptomsFound,
            _symptomsTotal,
            perfectBonusAmount,
            fullEvidenceBonus,
            falseClaimCount,
            falseClaimForfeit,
            totalCoupons);

        // What the ATM actually paid (after the checkpoint integrity multiplier, or 0 without power).
        return couponsDispensed;
    }

    [ClientRpc]
    private void ShowScoringResultsClientRpc(
        int anomalyAmount,
        int symptomsFound,
        int symptomsTotal,
        int perfectBonusAmount,
        int evidenceBonusAmount,
        int falseClaimCount,
        int falseClaimForfeit,
        int totalCoupons)
    {
        StartCoroutine(ShowCashPopUpSequence(anomalyAmount, symptomsFound, symptomsTotal, perfectBonusAmount,
            evidenceBonusAmount, falseClaimCount, falseClaimForfeit, totalCoupons));
    }

    private IEnumerator ShowCashPopUpSequence(
        int anomalyAmount,
        int symptomsFound,
        int symptomsTotal,
        int perfectBonusAmount,
        int evidenceBonusAmount,
        int falseClaimCount,
        int falseClaimForfeit,
        int totalCoupons)
    {
        yield return new WaitForSeconds(2f);

        // Message 1: Individual symptom identification breakdown.
        string anomalyMessage = symptomsTotal > 0
            ? Loc.T("Found {0}/{1} symptoms", symptomsFound, symptomsTotal)
            : Loc.T("No anomalies present");
        UIController.Instance.ShowCashPopUpNotification(anomalyAmount, anomalyMessage);

        yield return new WaitForSeconds(2f);

        // Message 2: Perfect identification bonus, if earned.
        if (perfectBonusAmount > 0)
        {
            UIController.Instance.ShowCashPopUpNotification(perfectBonusAmount, Loc.T("Perfect Inspection"));
            yield return new WaitForSeconds(2f);
        }

        // Message 3: Evidence bonus, if earned.
        if (evidenceBonusAmount > 0)
        {
            UIController.Instance.ShowCashPopUpNotification(evidenceBonusAmount, Loc.T("Evidence Filed"));
            yield return new WaitForSeconds(2f);
        }

        // Message 4: Coupons forfeited to false claims (ticked boxes or filed evidence for anomalies
        // the suspect doesn't have). Shown as a negative amount; it reduces earnings, never the base.
        if (falseClaimCount > 0 && falseClaimForfeit > 0)
        {
            UIController.Instance.ShowCashPopUpNotification(-falseClaimForfeit, Loc.T("False Claims ({0})", falseClaimCount));
            yield return new WaitForSeconds(2f);
        }

        // Final message: Total payout summary.
        UIController.Instance.ShowCashPopUpNotification(totalCoupons, Loc.T("Payout Issued"));
    }
    
    // Layer the struggle over the Timeline's walk and the suspect's restraint clip.
    // Use director time on both peers so a late visual RPC skips the same beats.
    private readonly Dictionary<Animator, (bool leftSide, Transform hand)> _escortGrips = new();
    private Animator[] _escortRigs;
    private SuspectCharacter _escortedSuspect;
    private Vector3 _escortStart, _escortForward;

    private static float PullBeat(float t, float start, float peak, float end)
    {
        float phase = t < peak ? Mathf.InverseLerp(start, peak, t) : Mathf.InverseLerp(end, peak, t);
        return Mathf.SmoothStep(0f, 1f, phase);
    }

    private void LateUpdate()
    {
        UpdateRoofWatcherPose();
        if (!_escortedSuspect || _escortedSuspect != suspectCharacter || !quarantineTimeline || !quarantineTimeline.isActiveAndEnabled) return;
        float t = (float)quarantineTimeline.time;
        Animator body = _escortedSuspect.animator;
        if (!body || !body.isHuman || !body.isActiveAndEnabled || t < 1.23f || t >= 3.68f) return;

        Transform root = _escortedSuspect.transform;
        Vector3 forward = root.forward;
        Vector3 right = root.right;
        // The near guard catches the sleeve first. Let the free arm reach for the
        // booth before the second guard takes it and commits his weight.
        float catchLeft = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1.27f, 1.57f, t));
        float catchRight = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1.49f, 1.86f, t));
        float release = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(3.68f, 3.05f, t));
        float recoil = PullBeat(t, 1.48f, 1.78f, 2.26f);
        float brace = PullBeat(t, 1.87f, 2.35f, 2.68f);
        float haul = PullBeat(t, 2.43f, 2.74f, 3.51f);
        float stumble = PullBeat(t, 2.85f, 3.18f, 3.68f);
        float twist = -recoil + .87f * brace - .52f * haul;
        float sink = .05f * recoil + .14f * brace + .08f * haul + .10f * stumble;
        Vector3 shift = forward * (.06f * brace - .10f * recoil - .16f * haul - .12f * stumble)
                        + right * (.105f * twist) - Vector3.up * sink;
        ShiftWeight(body, shift, 19f * brace - 9f * recoil - 12f * haul + 5f * stumble, 24f * twist);
        Transform head = body.GetBoneTransform(HumanBodyBones.Head);
        if (head)
        {
            float lag = PullBeat(t, 1.65f, 1.94f, 2.24f) + PullBeat(t, 2.65f, 2.93f, 3.26f);
            head.rotation = Quaternion.AngleAxis(12f * lag - 14f * brace - 10f * haul, right)
                            * Quaternion.AngleAxis(28f * recoil - 21f * brace, Vector3.up) * head.rotation;
        }

        // Hold the upper arms apart through the change from Shocked to Restrained.
        // The original clip brings both wrists behind the back at once.
        GuideCaptiveArm(body, true, right, forward, catchLeft * release, recoil, .42f * brace, haul);
        GuideCaptiveArm(body, false, right, forward, catchRight * release, .25f * recoil, brace, haul);

        foreach (Animator guard in _escortRigs)
        {
            if (!guard || !guard.isActiveAndEnabled || !guard.isHuman || guard == body) continue;
            Transform hips = guard.GetBoneTransform(HumanBodyBones.Hips);
            if (!hips) continue;
            // Pick the hand once. The soldiers pivot past the suspect on the
            // way to the gate, so testing their local axes every frame swaps arms.
            if (!_escortGrips.TryGetValue(guard, out var contact))
            {
                // The booth-side arm wraps over the sleeve. The far hand
                // supports the shoulder blade instead of crossing the body.
                bool useLeft = Vector3.Dot(_escortForward, guard.transform.right) < 0;
                contact = (Vector3.Dot(hips.position - root.position, right) < 0,
                    guard.GetBoneTransform(useLeft ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand));
                _escortGrips.Add(guard, contact);
            }
            bool left = contact.leftSide;
            float side = left ? -1f : 1f;
            float grip = (left ? catchLeft : catchRight) * release;
            float drive = left ? recoil + .75f * haul : .25f * recoil + haul;
            Vector3 load = -right * (side * .15f * grip) + forward * (.08f * brace - .14f * drive)
                           - Vector3.up * (.06f * grip + .08f * brace + .045f * drive);
            ShiftWeight(guard, load, 12f * brace - 13f * drive, -side * (13f * grip + 8f * drive));

            // Keep the inside hand on the bicep even as the prisoner twists away.
            Transform shoulder = body.GetBoneTransform(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            Transform elbow = body.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            Transform hand = contact.hand;
            if (hand && shoulder && elbow)
            {
                Vector3 hold = Vector3.Lerp(shoulder.position, elbow.position, .62f)
                               + right * (side * .055f) + forward * .115f;
                Reach(hand, Vector3.Lerp(hand.position, hold, grip), -Vector3.up);
                Transform support = guard.GetBoneTransform(hand == guard.GetBoneTransform(HumanBodyBones.LeftHand)
                    ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
                if (support)
                {
                    Vector3 back = shoulder.position + right * (side * .075f) - forward * .12f;
                    float supportGrip = grip * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1.63f, 1.97f, t));
                    Reach(support, Vector3.Lerp(support.position, back, supportGrip), -Vector3.up);
                }
            }
        }
    }

    private static void GuideCaptiveArm(Animator body, bool left, Vector3 right, Vector3 forward,
        float grip, float recoil, float reach, float haul)
    {
        if (grip <= 0f) return;
        Transform upper = body.GetBoneTransform(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
        Transform elbow = body.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
        Transform wrist = body.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
        if (!upper || !elbow || !wrist) return;

        // Solve for the wrist instead of rotating each arm segment independently.
        // Keep the elbow below the shoulder as the guards fold the arms back.
        Vector3 outside = left ? -right : right;
        float span = Vector3.Distance(upper.position, elbow.position) + Vector3.Distance(elbow.position, wrist.position);
        float restrained = Mathf.SmoothStep(0f, 1f, .65f * recoil + haul);
        Vector3 offset = outside * (.21f - .14f * restrained)
                         + forward * (.32f + .31f * reach - .68f * restrained)
                         - Vector3.up * (.56f + .12f * restrained - .18f * reach);
        Vector3 target = upper.position + offset * span;
        Vector3 pole = outside * .52f - forward * .87f - Vector3.up * .65f;
        Quaternion handLocal = wrist.localRotation;
        Reach(wrist, Vector3.Lerp(wrist.position, target, grip), pole, grip);
        wrist.localRotation = Quaternion.Slerp(wrist.localRotation, handLocal, grip);
    }

    private static void ShiftWeight(Animator rig, Vector3 displacement, float bend, float turn)
    {
        Transform hips = rig.GetBoneTransform(HumanBodyBones.Hips);
        Transform spine = rig.GetBoneTransform(HumanBodyBones.Spine);
        Transform left = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
        Transform right = rig.GetBoneTransform(HumanBodyBones.RightFoot);
        if (!hips || !spine || !left || !right) return;
        Vector3 l = left.position, r = right.position;
        hips.position += displacement;
        spine.rotation = Quaternion.AngleAxis(turn, Vector3.up)
                         * Quaternion.AngleAxis(bend, rig.transform.right) * spine.rotation;
        Reach(left, l, rig.transform.forward);
        Reach(right, r, rig.transform.forward);
    }

    // Two-bone solve in world space. Preserve the animated bend plane and the
    // orientation of each planted foot or gripping hand, including during steps.
    internal static void Reach(Transform tip, Vector3 target, Vector3 fallbackPole, float guide = 0f)
    {
        Transform joint = tip.parent, upper = joint.parent;
        Quaternion orientation = tip.rotation;
        Vector3 line = target - upper.position;
        Vector3 first = joint.position - upper.position;
        float a = first.magnitude, b = Vector3.Distance(joint.position, tip.position);
        if (line.sqrMagnitude < .0001f || Mathf.Min(a, b) < .001f) return;
        float d = Mathf.Clamp(line.magnitude, Mathf.Abs(a - b) + .0001f, a + b - .0001f);
        float along = (a * a + d * d - b * b) / (2f * d);
        Vector3 pole = Vector3.ProjectOnPlane(first, tip.position - upper.position);
        if (pole.sqrMagnitude < .0001f) pole = fallbackPole;
        if (guide > 0f)
        {
            Vector3 desired = Vector3.ProjectOnPlane(fallbackPole, line);
            if (desired.sqrMagnitude > .0001f)
                pole = Quaternion.AngleAxis(Vector3.SignedAngle(pole, desired, line) * guide, line) * pole;
        }
        Vector3 offset = Vector3.ProjectOnPlane(pole, line).normalized * Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
        upper.rotation = Quaternion.FromToRotation(first, line.normalized * along + offset) * upper.rotation;
        joint.rotation = Quaternion.FromToRotation(tip.position - joint.position, target - joint.position) * joint.rotation;
        tip.rotation = orientation;
    }

    public void Quarantine()
    {
        if (!IsServer) return;

        int currentDay = CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : -1;
        if (SuspectRunRecords.Instance != null && !SuspectRunRecords.Instance.HasQuarantineSlot(currentDay))
        {
            Debug.LogWarning("[SuspectController] Quarantine blocked: quarantine slots are full.");
            return;
        }

        StartCoroutine(QuarantineSequence());
    }

    [ClientRpc]
    private void QuarantineVisualsClientRpc(double serverTimeAtTimelineStart)
    {
        if (IsServer) return;
        StartCoroutine(QuarantineSequence(serverTimeAtTimelineStart));
    }

    /// <summary>
    /// Mirrors the server-only quarantine bookkeeping in <see cref="QuarantineSequence"/> onto every
    /// client's local <see cref="SuspectRunRecords"/> instance and re-fires
    /// <see cref="OnSuspectQuarantined"/> there, so <see cref="QuarantineBoardController"/> refreshes
    /// on clients too instead of only on the host.
    /// </summary>
    [ClientRpc]
    private void SyncQuarantineRecordClientRpc(string suspectDataName, int quarantinedOnDay)
    {
        if (IsServer) return;

        SuspectRunRecords.Instance?.ApplyQuarantineFromServer(suspectDataName, quarantinedOnDay);
        OnSuspectQuarantined?.Invoke();
    }

    private IEnumerator QuarantineSequence(double serverTimeAtTimelineStart = -1)
    {
        if (suspectCharacter == null)
            yield break;

        bool isClient = !IsServer;
        // Snapshot this visit at verdict time. Taking an old envelope during the escort
        // must not change the reaction or mark a later visit as a betrayal.
        bool paidBribe = IsServer && suspectCharacter.BribeCollectedThisVisit;

        if (!IsScriptedDay1TutorialSuspect)
            ShiftManager.Instance.QuarantinedSuspect(suspectCharacter);

        if (!isClient)
        {
            // Flag the record for infection score reset on the next day advance (server only).
            // Also record the current day so DailySuspectManager can skip this suspect on the
            // immediately following shift (one-day quarantine cooldown).
            SuspectRecord quarantineRecord = SuspectRunRecords.Instance?.GetRecord(suspectCharacter.Data);
            if (quarantineRecord != null)
            {
                quarantineRecord.RecordQuarantine(CampaignManager.Instance?.CurrentDay ?? -1, paidBribe);
                SuspectRunRecords.Instance.SaveRecords();
                OnSuspectQuarantined?.Invoke();

                // The record mutation above only happened in this server's own local
                // SuspectRunRecords instance — clients never touched their copy of the record and
                // never fired OnSuspectQuarantined, so their Quarantine Board never refreshed.
                // Push the same bookkeeping + refresh event out to every client explicitly.
                SyncQuarantineRecordClientRpc(suspectCharacter.Data.name, quarantineRecord.quarantinedOnDay);
            }
            suspectCharacter.animator.SetTrigger("Give");
            yield return new WaitForSeconds(1f);

            CleanupSpawnedFolder();

            // Stamp the server time right before the shared visual phase begins,
            // so the client can seek the timeline to the correct playhead position.
            QuarantineVisualsClientRpc(NetworkManager.Singleton.ServerTime.Time);
        }

        yield return new WaitForSeconds(2f);
        suspectCharacter.animator.SetTrigger("Shocked");

        if (quarantineTimeline != null)
        {
            quarantineTimeline.gameObject.SetActive(true);
            _escortGrips.Clear();
            _escortRigs = quarantineTimeline.GetComponentsInChildren<Animator>();
            _escortedSuspect = suspectCharacter;
            _escortStart = suspectCharacter.transform.position;
            _escortForward = suspectCharacter.transform.forward;
            quarantineTimeline.Play();

            // Seek the client's timeline forward to compensate for network latency only.
            // Both sides wait the same 2 seconds after the RPC, so we subtract that shared
            // delay — leaving just the one-way network latency as the seek offset.
            if (isClient && serverTimeAtTimelineStart > 0)
            {
                const double sharedDelaySeconds = 2.0;
                double elapsed = NetworkManager.Singleton.ServerTime.Time - serverTimeAtTimelineStart - sharedDelaySeconds;
                if (elapsed > 0)
                {
                    quarantineTimeline.time = elapsed;
                    quarantineTimeline.Evaluate();
                }
            }
        }

        if (IsServer && !paidBribe)
            DialogueManager.Instance.SayDialogue(suspectCharacter, Loc.N("Wait... No... I'm healthy.. No!"));

        yield return new WaitForSeconds(2f);

        if (suspectCharacter.lookAnimator != null)
        {
            suspectCharacter.lookAnimator.SetLookTarget(null);
        }

        suspectCharacter.animator.SetBool("BeingRestrained", true);

        // The guards start walking at 2.73s on the timeline, just after the restraint pose.
        const float protestDelay = .73f;
        float quarantiningTime = 4.5f;
        float timeElapsed = 0f;

        while (timeElapsed < quarantiningTime)
        {
            yield return new WaitForEndOfFrame();

            if (suspectCharacter == null)
                break;

            // Take up the slack in the follow track on the first backward
            // step. Hand off as the track reaches the same distance, without
            // snapping the prisoner back to the window after the yank.
            Vector3 follow = suspectQuarantineFollowPos.position;
            if (quarantineTimeline && _escortedSuspect == suspectCharacter)
            {
                float t = (float)quarantineTimeline.time;
                float step = Mathf.SmoothStep(0, .36f, Mathf.InverseLerp(2.61f, 3.22f, t));
                float travelled = Vector3.Dot(_escortStart - follow, _escortForward);
                float blend = Mathf.SmoothStep(1, 0, Mathf.InverseLerp(3.7f, 4.75f, t));
                follow -= _escortForward * (Mathf.Clamp(step - travelled, 0, step) * blend);
            }
            suspectCharacter.transform.position = follow;
            suspectCharacter.transform.rotation = suspectQuarantineFollowPos.rotation;
            if (paidBribe && timeElapsed < protestDelay && timeElapsed + Time.deltaTime >= protestDelay)
                DialogueManager.Instance.SayDialogue(suspectCharacter, Loc.N("Hey, I paid you!"));

            timeElapsed += Time.deltaTime;
        }

        if (IsServer)
        {
            DespawnSuspect(suspectCharacter);
            if (QuarantineWard.Instance) QuarantineWard.Instance.Refresh();
            ShiftManager.Instance.SetNextSuspectReady();
        }

        if (quarantineTimeline != null)
        {
            _escortedSuspect = null;
            _escortRigs = null;
            _escortGrips.Clear();
            quarantineTimeline.gameObject.SetActive(false);
        }
    }

    public void Kill()
    {
        if (!IsServer) return;
        StartCoroutine(KillSequence());
    }

    /// <summary>Triggers the kill machine sequence on all clients simultaneously with the server.</summary>
    [ClientRpc]
    private void KillVisualsClientRpc()
    {
        if (IsServer) return;
        KillMachineController.Instance.Kill();
    }

    private IEnumerator KillSequence()
    {
        if (suspectCharacter == null)
            yield break;

        if (!IsScriptedDay1TutorialSuspect)
            ShiftManager.Instance.KillSuspect(suspectCharacter);

        // Keep the identity out of circulation until the next replacement.
        SuspectRecord killRecord = SuspectRunRecords.Instance?.GetRecord(suspectCharacter.Data);
        if (killRecord != null)
        {
            populationService?.RecordContactableResidentKilled(killRecord);
            killRecord.RecordDeath(CampaignManager.Instance != null ? CampaignManager.Instance.CurrentDay : 1);
            SuspectRunRecords.Instance.SaveRecords();
            if (populationService != null)
                SaveDataManager.Instance?.SavePopulation(populationService.ToSaveData());

            // Guarded by BOTH the in-memory static (fast-path within this session) and the
            // save-file-persisted flag (SaveDataManager.HasEverKilledSuspect) — the static alone
            // would re-arm Ocho's booth encounter every time the player reloads a save that
            // already had a kill recorded, since statics reset on domain reload/app restart.
            bool alreadyKilledBefore = _hasEverKilled ||
                (SaveDataManager.Instance != null && SaveDataManager.Instance.HasEverKilledSuspect);

            // Day 1 kills never arm Ocho's booth encounter (and don't consume the one-shot flag),
            // so the first kill on Day 2 or later is the one that triggers it.
            bool canArmOcho = killRecord.killedOnDay >= OchoEncounterMinDay;

            if (!alreadyKilledBefore && canArmOcho)
            {
                _hasEverKilled = true;
                if (SaveDataManager.Instance != null)
                    SaveDataManager.Instance.HasEverKilledSuspect = true;
                OnFirstKillEver?.Invoke();
            }
        }

        yield return new WaitForSeconds(1f);
        SuspectCharacter thisCharacter = suspectCharacter;

        thisCharacter.animator.SetTrigger("Give");
        yield return new WaitForSeconds(1f);

        if (IsServer)
        {
            CleanupSpawnedFolder();
        }

        yield return new WaitForSeconds(1f);

        if (IsServer) DialogueManager.Instance.SayDialogue(thisCharacter, Loc.N("Wait... NO!!!"));
        thisCharacter.animator.SetTrigger("ShotUp");
        yield return new WaitForSeconds(1f);

        KillVisualsClientRpc();
        KillMachineController.Instance.Kill();

        yield return new WaitForSeconds(8f);

        if (IsServer)
        {
            DespawnSuspect(thisCharacter);
            ShiftManager.Instance.SetNextSuspectReady();
        }
    }

    public void SetCanInteract(bool canInteract)
    {
        if (suspectCharacter == null) return;
        suspectCharacter.SetCanInteract(canInteract);
    }

    public void GrabSuspect()
    {
        if (suspectCharacter == null) return;
        suspectCharacter.animator.SetBool("Restrained", true);
    }

    /// <summary>
    /// Cleans up the currently spawned folder (documents + folder object) without processing a
    /// verdict. Used by scripted encounters (e.g. <see cref="OchoBoothEncounter"/>) that reject
    /// the verdict visually instead of executing the normal Pass/Quarantine/Kill switch.
    /// </summary>
    public void CleanupSpawnedFolderForRejectedVerdict() => CleanupSpawnedFolder();

    /// <summary>
    /// Despawns the given suspect and clears it as the current suspect if it is still current,
    /// without running kill/quarantine payout logic. Used by scripted encounters that end a
    /// suspect's booth visit without a real verdict (e.g. <see cref="OchoBoothEncounter"/>).
    /// </summary>
    public void DespawnSuspectWithoutVerdict(SuspectCharacter suspectToDespawn) => DespawnSuspect(suspectToDespawn);

    /// <summary>
    /// Server-only. Hands back the lineup slot a scripted intercept consumed in
    /// WaitAndSpawnNextSuspect, so a bonus encounter spliced on top of the day's lineup (e.g.
    /// <see cref="OchoBoothEncounter"/>) doesn't eat a real suspect's turn. Without this the
    /// displaced suspect never spawns, the "Process N subjects" counter never completes, and
    /// <see cref="ShiftManager.SetNextSuspectReady"/> ends the shift early.
    /// </summary>
    public void RefundInterceptedLineupSlot()
    {
        if (!IsServer) return;
        if (suspectIndex.Value < 0) return;

        suspectIndex.Value -= 1;
        Debug.Log($"[SuspectController] Refunded intercepted lineup slot — suspectIndex back to {suspectIndex.Value}.");
    }

    private void CleanupSpawnedFolder()
    {
        if (spawnedFolder == null) return;

        // Despawn documents first — they are not hierarchy children of the folder
        // (ParentConstraint tracks them without reparenting), so DespawnWithChildren
        // won't reach them. DespawnTrackedDocuments uses the server-authoritative list
        // populated via RegisterDocumentServerRpc, since InteractWithItem only fires
        // on the local client and never populates documents on the server.
        spawnedFolder.DespawnTrackedDocuments();

        if (spawnedFolder.IsSpawned)
        {
            NetworkHelper.DespawnWithChildren(spawnedFolder.GetComponent<NetworkObject>());
        }

        spawnedFolder = null;
        OnTakeFolder?.Invoke();
    }

    private void DespawnSuspect(SuspectCharacter suspectToDespawn)
    {
        if (suspectToDespawn == null) return;

        // No longer at the booth once it's leaving — blocks any in-flight damage/shot RPCs.
        suspectToDespawn.SetIsAtBooth(false);
        suspectToDespawn.SetWalkingToBoothServer(false);

        NetworkObject netObj = suspectToDespawn.GetComponent<NetworkObject>();
        if (netObj != null && netObj.IsSpawned)
        {
            if (netObj.NetworkObjectId == _currentSuspectNetworkObjectId)
            {
                _currentSuspectInitialized = false;
                _currentSuspectNetworkObjectId = ulong.MaxValue;
            }

            netObj.Despawn();
        }
        else
        {
            Destroy(suspectToDespawn.gameObject);
        }

        if (suspectCharacter == suspectToDespawn)
        {
            suspectCharacter = null;
            OnCurrentSuspectDespawned?.Invoke();
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (IsServer)
        {
            SuspectCharacter.OnSuspectKilledByPlayer += HandleSuspectKilledByPlayer;
            SuspectCharacter.OnSuspectFledFromWounds += HandleSuspectFledFromWounds;
            // BlockVerdict may have been set before this object spawned.
            PushVerdictBlockedServer(HandOffPoint.BlockVerdictLocal);
        }

        suspectIndex.OnValueChanged += HandleSuspectIndexChanged;
    }

    public override void OnNetworkDespawn()
    {
        ClearRoofWatcher();
        departing.Clear();
        base.OnNetworkDespawn();
        SuspectCharacter.OnSuspectKilledByPlayer -= HandleSuspectKilledByPlayer;
        SuspectCharacter.OnSuspectFledFromWounds -= HandleSuspectFledFromWounds;
        suspectIndex.OnValueChanged -= HandleSuspectIndexChanged;
    }

    /// <summary>
    /// Raises <see cref="OnSuspectProgressChanged"/> whenever the lineup index changes.
    /// NetworkVariable.OnValueChanged fires locally on every peer (host and clients), so this
    /// keeps the day/night environment blend in sync without any extra RPCs.
    /// </summary>
    private void HandleSuspectIndexChanged(int previousValue, int newValue)
    {
        int total = dailySuspectManager != null ? dailySuspectManager.shiftSuspects.Count : 0;
        OnSuspectProgressChanged?.Invoke(newValue, total);
    }

    /// <summary>
    /// Called on the server when a suspect is killed by a player melee hit.
    /// Skips all scoring and payout, then advances the lineup after the death animation plays out.
    /// </summary>
    private void HandleSuspectKilledByPlayer(SuspectCharacter killed)
    {
        if (!IsServer) return;
        if (killed != suspectCharacter) return;

        // Itemize the kill on the end-of-shift report now, while the character's data is intact.
        // No paperwork was assessed and nothing was paid out. Skipped if this subject already has
        // an entry (e.g. struck down after their stamp verdict was recorded).
        if (!IsScriptedDay1TutorialSuspect && _reportRecordedFor != killed)
        {
            _reportRecordedFor = killed;
            ShiftManager.Instance?.RecordSubjectResult(BuildSubjectResult(
                killed, ShiftSubjectResult.NotAssessed, 0, 0, ShiftSubjectVerdict.Killed));

            // No verdict was delivered, so this suspect hasn't been counted yet — count it now
            // so the "Process N subjects" counter still reaches its total. Clears the full-mutant
            // flag so a full-mutant slot struck down here is never counted a second time.
            _fullMutantEncounterPending = false;
            ShiftManager.Instance?.SuspectResolvedWithoutVerdict();
        }

        StartCoroutine(KilledByPlayerSequence(killed));
    }

    /// <summary>
    /// Waits for the death animation, cleans up documents and the folder,
    /// despawns the suspect, and advances to the next suspect — with no payout.
    /// </summary>
    private IEnumerator KilledByPlayerSequence(SuspectCharacter killed)
    {
        killed.GetComponent<SuspectBarkController>()?.StopBarks();
        killed.GetComponent<SuspectReactionController>()?.StopReactions();

        // Give the death animation time to play before cleaning up.
        yield return new WaitForSeconds(3f);

        CleanupSpawnedFolder();
        DespawnSuspect(killed);
        ShiftManager.Instance.SetNextSuspectReady();
    }

    /// <summary>
    /// Called on the server when a non-mutant suspect flees the booth after being beaten past its
    /// wounded-flee health, without ever being stamped. Advances the lineup with no payout — the
    /// suspect's persistent record has already been forced to the fully-mutated threshold by
    /// <see cref="SuspectCharacter.FleeFromWounds"/>, so they return as a full mutant automatically.
    /// </summary>
    private void HandleSuspectFledFromWounds(SuspectCharacter fled)
    {
        if (!IsServer) return;
        if (fled != suspectCharacter) return;

        StartCoroutine(FledFromWoundsSequence(fled));
    }

    /// <summary>
    /// Waits for the flee animation to play, cleans up documents and the folder, despawns the
    /// suspect, and advances to the next suspect — with no payout, and logged separately from
    /// killed/passed outcomes via <see cref="ShiftManager.suspectsFled"/>.
    /// </summary>
    private IEnumerator FledFromWoundsSequence(SuspectCharacter fled)
    {
        fled.GetComponent<SuspectBarkController>()?.StopBarks();
        fled.GetComponent<SuspectReactionController>()?.StopReactions();

        // Give the flee animation time to play before cleaning up.
        yield return new WaitForSeconds(1.5f);

        CleanupSpawnedFolder();

        // Count the subject as processed (no verdict was delivered) unless a verdict already
        // counted it, or it's the Day 1 tutorial suspect. Clears the full-mutant flag so the
        // same slot is never counted twice.
        bool alreadyCounted = _reportRecordedFor == fled;
        if (!IsScriptedDay1TutorialSuspect && !alreadyCounted)
        {
            _fullMutantEncounterPending = false;
            ShiftManager.Instance.SuspectResolvedWithoutVerdict();
        }

        _reportRecordedFor = fled;
        ShiftManager.Instance.RecordSubjectResult(BuildSubjectResult(
            fled, ShiftSubjectResult.NotAssessed, 0, 0, ShiftSubjectVerdict.Fled));
        DespawnSuspect(fled);
        ShiftManager.Instance.suspectsFled += 1;
        ShiftManager.Instance.SetNextSuspectReady();
    }

    public void ResetSuspects()
    {
        if (IsServer)
            foreach (var walker in departing)
                if (walker && walker.IsSpawned) DespawnSuspect(walker);
        departing.Clear();
        suspectIndex.Value = -1;
        _currentSuspectInitialized = false;
        _fullMutantEncounterPending = false;
        _currentSuspectNetworkObjectId = ulong.MaxValue;
        suspectCharacter = null;
        spawnedFolder = null;
    }

    // ── Mutant Intruder ────────────────────────────────────────────────────────

    /// <summary>
    /// Spawns a mutant from the lineup pool and starts its booth-approach sequence.
    /// Called on the server when the current lineup slot is a mutant slot.
    /// </summary>
    private bool SpawnMutantIntruderServer(Vector3 position, Quaternion rotation, MutantSuspectBehaviour prefab, MutantIntruderData data)
    {
        if (!IsServer) return false;

        // Clear any leftover suspect reference so verdict/interact code sees null for this slot.
        suspectCharacter = null;
        _fullMutantEncounterPending = false;

        GameObject mutantObj = Instantiate(prefab.gameObject, position, rotation);
        NetworkObject netObj = mutantObj.GetComponent<NetworkObject>();

        if (netObj == null)
        {
            Debug.LogError("[SuspectController] Mutant intruder prefab is missing a NetworkObject — aborting spawn.");
            Destroy(mutantObj);
            return false;
        }

        // Keep MutantEnemy dormant (IsActive stays false) through the walk-in/bang-on-shutter
        // phase — mirrors the deferred-activation pattern used for suspects that transform into
        // mutants (see SuspectCharacter.BeginMutantBehavior). Without this, IsActive flips true
        // the instant Spawn() runs (before BeginLineup's SuspendForLineup() call, which only stops
        // the chase coroutine and never touches IsActive), so systems that gate on IsActive — e.g.
        // SoldierMutantResponder — would treat this mutant as a live hostile target while it's
        // still just walking up to and banging on the booth window. MutantSuspectBehaviour calls
        // InitialiseServer() itself once the mutant actually breaks through (ClimbThroughSequence).
        // Must be called before Spawn() — InitialiseServer() would otherwise run during it.
        netObj.GetComponent<MutantEnemy>()?.DisableAutoInit();

        netObj.Spawn();

        MutantSuspectBehaviour behaviour = mutantObj.GetComponent<MutantSuspectBehaviour>();
        if (behaviour == null)
        {
            Debug.LogError("[SuspectController] Mutant intruder prefab is missing MutantSuspectBehaviour — aborting.");
            netObj.Despawn();
            return false;
        }

        if (climbThroughTargetPos == null)
            Debug.LogWarning("[SuspectController] climbThroughTargetPos is not assigned — mutant breakthrough destination will be Vector3.zero.", this);

        Transform mutantStandPos = mutantBoothPos != null ? mutantBoothPos : standPos;
        behaviour.BeginLineup(data, mutantStandPos, despawnPos, climbThroughTargetPos, shutterController, this);
        _currentMutant = behaviour;
        _mutantIntruderEncounterPending = true;
        dailySuspectManager?.RecordMutantSpawn(prefab);
        return true;
    }

    /// <summary>
    /// Called by MutantSuspectBehaviour when its lineup sequence ends.
    /// Despawns the mutant if it retreated, then advances the lineup.
    /// </summary>
    public void OnMutantIntruderComplete(MutantSuspectBehaviour mutant, bool brokeThrough, bool staysAtWindow = false)
    {
        if (!IsServer) return;

        _currentMutant = null;

        // Despawn only if the mutant retreated and isn't staying at the window as a persistent threat.
        if (!brokeThrough && !staysAtWindow && mutant != null)
        {
            NetworkObject netObj = mutant.GetComponent<NetworkObject>();
            if (netObj != null && netObj.IsSpawned)
                netObj.Despawn();
        }

        // Both full-mutant suspects and mutant intruders end here. Both count toward
        // DailySuspectManager.TotalSuspectsThisShift, so tally the encounter as processed (once).
        if (_fullMutantEncounterPending || _mutantIntruderEncounterPending)
        {
            _fullMutantEncounterPending = false;
            _mutantIntruderEncounterPending = false;
            ShiftManager.Instance.SuspectResolvedWithoutVerdict();
        }

        ShiftManager.Instance.SetNextSuspectReady();
    }

    /// <summary>
    /// Entry point called by any client when a stamped folder is handed off.
    /// Routes to the server for authoritative payout calculation and verdict execution.
    /// </summary>
    public void DeliverVerdict(FolderController folder)
    {
        // Reject BEFORE committing the hand-off. OnHandOff flags the folder as handed off, which
        // permanently blocks FolderController.Interact — a verdict that is then ignored would leave
        // the folder stuck on the window, unpickable. HandOffPoint already gates on the replicated
        // IsReadyForVerdict; this is the authoritative re-check (non-host requests are re-checked
        // in DeliverVerdictServerRpc).
        if (IsServer && !EvaluateVerdictReadyServer())
        {
            Debug.Log("[SuspectController] DeliverVerdict: verdict gate closed (no suspect / paperwork not handed over, delay not elapsed, or documents not picked up) — folder left in place.");
            return;
        }

        // Never take a folder mid-stamp: the verdict sequence despawns it, which kills the
        // stamping player's UseStampSequence before it restores their controls. The stamp
        // sequence re-runs the hand-off itself once it finishes.
        if (IsServer && folder.IsStampSequenceActive)
        {
            Debug.Log("[SuspectController] DeliverVerdict: folder is mid-stamp — hand-off deferred to stamp completion.");
            return;
        }

        SetCanInteract(false);
        folder.OnHandOff();

        if (IsServer)
        {
            ExecuteVerdict(folder);
        }
        else
        {
            DeliverVerdictServerRpc(folder.GetComponent<NetworkObject>().NetworkObjectId);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void DeliverVerdictServerRpc(ulong folderNetworkObjectId)
    {
        if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(folderNetworkObjectId, out NetworkObject folderNetObj))
        {
            Debug.LogError($"DeliverVerdictServerRpc: could not find NetworkObject with id {folderNetworkObjectId}.");
            return;
        }

        FolderController folder = folderNetObj.GetComponent<FolderController>();
        if (folder == null)
        {
            Debug.LogError("DeliverVerdictServerRpc: NetworkObject does not have a FolderController.");
            return;
        }

        // Gate closed: don't write isHandedOff (which would lock the folder for everyone) and undo
        // the requesting client's local HandOffRequestedLocally flag.
        if (!EvaluateVerdictReadyServer())
        {
            Debug.Log("[SuspectController] DeliverVerdictServerRpc: verdict gate closed — rejecting hand-off.");
            folder.RejectHandOffClientRpc();
            return;
        }

        // Authoritative mid-stamp guard (server-only isStamping) — closes the race where a
        // client's poll saw the replicated isStamped before its stamp ClientRpc arrived.
        if (folder.IsStampSequenceActive)
        {
            Debug.Log("[SuspectController] DeliverVerdictServerRpc: folder is mid-stamp — rejecting hand-off.");
            folder.RejectHandOffClientRpc();
            return;
        }

        // OnHandOff writes isHandedOff (a server-authoritative NetworkVariable) which fires
        // OnFolderHandedOff on all clients. When a non-host player placed the folder the call
        // in DeliverVerdict ran on the client and the NV write was silently dropped — do it
        // here on the server so the event always fires and tutorial coroutines can advance.
        folder.OnHandOff();

        ExecuteVerdict(folder);
    }

    /// <summary>
    /// Forces every client out of any dialogue with the suspect a verdict was just delivered for:
    /// ends the local player's question conversation with them, tears down booth dialogue mode
    /// (suspect cam, movement/look lock, choice panel), and clears all on-screen dialogue
    /// subtitles and voice audio. Subtitles are left alone only when an unrelated scripted
    /// sequence (different speaker) currently owns the dialogue UI.
    /// </summary>
    [ClientRpc]
    private void ForceExitDialogueForVerdictClientRpc(NetworkObjectReference suspectRef)
    {
        NetworkObject suspectNetObj = null;
        SuspectCharacter suspect = null;
        if (suspectRef.TryGet(out NetworkObject resolved))
        {
            suspectNetObj = resolved;
            suspect = resolved.GetComponent<SuspectCharacter>();
        }

        suspect?.ForceEndDialogueForVerdictLocal();
        DialogueChoiceSystem.Instance?.ForceExitDialogueForVerdict();

        // Don't wipe subtitles that belong to another scripted conversation still running.
        bool unrelatedScriptedSequence = ScriptedDialogueRunner.IsAnyOtherSpeakerInActiveDialogue(
            suspectNetObj != null ? suspectNetObj.NetworkObjectId : 0UL);
        if (!unrelatedScriptedSequence)
            DialogueManager.Instance?.ForceClearAllSubtitles();
    }

    /// <summary>
    /// Server-only. Clears <see cref="HandOffPoint.BlockVerdict"/> on every client, not just
    /// the server. <see cref="HandOffPoint.BlockVerdict"/> is a per-process static that
    /// Day_01.DayActivated sets to true independently on every client (host and non-host
    /// alike). When the deferred verdict (e.g. Vlad's) is delivered, only the server's own
    /// copy of the flag was ever reset (via HandOffPoint.ClearPendingVerdict, called locally
    /// from the server-only dialogue-completion callback). A non-host client's (Player 2's)
    /// copy of BlockVerdict stayed stuck at true for the rest of the day, so every subsequent
    /// folder that client placed at the window — including the quarantine tutorial suspect —
    /// was silently rerouted into the deferred-verdict branch instead of being delivered,
    /// making it look like the verdict never registered. Call this immediately after
    /// HandOffPoint.ClearPendingVerdict() so every client's flag is reset together.
    /// </summary>
    public void ClearBlockVerdictAcrossAllClients()
    {
        if (!IsServer) return;
        ClearBlockVerdictClientRpc();
    }

    [ClientRpc]
    private void ClearBlockVerdictClientRpc()
    {
        HandOffPoint.BlockVerdict = false;
    }

    /// <summary>
    /// Performs the full verdict sequence: accuracy calculation, payout, and suspect processing.
    /// Must only be called on the server.
    /// </summary>
    private void ExecuteVerdict(FolderController folder)
    {
        if (!IsServer) return;

        if (suspectCharacter == null)
        {
            Debug.LogWarning("[SuspectController] ExecuteVerdict: no current suspect on the server — ignoring verdict.");
            return;
        }

        // Authoritatively disable interaction on EVERY client, not just the one who delivered
        // the verdict. DeliverVerdict's SetCanInteract(false) call only ever runs on the local
        // client that placed the stamped folder — SuspectCharacter.SetCanInteract() just flips a
        // Collider.enabled flag, which NGO does not auto-replicate. Without this broadcast, a
        // second player (e.g. Player 2) whose client never disabled the collider could still
        // click the suspect while it walks away mid Pass/Quarantine/Kill sequence, re-entering
        // dialogue mode and snapping their camera onto the departing suspect.
        suspectCharacter.SetCanInteractNetworked(false);

        // Scripted encounters (e.g. Ocho's booth confrontation) can reject verdicts entirely —
        // neither the kill machine nor quarantine actually process the suspect. Fully hand off
        // to the encounter's own scripted sequence instead of the normal payout/switch below.
        // spawnedFolder must still be tracked here so CleanupSpawnedFolderForRejectedVerdict()
        // (called by the encounter once it takes the folder) actually has something to despawn.
        OchoBoothEncounter ochoEncounter = suspectCharacter.GetComponent<OchoBoothEncounter>();
        if (ochoEncounter != null)
        {
            spawnedFolder = folder;
            ochoEncounter.HandleVerdictAttempt(folder);
            return;
        }

        // A delivered verdict closes this suspect out for good: no further interaction or
        // dialogue of any kind (networked, so it survives any later collider re-enable and
        // reaches late joiners). Then force every client out of any dialogue with them —
        // dialogue mode is local, per-client state, so another player who was mid-conversation
        // (or clicked in right as the verdict landed) would otherwise stay locked in with the
        // suspect cam latched on and the conversation's subtitles still on screen.
        suspectCharacter.CloseForVerdictServer();
        // One verdict per suspect: close the gate so a second folder placed while they leave does nothing.
        _paperworkGateSuspect = null;
        ForceExitDialogueForVerdictClientRpc(suspectCharacter.NetworkObject);

        suspectCharacter?.GetComponent<SuspectBarkController>()?.StopBarks();
        suspectCharacter?.GetComponent<SuspectReactionController>()?.StopReactions();

        spawnedFolder = folder;
        accuracyOfLastSuspectFolder = CalculateCategoryScores(folder, suspectCharacter);

        int couponsIssued = PayOutResults();

        // Itemized end-of-shift report entry — exactly what this verdict paid out. The Day 1
        // tutorial suspect is excluded, matching ShiftManager's processed/verdict tallies.
        if (!IsScriptedDay1TutorialSuspect)
        {
            _reportRecordedFor = suspectCharacter;
            ShiftManager.Instance?.RecordSubjectResult(BuildSubjectResult(
                suspectCharacter, _symptomsFound, _symptomsTotal, couponsIssued,
                ToSubjectVerdict(folder.StampType), folder.GetCheckedCategoryNames()));
        }

        switch (folder.StampType)
        {
            case StampContainer.StampType.Pass:
                Pass();
                break;
            case StampContainer.StampType.Quarantine:
                Quarantine();
                break;
            case StampContainer.StampType.Kill:
                Kill();
                break;
        }
    }

    private static ShiftSubjectVerdict ToSubjectVerdict(StampContainer.StampType stampType)
    {
        switch (stampType)
        {
            case StampContainer.StampType.Quarantine: return ShiftSubjectVerdict.Quarantined;
            case StampContainer.StampType.Kill: return ShiftSubjectVerdict.Killed;
            default: return ShiftSubjectVerdict.Passed;
        }
    }

    /// <summary>Player-facing subject name for the end-of-shift report.</summary>
    private static string GetSubjectDisplayName(SuspectCharacter character)
    {
        SuspectData data = character != null ? character.Data : null;
        if (data == null)
            return "Unknown Subject";

        string fullName = $"{data.FirstName} {data.LastName}".Trim();
        if (!string.IsNullOrEmpty(fullName))
            return fullName;

        return !string.IsNullOrWhiteSpace(data.Nickname) ? data.Nickname : data.name;
    }

    /// <summary>
    /// Builds one end-of-shift report entry, capturing the subject's identity (for the ID photo and
    /// ID number), the checkpoint integrity at this exact moment, and the per-anomaly breakdown for
    /// the report's detail popup. <paramref name="checkedCategories"/> is null when the paperwork was
    /// never assessed (killed / fled). Server only.
    /// </summary>
    private static ShiftSubjectResult BuildSubjectResult(
        SuspectCharacter character, int anomaliesCaught, int anomaliesTotal, int coupons, ShiftSubjectVerdict verdict,
        HashSet<string> checkedCategories = null)
    {
        SuspectData data = character != null ? character.Data : null;

        CheckpointIntegrityService integrity = CheckpointIntegrityService.Instance;
        integrity.Recalculate();
        float integrityPercent = integrity.MaxScore > 0f ? integrity.IntegrityScore / integrity.MaxScore : 1f;

        var result = new ShiftSubjectResult
        {
            SubjectName = GetSubjectDisplayName(character),
            AnomaliesCaught = anomaliesCaught,
            AnomaliesTotal = anomaliesTotal,
            CouponsEarned = coupons,
            Verdict = verdict,
            SuspectAssetName = data != null ? data.name : string.Empty,
            IDNumber = data != null ? data.IDNumber : string.Empty,
            UsedReplacementPhoto = character != null && character.IsReplacement,
            HasIntegrity = true,
            IntegrityAtProcessing = Mathf.Clamp01(integrityPercent)
        };

        AnomalyController anomalies = character != null ? character.AnomalyController : null;
        result.CaptureBreakdown(anomalies != null ? anomalies.activeAnomalies : null, checkedCategories);
        return result;
    }

    
}
