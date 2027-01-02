using System.Collections;
using DG.Tweening;
using FIMSpace.FProceduralAnimation;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Server-authoritative state machine that drives a mutant through the suspect lineup.
/// Handles walk-to-booth, rotation, shutter check, climb-through or bang-and-retreat.
/// Keeps MutantEnemy disabled until a successful breakthrough, then hands off to it.
/// Requires: NetworkObject, NavMeshAgent, Animator, MutantEnemy.
/// </summary>
[RequireComponent(typeof(NavMeshAgent))]
public class MutantSuspectBehaviour : NetworkBehaviour
{
    // ── Config ─────────────────────────────────────────────────────────────────

    [Tooltip("If false, this mutant will never climb through the booth window even when the shutter is open. It will bang on the window frame and retreat instead.")]
    [SerializeField] private bool canClimb = true;

    [Tooltip("How long the climbing animation bool stays true after the climb begins. Set to 0 to turn it off exactly when the movement tween finishes.")]
    [SerializeField] private float _climbAnimHoldSeconds = 0.1f;

    [Header("Window Attack Spacing")]
    [Tooltip("Metres the mutant shuffles backwards (away from the booth window) when it starts its first window slam, " +
             "so its fist doesn't clip through the shutter/glass. 0 disables.")]
    [Min(0f)]
    [SerializeField] private float _windowAttackStepBackDistance = 0.15f;

    [Tooltip("Seconds the backward shuffle takes. Clamped to the attack impact delay so it finishes before the first blow lands.")]
    [Min(0f)]
    [SerializeField] private float _windowAttackStepBackSeconds = 0.2f;

    [Header("Sounds")]
    [Tooltip("Played on all clients at the moment the mutant begins climbing through the booth window.")]
    [SerializeField] private AudioClip _climbThroughSound;

    [Tooltip("Short stinger played on all clients the moment the mutant finishes climbing through and lands inside.")]
    [SerializeField] private AudioClip _climbLandSound;

    [Tooltip("If true, the chase music clip will play when this mutant breaks through the window. " +
             "Enable only on suspect characters that transform into a mutant mid-shift.")]
    [SerializeField] private bool _playChaseMusic = false;

    [Header("Chase Music")]
    [Tooltip("Looping music that plays on all clients once the mutant has landed inside and starts chasing. " +
             "Faded out automatically when the mutant flees or dies.")]
    [SerializeField] private AudioClip _chaseMusic;

    [Tooltip("Seconds to fade the chase music in after the mutant lands.")]
    [Min(0f)]
    [SerializeField] private float _chaseMusicFadeInSeconds = 1.5f;

    private MutantIntruderData _data;
    private Transform _standPos;
    private Transform _despawnPos;
    private Transform _climbThroughTargetPos;
    private ShutterController _shutterController;
    private SuspectController _controller;

    // ── Components ─────────────────────────────────────────────────────────────

    private NavMeshAgent _agent;
    private Animator _animator;
    private MutantEnemy _mutantEnemy;

    // ── State ──────────────────────────────────────────────────────────────────

    private Tween _activeTween;
    private Coroutine _postHitLineupReleaseCoroutine;
    private bool _isDone;
    private bool _isAtBoothWindowServer;
    private bool _lineupSlotReleasedAtWindow;
    private bool _defeatRewardArmed;
    private bool _hasSteppedBackForWindowAttack;

    /// <summary>
    /// Replicated mirror of the server's at-booth-window state. Client-side weapon hit resolution
    /// reads it (via <see cref="MutantEnemy.CanBeDamagedByPlayers"/>) so a dormant window-banging
    /// mutant is reported as a mutant hit and the server can hand it to hostile AI.
    /// </summary>
    private readonly NetworkVariable<bool> _windowAttackHittable = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>True on every peer while this mutant is attacking the booth window and can be hit to provoke it.</summary>
    public bool IsWindowAttackHittable => _windowAttackHittable.Value;

    /// <summary>Server-side at-window state; writes keep <see cref="_windowAttackHittable"/> in sync.</summary>
    private bool _isAtBoothWindow
    {
        get => _isAtBoothWindowServer;
        set
        {
            _isAtBoothWindowServer = value;
            if (IsServer && IsSpawned && _windowAttackHittable.Value != value)
                _windowAttackHittable.Value = value;
        }
    }

    private const float WindowHitNavMeshSnapDistance = 3f;

    private const float PostHitNoCombatReleaseSeconds = 5f;

    /// <summary>
    /// Optional callback fired on the server when the lineup sequence completes.
    /// Receives true if the mutant broke through, false if it retreated or despawned.
    /// Set this before calling BeginLineup() when bypassing SuspectController (e.g. AlexeiController).
    /// </summary>
    public System.Action<bool> OnSequenceComplete;

    /// <summary>
    /// When true, the mutant despawns immediately after finishing the shutter-bang sequence
    /// instead of walking back to the despawn point. Default false.
    /// Set this before calling BeginAtStandPos() for scripted entrances (e.g. Alexei cutscene).
    /// </summary>
    public bool DespawnInsteadOfRetreat { get; set; }

    private const float ArrivalPollInterval = 0.1f;
    private const float ArrivalTolerance = 0.25f;
    private const float GiveUpPauseDuration = 0.1f;
    private const string ClimbingAnimBool = "climbing";
    private const string BangOnShuttersAnimBool = "BangOnShutters";
    private const string GroundedAnimBool = "Grounded";

    /// <summary>
    /// Returns true when there is a physical barrier for the mutant to bang against.
    /// Returns false — suppressing the BangOnShutters trigger — when the shutter is open
    /// AND the glass pane is already smashed, meaning nothing is left to hit.
    /// </summary>
    /// <summary>Seconds from bang start to the fist landing (clamped inside the attack window).</summary>
    private float ImpactDelay => Mathf.Clamp(_data.attackImpactDelaySeconds, 0f, _data.attackAnimDurationSeconds);

    /// <summary>Remaining attack-bool hold time after the impact point.</summary>
    private float PostImpactAnimRemainder => Mathf.Max(0f, _data.attackAnimDurationSeconds - ImpactDelay);

    private bool HasBarrierToBangOn()
    {
        bool shutterOpen = _shutterController != null && _shutterController.IsOpen;
        bool glassGone   = BreakableGlassController.Instance == null
                           || BreakableGlassController.Instance.IsSmashed;
        return !shutterOpen || !glassGone;
    }

    // ── Lifecycle ──────────────────────────────────────────────────────────────

    private void Awake()
    {
        _agent = GetComponent<NavMeshAgent>();
        _animator = GetComponentInChildren<Animator>();
        _mutantEnemy = GetComponent<MutantEnemy>();
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        _isAtBoothWindowServer = false;
        _postHitLineupReleaseCoroutine = null;
        DisarmDefeatReward();
        _activeTween?.Kill();
        StopAllCoroutines();
    }

    // ── Public API ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Begins the full mutant-in-lineup sequence.
    /// Must be called on the server only, immediately after the NetworkObject is spawned.
    /// </summary>
    public void BeginLineup(
        MutantIntruderData data,
        Transform standPos,
        Transform despawnPos,
        Transform climbThroughTargetPos,
        ShutterController shutterController,
        SuspectController controller)
    {
        if (!IsServer) return;

        _isDone = false;
        _isAtBoothWindow = false;
        _lineupSlotReleasedAtWindow = false;
        _hasSteppedBackForWindowAttack = false;

        _data = data;
        _standPos = standPos;
        _despawnPos = despawnPos;
        _climbThroughTargetPos = climbThroughTargetPos;
        _shutterController = shutterController;
        _controller = controller;

        SubscribeLineupDeathSafetyNet();
        ArmDefeatReward();

        // Suspend the chase loop before it gets a chance to run (it defers one frame),
        // so MutantSuspectBehaviour has exclusive control during the lineup sequence.
        _mutantEnemy?.SuspendForLineup();

        // MutantEnemy.Update() is the only thing that syncs the networked "Grounded" animator
        // state (from NavMeshAgent.isOnNavMesh), and it no-ops for the whole lineup sequence
        // because SuspendForLineup() stops its coroutines while _isActive is still false and the
        // NavMeshAgent is disabled for the DOTween walk-in. Its NetworkVariable defaults to
        // false, and nothing will ever flip it back to true while those guards hold — so without
        // this the mutant plays a floating/falling pose for the entire walk-in instead of
        // walking. Force it true here since the mutant is standing on solid ground for the whole
        // lineup sequence, not falling.
        SetAnimBool(GroundedAnimBool, true);

        // Zero out procedural leg IK for the whole walk-in — it's driven by transform.DOMove,
        // not real grounded locomotion, and LegsAnimator's foot planting fights that tweened
        // motion. Restored once the mutant either breaks through the window (ClimbThroughSequence)
        // or gives up and starts a genuine NavMeshAgent-driven retreat (RetreatingSequence).
        SetLegsAnimatorsBlendClientRpc(0f);

        StartCoroutine(LineupSequence());
    }

    /// <summary>
    /// Immediately hands a window-banging mutant to <see cref="MutantEnemy"/> after a player
    /// damages it. The active booth coroutine is cancelled so it cannot keep striking the window
    /// once normal hostile AI has taken over. Server only.
    /// </summary>
    public bool TryActivateFromWindowHit()
    {
        if (!IsServer || _isDone || !_isAtBoothWindow || _mutantEnemy == null || _mutantEnemy.IsActive)
            return false;

        _isAtBoothWindow = false;
        _isDone = true;
        _activeTween?.Kill();
        _activeTween = null;
        StopAllCoroutines();

        SetAttackClientRpc(false);
        SetWalkingClientRpc(false);
        SetClimbingClientRpc(false);
        SetAnimBool(GroundedAnimBool, true);
        SetLegsAnimatorsBlendClientRpc(1f);

        if (_agent != null && !_agent.enabled)
            _agent.enabled = true;

        // The stand position sits at the booth wall, possibly just off the Mutant NavMesh.
        // InitialiseServer writes agent.isStopped immediately, which throws off-mesh.
        if (_agent != null && !_agent.isOnNavMesh)
        {
            var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = NavMesh.AllAreas };
            if (NavMesh.SamplePosition(transform.position, out NavMeshHit navHit, WindowHitNavMeshSnapDistance, filter))
                _agent.Warp(navHit.position);
        }

        // Match the normal climb-through handoff: the mutant is hostile immediately, while its
        // standard target selection still prioritises nearby players over the booth target.
        if (_controller != null)
            _mutantEnemy.SetAggroTarget(_controller.transform);
        _mutantEnemy.SetForceAggro(true);
        _mutantEnemy.InitialiseServer();

        if (!_mutantEnemy.IsActive)
            return false;

        SubscribeBreakthroughRemovalHandler();
        if (!_lineupSlotReleasedAtWindow)
            _postHitLineupReleaseCoroutine = StartCoroutine(ReleaseLineupAfterCombatLoss());
        return true;
    }

    /// <summary>
    /// Switches the lineup safety-net callback to the post-breach completion callback. Once the
    /// mutant is under hostile AI control, its eventual removal counts as a breakthrough.
    /// </summary>
    private void SubscribeBreakthroughRemovalHandler()
    {
        if (_mutantEnemy == null) return;

        UnsubscribeLineupDeathSafetyNet();
        _mutantEnemy.OnRemovedFromPlay -= HandleRemovedFromPlayAfterBreakthrough;
        _mutantEnemy.OnRemovedFromPlay += HandleRemovedFromPlayAfterBreakthrough;
    }

    private void HandleRemovedFromPlayAfterBreakthrough()
    {
        ReleaseLineupAfterWindowHit();
        OnSequenceComplete?.Invoke(true);
    }

    /// <summary>
    /// Waits until this post-hit mutant has spent five continuous seconds without a combat target,
    /// then releases the next-suspect button while the hostile mutant remains in play.
    /// </summary>
    private IEnumerator ReleaseLineupAfterCombatLoss()
    {
        float noCombatSince = Time.time;

        while (_mutantEnemy != null && !_mutantEnemy.IsDead)
        {
            if (_mutantEnemy.HasCombatTarget)
                noCombatSince = Time.time;
            else if (Time.time >= noCombatSince + PostHitNoCombatReleaseSeconds)
            {
                ReleaseLineupAfterWindowHit();
                yield break;
            }

            yield return null;
        }
    }

    /// <summary>
    /// Releases the lineup only once after a window-hit activation. The mutant remains active and
    /// may continue fighting after the next suspect is available.
    /// </summary>
    private void ReleaseLineupAfterWindowHit()
    {
        if (_lineupSlotReleasedAtWindow)
            return;

        _lineupSlotReleasedAtWindow = true;
        if (_postHitLineupReleaseCoroutine != null)
            StopCoroutine(_postHitLineupReleaseCoroutine);
        _postHitLineupReleaseCoroutine = null;
        _controller?.OnMutantIntruderComplete(this, brokeThrough: true);
    }

    // ── Defeat Reward ──────────────────────────────────────────────────────────

    /// <summary>
    /// Arms the one-time coupon reward for defeating this mutant. Only lineup mutants (those with a
    /// <see cref="SuspectController"/>: booth intruders and full-mutant suspects) are eligible —
    /// scripted entrances like Alexei pass a null controller and are skipped. Server only.
    /// </summary>
    private void ArmDefeatReward()
    {
        DisarmDefeatReward();
        if (_controller == null || _mutantEnemy == null || _data == null || _data.defeatCouponReward <= 0)
            return;

        _defeatRewardArmed = true;
        _mutantEnemy.OnRemovedFromPlay += HandleRemovedFromPlayForDefeatReward;
    }

    private void DisarmDefeatReward()
    {
        _defeatRewardArmed = false;
        if (_mutantEnemy != null)
            _mutantEnemy.OnRemovedFromPlay -= HandleRemovedFromPlayForDefeatReward;
    }

    /// <summary>
    /// Dispenses coupons from the <see cref="ATM"/> when the mutant is removed because players beat it — a permanent kill or a
    /// beaten-and-fled escape, paid once the flee finishes (both leave <see cref="MutantEnemy.IsDead"/> true).
    /// Removal for any other reason pays nothing. Fires at most once per lineup appearance (shared
    /// with the window thwart reward).
    /// </summary>
    private void HandleRemovedFromPlayForDefeatReward()
    {
        bool wasArmed = _defeatRewardArmed;
        DisarmDefeatReward();

        if (!IsServer || !wasArmed || _mutantEnemy == null || !_mutantEnemy.IsDead || _data == null)
            return;

        DispenseLineupReward(thwartedAtWindow: false);
    }

    /// <summary>
    /// Pays the lineup reward when the mutant loses interest at the booth window without getting
    /// in (players kept it out with the shutter/glass). Consumes the same one-time reward as a
    /// defeat, so a mutant that gives up and is then killed while retreating pays only once.
    /// Server only.
    /// </summary>
    private void AwardThwartReward()
    {
        bool wasArmed = _defeatRewardArmed;
        DisarmDefeatReward();

        if (!IsServer || !wasArmed || _data == null)
            return;

        DispenseLineupReward(thwartedAtWindow: true);
    }

    private void DispenseLineupReward(bool thwartedAtWindow)
    {
        int reward = _data.defeatCouponReward;
        if (reward <= 0)
            return;

        if (ATM.Instance == null)
        {
            Debug.LogError("[MutantSuspectBehaviour] ATM.Instance is null — mutant reward coupons not dispensed.");
            return;
        }

        // Coupons are physically dispensed by the ATM (scaled by Checkpoint Integrity); money is
        // credited when players pick them up via CouponPickup. Returns 0 if the ATM is unpowered.
        int dispensed = ATM.Instance.SpawnCoupons(reward);
        if (dispensed <= 0)
            return;

        bool showFullMutantDefeated = !thwartedAtWindow && TryGetComponent<SuspectCharacter>(out _);
        ShowDefeatRewardClientRpc(dispensed, showFullMutantDefeated);
    }

    [ClientRpc]
    private void ShowDefeatRewardClientRpc(int amount, bool isFullMutant)
    {
        UIController.Instance?.ShowCashPopUpNotification(amount, isFullMutant ? Loc.T("Full Mutant Defeated") : Loc.T("Mutant Thwarted"));
    }

    // ── Safety Net ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Safety net for a mutant killed (or that flees) while still under
    /// MutantSuspectBehaviour's control — i.e. any time before it climbs through and hands
    /// off to MutantEnemy. Without this, killing a mutant mid-walk-in or mid-attack (e.g.
    /// while it's banging on the shutter) would fire MutantEnemy.OnRemovedFromPlay with no
    /// listener attached (ClimbThroughSequence only subscribes its own breakthrough handler
    /// *after* a successful climb-through), so the lineup slot would never be released and
    /// the next-suspect bell/button would stay dead forever.
    /// Unsubscribed once the mutant either breaks through (ClimbThroughSequence takes over
    /// with its own brokeThrough:true handler) or the sequence finishes normally, so it never
    /// double-fires OnMutantIntruderComplete.
    /// </summary>
    private void SubscribeLineupDeathSafetyNet()
    {
        if (_mutantEnemy == null) return;
        _mutantEnemy.OnRemovedFromPlay -= HandleRemovedFromPlayDuringLineup;
        _mutantEnemy.OnRemovedFromPlay += HandleRemovedFromPlayDuringLineup;
    }

    private void UnsubscribeLineupDeathSafetyNet()
    {
        if (_mutantEnemy == null) return;
        _mutantEnemy.OnRemovedFromPlay -= HandleRemovedFromPlayDuringLineup;
    }

    private void HandleRemovedFromPlayDuringLineup()
    {
        // Already handled via a normal completion path (give-up/retreat/despawn) or via the
        // breakthrough-specific handler in ClimbThroughSequence — nothing to do.
        if (_isDone) return;

        _isDone = true;
        _activeTween?.Kill();
        StopAllCoroutines();

        _controller?.OnMutantIntruderComplete(this, brokeThrough: false);
        OnSequenceComplete?.Invoke(false);
    }

    // ── Coroutines ─────────────────────────────────────────────────────────────

    private IEnumerator LineupSequence()
    {
        if (!IsServer || _isDone) yield break;

        // Disable the NavMeshAgent during the DOMove walk-in phase so it doesn't
        // steer or override position — mirrors exactly how SuspectController.InitiateSuspect works.
        _agent.enabled = false;

        // Walk to the booth stand position using DOTween (position only, rotation unchanged).
        SetWalkingClientRpc(true);

        bool walkDone = false;
        _activeTween = transform
            .DOMove(_standPos.position, _data.walkInDurationSeconds)
            .OnComplete(() => walkDone = true);

        yield return new WaitUntil(() => walkDone);

        if (_isDone) yield break;

        // Arrived — stop walking, then rotate to face the booth window.
        SetWalkingClientRpc(false);

        bool rotationDone = false;
        _activeTween = transform
            .DORotateQuaternion(_standPos.rotation, 0.5f)
            .OnComplete(() => rotationDone = true);

        yield return new WaitUntil(() => rotationDone);

        // Brief pause before acting.
        yield return new WaitForSeconds(_data.preAttackPauseSeconds);

        if (_isDone) yield break;

        // Climbing mutants share one window-attack loop that handles shutter, glass and
        // climb-through; non-climbing mutants bang and lose interest.
        if (canClimb)
            yield return StartCoroutine(WindowAttackSequence());
        else
            yield return StartCoroutine(ShutterBangSequence());
    }

    /// <summary>Climbs through the open booth window into the player area, then enables MutantEnemy.</summary>
    private IEnumerator ClimbThroughSequence()
    {
        if (!IsServer || _isDone) yield break;

        _isAtBoothWindow = false;

        SetClimbingClientRpc(true);
        PlayClimbThroughSoundClientRpc();

        // Disable procedural leg IK for the duration of the climb — the tweened climb-through
        // motion isn't grounded locomotion, so LegsAnimator would otherwise fight the pose.
        // (Already zero since spawn/BeginLineup — reasserted here in case this mutant entered via
        // BeginAtStandPos after a normal-suspect arrival that had already restored it to full.)
        SetLegsAnimatorsBlendClientRpc(0f);

        // Disable agent so DOTween can move freely across the counter (off-mesh).
        _agent.enabled = false;

        bool moveDone = false;
        _activeTween = transform
            .DOMove(_climbThroughTargetPos.position, _data.climbDurationSeconds)
            .OnComplete(() => moveDone = true);

        // Fire the climbing bool like a trigger — hold briefly then clear so the
        // animation plays exactly once without looping for the full climb duration.
        yield return new WaitForSeconds(_climbAnimHoldSeconds);
        SetClimbingClientRpc(false);

        // Wait for the actual movement tween to finish.
        yield return new WaitUntil(() => moveDone);
        PlayClimbLandSoundClientRpc();
        if (_playChaseMusic)
            StartChaseMusicClientRpc();

        // Climb-through is complete — re-enable leg IK before the mutant resumes normal
        // grounded locomotion under MutantEnemy's control.
        SetLegsAnimatorsBlendClientRpc(1f);

        if (_isDone) yield break;

        // Stop the walking animation — MutantEnemy drives its own Speed parameter from here on.
        SetWalkingClientRpc(false);

        // Re-enable the NavMeshAgent so ChaseLoop can place the agent on the mesh.
        // One frame is required for the agent to link onto the NavMesh surface after
        // being re-enabled at the new position; without it isOnNavMesh returns false.
        _agent.enabled = true;
        yield return null;

        // Enable MutantEnemy on all clients (animation sync) and hand off server control.
        EnableMutantEnemyClientRpc();

        if (_mutantEnemy != null)
        {
            // Aggro on the booth itself once inside.
            if (_controller != null)
                _mutantEnemy.SetAggroTarget(_controller.transform);
            
            _mutantEnemy.SetForceAggro(true);
            _mutantEnemy.InitialiseServer();

            // Swap the lineup death safety net for the breakthrough-specific handler — from
            // here on the mutant is loose in the player area, so removal counts as brokeThrough.
            SubscribeBreakthroughRemovalHandler();
        }

        _isDone = true;

        // Fallback: if there is no MutantEnemy to listen to, notify immediately.
        if (_mutantEnemy == null)
        {
            _controller?.OnMutantIntruderComplete(this, brokeThrough: true);
            OnSequenceComplete?.Invoke(true);
        }
    }

    /// <summary>
    /// Attacks the booth window. Non-climbing mutants attack for a fixed duration, then lose
    /// interest and retreat. Climbing mutants are routed to <see cref="WindowAttackSequence"/>.
    /// </summary>
    private IEnumerator ShutterBangSequence()
    {
        if (!IsServer || _isDone) yield break;

        _isAtBoothWindow = true;

        if (!canClimb)
        {
            // Release the lineup slot right away — this mutant stays at the window as a persistent threat
            // while the rest of the shift continues normally.
            _lineupSlotReleasedAtWindow = true;
            _controller?.OnMutantIntruderComplete(this, brokeThrough: false, staysAtWindow: true);

            // The slot is released for good at this point — unsubscribe the lineup death safety
            // net so a later kill/despawn doesn't call OnMutantIntruderComplete a second time
            // (which would try to despawn this mutant and re-arm the bell again).
            UnsubscribeLineupDeathSafetyNet();

            // Attack the window until the loses-interest timer expires.
            float endTime = Time.time + _data.losesInterestAfterSeconds;
            while (!_isDone && Time.time < endTime)
            {
                if (HasBarrierToBangOn())
                {
                    StepBackForWindowAttack();
                    SetAttackClientRpc(true);
                }
                yield return new WaitForSeconds(ImpactDelay);
                if (_isDone) yield break;
                HitShutterClientRpc();
                yield return new WaitForSeconds(PostImpactAnimRemainder);
                SetAttackClientRpc(false);
                yield return new WaitForSeconds(Mathf.Max(0f, _data.bangIntervalSeconds - _data.attackAnimDurationSeconds));
            }

            if (_isDone) yield break;

            // Lost interest — counts as thwarted. Then either despawn or retreat.
            AwardThwartReward();

            if (DespawnInsteadOfRetreat)
            {
                _isDone = true;
                OnSequenceComplete?.Invoke(false);
                if (NetworkObject.IsSpawned) NetworkObject.Despawn();
                yield break;
            }

            yield return StartCoroutine(RetreatingSequence(notifyController: false));
            yield break;
        }

        // Climbing mutant: shared window-attack loop (shutter and glass).
        yield return StartCoroutine(WindowAttackSequence());
    }

    /// <summary>
    /// Window attack for climbing mutants (lineup intruders, full-mutant suspects, Alexei).
    /// Bangs on whatever currently blocks the booth window — the closed shutter, or the exposed
    /// glass when the shutter is up — for ONE shared budget of
    /// <see cref="MutantIntruderData.shutterBangCount"/> bangs (≈ count × bangIntervalSeconds).
    /// The shutter opening or closing mid-attack only switches the target surface; it never ends
    /// the attack early or resets the budget, so every climbing mutant stays at the window for the
    /// same several seconds before giving up. Each glass hit deals one hit to
    /// <see cref="BreakableGlassController"/> (damage persists across visits until
    /// <see cref="BreakableGlassController.ResetGlass"/>). If the shutter is open and the glass is
    /// gone/smashed, the mutant climbs through immediately.
    /// </summary>
    private IEnumerator WindowAttackSequence()
    {
        if (!IsServer || _isDone) yield break;

        _isAtBoothWindow = true;

        var glass = BreakableGlassController.Instance;
        int bangsRemaining = Mathf.Max(1, _data.shutterBangCount);

        while (bangsRemaining > 0)
        {
            if (_isDone) yield break;

            bool shutterOpen = _shutterController != null && _shutterController.IsOpen;

            // Window fully exposed (shutter up, glass gone) — break through.
            if (shutterOpen && (glass == null || glass.IsSmashed))
            {
                yield return StartCoroutine(ClimbThroughSequence());
                yield break;
            }

            bool swingAtGlass = shutterOpen;

            StepBackForWindowAttack();
            SetAttackClientRpc(true);
            yield return new WaitForSeconds(ImpactDelay);
            if (_isDone) yield break;

            // Re-check at the impact point: ShutterController.IsOpen flips the instant the switch
            // is hit, well before the panel visually finishes moving, so treat it as already in
            // its new state.
            bool shutterOpenAtImpact = _shutterController != null && _shutterController.IsOpen;

            if (!shutterOpenAtImpact)
            {
                // Shutter is (or just became) closed — the blow lands on the shutter.
                HitShutterClientRpc();
            }
            else if (swingAtGlass && glass != null)
            {
                int newHits = glass.RegisterHit();

                if (glass.IsSmashed)
                {
                    // Final blow — transition to broken glass on all clients, then climb through.
                    SmashGlassClientRpc();
                    yield return new WaitForSeconds(PostImpactAnimRemainder);
                    SetAttackClientRpc(false);
                    yield return StartCoroutine(ClimbThroughSequence());
                    yield break;
                }

                // Intermediate hit — update crack visual on all clients.
                UpdateGlassClientRpc(newHits);
            }
            // else: shutter opened during a swing aimed at the shutter — the blow lands on nothing;
            // the next iteration retargets the glass.

            yield return new WaitForSeconds(PostImpactAnimRemainder);
            SetAttackClientRpc(false);
            yield return new WaitForSeconds(Mathf.Max(0f, _data.bangIntervalSeconds - _data.attackAnimDurationSeconds));

            bangsRemaining--;
        }

        if (_isDone) yield break;

        // Exhausted the shared attack budget without getting in — give up.
        yield return new WaitForSeconds(GiveUpPauseDuration);

        if (_isDone) yield break;

        // Kept out of the booth until it lost interest — players thwarted it.
        AwardThwartReward();

        if (DespawnInsteadOfRetreat)
        {
            _isDone = true;
            _controller?.OnMutantIntruderComplete(this, brokeThrough: false);
            OnSequenceComplete?.Invoke(false);
            if (NetworkObject.IsSpawned) NetworkObject.Despawn();
            yield break;
        }

        yield return StartCoroutine(RetreatingSequence(notifyController: true));
    }

    /// <summary>
    /// Server-side: on the first window slam of this visit, tweens the mutant a short distance
    /// straight back from the window (opposite its flattened facing) so the slam animation's fist
    /// stops short of the shutter/glass instead of clipping through. Runs alongside the attack
    /// animation and is clamped to finish before the impact point. Climb-through tweens from the
    /// current position, and retreat/hostile handoff re-link to the NavMesh, so the offset is safe.
    /// </summary>
    private void StepBackForWindowAttack()
    {
        if (_hasSteppedBackForWindowAttack) return;
        _hasSteppedBackForWindowAttack = true;

        if (_windowAttackStepBackDistance <= 0f) return;

        Vector3 back = -transform.forward;
        back.y = 0f;
        if (back.sqrMagnitude < 0.0001f) return;

        Vector3 target = transform.position + back.normalized * _windowAttackStepBackDistance;
        float duration = Mathf.Min(_windowAttackStepBackSeconds, ImpactDelay);

        _activeTween?.Kill();
        if (duration <= 0f)
        {
            transform.position = target;
            _activeTween = null;
            return;
        }

        _activeTween = transform.DOMove(target, duration).SetEase(Ease.OutQuad);
    }

    /// <summary>
    /// Snaps to face the despawn point, sprints back to it, then either calls
    /// <see cref="SuspectController.OnMutantIntruderComplete"/> (climbing mutants that gave up)
    /// or despawns directly (non-climbing mutants whose lineup slot was already released).
    /// A hard <see cref="MutantIntruderData.retreatDespawnTimeout"/> deadline ensures the
    /// mutant is force-despawned within that window even if it never reaches the despawn point.
    /// </summary>
    private IEnumerator RetreatingSequence(bool notifyController)
    {
        if (_isDone) yield break;

        // Leaving the window — no longer provokable by a hit.
        _isAtBoothWindow = false;

        float retreatDeadline = Time.time + _data.retreatDespawnTimeout;
        bool turned = TryGetComponent(out SuspectCharacter resident) && resident.IsFullMutantInPlay;
        if (turned) resident.TrySayFullMutantEscapeLine();

        // Quick snap-turn toward the despawn direction.
        Vector3 toSpawn = _despawnPos.position - transform.position;
        toSpawn.y = 0f;
        if (toSpawn.sqrMagnitude > 0.001f)
        {
            bool rotDone = false;
            _activeTween = transform
                .DORotateQuaternion(Quaternion.LookRotation(toSpawn.normalized), 0.2f)
                .OnComplete(() => rotDone = true);

            // Honour the hard deadline even during the turn.
            while (!rotDone && Time.time < retreatDeadline)
                yield return null;
        }

        if (_isDone) yield break;

        SetWalkingClientRpc(true);

        // About to hand off to real NavMeshAgent-driven movement (not a DOTween) — restore
        // procedural leg IK now so the retreat actually plants its feet correctly, mirroring
        // ClimbThroughSequence's restore on the breakthrough path.
        SetLegsAnimatorsBlendClientRpc(1f);

        // Re-enable the NavMeshAgent for retreat pathfinding (was disabled during walk-in).
        var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = _agent.areaMask };
        if (turned && !_agent.enabled &&
            NavMesh.SamplePosition(transform.position, out var start, WindowHitNavMeshSnapDistance, filter))
            transform.position = start.position;
        _agent.enabled = true;
        yield return null; // One frame for the agent to link onto the NavMesh.

        if (_agent.isOnNavMesh)
        {
            _agent.speed = _data.retreatSpeed;
            Vector3 exit = _despawnPos.position;
            if (turned)
            {
                _agent.isStopped = false;
                _agent.stoppingDistance = 0f;
                if (NavMesh.SamplePosition(exit, out var end, WindowHitNavMeshSnapDistance, filter))
                    exit = end.position;
            }
            _agent.SetDestination(exit);
            Vector3 anchor = transform.position;
            float checkAt = Time.time + 0.75f;
            bool detouring = false;

            // Sprint until arrival OR the hard deadline fires — whichever comes first.
            while (!_isDone && Time.time < retreatDeadline)
            {
                if (!_agent.isOnNavMesh) break;
                bool arrived = !_agent.pathPending && _agent.remainingDistance <= _agent.stoppingDistance + ArrivalTolerance;
                if (arrived && !detouring && (!turned || _agent.pathStatus == NavMeshPathStatus.PathComplete))
                    break;
                if (turned && (Time.time >= checkAt || (detouring && arrived)))
                {
                    if (detouring)
                    {
                        _agent.SetDestination(exit);
                        detouring = false;
                    }
                    else if ((transform.position - anchor).sqrMagnitude < 0.25f)
                    {
                        detouring = MutantEnemy.TryStepAroundBlockage(_agent, exit);
                        if (!detouring) _agent.SetDestination(exit);
                    }
                    anchor = transform.position;
                    checkAt = Time.time + (detouring ? 1.5f : .75f);
                }
                yield return new WaitForSeconds(ArrivalPollInterval);
            }

            if (_agent.isOnNavMesh) _agent.ResetPath();
        }

        SetWalkingClientRpc(false);
        _isDone = true;

        if (notifyController)
        {
            // Climbing mutant gave up — let the controller clean up and queue the next suspect.
            _controller?.OnMutantIntruderComplete(this, brokeThrough: false);
            OnSequenceComplete?.Invoke(false);
        }
        else
        {
            // Non-climbing mutant — controller was already notified; just despawn.
            if (NetworkObject.IsSpawned)
                NetworkObject.Despawn();
            OnSequenceComplete?.Invoke(false);
        }
    }

    // ── Scripted Entrance ──────────────────────────────────────────────────────

    /// <summary>
    /// Begins the window interaction sequence from the stand position, skipping the walk-in phase.
    /// Use this when the mutant has already been placed at the booth window via a scripted entrance
    /// (e.g. falling from above). Must be called on the server only, after the NetworkObject is spawned.
    /// </summary>
    public void BeginAtStandPos(
        MutantIntruderData data,
        Transform standPos,
        Transform despawnPos,
        Transform climbThroughTargetPos,
        ShutterController shutterController,
        SuspectController controller)
    {
        if (!IsServer) return;

        _isDone = false;
        _isAtBoothWindow = false;
        _lineupSlotReleasedAtWindow = false;
        _hasSteppedBackForWindowAttack = false;

        _data = data;
        _standPos = standPos;
        _despawnPos = despawnPos;
        _climbThroughTargetPos = climbThroughTargetPos;
        _shutterController = shutterController;
        _controller = controller;

        SubscribeLineupDeathSafetyNet();
        ArmDefeatReward();

        _mutantEnemy?.SuspendForLineup();

        // See BeginLineup for why this is required — SuspendForLineup() stops MutantEnemy's
        // coroutines but leaves it enabled, and its Update() (the only thing that keeps the
        // networked "Grounded" bool in sync) no-ops while _isActive is false, so it would
        // otherwise be stuck at its default false for this entire scripted-entrance sequence too.
        SetAnimBool(GroundedAnimBool, true);

        // Zero out procedural leg IK for the standing/climb sequence — see BeginLineup for why.
        SetLegsAnimatorsBlendClientRpc(0f);

        StartCoroutine(AtStandPosSequence());
    }

    private IEnumerator AtStandPosSequence()
    {
        if (!IsServer || _isDone) yield break;

        _agent.enabled = false;

        // Rotate to face the booth window.
        bool rotationDone = false;
        _activeTween = transform
            .DORotateQuaternion(_standPos.rotation, 0.5f)
            .OnComplete(() => rotationDone = true);

        yield return new WaitUntil(() => rotationDone);

        yield return new WaitForSeconds(_data.preAttackPauseSeconds);

        if (_isDone) yield break;

        if (canClimb)
            yield return StartCoroutine(WindowAttackSequence());
        else
            yield return StartCoroutine(ShutterBangSequence());
    }

    /// <summary>
    /// Assigns the Animator reference used for all animation RPCs.
    /// Call this after swapping the mesh on a full-mutant SuspectCharacter prefab so that
    /// walking, climbing, and attack bools are driven on the correct skeleton.
    /// </summary>
    public void SetAnimator(Animator a) => _animator = a;

    /// <summary>Server-side: sets an Animator bool on all clients.</summary>
    public void SetAnimBool(string paramName, bool value) => SetAnimBoolClientRpc(paramName, value);

    /// <summary>Server-side: fires an Animator trigger on all clients.</summary>
    public void TriggerAnim(string paramName) => TriggerAnimClientRpc(paramName);

    // ── ClientRpcs ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Sets the Walking animator bool on all clients. Also drives the Speed float directly
    /// (1 while walking, 0 when stopped) since MutantEnemy's own Speed sync is suspended for
    /// the whole lineup/retreat sequence (SuspendForLineup / DOTween-driven walk-in) — without
    /// this the locomotion blend tree has no Speed input and the walk-in plays as an idle pose.
    /// </summary>
    [ClientRpc]
    private void SetWalkingClientRpc(bool walking)
    {
        if (_animator != null)
        {
            _animator.SetBool("Walking", walking);
            _animator.SetFloat("Speed", walking ? 1f : 0f);
        }
    }

    /// <summary>Sets the climbing animator bool on all clients for the breakthrough sequence.</summary>
    [ClientRpc]
    private void SetClimbingClientRpc(bool climbing)
    {
        if (_animator != null)
            _animator.SetBool(ClimbingAnimBool, climbing);
    }

    /// <summary>
    /// Enables or disables every <see cref="LegsAnimator"/> on this mutant (and its children)
    /// on all clients by setting its Blend to 0 or 1 (rather than toggling 'enabled', which would
    /// permanently skip LegsAnimator's own Start()/Initialize() if disabled before it first runs).
    /// Used to suspend procedural leg IK during the DOTween-driven walk-in and window
    /// climb-through, then restore it once the mutant resumes genuine NavMeshAgent-driven
    /// grounded locomotion (post-breakthrough chase, or retreat).
    /// </summary>
    [ClientRpc]
    private void SetLegsAnimatorsBlendClientRpc(float blend)
    {
        foreach (LegsAnimator legsAnimator in GetComponentsInChildren<LegsAnimator>(true))
        {
            legsAnimator.LegsAnimatorBlend = blend;
        }
    }

    /// <summary>Sets the BangOnShutters animator bool on all clients. Used to drive the shutter-attack animation.</summary>
    [ClientRpc]
    private void SetAttackClientRpc(bool attacking)
    {
        if (_animator != null)
            _animator.SetBool(BangOnShuttersAnimBool, attacking);
    }

    /// <summary>Fires an animator trigger on all clients.</summary>
    [ClientRpc]
    private void TriggerAnimClientRpc(string trigger)
    {
        if (_animator != null && !string.IsNullOrEmpty(trigger))
            _animator.SetTrigger(trigger);
    }

    /// <summary>Sets a named Animator bool on all clients. Used for scripted-entrance animations (e.g. falling, landing).</summary>
    [ClientRpc]
    private void SetAnimBoolClientRpc(string paramName, bool value)
    {
        if (_animator != null && !string.IsNullOrEmpty(paramName))
            _animator.SetBool(paramName, value);
    }

    /// <summary>No-op now that MutantEnemy's 'enabled' flag is never toggled — its
    /// InitialiseServer() call already set its internal _isActive NetworkVariable, which
    /// replicates on its own. Kept as a harmless RPC stub in case other callers still expect
    /// this hook to exist.</summary>
    [ClientRpc]
    private void EnableMutantEnemyClientRpc()
    {
    }

    /// <summary>Triggers hit feedback (sound + shake) on the shutter for all clients.</summary>
    [ClientRpc]
    private void HitShutterClientRpc()
    {
        ShutterController.Instance?.OnHitByMutant();
    }

    /// <summary>
    /// Updates the glass crack overlay to the given intermediate hit count on all clients.
    /// Called after every non-smashing hit in <see cref="WindowAttackSequence"/>.
    /// </summary>
    [ClientRpc]
    private void UpdateGlassClientRpc(int hitCount)
    {
        BreakableGlassController.Instance?.OnHitByMutant(hitCount);
    }

    /// <summary>
    /// Transitions the glass to the fully smashed state on all clients (hides normal glass,
    /// activates broken shards). Called on the final blow in <see cref="WindowAttackSequence"/>.
    /// </summary>
    [ClientRpc]
    private void SmashGlassClientRpc()
    {
        BreakableGlassController.Instance?.ApplySmash();
    }

    /// <summary>Plays the climb-through sound at full volume on all clients.</summary>
    [ClientRpc]
    private void PlayClimbThroughSoundClientRpc()
    {
        if (_climbThroughSound != null)
            SFXController.Instance?.Play(_climbThroughSound);
    }

    /// <summary>Plays the climb-land stinger on all clients the moment the mutant finishes climbing through.</summary>
    [ClientRpc]
    private void PlayClimbLandSoundClientRpc()
    {
        if (_climbLandSound != null)
            SFXController.Instance?.Play(_climbLandSound);
    }

    /// <summary>Starts the looping chase music on all clients with a fade-in.</summary>
    [ClientRpc]
    private void StartChaseMusicClientRpc()
    {
        if (_chaseMusic != null)
            MusicManager.Instance?.Play(_chaseMusic, loop: true, fadeInDuration: _chaseMusicFadeInSeconds);
    }
}
