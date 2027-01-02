using System;
using System.Collections;
using System.Collections.Generic;
using FIMSpace.FProceduralAnimation;
using Unity.Collections;
using GoodCopBadCop.Enemies;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

public enum DeathBehaviour { Destroy, PlayAnimation }

/// <summary>
/// Server-authoritative mutant NPC.
/// Chases the nearest living player and attacks them when within range.
/// Requires: NetworkObject, NavMeshAgent, Animator (optional).
/// </summary>
[RequireComponent(typeof(NavMeshAgent))]
public partial class MutantEnemy : NetworkBehaviour
{
    private static readonly List<MutantEnemy> s_activeInstances = new List<MutantEnemy>();

    /// <summary>
    /// Every MutantEnemy on an active GameObject (dormant suspects and players included; filter
    /// with <see cref="IsActive"/>/<see cref="IsDead"/>). Maintained via OnEnable/OnDisable so hot
    /// scans don't need FindObjectsByType. Do not add/remove instances while iterating.
    /// </summary>
    public static IReadOnlyList<MutantEnemy> ActiveInstances => s_activeInstances;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetActiveInstances() => s_activeInstances.Clear();

    private void OnEnable()  => s_activeInstances.Add(this);
    private void OnDisable() => s_activeInstances.Remove(this);

    /// <summary>
    /// Fired on the server just before this mutant is removed from play — either by fleeing
    /// and despawning, or by dying. Subscribe to this to defer any post-breakthrough logic
    /// (e.g. queuing the next suspect) until the mutant is truly out of the scene.
    /// </summary>
    public event Action OnRemovedFromPlay;

    /// <summary>
    /// Fired on the server the instant a <see cref="fleeInsteadOfDie"/> mutant begins its
    /// flee-and-despawn sequence — i.e. as soon as it starts running, unlike
    /// <see cref="OnRemovedFromPlay"/> which only fires once <see cref="fleeDespawnTimeout"/>
    /// has elapsed and the mutant is actually gone. Subscribe here to react immediately to the
    /// flee itself (e.g. a scripted finale mutant fleeing should end the encounter right away).
    /// </summary>
    public event Action OnFleeStarted;

    /// <summary>
    /// Fired on the server every time this mutant accepts damage in <see cref="TakeDamage"/>,
    /// before a lethal hit is resolved (so it also fires for a one-shot kill). Used by
    /// <see cref="FollowTrailThreat"/> so shooting a held pack mutant from out of range starts
    /// the encounter.
    /// </summary>
    public event Action<MutantEnemy> OnDamaged;

    // ── Static events ─────────────────────────────────────────────────────────

    /// <summary>
    /// Fired on the server when any <see cref="MutantEnemy"/> instance dies.
    /// <see cref="KillMutantTask"/> and other systems subscribe to this to detect scripted
    /// mutant kills without needing a direct reference to the instance.
    /// </summary>
    public static event Action OnAnyMutantKilled;

    /// <summary>
    /// Fired on the server the first time any <see cref="MutantEnemy"/> instance acquires a
    /// player target (i.e. transitions from idle/patrol to actively chasing).
    /// <see cref="FollowTrailThreat"/> subscribes while the follow-trail task is active so that
    /// encountering a pack mutant early skips straight to the kill-mutants task.
    /// </summary>
    /// <summary>
    /// Fired the first time ANY mutant anywhere in the world spots a player, passing the mutant
    /// instance that did the spotting. Subscribers that care about a specific pack (e.g.
    /// <see cref="FollowTrailThreat"/>) must check whether the passed mutant is one of theirs —
    /// this fires for the ambient world-population spawner's mutants too, not just packs.
    /// </summary>
    public static event Action<MutantEnemy> OnAnyMutantSpottedPlayer;

    // ── Configuration ─────────────────────────────────────────────────────────

    [SerializeField] private MutantEnemyData data;

    [Header("Animation (optional)")]
    [SerializeField] private Animator animator;
    [SerializeField] private string speedParameterName = "Speed";
    [SerializeField] private string groundedParameterName = "Grounded";
    [SerializeField] private string attackBoolName = "Attack";
    [SerializeField] private string deathBoolName = "Death";
    [Tooltip("Bool parameter set to true whenever the agent is moving. Derived from the synced Speed value — no extra NetworkVariable required.")]
    [SerializeField] private string runningBoolName = "Running";

    [Header("Ragdoll (optional)")]
    [Tooltip("Ragdoll controller for this mutant's rig. Enabled (which also disables the Animator above) on a permanent death, so the corpse falls physically instead of playing a death animation.")]
    [SerializeField] private RagdollController ragdollController;

    [Header("Look At (FLook Animator)")]
    [Tooltip("FIMSpace.FLook.FLookAnimator used to turn the head/spine toward the chased player. " +
             "If left empty, auto-assigned from a FLookAnimator found on this GameObject or its children.")]
    [SerializeField] private FIMSpace.FLook.FLookAnimator lookAnimator;

    [Tooltip("Maximum distance at which the mutant will aim the look animator at the player it is chasing. " +
             "Independent from attackRange/detectionRadius so head-tracking can be tuned separately.")]
    [SerializeField] private float lookAtRange = 12f;

    [Header("Attack Hitbox")]
    [Tooltip("Hitbox component used to sphere-cast at the melee hit frame.")]
    [SerializeField] private MutantAttackHitbox attackHitbox;

    [Tooltip("Seconds into the primary attack clip (\"Mutant Attack\") at which the melee impact lands. " +
             "Measured in clip time — scaled by the attack state's speed and the Animator's speed at runtime.")]
    [SerializeField] private float attackHitDelay = 0.4f;

    [Header("Second Attack Animation (optional)")]
    [Tooltip("When enabled, the mutant randomly picks between the primary attack state (\"Mutant Attack\") " +
             "and the second attack state below each time it attacks.")]
    [SerializeField] private bool useSecondAttackAnimation = false;

    [Tooltip("Animator state name to CrossFade into for the second attack animation. Only used when " +
             "useSecondAttackAnimation is enabled.")]
    [SerializeField] private string secondAttackStateName = "Mutant Attack 2";

    [Tooltip("Seconds into the second attack clip at which the melee impact lands. Only used when " +
             "useSecondAttackAnimation is enabled.")]
    [SerializeField] private float secondAttackHitDelay = 0.4f;

    private const string PrimaryAttackStateName = "Mutant Attack";
    private const float AttackCrossFadeDuration = 0.2f;

    [Header("Hit / Knockback Animation (optional)")]
    [Tooltip("When enabled, fires hitTriggerName on the Animator whenever this mutant survives a " +
             "knockback-carrying hit. Leave disabled for mutants whose rig/controller has no hit-reaction " +
             "state set up.")]
    [SerializeField] private bool enableHitAnimation = false;

    [Tooltip("Animator trigger parameter name fired for the hit/knockback reaction. Using a trigger (rather " +
             "than CrossFade) lets the Animator Controller's own transitions decide how/when to blend into " +
             "it, so it doesn't stomp whatever state (attack, locomotion, etc.) is currently playing. Only " +
             "used when enableHitAnimation is enabled.")]
    [SerializeField] private string hitTriggerName = "Hit";

    [Header("Door Interaction")]
    [Tooltip("Radius within which the mutant detects and forces open doors or gates blocking its NavMesh path.")]
    [SerializeField] private float doorDetectionRadius = 3f;

    [Tooltip("Minimum time in seconds between consecutive door-open attempts.")]
    [SerializeField] private float doorOpenCooldownDuration = 3f;

    [Header("Hit Feedback")]
    [Tooltip("Particle prefab instantiated on all clients at the point of impact when this enemy is hit.")]
    [SerializeField] private GameObject hitParticlePrefab;

    [Header("Gore")]
    [Tooltip("Collider used to compute random surface spawn points for gore pieces. Defaults to a CapsuleCollider or, failing that, any Collider found on this GameObject.")]
    [SerializeField] private Collider goreCollider;

    [Tooltip("Drop physical or cosmetic chunks in addition to the death blood splatters.")]
    [SerializeField] private bool dropGoreChunksOnDeath = false;

    [Tooltip("Random gore chunk/giblet prefabs that burst out of this mutant on a permanent death. Leave empty to disable gore entirely.")]
    [SerializeField] private GameObject[] goreDropPrefabs;

    [Tooltip("Minimum and maximum number of gore pieces spawned in the burst when this mutant dies.")]
    [SerializeField] private Vector2Int deathGoreBurstCountRange = new Vector2Int(4, 8);

    [Tooltip("Minimum and maximum random pop speed (units/sec) applied to each gore piece spawned in the death burst.")]
    [SerializeField] private Vector2 deathGoreBurstSpeedRange = new Vector2(3f, 7f);

    [Tooltip("Seconds before a spawned gore piece is automatically destroyed.")]
    [Min(0f)]
    [SerializeField] private float goreLifetime = 10f;

    [Tooltip("If a gore piece's Y position ever drops this many units below the point it spawned " +
             "at (e.g. it clipped through the floor and is falling forever, out of reach), it is " +
             "immediately despawned/destroyed instead of being left to fall indefinitely.")]
    [Min(0.1f)]
    [SerializeField] private float goreMaxFallDistance = 15f;

    [Tooltip("Seconds after a cosmetic gore piece becomes active before its Rigidbody is switched " +
             "to kinematic (perf optimization — once it's popped/fallen/settled there's no gameplay " +
             "reason left to keep simulating it). Networked JunkItem gore is unaffected; its " +
             "kinematic state is already managed by Netcode's NetworkRigidbody.")]
    [Min(0f)]
    [SerializeField] private float goreKinematicDelay = 2f;

    [Tooltip("Blood decal prefabs spawned on the ground where a cosmetic gore piece lands (i.e. one that landed outside the Trash Task's yard). Purely cosmetic/local — leave empty to disable landing decals.")]
    [SerializeField] private GameObject[] bloodDecalPrefabs;

    [Tooltip("Layer(s) considered 'ground' for the purpose of spawning a landing blood decal under a gore piece.")]
    [SerializeField] private LayerMask goreGroundLayer;

    [Tooltip("Seconds before a landing blood decal is automatically destroyed. 0 = never.")]
    [Min(0f)]
    [SerializeField] private float bloodDecalLifetime = 20f;

    [Tooltip("Networked blood-decal prefabs (must have a NetworkObject + GraffitiInteractable) spawned " +
             "under EVERY gore piece dropped in a death burst, whether or not it lands inside the Trash " +
             "Task's yard. Handed to CleanBloodTask as cosmetic blood (mop-able, never counted toward " +
             "any task or Checkpoint Integrity). All must be registered as Network Prefabs in the " +
             "NetworkManager. Leave empty to disable gore blood splatters entirely.")]
    [SerializeField] private GameObject[] yardBloodDecalPrefabs;

    [Tooltip("Small cosmetic blood-spray particle spawned alongside every gore blood-splatter decal " +
             "(both the yard splatter and any cosmetic landing decal), aligned with the same ground " +
             "normal and in world space. Purely cosmetic/local — not a NetworkObject, but broadcast to " +
             "every client via RPC for the yard splatter so it's visible everywhere. Leave unassigned " +
             "to disable.")]
    [SerializeField] private GameObject bloodParticlePrefab;

    [Tooltip("Seconds before a spawned blood particle effect is automatically destroyed.")]
    [Min(0f)]
    [SerializeField] private float bloodParticleLifetime = 3f;

    [Tooltip("'Splat' sound played (spatialized at the contact point, via SFXController) the instant a " +
             "cosmetic gore piece from the death burst first lands on the ground. Leave unassigned to disable.")]
    [SerializeField] private AudioClip goreLandingSound;

    [Header("Corpse Junk")]
    [Tooltip("Optional JunkItem component pre-attached (and disabled) to this corpse, matching the same " +
             "pre-attached-but-disabled pattern documented on JunkItem for SuspectCharacter bodies. When " +
             "assigned and Death Behaviour is PlayAnimation (the corpse persists instead of despawning " +
             "immediately), this is enabled on death so the corpse becomes collectible junk and is " +
             "registered with TakeOutTrashTask. Leave unassigned to skip (e.g. mutants using the Destroy " +
             "death behaviour, which despawn immediately and leave nothing to collect).")]
    [SerializeField] private JunkItem corpseJunkItem;

    [Tooltip("Dedicated interaction collider for corpseJunkItem. Kept disabled until death and excluded " +
             "from DisableColliders() so junk pickup still works after the corpse's other colliders are " +
             "disabled. Required (on the Interactable layer) when corpseJunkItem is assigned.")]
    [SerializeField] private Collider corpseJunkInteractionCollider;

    [Tooltip("When the corpse becomes collectible, replace corpseJunkInteractionCollider with a trigger box " +
             "fitted to the body's current skeletal pose (see CorpseInteractionColliderFitter). The authored " +
             "collider is shaped for the standing body, so a lying corpse (especially a quadruped like the " +
             "horse) was hard to target. Falls back to the authored collider when there are no skinned bones.")]
    [SerializeField] private bool fitCorpseColliderToPose = true;

    [Tooltip("World-space padding (m) added around the corpse's bones by the fitted interaction box, to reach " +
             "from the joint centres out to the body surface.")]
    [Min(0f)]
    [SerializeField] private float corpseColliderPadding = 0.3f;


    [Header("Aggro Target")]
    [Tooltip("If false, this mutant will never head for the booth on its own, regardless of the aggro chance roll.")]
    [SerializeField] private bool canAggro = true;

    [Tooltip("Transform the mutant will move toward when aggroed (e.g. the booth). Can also be assigned at runtime via SetAggroTarget().")]
    [SerializeField] private Transform aggroTarget;

    [Header("Death")]
    [Tooltip("Destroy: despawns immediately on death. PlayAnimation: triggers the death animation then despawns after a delay.")]
    [SerializeField] private DeathBehaviour deathBehaviour = DeathBehaviour.Destroy;

    [Tooltip("Seconds to wait after triggering the death animation before despawning. Only used when Death Behaviour is PlayAnimation.")]
    [Min(0f)]
    [SerializeField] private float deathAnimationDuration = 2f;

    [Tooltip("Sound played spatially on all clients when this enemy dies (or starts fleeing, for " +
             "flee-instead-of-die units). If unassigned, falls back to a low-pitched chase clip.")]
    [SerializeField] private AudioClip deathSound;

    [Header("Sounds")]
    [Tooltip("Clips played spatially at random when this mutant takes a hit and survives. " +
             "If empty, falls back to a higher-pitched chase clip so every mutant reacts to hits.")]
    [SerializeField] private AudioClip[] _hurtSounds;

    [Tooltip("Clips played spatially at random while this mutant is actively chasing a player. " +
             "Acts as an audible \"grunt\" that can alert nearby players to the mutant's presence.")]
    [SerializeField] private AudioClip[] _chaseSounds;

    [Tooltip("Minimum seconds between random chase screams/grunts.")]
    [Min(0.5f)]
    [SerializeField] private float _chaseScreamIntervalMin = 3f;

    [Tooltip("Maximum seconds between random chase screams/grunts.")]
    [Min(0.5f)]
    [SerializeField] private float _chaseScreamIntervalMax = 6f;

    [Tooltip("Random delay range (seconds) before the first grunt after this mutant acquires a target, " +
             "so a chase is announced almost immediately instead of after a full interval.")]
    [SerializeField] private Vector2 _chaseFirstGruntDelay = new Vector2(0.3f, 1.2f);

    [Range(0f, 1f)]
    [Tooltip("Base volume of hurt / chase / death vocals before the SFX volume setting is applied.")]
    [SerializeField] private float _vocalVolume = 1f;

    [Tooltip("Distance (m) within which hurt / chase vocals play at full volume.")]
    [Min(0.01f)]
    [SerializeField] private float _vocalMinDistance = 2.5f;

    [Tooltip("Distance (m) at which hurt / chase vocals fade to silence (linear rolloff).")]
    [Min(0.1f)]
    [SerializeField] private float _vocalMaxDistance = 18f;

    [Tooltip("Distance (m) within which the death sound plays at full volume.")]
    [Min(0.01f)]
    [SerializeField] private float _deathMinDistance = 3.5f;

    [Tooltip("Distance (m) at which the death sound fades to silence (linear rolloff).")]
    [Min(0.1f)]
    [SerializeField] private float _deathMaxDistance = 26f;

    [Range(0, 256)]
    [Tooltip("AudioSource priority for vocals (0 = highest). Kept above default (128) so grunts, hurt " +
             "and death sounds aren't voice-stolen by gunfire/footsteps during busy fights.")]
    [SerializeField] private int _vocalPriority = 48;

    [Tooltip("Minimum seconds between hurt sounds. Prevents shotgun pellets / flamethrower ticks from " +
             "stacking a dozen overlapping hurt clips in one frame.")]
    [Min(0f)]
    [SerializeField] private float _hurtSoundCooldown = 0.35f;

    [Tooltip("Pitch multiplier applied when a chase clip is reused as a hurt sound (no hurt clips assigned).")]
    [SerializeField] private float _hurtFallbackPitch = 1.2f;

    [Tooltip("Pitch multiplier applied when a chase clip is reused as the death sound (no death clip assigned).")]
    [SerializeField] private float _deathFallbackPitch = 0.75f;

    [Range(0f, 0.5f)]
    [Tooltip("Random pitch variance applied to each vocal clip.")]
    [SerializeField] private float _vocalPitchRandomness = 0.08f;

    [Tooltip("Seconds to fade out chase music when this mutant dies or flees.")]
    [Min(0f)]
    [SerializeField] private float _chaseMusicFadeOutSeconds = 2f;

    [Header("Footsteps")]
    [Tooltip("Clips played spatially at random for footsteps while this mutant is outside.")]
    [SerializeField] private AudioClip[] _outsideFootstepClips;

    [Tooltip("Clips played spatially at random for footsteps while this mutant is inside.")]
    [SerializeField] private AudioClip[] _insideFootstepClips;

    [Tooltip("Seconds between footstep sounds while moving. Mirrors the interval used by SuspectFootstepsAudio.")]
    [Min(0.05f)]
    [SerializeField] private float _footstepInterval = 0.5f;

    [Tooltip("Minimum NavMeshAgent speed (m/s) required to trigger footsteps.")]
    [SerializeField] private float _footstepMovementThreshold = 0.1f;

    [Range(0f, 0.5f)]
    [Tooltip("Random pitch variance applied to each footstep clip.")]
    [SerializeField] private float _footstepPitchRandomness = 0.1f;

    private const string FootstepAudioChildName = "Footsteps";

    [Tooltip("Dedicated AudioSource that follows this mutant and plays footsteps. Forced to fully 3D " +
             "linear rolloff in Awake. If unassigned, an AudioSource on a direct child named \"Footsteps\" " +
             "is used; failing that, falls back to a one-shot SFXController emitter.")]
    [SerializeField] private AudioSource _footstepAudioSource;

    [Range(0f, 1f)]
    [Tooltip("Base volume of each footstep before the SFX volume setting is applied.")]
    [SerializeField] private float _footstepVolume = 1f;

    [Tooltip("Distance (m) within which footsteps play at full volume.")]
    [Min(0.01f)]
    [SerializeField] private float _footstepMinDistance = 4f;

    [Tooltip("Distance (m) at which footsteps fade to silence (linear rolloff).")]
    [Min(0.1f)]
    [SerializeField] private float _footstepMaxDistance = 24f;

    [Tooltip("Agent speed (m/s) at which the footstep interval equals Footstep Interval. Faster movement " +
             "(e.g. sprinting at a player) shortens the interval proportionally so steps match the gait. " +
             "0 disables speed scaling.")]
    [Min(0f)]
    [SerializeField] private float _footstepReferenceSpeed = 3.5f;

    [Tooltip("Set to true when this mutant is outdoors, false when indoors. Controls which footstep clip set is used.")]
    [SerializeField] private bool _isOutside = true;

    [Header("Flee Behaviour")]
    [Tooltip("When enabled, reaching zero health triggers a rapid flee-and-despawn instead of a normal death. " +
             "Intended for fully-mutated civilian variants that cannot be permanently killed in the world.")]
    [SerializeField] private bool fleeInsteadOfDie = false;

    [Tooltip("Only used with fleeInsteadOfDie. When true (default), a killing blow from fire (flamethrower / " +
             "SetOnFire) is a permanent death. Disable for story mutants (e.g. Ocho) that must always flee, " +
             "even when burned.")]
    [SerializeField] private bool fireKillsPermanently = true;

    [Tooltip("NavMesh movement speed during the flee phase. Should be noticeably faster than normal move speed.")]
    [Min(1f)]
    [SerializeField] private float fleeSpeed = 12f;

    [Tooltip("Seconds after beginning the flee before the mutant force-despawns regardless of distance.")]
    [Min(1f)]
    [SerializeField] private float fleeDespawnTimeout = 8f;

    [Tooltip("While fleeing with no complete escape path (e.g. trapped inside the booth after climbing " +
             "through the window), the mutant runs to the nearest closed door within this radius and " +
             "forces it open — even a locked one.")]
    [Min(0f)]
    [SerializeField] private float fleeBreakoutDoorRadius = 8f;

    [Tooltip("While fleeing, if the mutant moves less than fleeStuckMinDistance over this many seconds " +
             "(e.g. pinned against a fence because the open ground away from the player is gated in), " +
             "it breaks out through the nearest closed gate/door even when a 'complete' path exists.")]
    [Min(0.25f)]
    [SerializeField] private float fleeStuckSeconds = 0.75f;

    [Tooltip("Minimum distance (m) the fleeing mutant must cover within fleeStuckSeconds to not count as stuck.")]
    [Min(0.05f)]
    [SerializeField] private float fleeStuckMinDistance = 1f;

    [Tooltip("Search radius (m) for a closed gate/door to break out through once the fleeing mutant is stuck.")]
    [Min(0f)]
    [SerializeField] private float fleeStuckGateSearchRadius = 25f;

    [Tooltip("Seconds the mutant keeps running out through a gate it just burst open before it resumes " +
             "steering away from the nearest player.")]
    [Min(0f)]
    [SerializeField] private float fleeThroughGateCommitSeconds = 2.5f;

    [Tooltip("How far (m) past a burst-open gate the mutant aims for while committed to running through it.")]
    [Min(1f)]
    [SerializeField] private float fleeThroughGateExitDistance = 6f;

    [Header("Friendly Fire")]
    [Tooltip("When true, TakeDamage() is a no-op for this mutant — pistol shots, melee hits (shovel, " +
             "hammer), shotgun pellets, flamethrower ticks, etc. all do nothing, regardless of whether " +
             "this mutant is currently active/hostile. Use this on suspects that should never be harmed " +
             "by player weapons — e.g. guard soldiers or story-critical suspects like Vlad.")]
    [SerializeField] private bool _ignoreFriendlyFireDamage = false;

    [Header("Deferred Initialisation")]
    [Tooltip("When false, InitialiseServer() is NOT called automatically on OnNetworkSpawn. " +
             "Use this when the enemy lives on a SuspectCharacter prefab and should only activate " +
             "after its booth cutscene completes. Call InitialiseServer() manually via SuspectCharacter.BeginMutantBehavior().")]
    [SerializeField] private bool _autoInitialiseOnSpawn = true;

    [Header("Full Mutant")]
    [Tooltip("Multiplier applied to MutantEnemyData.maxHealth when this enemy is a suspect that has " +
             "turned into a full mutant (set via MarkAsFullMutant() from SuspectCharacter.ActivateFullMutantForm). " +
             "2 = +100% health.")]
    [Min(0.01f)]
    [SerializeField] private float _fullMutantHealthMultiplier = 2f;

    // ── State ──────────────────────────────────────────────────────────────────

    private bool _isFullMutant;

    private NavMeshAgent _agent;
    private Transform _currentTarget;
    // Set only by the isolated attack room on the server. Spectators may walk up to the victim.
    internal Transform DemoTarget { get; set; }
    private float _health;
    private float _maxHealth;
    private float _attackCooldownTimer;
    private float _doorOpenCooldownTimer;
    private float _chaseScreamTimer;
    private bool _hadChaseTarget;
    private float _nextHurtSoundTime;
    private float _footstepTimer;
    private bool _isDead;
    private Coroutine _knockbackCoroutine;

    // Patrol & aggro state (server only)
    private Vector3 _spawnPosition;
    private bool _isAggroed;
    private bool _forceAggro;
    private bool _patrolWaiting;
    private float _patrolWaitTimer;
    private PerimiterFence _fenceTarget;
    private DoorController _doorTarget;

    // Flee breakout state (server only)
    private NavMeshPath _fleePath;
    private bool _fleeBreakoutPending;
    private Vector3 _fleeStuckAnchorPos;
    private float _fleeStuckAnchorTime;
    private Vector3 _fleeCommitTarget;
    private float _fleeCommitUntil;
    private const float FleeTickSeconds = 0.25f;

    // Committed flee steering (server only). The mutant holds one escape destination until it
    // nears it or the player cuts it off, instead of re-pathing every tick (which made it hitch).
    private NavMeshPath _fleeCandidatePath;
    private Vector3 _fleeDestination;
    private bool _hasFleeDestination;
    private float _fleeApproachUntil;
    private const float FleeDestinationDistance = 25f;
    private const float FleeRepickRemainingDistance = 6f;
    private const float FleeApproachCommitSeconds = 2.5f;
    private static readonly float[] FleeCandidateAngles = { 0f, 35f, -35f, 70f, -70f, 110f, -110f };

    // Lose-interest state (server only)
    /// <summary>Seconds accumulated while stuck at an unreachable target (door banging / settled partial path).</summary>
    private float _frustrationTime;
    /// <summary>Target the frustration timer is counting against; switching targets resets it.</summary>
    private object _frustrationTarget;
    /// <summary>
    /// Players/soldiers this mutant gave up on, mapped to the next Time.time their reachability may be
    /// re-checked. Ignored by targeting until reachable again and within renotice radius.
    /// </summary>
    private readonly Dictionary<Transform, float> _lostInterestTargets = new Dictionary<Transform, float>();
    /// <summary>True once this mutant gave up on its aggroTarget (e.g. the booth); it then patrols the yard instead.</summary>
    private bool _aggroLostInterest;
    /// <summary>True while patrolling around <see cref="_giveUpPatrolCenter"/> after losing interest.</summary>
    private bool _hasGiveUpPatrol;
    private Vector3 _giveUpPatrolCenter;
    /// <summary>Until this Time.time, lost-interest targets are re-noticed at any distance (set when hurt).</summary>
    private float _provokedUntil;
    private NavMeshPath _reachabilityPath;
    private const float LostInterestRecheckInterval = 1f;
    private const float ProvokedDuration = 6f;

    private bool IsAggroActive => _isAggroed && aggroTarget != null && !_aggroLostInterest;

    /// <summary>
    /// When true, the Chase branch of <see cref="ChaseLoop"/> re-targets whichever living
    /// player is currently nearest with no <see cref="MutantEnemyData.detectionRadius"/> cap,
    /// and smashes through any blocking <see cref="PerimiterFence"/> along the way — same as
    /// the aggro-to-<see cref="aggroTarget"/> path, but toward a dynamic player target instead
    /// of a fixed structure. Set via <see cref="SetBreachChargeMode"/>, used by
    /// <see cref="MutantBreachManager"/> so breach mutants relentlessly charge players instead
    /// of patrolling or waiting for one to wander into detection range.
    /// </summary>
    private bool _breachChargeMode;

    /// <summary>
    /// When true, this mutant is frozen in place — it does not target, chase, patrol, or attack,
    /// regardless of any player's proximity. Used by pack spawns (e.g. <see cref="FollowTrailThreat"/>)
    /// to keep freshly-spawned mutants exactly where they landed until a player actually approaches
    /// the encounter area, instead of letting them immediately wander/patrol away from it. Set via
    /// <see cref="SetHeld"/>; takes effect on the very next <see cref="ChaseLoop"/> tick.
    /// </summary>
    private bool _isHeld;

    /// <summary>
    /// Earliest time (Time.time) at which the breach-charge Chase branch is allowed to hunt for
    /// a new blocking fence again after the previous one broke. Gives the mutant a couple of
    /// seconds to actually walk through the gap it just opened before the straight-line sweep in
    /// <see cref="FindBlockingFenceTowardTarget"/> is allowed to flag a neighbouring, merely
    /// nearby fence segment as "blocking" — without this, a mutant would immediately re-detect
    /// an adjacent intact panel it never actually needed to break and go smash that too instead
    /// of walking through the opening straight ahead of it.
    /// </summary>
    private float _fenceRecheckAllowedTime;

    /// <summary>
    /// Until this Time.time, ChaseLoop forces a real SetDestination every tick (bypassing
    /// dedup). Set when a fence breaks: disabling its carving NavMeshObstacle re-links the
    /// NavMesh a frame or two later, so a path computed right at the break is still the stale
    /// partial one that routes around the old carve.
    /// </summary>
    private float _forceRepathUntilTime;

    /// <summary>Agent type the NavMeshAgent was authored with (NPC NavMesh). Used for patrol/idle.</summary>
    private int _defaultAgentTypeId;

    // Destination deduplication — prevents redundant SetDestination calls for stationary
    // targets, which cause a 1-frame path-recalculation stutter every retarget tick.
    private Vector3 _lastSetDestination = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
    private object _lastDestinationTarget;
    private const float DestinationChangeSqrThreshold = 0.25f; // skip re-set if target moved < 0.5 m

    /// <summary>Grace period after breaking a fence before hunting for another blocking one — see <see cref="_fenceRecheckAllowedTime"/>.</summary>
    private const float FenceRecheckGraceSeconds = 2f;

    // Stuck watchdog (server only) — see UpdateStuckWatchdog / TryRecoverOntoNavMesh.
    private Vector3 _stuckCheckPosition;
    private float _stuckTimer;
    private int _unstickAttempts;
    private float _nextOffMeshWarningTime;
    private const float StuckTimeoutSeconds = 2.5f;
    private const float StuckMinProgress = 0.3f;
    private static readonly float[] NavMeshRecoveryRadii = { 1f, 3f, 6f, 12f };
    private static readonly float[] UnstickSearchRadii = { 1.5f, 3f, 5f, 8f };

    /// <summary>
    /// True once this enemy has died, regardless of whether it has been despawned yet.
    /// </summary>
    public bool IsDead => _isDead;

    /// <summary>
    /// Valid only once <see cref="OnRemovedFromPlay"/> has fired. True when this enemy's removal
    /// was a genuine permanent death (normal kill, or a fire kill on a flee-instead-of-die unit).
    /// False when it was a flee-and-despawn (fleeInsteadOfDie unit killed by non-fire damage).
    /// <see cref="SuspectCharacter"/> reads this inside its OnRemovedFromPlay handler to decide
    /// whether to register or clear the legacy-mutant record for this suspect.
    /// </summary>
    public bool DiedPermanently { get; private set; }

    /// <summary>
    /// True once this mutant has been activated (<see cref="InitialiseServer"/> has run and
    /// <see cref="_isActive"/> is set), false while dormant. A <see cref="SuspectCharacter"/>'s
    /// own <see cref="MutantEnemy"/> component stays false until it actually transforms — read
    /// this to distinguish a genuine roaming/hostile mutant from a suspect that hasn't turned
    /// yet. Server value, replicated to every client via NetworkVariable.
    /// </summary>
    internal bool IsPermanentCorpse => _isPermanentCorpse.Value;
    public bool IsActive => _isActive.Value;

    /// <summary>
    /// True for a roaming, living mutant whose body the local player should not physically collide
    /// with (see PlayerMovementController.UpdateMutantCollisionIgnores). Dormant suspects stay solid.
    /// </summary>
    public bool IsHostileBody => IsActive && !_isDead;

    /// <summary>
    /// The mutant's true body radius for player separation — the NavMeshAgent radius, not the root
    /// CapsuleCollider, which on several prefabs is oversized (r 2.26) for hit detection.
    /// </summary>
    public float BodyRadius => _agent != null ? _agent.radius : 0.5f;

    private Collider[] _bodyBlockers;

    /// <summary>
    /// Solid (non-trigger) colliders on the mutant root, excluding CharacterControllers (resurrected
    /// corpses keep their player CC and must stay solid). These are moved by the NavMeshAgent with
    /// no Rigidbody, so overlapping a player makes the CharacterController's overlap recovery pop the
    /// player out — straight through a wall if one is behind them.
    /// </summary>
    public Collider[] BodyBlockers
    {
        get
        {
            if (_bodyBlockers == null)
            {
                var list = new List<Collider>();
                foreach (Collider col in GetComponents<Collider>())
                {
                    if (col != null && !col.isTrigger && !(col is CharacterController))
                        list.Add(col);
                }
                _bodyBlockers = list.ToArray();
            }
            return _bodyBlockers;
        }
    }

    /// <summary>
    /// True when this mutant has been flagged as a boss (see <see cref="SetBossHealthBar"/>) and
    /// should drive the screen-top <see cref="BossHealthBarUI"/>. Replicated to every peer.
    /// </summary>
    public bool IsBoss => _isBoss.Value;

    /// <summary>Boss name shown above the health bar. May be empty (nameless boss). Replicated.</summary>
    public string BossDisplayName => _bossDisplayName.Value.ToString();

    /// <summary>
    /// Current health as 0–1 of max. Only kept in sync for bosses (<see cref="IsBoss"/>) so normal
    /// mutants don't send per-hit health traffic. Replicated.
    /// </summary>
    public float BossHealthNormalized => _bossHealthNormalized.Value;

    private MutantSuspectBehaviour _suspectBehaviour;

    /// <summary>
    /// True when player weapons should treat this as a mutant hit: active mutants, plus dormant
    /// lineup mutants banging on the booth window (the hit hands them to hostile AI in
    /// <see cref="TakeDamage"/>). Replicated, so it is safe for client-side hit resolution.
    /// Dormant player-corpse mutants stay false so shots still reach PlayerHealth.
    /// </summary>
    public bool CanBeDamagedByPlayers =>
        _isActive.Value ||
        (_suspectBehaviour != null && _suspectBehaviour.IsWindowAttackHittable);

    // The captive stays protected until the server releases him.
    private readonly NetworkVariable<bool> _passiveOperator = new();

    private void UpdateOperatorSeat(bool previous, bool seated)
    {
        if (seated) gameObject.AddComponent<GoodCopBadCop.Broadcast.OperatorPose>();
        else if (TryGetComponent<GoodCopBadCop.Broadcast.OperatorPose>(out var pose))
        {
            pose.enabled = false;
            Destroy(pose);
        }
    }

    public void SeatRadioOperatorServer()
    {
        if (IsServer && !_isActive.Value) _passiveOperator.Value = true;
    }

    /// <summary>
    /// Server-side: whether this active mutant currently has a living player or responder target.
    /// Callers can use this to distinguish active pursuit/attack from aggroing on static world targets.
    /// </summary>
    public bool HasCombatTarget => _currentTarget != null;

    /// <summary>
    /// True when this mutant is outdoors, false when indoors. Controls which footstep clip set
    /// (<see cref="_outsideFootstepClips"/> vs <see cref="_insideFootstepClips"/>) is used.
    /// Mirrors <see cref="SuspectFootstepsAudio.IsOutside"/> — set externally if a mutant needs
    /// to track indoor/outdoor transitions at runtime. Defaults to the inspector-configured value.
    /// </summary>
    public bool IsOutside
    {
        get => _isOutside;
        set => _isOutside = value;
    }

    // Synced animator speed so non-owners see movement blend correctly
    private readonly NetworkVariable<float> _networkSpeed = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // Synced animator grounded state so non-owners see the correct grounded blend
    private readonly NetworkVariable<bool> _networkGrounded = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // The chased object ID plus one. Zero means no target, and object ID zero is valid.
    // Resolved locally on every client into a Transform so FLookAnimator can be driven
    // without requiring the target reference itself to be replicated.
    private readonly NetworkVariable<ulong> _networkLookTargetId = new NetworkVariable<ulong>(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    /// <summary>
    /// Server-authoritative gameplay-active flag. Replaces toggling <c>enabled</c> on this
    /// component: this NetworkBehaviour's own Unity-level enabled state must never change again
    /// (see <see cref="Awake"/>) because Netcode decides which NetworkBehaviours to include in a
    /// scene-object's synchronization stream based on each machine's own local
    /// isActiveAndEnabled at that moment — if the server had this component enabled (active
    /// mutant) while a newly-joining client's freshly-loaded copy still had it disabled (its own
    /// Awake-time default), the two machines built different-length synchronization payloads for
    /// the same object, corrupting the byte stream and native-crashing the client
    /// (NetworkObject.SynchronizeNetworkBehaviours). Being a NetworkVariable, this flag's current
    /// value is delivered correctly to every client — including ones that join long after the
    /// mutant activated — via ordinary variable replication instead of a ClientRpc that only
    /// reaches whoever happens to be connected at the moment it fires.
    /// </summary>
    private readonly NetworkVariable<bool> _isActive = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // Boss health bar state. _isBoss drives the bar; the name is optional (empty = no label).
    // Health is 0–1 and only written while IsBoss. NetworkVariables (not RPCs) so late joiners
    // see the bar mid-fight.
    private readonly NetworkVariable<bool> _isBoss = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<FixedString64Bytes> _bossDisplayName = new NetworkVariable<FixedString64Bytes>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<float> _bossHealthNormalized = new NetworkVariable<float>(
        1f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // Corpse state for late joiners. Connected clients get the death through the existing
    // ClientRpcs (which keep their ordering relative to the gore RPCs); clients that join later
    // never receive those, so OnNetworkSpawn re-applies the corpse from these values.
    private readonly NetworkVariable<bool> _isPermanentCorpse = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<bool> _isCorpseJunkCollectible = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // ── Lifecycle ──────────────────────────────────────────────────────────────

    private void Awake()
    {
        GoodCopBadCop.Effects.ActorRimRenderer.Register(this);
        _agent = GetComponent<NavMeshAgent>();
        _suspectBehaviour = GetComponent<MutantSuspectBehaviour>();

        if (goreCollider == null)
            goreCollider = GetComponent<CapsuleCollider>() as Collider ?? GetComponent<Collider>();

        if (lookAnimator == null)
            lookAnimator = GetComponentInChildren<FIMSpace.FLook.FLookAnimator>(true);

        if (_footstepAudioSource == null)
        {
            Transform footstepChild = transform.Find(FootstepAudioChildName);
            if (footstepChild != null)
                _footstepAudioSource = footstepChild.GetComponent<AudioSource>();
        }

        if (_footstepAudioSource != null)
        {
            SpatialAudioUtility.ConfigureShortRange3D(_footstepAudioSource, _footstepMinDistance, _footstepMaxDistance);
            _footstepAudioSource.playOnAwake = false;
            _footstepAudioSource.loop = false;
        }

        // Always stay enabled — see the comment on _isActive above. Dormancy is now driven
        // entirely by _isActive (defaults to false), never by this component's own Unity
        // enabled flag, so every client's synchronization payload for this NetworkBehaviour
        // stays consistent regardless of when it joins.
        enabled = true;
    }


    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _passiveOperator.OnValueChanged += UpdateOperatorSeat;
        if (_passiveOperator.Value) UpdateOperatorSeat(false, true);

        if (IsServer && _autoInitialiseOnSpawn)
        {
            InitialiseServer();
        }

        // All clients track the synced speed and grounded state for animation
        _attackCue.OnValueChanged += OnSignatureChanged;
        OnSignatureChanged(default, _attackCue.Value);
        _networkSpeed.OnValueChanged += OnNetworkSpeedChanged;
        ApplyAnimatorSpeed(_networkSpeed.Value);

        _networkGrounded.OnValueChanged += OnNetworkGroundedChanged;
        ApplyAnimatorGrounded(_networkGrounded.Value);

        // All clients resolve the synced look target id into a local Transform for FLookAnimator.
        _networkLookTargetId.OnValueChanged += OnNetworkLookTargetChanged;
        ApplyLookTarget(_networkLookTargetId.Value);

        // All clients show the screen-top boss health bar while this mutant is flagged as a boss.
        _isBoss.OnValueChanged += OnIsBossChanged;
        RefreshBossHealthBar();

        // Late joiner arriving after a permanent kill: it never received the death ClientRpcs,
        // so rebuild the corpse locally (pose then comes from RagdollPoseSync's snapshot).
        if (!IsServer && _isPermanentCorpse.Value)
        {
            ApplyCorpseStateLocal();
            if (_isCorpseJunkCollectible.Value)
                ApplyCorpseJunkPickupState();
        }

        // Server-only: any corpse still lingering (deathBehaviour == PlayAnimation, see Die())
        // gets swept away the next time a day starts, regardless of where it died.
        if (IsServer && ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart += DespawnCorpseOnDayStart;
    }

    public override void OnNetworkDespawn()
    {
        RestoreOperatorData();
        _passiveOperator.OnValueChanged -= UpdateOperatorSeat;
        base.OnNetworkDespawn();
        _attackCue.OnValueChanged -= OnSignatureChanged;
        _networkSpeed.OnValueChanged -= OnNetworkSpeedChanged;
        _networkGrounded.OnValueChanged -= OnNetworkGroundedChanged;
        _networkLookTargetId.OnValueChanged -= OnNetworkLookTargetChanged;
        _isBoss.OnValueChanged -= OnIsBossChanged;
        BossHealthBarUI.Unregister(this);

        if (IsServer && ShiftManager.Instance != null)
            ShiftManager.Instance.OnDayStart -= DespawnCorpseOnDayStart;
    }

    // ── Boss Health Bar ────────────────────────────────────────────────────────

    /// <summary>
    /// Server-only. Flags this mutant as a boss so every client shows its health in the
    /// screen-top <see cref="BossHealthBarUI"/>. Call after <see cref="NetworkObject.Spawn"/>.
    /// A null/empty <paramref name="displayName"/> shows the bar without a name label.
    /// Pass <paramref name="isBoss"/> = false to clear.
    /// </summary>
    public void SetBossHealthBar(string displayName, bool isBoss = true)
    {
        if (!IsServer) return;

        // Name first so clients already have it when the _isBoss change registers the bar.
        _bossDisplayName.Value = !isBoss || string.IsNullOrEmpty(displayName)
            ? default
            : new FixedString64Bytes(displayName.Length > 60 ? displayName.Substring(0, 60) : displayName);
        _isBoss.Value = isBoss;

        SyncBossHealth();
    }

    /// <summary>Server-only: pushes current health to the replicated 0–1 value when this is a boss.</summary>
    private void SyncBossHealth()
    {
        if (!IsServer || !IsSpawned || !IsBoss) return;

        float normalized = _isDead ? 0f : (_maxHealth > 0f ? Mathf.Clamp01(_health / _maxHealth) : 1f);
        _bossHealthNormalized.Value = normalized;
    }

    private void OnIsBossChanged(bool previous, bool current)
    {
        RefreshBossHealthBar();
    }

    private void RefreshBossHealthBar()
    {
        if (IsBoss)
        {
            BossHealthBarUI.Register(this);
            if (transform.Find("Chair restraints") && !TryGetComponent<OperatorEffects>(out _))
                gameObject.AddComponent<OperatorEffects>();
        }
        else
            BossHealthBarUI.Unregister(this);
    }

    /// <summary>
    /// Server-side <see cref="ShiftManager.OnDayStart"/> handler. Corpses left behind by a
    /// permanent kill with <see cref="deathBehaviour"/> set to <see cref="DeathBehaviour.PlayAnimation"/>
    /// are never despawned by <see cref="Die"/> itself (they persist so they can be collected as
    /// junk — see <see cref="EnableCorpseJunkPickup"/>), so any that are still around once the
    /// next day starts are cleaned up here instead of lingering forever.
    /// </summary>
    private void DespawnCorpseOnDayStart()
    {
        // DiedPermanently (as opposed to _isDead alone) excludes mutants mid-flee — those
        // despawn on their own via FleeAndDespawn and should survive to be re-encountered later,
        // not be swept up as a corpse.
        if (!DiedPermanently || !IsSpawned)
            return;

        // A killed resurrected player corpse that is still its owner's PlayerObject must never be
        // despawned out from under the spectating client — ReviveManager owns that lifecycle.
        if (NetworkObject.IsPlayerObject)
            return;

        NetworkObject.Despawn();
    }

    /// <summary>True when a permanent death leaves a persisting corpse (not despawned by <see cref="Die"/>).</summary>
    public bool LeavesCorpse => deathBehaviour == DeathBehaviour.PlayAnimation;

    // ── Day-transition cleanup ────────────────────────────────────────────────

    /// <summary>
    /// Server-only. Despawns every mutant still in play so no mutant carries over into the next
    /// day. Called by <see cref="ShiftManager.TriggerEndOfShiftReportServerRpc"/> when the player
    /// ends the day at the bunk bed, before the campaign advances and the report is shown.
    /// Covers ambient, pack, breach, legacy, scripted and booth-intruder mutants, mutants mid-flee,
    /// and suspects that have turned into full mutants. Skipped:
    ///   • ordinary dormant suspects (owned by <see cref="SuspectController"/>);
    ///   • resurrected player corpses (owned by ReviveManager / <see cref="CorpseResurrectionController"/>);
    ///   • permanently-killed corpses (swept by <see cref="DespawnCorpseOnDayStart"/>);
    ///   • in-scene placed objects, which must not be destroyed by a runtime despawn.
    /// </summary>
    /// <returns>Number of mutants despawned.</returns>
    public static int DespawnAllForDayTransitionServer()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsServer) return 0;

        int count = 0;
        MutantEnemy[] mutants = FindObjectsByType<MutantEnemy>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (MutantEnemy mutant in mutants)
        {
            if (mutant == null || !mutant.ShouldDespawnForDayTransition()) continue;
            mutant.DespawnForDayTransitionServer();
            count++;
        }

        if (count > 0)
            Debug.Log($"[MutantEnemy] Day transition — despawned {count} leftover mutant(s).");
        return count;
    }

    private bool ShouldDespawnForDayTransition()
    {
        if (!IsSpawned || NetworkObject == null) return false;
        if (NetworkObject.IsPlayerObject || NetworkObject.InScenePlaced) return false;
        if (GetComponent<CorpseResurrectionController>() != null) return false;
        if (DiedPermanently) return false;

        SuspectCharacter suspect = GetComponent<SuspectCharacter>();
        if (suspect != null)
            return suspect.IsFullMutantInPlay;

        return true;
    }

    /// <summary>
    /// Server-only. Removes this mutant immediately, treating it as having escaped (not killed):
    /// no kill event, no MutantBit, no corpse. A turned suspect is recorded as a legacy mutant via
    /// <see cref="SuspectCharacter.ResolveFullMutantAsEscapedServer"/>. Instance listeners are
    /// dropped instead of invoked so lineup/pack/finale callbacks from the finished day cannot
    /// advance the next day's state (e.g. ready the next suspect or end a shift).
    /// </summary>
    private void DespawnForDayTransitionServer()
    {
        bool wasChasing = _currentTarget != null;
        StopAllCoroutines();
        _isDead = true;
        _swarm.Value = default;
        DiedPermanently = false;

        if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
            _agent.ResetPath();

        GetComponent<SuspectCharacter>()?.ResolveFullMutantAsEscapedServer();

        OnRemovedFromPlay = null;
        OnFleeStarted = null;

        if (wasChasing)
            StopChaseMusicClientRpc();

        NetworkObject.Despawn();
    }

    /// <summary>
    /// Configures this MutantEnemy as the dormant brain of a resurrected player corpse
    /// (<see cref="CorpseResurrectionController"/>): killing it is always a real death (never a
    /// flee-and-despawn), the body ragdolls through <paramref name="ragdoll"/> and persists so it
    /// can be bagged. Call from Awake on every peer, before spawn.
    /// </summary>
    public void ConfigureAsPersistentCorpse(RagdollController ragdoll)
    {
        fleeInsteadOfDie = false;
        deathBehaviour = DeathBehaviour.PlayAnimation;

        if (ragdollController == null)
            ragdollController = ragdoll;
    }

    /// <summary>
    /// Sets up health, NavMeshAgent settings, and starts the chase loop.
    /// Called automatically from OnNetworkSpawn on the server, unless a MutantSuspectBehaviour
    /// component is present — in that case it is called manually after lineup breakthrough.
    /// </summary>
    public void InitialiseServer()
    {
        if (data == null)
        {
            Debug.LogError($"[MutantEnemy] No MutantEnemyData assigned on {gameObject.name}. Despawning.", this);
            NetworkObject.Despawn();
            return;
        }

        if (!_isFullMutant && data.liftSlash) _signature = new FullMutantAttack(FullMutantStyle.LiftSlash);
        if (IsServer && _signature.CommandsBees) _swarm.Value = new SwarmState { Phase = BeePhase.Orbit };
        _health = data.maxHealth * (_isFullMutant ? _fullMutantHealthMultiplier : 1f);
        _maxHealth = _health;
        SyncBossHealth();

        // Marks this mutant as gameplay-active. Does NOT touch this component's Unity
        // enabled flag — that stays permanently true from Awake() onward (see _isActive).
        if (IsServer)
            _isActive.Value = true;

        _agent.speed = data.moveSpeed;
        _agent.angularSpeed = data.angularSpeed;
        _agent.acceleration = data.acceleration;
        _agent.stoppingDistance = data.stoppingDistance;
        _agent.updateRotation = true;
        // isStopped throws on a disabled/off-mesh agent, which would abort before ChaseLoop
        // starts and leave an "active" mutant that never targets anyone. ChaseLoop recovers
        // off-mesh agents itself (TryRecoverOntoNavMesh).
        if (_agent.enabled && _agent.isOnNavMesh)
            _agent.isStopped = false;
        else
            Debug.LogWarning($"[MutantEnemy] {name} initialised with its NavMeshAgent " +
                             $"{(_agent.enabled ? "off the NavMesh" : "disabled")} — ChaseLoop will try to recover.", this);

        _defaultAgentTypeId = _agent.agentTypeID;

        _spawnPosition = transform.position;
        _isAggroed = canAggro && aggroTarget != null && (_forceAggro || UnityEngine.Random.value < data.aggroChance);

        _aggroLostInterest = false;
        _hasGiveUpPatrol = false;
        _lostInterestTargets.Clear();
        ResetFrustration();

        _chaseScreamTimer = UnityEngine.Random.Range(_chaseScreamIntervalMin, _chaseScreamIntervalMax);

        StartCoroutine(ChaseLoop());
    }

    /// <summary>
    /// Assigns the Animator reference used for speed and grounded blending.
    /// Call this before <see cref="InitialiseServer"/> when the enemy's Animator lives on a
    /// child that is only activated at runtime (e.g. the Mutated Version mesh on a SuspectCharacter prefab).
    /// </summary>
    public void SetAnimator(Animator a, SuspectData suspect = null)
    {
        animator = a;
        // Only the transformed rig is short. The civilian keeps the shared suspect capsule.
        if (suspect != null && suspect.fullMutantStyle == FullMutantStyle.TripleSwipe &&
            TryGetComponent<CapsuleCollider>(out var body))
        {
            body.radius = 0.49f;
            body.height = 2.19f;
            body.center = Vector3.up * (body.height * 0.5f);
        }
        _drawController = suspect == null ? null : suspect.drawAttackController;
        _alternateController = suspect == null ? null :
            suspect.fullMutantStyle == FullMutantStyle.Barrier
                ? suspect.forwardAttackController : suspect.delayedAttackController;
        if (a != null && a.runtimeAnimatorController != _alternateController && a.runtimeAnimatorController != _drawController)
            _primaryController = a.runtimeAnimatorController;
        // The mutant mesh may have been inactive when the initial network state arrived.
        if (!IsSpawned) return;
        ApplyAnimatorSpeed(_networkSpeed.Value);
        ApplyAnimatorGrounded(_networkGrounded.Value);
        OnSignatureChanged(default, _attackCue.Value);
    }

    /// <summary>
    /// Prevents <see cref="InitialiseServer"/> from firing automatically during
    /// <see cref="OnNetworkSpawn"/>. Must be called before <see cref="NetworkObject.Spawn"/>
    /// on the server when this enemy lives on a <see cref="SuspectCharacter"/> prefab and must
    /// stay dormant until the booth cutscene ends and
    /// <see cref="SuspectCharacter.BeginMutantBehavior"/> fires.
    /// </summary>
    public void DisableAutoInit() => _autoInitialiseOnSpawn = false;

    /// <summary>
    /// Flags this enemy as a suspect that has turned into a full mutant, so the next
    /// <see cref="InitialiseServer"/> scales starting health by <see cref="_fullMutantHealthMultiplier"/>.
    /// Server-only; called from <see cref="SuspectCharacter.ActivateFullMutantForm"/>.
    /// </summary>
    public void MarkAsFullMutant(SuspectData suspect = null)
    {
        _isFullMutant = true;
        _signature = new FullMutantAttack(suspect != null ? suspect.fullMutantStyle : FullMutantStyle.Standard);
    }

    // ── Server Loops ───────────────────────────────────────────────────────────

    /// <summary>
    /// Periodically re-evaluates the nearest player target and issues NavMesh destinations.
    /// Priority order per tick: Chase > Aggro toward target > Patrol > Idle.
    /// Runs only on the server.
    /// </summary>
    private IEnumerator ChaseLoop()
    {
        const float retargetInterval = 0.5f;

        // Wait one frame for the NavMeshAgent to place itself on the NavMesh surface
        // after being instantiated at runtime. Without this, SetDestination silently
        // fails on freshly spawned agents that haven't yet been linked to the mesh.
        yield return null;

        while (!_isDead)
        {
            if (!_agent.isOnNavMesh && !TryRecoverOntoNavMesh())
            {
                yield return new WaitForSeconds(retargetInterval);
                continue;
            }

            if (InSignatureAttack)
            {
                yield return null;
                continue;
            }

            if (_signature.Enabled)
            {
                _agent.speed = data.moveSpeed;
                _agent.stoppingDistance = data.stoppingDistance;
            }

            if (_isHeld)
            {
                // Frozen — no targeting, no movement, no patrol. Just sit tight until released.
                SetAgentType(_defaultAgentTypeId);
                _agent.ResetPath();
                ResetStuckWatchdog();
                yield return new WaitForSeconds(retargetInterval);
                continue;
            }

            bool wasChasing = _currentTarget != null;
            _currentTarget = DemoTarget != null
                ? (DemoTarget.TryGetComponent<PlayerHealth>(out var demoHealth) && !demoHealth.IsDead ? DemoTarget : null)
                : FindNearestTarget(ignoreDetectionRadius: _breachChargeMode);

            if (_signature.Jabs && _currentTarget == null) _pulseTarget = null;
            if (!wasChasing && _currentTarget != null)
                OnAnyMutantSpottedPlayer?.Invoke(this);

            // Mutants always use their default (Humanoid) agent type. During a breach the
            // MutantBreachManager disables perimeter-fence carving so paths run through fence lines.
            bool assaulting = _currentTarget != null || IsAggroActive;

            if (_currentTarget == null && !IsAggroActive)
                ResetFrustration();

            if (assaulting)
                UpdateStuckWatchdog(_currentTarget != null ? _currentTarget.position : aggroTarget.position, retargetInterval);
            else
                ResetStuckWatchdog();

            if (_currentTarget != null)
            {
                // ── Chase ──────────────────────────────────────────────────────

                if (_signature.Chops && _attackCue.Value.Style != FullMutantStyle.AxeChop && _knockbackCoroutine == null)
                {
                    BeginSignatureAttack(drawing: true);
                    yield return null;
                    continue;
                }

                // Re-check for a blocking fence every tick while chasing — in every mode, not just
                // breach charge — so any mutant (ambient, aggroed, or breach) smashes through a
                // fence standing between it and the player. Checks both the straight line to the
                // player and the agent's actual path: on the Mutant NavMesh the path runs straight
                // through fence lines, so any fence it crosses must be broken, not walked through.
                {
                    if (_fenceTarget == null && Time.time >= _fenceRecheckAllowedTime)
                        _fenceTarget = FindBlockingFenceTowardTarget(_currentTarget.position)
                                       ?? FindBlockingFenceAlongPath();

                    if (_fenceTarget != null && _fenceTarget.IsSpawned && !_fenceTarget.IsPassableByMutant
                        && (data.smashFenceInOneHit || !IsInsideYard()))
                    {
                        if (_knockbackCoroutine == null)
                            _agent.isStopped = false;
                        _agent.stoppingDistance = data.fenceStopDistance;
                        SetAgentDestination(GetFenceApproachPoint(_fenceTarget, _currentTarget.position), _fenceTarget);

                        if (IsFenceTargetInRange())
                            TryAttackFence();

                        yield return new WaitForSeconds(retargetInterval);
                        continue;
                    }

                    // No blocking fence (or it just broke) — drop it, give ourselves a couple of
                    // seconds to actually walk through the opening before hunting for another
                    // one, and fall through to a direct charge at the player below.
                    if (_fenceTarget != null)
                    {
                        _fenceRecheckAllowedTime = Time.time + FenceRecheckGraceSeconds;
                        _forceRepathUntilTime = Time.time + FenceRecheckGraceSeconds;
                    }
                    _fenceTarget = null;
                    _agent.stoppingDistance = data.stoppingDistance;
                }

                if (Time.time < _forceRepathUntilTime)
                    InvalidateDestination();
                if (_signature.Enabled)
                {
                    // The shared agent stops three metres away, out of reach for a planted crush.
                    _agent.stoppingDistance = _signature.Rushes ? 1.1f : 0.95f;
                    // Leave room for Sandro’s extended arm to cross the target.
                    if (_signature.Spins) _agent.stoppingDistance = 2.1f;
                    if (_signature.TripleSwipe)
                    {
                        _agent.stoppingDistance = FullMutantAttack.TripleSwipeStandOff;
                        _agent.speed = 1.45f;
                    }
                    if (_signature.Hooks)
                    {
                        _agent.stoppingDistance = 1.22f;
                        _agent.speed = 3.21f;
                    }
                    if (_signature.Flies)
                    {
                        _agent.stoppingDistance = 1.3f;
                        _agent.speed = 3.59f;
                    }
                    if (_signature.Pounces)
                    {
                        _agent.stoppingDistance = 1.25f;
                        _agent.speed = 3.04f;
                    }
                    if (_signature.Slashes)
                    {
                        _agent.stoppingDistance = 1.35f;
                        _agent.speed = 3.12f;
                    }
                    if (_signature.CommandsBees)
                    {
                        _agent.stoppingDistance = 2f;
                        _agent.speed = 2.58f;
                    }
                    if (_signature.Snips)
                    {
                        _agent.stoppingDistance = 1.32f;
                        _agent.speed = 3.45f;
                    }
                    if (_signature.Overhead)
                    {
                        _agent.stoppingDistance = 2f;
                        _agent.speed = 3f;
                    }
                    if (_signature.DoubleSwipe)
                    {
                        _agent.stoppingDistance = _signature.LongArmSwipe ? 1.65f : 1.1f;
                        _agent.speed = _signature.LongArmSwipe ? 1.76f : 4.5f;
                    }
                    if (_signature.Jabs)
                    {
                        _agent.stoppingDistance = 1.5f;
                        _agent.speed = PulseChaseSpeed();
                    }
                    if (_signature.Bites)
                    {
                        _agent.stoppingDistance = 0.53f;
                        _agent.speed = 1.9f;
                    }
                    if (_signature.Lifts) _agent.stoppingDistance = 1.3f;
                    if (_signature.Grabs)
                    {
                        _agent.stoppingDistance = 1.7f;
                        _agent.speed = Mathf.Max(data.moveSpeed, 7.5f);
                    }
                    if (_signature.Slaps)
                    {
                        // Match the shuffle and leave room for the palm to sweep across the player.
                        _agent.stoppingDistance = 1.9f;
                        _agent.speed = Mathf.Min(data.moveSpeed, 0.55f);
                    }
                    if (_signature.Lunges)
                    {
                        // Keep her long arm in range during recovery and match the crossover gait.
                        _agent.stoppingDistance = 2.25f;
                        _agent.speed = Mathf.Min(data.moveSpeed, 1.65f);
                    }
                    if (_signature.Rushes) _agent.speed = Mathf.Min(data.moveSpeed, 1.15f);
                    if (_signature.Dives) _agent.speed = Mathf.Max(data.moveSpeed, 5.2f);
                    // Match the folded-arm sprint stride on Noe's scaled rig.
                    if (_signature.Headbutts) _agent.speed = Mathf.Max(data.moveSpeed, 6.8f);
                    if (_signature.Ambushes) _agent.speed = Mathf.Min(data.moveSpeed, 1.45f);
                    if (_operatorOriginal) _agent.speed = data.moveSpeed;
                }
                Vector3 destination = _signature.Predicts ? PredictCrossing(0f) : _currentTarget.position;
                bool parkingAttendant = _signature.Blocks || _signature.Advances;
                if (parkingAttendant)
                    _signature = FullMutantAttack.ChooseBarrier(destination - transform.position,
                        transform.forward, !_preferSideBlock && _alternateController != null);
                if ((_signature.Deals || parkingAttendant || _signature.Arcs) && HasClearMeleePath(_currentTarget))
                {
                    Vector3 offset = destination - transform.position;
                    Vector3 step = _signature.Arcs ? _signature.ArcStep(offset) : _signature.ShuffleStep(offset, _shuffleLeft);
                    if (step != Vector3.ProjectOnPlane(offset, Vector3.up) &&
                        !_agent.Raycast(transform.position + step, out _) &&
                        !IsLineBlockedByGeometry(transform.position + Vector3.up,
                            transform.position + step + Vector3.up, _currentTarget))
                    {
                        destination = transform.position + step;
                        if (!_signature.Arcs) _shuffleLeft = !_shuffleLeft;
                    }
                }
                if (_signature.Rams)
                {
                    Vector3 heading = Vector3.ProjectOnPlane(destination - transform.position, Vector3.up).normalized;
                    bool straight = Vector3.Dot(_lastRamHeading, heading) > 0.97f &&
                        Vector3.Dot(transform.forward, heading) > 0.94f &&
                        Time.time - _lastRunSample < retargetInterval * 1.6f &&
                        _agent.velocity.sqrMagnitude > 0.1f && !_agent.Raycast(destination, out _) &&
                        HasClearMeleePath(_currentTarget);
                    _straightRun = straight ? Mathf.Min(1f, _straightRun + retargetInterval) : 0f;
                    _lastRamHeading = heading;
                    _lastRunSample = Time.time;
                    _agent.speed = data.moveSpeed * Mathf.Lerp(0.78f, 1.25f, _straightRun);
                }
                SetAgentDestination(destination, _currentTarget);

                float distanceToTarget = Vector3.Distance(transform.position, _currentTarget.position);
                bool pathBlocked = !_agent.pathPending
                                   && _agent.pathStatus != NavMeshPathStatus.PathComplete;

                // A player sealed behind a wall/closed door can be within attackRange of the mutant
                // pressed against the other side. That's a siege, not melee — don't swing (and reset
                // frustration) through the wall.
                bool sealedOffBehindWall = pathBlocked
                                           && IsLineBlockedByGeometry(transform.position + Vector3.up,
                                                                      _currentTarget.position + Vector3.up,
                                                                      _currentTarget);

                float meleeRange = _signature.Enabled ? _signature.Range : data.attackRange;
                if (distanceToTarget <= meleeRange && !sealedOffBehindWall &&
                    (!_signature.Enabled || HasClearMeleePath(_currentTarget)))
                {
                    ResetFrustration();
                    TryAttack();
                }
                else if (pathBlocked)
                {
                    // Carved fences cut the NavMesh, so the target is unreachable and the path
                    // ends at the edge of the carved gap. If the straight-line sweep missed the
                    // fence (e.g. the sweep slipped past a panel edge), attack whichever
                    // fence is at the end of the path. Otherwise, fall back to door banging.
                    PerimiterFence pathBlocker = Time.time >= _fenceRecheckAllowedTime
                        ? FindFenceNearPoint(_agent.pathEndPosition)
                        : null;

                    if (pathBlocker != null)
                    {
                        _fenceTarget = pathBlocker;
                    }
                    else
                    {
                        TryBangBlockingDoorTowardTarget(_currentTarget);

                        // Stuck at the end of a partial path (player sealed in the booth): build
                        // frustration and eventually give up on this player and patrol the yard.
                        if (IsSettledAtPartialPathEnd()
                            && AccumulateFrustration(_currentTarget, retargetInterval))
                        {
                            LoseInterestInCurrentTarget();
                        }
                    }
                }
                else if (!_agent.pathPending)
                {
                    // Reachable again (path complete) — still a real chase, not a siege.
                    ResetFrustration();
                }
            }
            else
            {
                // Lost or never had a player target; reset patrol state so we
                // pick a new waypoint immediately rather than waiting out a stale timer.
                if (wasChasing)
                {
                    _patrolWaiting = false;
                    // Drop any fence picked toward the (now lost) player so the aggro branch
                    // below re-evaluates the fence actually between us and the aggro target.
                    _fenceTarget = null;
                    _agent.stoppingDistance = data.stoppingDistance;
                }

                if (_isAggroed && aggroTarget != null && !_aggroLostInterest)
                {
                    // ── Aggro ──────────────────────────────────────────────────

                    // Drop stale door target.
                    if (_doorTarget != null && (!_doorTarget.IsSpawned || !_doorTarget.IsDoorClosed))
                    {
                        _doorTarget = null;
                        InvalidateDestination();
                    }

                    // Re-check for a fence directly between us and the aggro target before
                    // committing to a NavMesh route — this must happen every tick (not just when
                    // _fenceTarget is null in Update()) so a freshly-detected fence redirects the
                    // agent immediately instead of first routing the long way around via NavMesh.
                    if (_fenceTarget == null && Time.time >= _fenceRecheckAllowedTime)
                        _fenceTarget = FindBlockingFenceTowardTarget(aggroTarget.position)
                                       ?? FindBlockingFenceAlongPath();
                    else if (_fenceTarget != null && (!_fenceTarget.IsSpawned || _fenceTarget.IsPassableByMutant || IsInsideYard()))
                    {
                        // Breach mode skips Update's aggro logic. Release a broken panel here
                        // and allow time to cross the opening before acquiring another one.
                        _fenceTarget = null;
                        _fenceRecheckAllowedTime = Time.time + FenceRecheckGraceSeconds;
                        _forceRepathUntilTime = _fenceRecheckAllowedTime;
                        _agent.stoppingDistance = data.stoppingDistance;
                        InvalidateDestination();
                    }

                    if (_fenceTarget != null)
                    {
                        // Navigate straight to the point on the fence blocking our path — not its
                        // GameObject pivot, which may sit on the unwalkable carved-out point or far
                        // along a long fence run. Uses fenceStopDistance (tuned to the fence's
                        // surface) rather than the general-purpose stoppingDistance, so the mutant
                        // closes in all the way to melee range instead of stopping at the same
                        // distance it would use for chasing a player or bashing a door.
                        if (_knockbackCoroutine == null)
                            _agent.isStopped = false;
                        _agent.stoppingDistance = data.fenceStopDistance;
                        SetAgentDestination(GetFenceApproachPoint(_fenceTarget, aggroTarget.position), _fenceTarget);

                        // Breaking a fence is real progress, not a siege at a sealed door.
                        ResetFrustration();

                        if (IsFenceTargetInRange())
                            TryAttackFence();
                    }
                    else if (_doorTarget != null)
                    {
                        if (_knockbackCoroutine == null)
                            _agent.isStopped = false;
                        _agent.stoppingDistance = data.stoppingDistance;
                        SetAgentDestination(_doorTarget.transform.position, _doorTarget);

                        float distToDoor = Vector3.Distance(transform.position, _doorTarget.transform.position);
                        if (distToDoor <= data.attackRange)
                        {
                            TryBangDoor(_doorTarget);

                            if (AccumulateFrustration(aggroTarget, retargetInterval))
                                LoseInterestInAggroTarget();
                        }
                    }
                    else
                    {
                        if (_knockbackCoroutine == null)
                            _agent.isStopped = false;
                        _agent.stoppingDistance = data.stoppingDistance;
                        if (Time.time < _forceRepathUntilTime)
                            InvalidateDestination();
                        SetAgentDestination(aggroTarget.position, aggroTarget);

                        // Once the agent reaches the booth wall (partial path), find the door.
                        bool agentSettled = _agent.hasPath
                                         && !_agent.pathPending
                                         && _agent.pathStatus != NavMeshPathStatus.PathComplete
                                         && _agent.remainingDistance <= _agent.stoppingDistance + 0.5f;

                        if (agentSettled)
                        {
                            _doorTarget = FindNearestBlockingDoor();

                            // No door to bang either — still stuck against the wall, so count it.
                            if (_doorTarget == null && AccumulateFrustration(aggroTarget, retargetInterval))
                                LoseInterestInAggroTarget();
                        }
                    }
                }
                else if (_hasGiveUpPatrol)
                {
                    // ── Give-up Patrol (lost interest in the booth) ────────────
                    UpdatePatrol();
                }
                else if (data.enablePatrol)
                {
                    // ── Patrol ─────────────────────────────────────────────────
                    UpdatePatrol();
                }
                else
                {
                    // ── Idle ───────────────────────────────────────────────────
                    _agent.ResetPath();
                }
            }

            yield return new WaitForSeconds(retargetInterval);
        }
    }

    // ── Patrol ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Manages waypoint selection for the patrol state.
    /// Called every <see cref="ChaseLoop"/> tick when no player is in range and the enemy is not aggroed.
    /// </summary>
    private void UpdatePatrol()
    {
        // Keep moving toward the current waypoint if we haven't arrived yet.
        if (_agent.hasPath && _agent.remainingDistance > _agent.stoppingDistance)
            return;

        // Arrived (or no path). Start or continue the idle wait before the next waypoint.
        if (!_patrolWaiting)
        {
            _patrolWaiting = true;
            _patrolWaitTimer = Time.time + UnityEngine.Random.Range(data.patrolWaitMin, data.patrolWaitMax);
            _agent.ResetPath();
        }

        if (Time.time >= _patrolWaitTimer)
        {
            _patrolWaiting = false;
            TrySetPatrolDestination();
        }
    }

    /// <summary>
    /// Samples a random reachable NavMesh point within <see cref="MutantEnemyData.patrolRadius"/>
    /// of the spawn position and sets it as the agent destination.
    /// </summary>
    private void TrySetPatrolDestination()
    {
        var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = NavMesh.AllAreas };

        if (_hasGiveUpPatrol)
        {
            // Roam the yard around the abandoned target (the booth), staying off its doorstep
            // so the player has a real window to step out.
            float minDist = data.giveUpPatrolMinDistance;
            float maxDist = Mathf.Max(minDist + 1f, data.giveUpPatrolMaxDistance);
            for (int attempt = 0; attempt < 6; attempt++)
            {
                Vector2 dir = UnityEngine.Random.insideUnitCircle.normalized;
                if (dir.sqrMagnitude < 0.01f) dir = Vector2.right;
                Vector3 offset = new Vector3(dir.x, 0f, dir.y) * UnityEngine.Random.Range(minDist, maxDist);

                if (!NavMesh.SamplePosition(_giveUpPatrolCenter + offset, out NavMeshHit giveUpHit, 4f, filter))
                    continue;

                Vector3 flat = giveUpHit.position - _giveUpPatrolCenter;
                flat.y = 0f;
                if (flat.sqrMagnitude < minDist * minDist * 0.8f)
                    continue;

                if (!IsPointReachable(giveUpHit.position, 1.5f))
                    continue;

                _agent.SetDestination(giveUpHit.position);
                return;
            }
            // Fall through to a regular spawn-anchored waypoint if the yard sampling failed.
        }

        Vector3 randomOffset = UnityEngine.Random.insideUnitSphere * data.patrolRadius;
        randomOffset.y = 0f;
        Vector3 candidate = _spawnPosition + randomOffset;

        if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, data.patrolRadius, filter))
            _agent.SetDestination(hit.position);
    }

    // ── Lose Interest ──────────────────────────────────────────────────────────

    /// <summary>
    /// True when the agent has walked as far as its partial path allows (e.g. up against the
    /// booth wall/door with the player sealed inside) and is no longer closing the distance.
    /// </summary>
    private bool IsSettledAtPartialPathEnd()
    {
        return _agent.hasPath
            && !_agent.pathPending
            && _agent.pathStatus != NavMeshPathStatus.PathComplete
            && _agent.remainingDistance <= _agent.stoppingDistance + 1.5f;
    }

    /// <summary>
    /// Adds <paramref name="dt"/> to the frustration timer for <paramref name="target"/> (switching
    /// targets restarts it). Returns true once <see cref="MutantEnemyData.loseInterestDelay"/> is hit.
    /// </summary>
    private bool AccumulateFrustration(object target, float dt)
    {
        if (!data.enableLoseInterest || target == null)
            return false;

        if (!ReferenceEquals(target, _frustrationTarget))
        {
            _frustrationTarget = target;
            _frustrationTime = 0f;
        }

        _frustrationTime += dt;
        return _frustrationTime >= data.loseInterestDelay;
    }

    private void ResetFrustration()
    {
        _frustrationTime = 0f;
        _frustrationTarget = null;
    }

    /// <summary>
    /// Gives up on the unreachable chase target (player in the booth): ignores it until it is
    /// reachable again and close by, drops any booth aggro, and starts patrolling the yard.
    /// </summary>
    private void LoseInterestInCurrentTarget()
    {
        if (_currentTarget == null)
            return;

        _lostInterestTargets[_currentTarget] = Time.time + LostInterestRecheckInterval;
        BeginGiveUpPatrol(_currentTarget.position);
        _currentTarget = null;

        // Otherwise the aggro branch would march straight back to the booth door next tick.
        if (_isAggroed && aggroTarget != null)
            _aggroLostInterest = true;
    }

    /// <summary>Gives up on the fixed aggro target (the booth) and starts patrolling the yard around it.</summary>
    private void LoseInterestInAggroTarget()
    {
        _aggroLostInterest = true;
        BeginGiveUpPatrol(aggroTarget != null ? aggroTarget.position : transform.position);
    }

    private void BeginGiveUpPatrol(Vector3 center)
    {
        ResetFrustration();
        _hasGiveUpPatrol = true;
        _giveUpPatrolCenter = center;
        _doorTarget = null;
        _fenceTarget = null;
        _patrolWaiting = false;
        _agent.stoppingDistance = data.stoppingDistance;
        if (_knockbackCoroutine == null)
            _agent.isStopped = false;
        _agent.ResetPath();
        InvalidateDestination();
        ResetStuckWatchdog();
        TrySetPatrolDestination();
    }

    /// <summary>
    /// Whether a target this mutant gave up on should still be ignored. It is re-noticed once it
    /// is reachable again (e.g. left the booth) and within <see cref="MutantEnemyData.renoticeRadius"/>
    /// — or at any distance while <see cref="_provokedUntil"/> is active (the mutant was just hurt).
    /// Reachability is re-checked at most every <see cref="LostInterestRecheckInterval"/> seconds.
    /// </summary>
    private bool IsIgnoredLostInterestTarget(Transform target, float sqrDist)
    {
        if (!_lostInterestTargets.TryGetValue(target, out float nextCheck))
            return false;

        bool provoked = Time.time < _provokedUntil;
        if (!provoked && sqrDist > data.renoticeRadius * data.renoticeRadius)
            return true;

        if (Time.time < nextCheck)
            return true;

        if (IsPointReachable(target.position, 1.5f))
        {
            _lostInterestTargets.Remove(target);
            return false;
        }

        _lostInterestTargets[target] = Time.time + LostInterestRecheckInterval;
        return true;
    }

    /// <summary>
    /// True when a complete NavMesh path exists from this mutant to <paramref name="point"/> and
    /// ends within <paramref name="tolerance"/> metres of it.
    /// </summary>
    private bool IsPointReachable(Vector3 point, float tolerance)
    {
        if (_agent == null || !_agent.isOnNavMesh)
            return false;

        _reachabilityPath ??= new NavMeshPath();
        var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = _agent.areaMask };
        if (!NavMesh.CalculatePath(_agent.nextPosition, point, filter, _reachabilityPath)
            || _reachabilityPath.status != NavMeshPathStatus.PathComplete)
            return false;

        Vector3[] corners = _reachabilityPath.corners;
        if (corners.Length == 0)
            return false;

        Vector3 end = corners[corners.Length - 1];
        end.y = point.y = 0f;
        return (end - point).sqrMagnitude <= tolerance * tolerance;
    }

    // ── Fence Assault ──────────────────────────────────────────────────────────

    /// <summary>
    /// Sets the NavMesh agent's destination, skipping the call entirely when the target
    /// identity and position have not meaningfully changed since the last call.
    /// Switching to a different target always forces a new <see cref="NavMeshAgent.SetDestination"/> call.
    /// </summary>
    private void SetAgentDestination(Vector3 destination, object targetIdentity = null)
    {
        bool sameTarget = targetIdentity != null && targetIdentity == _lastDestinationTarget;
        if (sameTarget && (destination - _lastSetDestination).sqrMagnitude <= DestinationChangeSqrThreshold)
            return;

        _lastDestinationTarget = targetIdentity;
        _lastSetDestination = destination;
        _agent.SetDestination(destination);
    }

    /// <summary>
    /// Resets destination-deduplication state so the very next <see cref="SetAgentDestination"/>
    /// call always triggers a real <see cref="NavMeshAgent.SetDestination"/>, forcing the agent
    /// to replan its path. Call this whenever a blocking obstacle is removed.
    /// </summary>
    private void InvalidateDestination()
    {
        _lastDestinationTarget = null;
        _lastSetDestination    = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
    }

    /// <summary>
    /// Returns true when any collider belonging to <see cref="_fenceTarget"/> overlaps the
    /// attack-range sphere around the mutant. Uses collider overlap so it works correctly
    /// for long fence segments whose transform center may be several metres away.
    /// </summary>
    private bool IsFenceTargetInRange()
    {
        if (_fenceTarget == null) return false;

        Collider[] cols = Physics.OverlapSphere(transform.position, data.attackRange);
        foreach (Collider col in cols)
        {
            if (col.GetComponentInParent<PerimiterFence>() == _fenceTarget)
                return true;
        }
        return false;
    }

    /// <summary>
    /// True when the mutant stands inside the fenced yard, defined by the
    /// <see cref="TakeOutTrashTask"/>'s trash <see cref="SpawnZone"/>s. Once inside, the mutant has
    /// already made it past the perimeter, so every fence-acquisition path (straight-line sweep,
    /// path sweep, partial-path end, stuck-against-fence) returns nothing and any held fence target
    /// is dropped — it goes straight for its player/aggro target instead of smashing interior or
    /// neighbouring fence segments that happen to lie along its route.
    /// </summary>
    private bool IsInsideYard()
    {
        TakeOutTrashTask task = TakeOutTrashTask.Instance;
        return task != null && task.IsPositionInSpawnZones(transform.position);
    }

    /// <summary>
    /// SphereCasts in a straight line from the mutant directly toward <paramref name="targetPosition"/>
    /// and returns the nearest non-passable <see cref="PerimiterFence"/> found along that line, up to
    /// the full distance to the target.
    ///
    /// This is intentionally independent of the mutant's current facing/movement direction: while
    /// aggroed, the NavMeshAgent's own path (which routes around the fence's carved NavMeshObstacle)
    /// must not be trusted to reveal fences that stand directly between the mutant and its target — an
    /// aggroed mutant knows it can smash through fences, so it should beeline straight at the target and
    /// only detour to attack whichever fence segment is actually in the way of that straight line.
    /// </summary>
    private PerimiterFence FindBlockingFenceTowardTarget(Vector3 targetPosition)
    {
        // Ocho can already overlap a trash spawn zone while still outside the fence.
        // Only a panel directly between him and the player overrides that heuristic.
        if (!data.smashFenceInOneHit && IsInsideYard())
            return null;

        // Cast from chest height toward the target, ignoring vertical offset.
        Vector3 origin = transform.position + Vector3.up * 1f;
        Vector3 toTarget = targetPosition - origin;
        toTarget.y = 0f;

        float distance = toTarget.magnitude;
        if (distance < 0.01f)
            return null;

        Vector3 direction = toTarget / distance;
        return SweepForFence(origin, direction, distance);
    }

    /// <summary>
    /// Sweeps the agent's current path corner-by-corner (up to <paramref name="maxDistance"/>
    /// metres ahead) and returns the first intact fence the route crosses. On the Mutant NavMesh,
    /// fences aren't baked in, so a path that bends (e.g. around a building) can cross a fence
    /// line that the straight-line check toward the target misses.
    /// </summary>
    private PerimiterFence FindBlockingFenceAlongPath(float maxDistance = 25f)
    {
        if (IsInsideYard() || !_agent.hasPath || _agent.pathPending)
            return null;

        return FenceOnRoute(_agent.path.corners, maxDistance);
    }

    // During a breach the mesh can go straight through a solid fence. Escape routes
    // must check the panels even from inside the yard, where pursuit ignores them.
    private PerimiterFence FenceOnRoute(Vector3[] corners, float maxDistance)
    {
        Vector3 from = transform.position;
        float travelled = 0f;

        for (int i = 1; i < corners.Length && travelled < maxDistance; i++)
        {
            Vector3 segment = corners[i] - from;
            segment.y = 0f;
            float length = segment.magnitude;
            if (length < 0.01f)
                continue;

            float castLength = Mathf.Min(length, maxDistance - travelled);
            PerimiterFence fence = SweepForFence(from + Vector3.up * 1f, segment / length, castLength);
            if (fence != null)
                return fence;

            travelled += length;
            from = corners[i];
        }

        return null;
    }

    private static PerimiterFence SweepForFence(Vector3 origin, Vector3 direction, float distance)
    {
        // Kept tight (well under half a fence panel's width) so only a fence genuinely dead
        // ahead of the mutant registers as "blocking" — a wider sweep was grazing the edge of
        // an adjacent, easily-walkable-around panel right after breaking the one actually in
        // the way, causing the mutant to smash a second fence it never needed to.
        const float radius = 0.35f;

        RaycastHit[] hits = Physics.SphereCastAll(origin, radius, direction, distance);
        if (hits.Length == 0)
            return null;

        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (RaycastHit hit in hits)
        {
            PerimiterFence fence = hit.collider.GetComponentInParent<PerimiterFence>();
            if (fence != null && fence.IsSpawned && !fence.IsPassableByMutant)
                return fence;
        }

        return null;
    }

    // ── Agent type switching ───────────────────────────────────────────────────

    /// <summary>
    /// Moves the agent onto the NavMesh of <paramref name="agentTypeId"/>. Re-enables the agent so
    /// it binds to the new mesh, then warps it to the nearest point on that mesh if needed. For
    /// example, a mutant standing in a fence gap it just broke is off the NPC mesh, where the
    /// fence is still baked in. Clears destination dedup so the next tick re-plans on the new mesh.
    /// </summary>
    private void SetAgentType(int agentTypeId)
    {
        if (!_agent.enabled || _agent.agentTypeID == agentTypeId)
            return;

        Vector3 position = transform.position;
        bool wasStopped = _agent.isOnNavMesh && _agent.isStopped;

        _agent.enabled = false;
        _agent.agentTypeID = agentTypeId;
        _agent.enabled = true;

        if (!_agent.isOnNavMesh)
        {
            var filter = new NavMeshQueryFilter { agentTypeID = agentTypeId, areaMask = NavMesh.AllAreas };
            if (NavMesh.SamplePosition(position, out NavMeshHit hit, 3f, filter))
                _agent.Warp(hit.position);
        }

        if (_agent.isOnNavMesh)
            _agent.isStopped = wasStopped;

        InvalidateDestination();
    }

    // ── NavMesh recovery / stuck watchdog ──────────────────────────────────────

    /// <summary>
    /// Called when the agent is not linked to any NavMesh (e.g. spawned slightly off/above the mesh,
    /// inside a carved obstacle, or an agent-type switch whose 3 m warp failed). Without this the
    /// ChaseLoop skipped every tick forever and the mutant stood frozen until moved by hand.
    /// Searches outward on the current agent type, then falls back to the default (NPC) type.
    /// </summary>
    private bool TryRecoverOntoNavMesh()
    {
        if (!_agent.enabled)
            return false;
        if (_agent.isOnNavMesh)
            return true;

        if (TryWarpToNearestNavMesh(_agent.agentTypeID))
            return true;

        if (_agent.agentTypeID != _defaultAgentTypeId)
        {
            SetAgentType(_defaultAgentTypeId);
            if (_agent.isOnNavMesh || TryWarpToNearestNavMesh(_defaultAgentTypeId))
                return true;
        }

        if (Time.time >= _nextOffMeshWarningTime)
        {
            _nextOffMeshWarningTime = Time.time + 5f;
            Debug.LogWarning($"[MutantEnemy] {name} is off the NavMesh at {transform.position} and no mesh was found " +
                             $"within {NavMeshRecoveryRadii[NavMeshRecoveryRadii.Length - 1]}m.", this);
        }
        return false;
    }

    private bool TryWarpToNearestNavMesh(int agentTypeId)
    {
        var filter = new NavMeshQueryFilter { agentTypeID = agentTypeId, areaMask = NavMesh.AllAreas };
        foreach (float radius in NavMeshRecoveryRadii)
        {
            if (!NavMesh.SamplePosition(transform.position, out NavMeshHit hit, radius, filter))
                continue;

            if (_agent.Warp(hit.position) && _agent.isOnNavMesh)
            {
                _agent.isStopped = false;
                InvalidateDestination();
                ResetStuckWatchdog();
                Debug.Log($"[MutantEnemy] {name} recovered onto NavMesh ({hit.distance:F2}m).", this);
                return true;
            }
        }
        return false;
    }

    private void ResetStuckWatchdog()
    {
        _stuckCheckPosition = transform.position;
        _stuckTimer = 0f;
        _unstickAttempts = 0;
    }

    /// <summary>
    /// Detects an assaulting mutant that should be closing on <paramref name="goal"/> but hasn't
    /// moved for <see cref="StuckTimeoutSeconds"/> (wedged against another agent/geometry, or on a
    /// tiny disconnected NavMesh island). Legit stationary states — attacking, fence/door bashing,
    /// knockback, stopped — reset the timer.
    /// </summary>
    private void UpdateStuckWatchdog(Vector3 goal, float tickInterval)
    {
        Vector3 moved = transform.position - _stuckCheckPosition;
        moved.y = 0f;
        if (!ShouldBeMakingProgress(goal) || moved.sqrMagnitude > StuckMinProgress * StuckMinProgress)
        {
            ResetStuckWatchdog();
            return;
        }

        _stuckTimer += tickInterval;
        if (_stuckTimer < StuckTimeoutSeconds)
            return;

        _stuckTimer = 0f;
        _unstickAttempts++;
        TryUnstick(goal);
    }

    private bool ShouldBeMakingProgress(Vector3 goal)
    {
        if (_knockbackCoroutine != null || _agent.isStopped || _agent.pathPending)
            return false;

        Vector3 toGoal = goal - transform.position;
        toGoal.y = 0f;
        if (toGoal.magnitude <= data.attackRange + 0.5f)
            return false;

        if (_fenceTarget != null && IsFenceTargetInRange())
            return false;

        if (_doorTarget != null &&
            Vector3.Distance(transform.position, _doorTarget.transform.position) <= data.attackRange * 1.5f)
            return false;

        // Chasing a target that is sealed off (e.g. player shut inside the booth): walking as far
        // as the partial path allows is a legit siege. Frustration (ChaseLoop) handles it by
        // giving up and wandering — the watchdog must not warp the mutant toward the target.
        // Breaches keep the watchdog, since breach mutants rely on it to escape NavMesh islands.
        bool breachRunning = MutantBreachManager.Instance != null && MutantBreachManager.Instance.IsBreachRunning;
        if (_currentTarget != null && !breachRunning && IsSettledAtPartialPathEnd())
            return false;

        return true;
    }

    private static readonly RaycastHit[] LineOfSightHits = new RaycastHit[16];

    /// <summary>
    /// True when static/solid geometry (walls, closed doors, fences) lies on the straight line
    /// between <paramref name="from"/> and <paramref name="to"/>. Ignores triggers, this mutant,
    /// <paramref name="ignoreRoot"/>, other agents/players, and loose physics props.
    /// </summary>
    private bool IsLineBlockedByGeometry(Vector3 from, Vector3 to, Transform ignoreRoot = null)
    {
        Vector3 delta = to - from;
        float distance = delta.magnitude;
        if (distance < 0.01f)
            return false;

        int count = Physics.RaycastNonAlloc(from, delta / distance, LineOfSightHits, distance,
                                            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider col = LineOfSightHits[i].collider;
            if (col == null)
                continue;
            Transform t = col.transform;
            if (t.IsChildOf(transform) || (ignoreRoot != null && t.IsChildOf(ignoreRoot)))
                continue;
            if (_operatorOriginal && ShiftManager.Instance && ShiftManager.Instance.IsStudioFurniture(t))
                continue;
            if (col.attachedRigidbody != null && !col.attachedRigidbody.isKinematic)
                continue;
            if (col.GetComponentInParent<NavMeshAgent>() != null || col.GetComponentInParent<PlayerInstance>() != null)
                continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// First attempt: drop the path and force a fresh replan. Later attempts: warp to a nearby
    /// NavMesh point that has a complete path to <paramref name="goal"/>.
    /// </summary>
    private void TryUnstick(Vector3 goal)
    {
        _agent.ResetPath();
        InvalidateDestination();

        // Wedged during a breach: fence carving is off, so the path runs through a fence the sweep
        // didn't register. Target any intact fence we're pressed against.
        if (MutantBreachManager.Instance != null && MutantBreachManager.Instance.IsBreachRunning)
        {
            PerimiterFence touching = FindFenceNearPoint(transform.position);
            if (touching != null)
            {
                _fenceTarget = touching;
                Debug.Log($"[MutantEnemy] {name} was stuck against fence {touching.name} — attacking it.", this);
                return;
            }
        }

        if (_unstickAttempts <= 1)
            return;

        var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = _agent.areaMask };

        // The goal (a player inside the compound or booth) is often off-mesh or sealed off by
        // carved fences, so a complete path is usually impossible during a breach. Accept any
        // candidate whose path ends meaningfully closer to the goal than our current path does.
        // That escapes the tiny disconnected NavMesh islands that left breach mutants jittering in place.
        Vector3 goalPoint = NavMesh.SamplePosition(goal, out NavMeshHit goalHit, 3f, filter) ? goalHit.position : goal;
        var path = new NavMeshPath();
        Vector3 origin = transform.position;
        float currentEndDistance = PathEndDistanceToGoal(origin, goalPoint, filter, path);
        const float requiredImprovement = 3f;
        const int directions = 8;
        float angleOffset = UnityEngine.Random.Range(0f, 360f);

        foreach (float radius in UnstickSearchRadii)
        {
            for (int i = 0; i < directions; i++)
            {
                float angle = (angleOffset + i * (360f / directions)) * Mathf.Deg2Rad;
                Vector3 candidate = origin + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;

                if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 1f, filter))
                    continue;
                float candidateEndDistance = PathEndDistanceToGoal(hit.position, goalPoint, filter, path);
                bool complete = path.status == NavMeshPathStatus.PathComplete;
                if (candidateEndDistance == float.MaxValue)
                    continue;
                if (!complete && candidateEndDistance > currentEndDistance - requiredImprovement)
                    continue;

                // Never teleport through a wall/closed door (e.g. into the sealed booth).
                if (IsLineBlockedByGeometry(origin + Vector3.up, hit.position + Vector3.up))
                    continue;

                if (_agent.Warp(hit.position))
                {
                    _agent.isStopped = false;
                    InvalidateDestination();
                    _stuckCheckPosition = transform.position;
                    Debug.Log($"[MutantEnemy] {name} was stuck — warped {radius}m to a reachable NavMesh point.", this);
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Horizontal distance from the end of the NavMesh path (<paramref name="from"/> → <paramref name="goal"/>)
    /// to the goal. 0 for a complete path; float.MaxValue when no path could be calculated at all.
    /// </summary>
    private static float PathEndDistanceToGoal(Vector3 from, Vector3 goal, NavMeshQueryFilter filter, NavMeshPath path)
    {
        if (!NavMesh.CalculatePath(from, goal, filter, path) || path.corners.Length == 0)
            return float.MaxValue;
        if (path.status == NavMeshPathStatus.PathComplete)
            return 0f;

        Vector3 delta = goal - path.corners[path.corners.Length - 1];
        delta.y = 0f;
        return delta.magnitude;
    }

    /// <summary>
    /// Returns a NavMesh point on the mutant's own side of <paramref name="fence"/>, just outside
    /// its carved gap, used as the destination when attacking a fence.
    ///
    /// With carving on, the fence's contact point lies inside the carved hole. Sending that point to
    /// SetDestination made NavMesh snap it to whichever side of the fence was nearest, often the far
    /// (target) side, so the mutant routed the long way around (through a gate) or wandered along
    /// the fence. Pushing the point back toward the mutant and verifying it stays on the mutant's
    /// side keeps the path complete and short. The mutant walks straight up to the panel and
    /// ends well within attackRange of its collider.
    /// </summary>
    private Vector3 GetFenceApproachPoint(PerimiterFence fence, Vector3 targetPosition)
    {
        Vector3 self = transform.position;
        Collider fenceCollider = GetSolidFenceCollider(fence);
        Vector3 contact = fenceCollider != null ? fenceCollider.ClosestPoint(self) : fence.transform.position;
        // The tall panel collider preserves the mutant's hillside elevation. Sample the
        // NavMesh at the fence base so the approach stays valid as the mutant climbs.
        contact.y = fence.transform.position.y;

        // Direction from the fence back toward the mutant — i.e. "our" side of the fence.
        Vector3 away = self - contact;
        away.y = 0f;
        if (away.sqrMagnitude < 0.0001f)
        {
            away = self - targetPosition;
            away.y = 0f;
        }
        if (away.sqrMagnitude < 0.0001f)
            away = -transform.forward;
        away.Normalize();

        float radius = _agent.radius;
        var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = _agent.areaMask };
        float[] offsets = { radius + 0.3f, radius + 0.8f, radius + 1.5f };
        foreach (float offset in offsets)
        {
            Vector3 candidate = contact + away * offset;
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 1f, filter))
                continue;

            // Reject samples that snapped across the carve onto the far side of the fence.
            Vector3 fromContact = hit.position - contact;
            fromContact.y = 0f;
            if (Vector3.Dot(fromContact, away) > 0.05f)
                return hit.position;
        }

        // Nothing valid sampled (e.g. already pressed against the carve edge) — hold position;
        // IsFenceTargetInRange will still let the attack fire.
        return self;
    }

    /// <summary>
    /// Prefers a non-trigger collider on the fence so approach/contact math uses the physical
    /// panel rather than any interaction/repair trigger volume.
    /// </summary>
    private static Collider GetSolidFenceCollider(PerimiterFence fence)
    {
        Collider fallback = null;
        foreach (Collider col in fence.GetComponentsInChildren<Collider>())
        {
            if (!col.enabled) continue;
            if (!col.isTrigger) return col;
            if (fallback == null) fallback = col;
        }
        return fallback;
    }

    /// <summary>
    /// Returns the nearest intact <see cref="PerimiterFence"/> around <paramref name="point"/>.
    /// Used with <see cref="NavMeshAgent.pathEndPosition"/> of a partial path: with carving on,
    /// an unreachable target's path ends at the edge of the carved gap of the fence cutting the
    /// mutant off.
    /// </summary>
    private PerimiterFence FindFenceNearPoint(Vector3 point)
    {
        if (IsInsideYard())
            return null;

        Collider[] cols = Physics.OverlapSphere(point, _agent.radius + 1.5f);
        PerimiterFence best = null;
        float bestSqr = float.MaxValue;

        foreach (Collider col in cols)
        {
            PerimiterFence fence = col.GetComponentInParent<PerimiterFence>();
            if (fence == null || !fence.IsSpawned || fence.IsPassableByMutant)
                continue;

            float sqr = (col.bounds.ClosestPoint(point) - point).sqrMagnitude;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = fence;
            }
        }

        return best;
    }

    /// <summary>
    /// Triggers an attack against the cached fence target if the cooldown has elapsed.
    /// Plays the standard attack animation and schedules the impact hit via <see cref="DelayedFenceHit"/>.
    /// </summary>
    private void TryAttackFence()
    {
        if (Time.time < _attackCooldownTimer || _fenceTarget == null)
            return;

        if (data.smashFenceInOneHit && _currentTarget != null)
        {
            Vector3 toward = Vector3.ProjectOnPlane(_currentTarget.position - transform.position, Vector3.up);
            if (Vector3.Angle(transform.forward, toward) > 25f) return;
        }

        _attackCooldownTimer = Time.time + data.attackCooldown;

        // Capture the target NOW so DelayedFenceHit doesn't accidentally hit whichever
        // fence happens to be cached when the coroutine executes.
        PerimiterFence target = _fenceTarget;

        float hitDelay = PlayAttackAnimation();
        StartCoroutine(DelayedFenceHit(target, hitDelay));
    }

    /// <summary>
    /// Waits for the melee impact frame then fires the hitbox's fence scan — the same OverlapSphere
    /// that the player attack uses, so the hit only registers when the animation reaches the mutant's
    /// arm. Falls back to a centre-distance check when no hitbox is assigned.
    /// </summary>
    private IEnumerator DelayedFenceHit(PerimiterFence fence, float hitDelay)
    {
        yield return new WaitForSeconds(hitDelay);

        if (_isDead || fence == null || !fence.IsSpawned)
            yield break;

        if (data.smashFenceInOneHit)
        {
            // A giant's hand hitbox can pass above the panel. Check the actual panel
            // at contact, not a second overlap centred on the elevated hand.
            if (!IsServer || !_isActive.Value || fence.IsPassableByMutant || _isHeld) yield break;
            Collider panel = GetSolidFenceCollider(fence);
            if (!panel) yield break;
            Vector3 contact = panel.ClosestPoint(transform.position + Vector3.up);
            if ((contact - transform.position - Vector3.up).sqrMagnitude > data.attackRange * data.attackRange)
                yield break;

            fence.TakeMutantHitServer(fence.MaxHealth, contact);
            if (fence.IsPassableByMutant && data.fenceBreakScream)
            {
                PlayFenceBreakScreamClientRpc();
                _chaseScreamTimer = _chaseScreamIntervalMax;
            }
            yield break;
        }

        if (attackHitbox != null)
        {
            attackHitbox.PerformFenceHitScan(data.fenceDamagePerHit, fence);
        }
        else
        {
            // Fallback: centre-distance check when no hitbox component is configured.
            if (Vector3.Distance(transform.position, fence.transform.position) <= data.attackRange)
            {
                // Approximate hit position as the point on the fence closest to this mutant.
                Collider fenceCollider = fence.GetComponentInChildren<Collider>();
                Vector3 hitPosition = fenceCollider != null
                    ? fenceCollider.ClosestPoint(transform.position)
                    : fence.transform.position;
                fence.TakeMutantHitServer(data.fenceDamagePerHit, hitPosition);
            }
        }
    }

    private void Update()
    {
        if (!IsServer || !_isActive.Value || !_agent.isActiveAndEnabled) return;
        if (_operatorOriginal && _resumeOperator > 0 && Time.time >= _resumeOperator)
        {
            _resumeOperator = 0;
            SetHeld(false);
            InvalidateDestination();
        }

        // Always sync locomotion state so clients see movement during flee even though _isDead is true.
        // A committed charge uses agent.Move while path following is stopped.
        float agentSpeed = _agent.velocity.magnitude;
        if (_signature.Lifts && InSignatureAttack && _headingLocked && !_contactResolved && _rushLength > 0)
            agentSpeed = _rushLength / FullMutantAttack.LiftRunTime(_rushLength);
        _networkSpeed.Value = agentSpeed;
        _networkGrounded.Value = _agent.isOnNavMesh;

        if (_isDead) return;

        // ── Chase Scream ───────────────────────────────────────────────────────
        if (_currentTarget != null)
        {
            // Announce a freshly-acquired target with a quick grunt instead of waiting a full interval.
            if (!_hadChaseTarget)
            {
                _hadChaseTarget = true;
                _chaseScreamTimer = UnityEngine.Random.Range(
                    Mathf.Max(0f, _chaseFirstGruntDelay.x),
                    Mathf.Max(_chaseFirstGruntDelay.x, _chaseFirstGruntDelay.y));
            }

            _chaseScreamTimer -= Time.deltaTime;
            if (_chaseScreamTimer <= 0f && _chaseSounds != null && _chaseSounds.Length > 0)
            {
                int idx = UnityEngine.Random.Range(0, _chaseSounds.Length);
                PlayChaseSoundClientRpc(idx);
                _chaseScreamTimer = UnityEngine.Random.Range(_chaseScreamIntervalMin, Mathf.Max(_chaseScreamIntervalMin, _chaseScreamIntervalMax));
            }
        }
        else
        {
            _hadChaseTarget = false;
        }

        // ── Footsteps ──────────────────────────────────────────────────────────
        // Server-driven, same as the chase scream above — the agent's movement state only
        // reliably reflects reality on the server, so footstep timing is computed here and
        // broadcast to clients via RPC rather than relying on each client's own (unmoved)
        // NavMeshAgent velocity, matching the pattern used for chase/hurt sounds.
        bool isMoving = agentSpeed > _footstepMovementThreshold;
        if (isMoving)
        {
            // Faster gait → shorter interval, clamped so slow shuffles don't go silent and
            // sprints don't machine-gun.
            float interval = _footstepInterval;
            if (_footstepReferenceSpeed > 0f)
                interval = Mathf.Clamp(_footstepInterval * (_footstepReferenceSpeed / Mathf.Max(agentSpeed, 0.01f)),
                                       _footstepInterval * 0.5f, _footstepInterval * 1.5f);

            _footstepTimer += Time.deltaTime;
            if (_footstepTimer >= interval)
            {
                _footstepTimer = 0f;
                AudioClip[] clips = _isOutside ? _outsideFootstepClips : _insideFootstepClips;
                if (clips != null && clips.Length > 0)
                {
                    int idx = UnityEngine.Random.Range(0, clips.Length);
                    PlayFootstepClientRpc(_isOutside, idx);
                }
            }
        }
        else
        {
            _footstepTimer = 0f;
        }

        if (InSignatureAttack)
        {
            TickSignatureAttack();
            return;
        }

        // A fast chaser can cross its entire hand path between half-second retargets.
        // Check the current target as it enters reach, without changing who the agent pursues.
        if (_signature.BrakesForStrike && !_isHeld && _currentTarget != null && _agent.isOnNavMesh &&
            !_agent.isStopped && Time.time >= _attackCooldownTimer &&
            (_currentTarget.position - transform.position).sqrMagnitude <= _signature.Range * _signature.Range &&
            HasClearMeleePath(_currentTarget))
        {
            TryAttack();
            if (InSignatureAttack) return;
        }

        // ── Rotation Tracking ──────────────────────────────────────────────────
        // If we are in range to attack something, ensure we rotate to face it 
        // regardless of whether the NavMeshAgent is currently "moving".
        Transform faceTarget = null;
        if (_currentTarget != null && Vector3.Distance(transform.position, _currentTarget.position) <= data.attackRange)
        {
            faceTarget = _currentTarget;
        }
        else if (_fenceTarget != null && IsFenceTargetInRange())
        {
            faceTarget = data.smashFenceInOneHit && _currentTarget != null ? _currentTarget : _fenceTarget.transform;
        }
        else if (_doorTarget != null && Vector3.Distance(transform.position, _doorTarget.transform.position) <= data.attackRange * 1.5f)
        {
            faceTarget = _doorTarget.transform;
        }

        if (faceTarget != null)
        {
            Vector3 toTarget = faceTarget.position - transform.position;
            toTarget.y = 0f;
            if (toTarget.sqrMagnitude > 0.01f)
            {
                Quaternion targetRot = Quaternion.LookRotation(toTarget);
                transform.rotation = Quaternion.RotateTowards(
                    transform.rotation, targetRot, data.angularSpeed * Time.deltaTime);
            }
        }

        // ── Look At (FLook Animator) ────────────────────────────────────────────
        UpdateLookAtTarget();

        // ── Aggro / Fence Logic ────────────────────────────────────────────────
        // Skipped in breach charge mode and whenever a player is being chased — ChaseLoop's Chase
        // branch already handles fence-smashing toward the dynamic player target every retarget
        // tick, and this block would otherwise fight it by picking fences toward the fixed aggroTarget.
        if (!_breachChargeMode && _currentTarget == null && IsAggroActive)
        {
            if (_fenceTarget == null)
            {
                // Check the straight line to the aggro target every frame, independent of the
                // agent's current facing/movement — while aggroed the mutant beelines for the
                // target and only detours to smash through whichever fence is actually in the way.
                _fenceTarget = FindBlockingFenceTowardTarget(aggroTarget.position);
            }
            else if (!_fenceTarget.IsSpawned || _fenceTarget.IsPassableByMutant || IsInsideYard())
            {
                // Fence broken (or we're already inside the yard) — resume navigation toward the aggro target immediately.
                _fenceTarget = null;
                _forceRepathUntilTime = Time.time + FenceRecheckGraceSeconds;
                if (_knockbackCoroutine == null)
                    _agent.isStopped = false;
                _agent.stoppingDistance = data.stoppingDistance;
                InvalidateDestination();
                _agent.SetDestination(aggroTarget.position);
            }
            else if (IsFenceTargetInRange())
            {
                // Do NOT force _agent.isStopped here — attackRange (used by IsFenceTargetInRange)
                // is intentionally larger than the fence-specific approach distance, so freezing
                // movement as soon as it's true stops the mutant well before it closes in to
                // fenceStopDistance. Let the NavMeshAgent's own stoppingDistance/autoBraking (set
                // to data.fenceStopDistance in ChaseLoop) bring it to a natural stop right at the
                // fence, and only gate the attack trigger on range here.
                TryAttackFence();
            }
        }
    }

    // ── Targeting ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Assigns the aggro target at runtime (e.g. called by the spawner before <see cref="NetworkObject.Spawn"/>).
    /// If <paramref name="target"/> is non-null and the aggro chance roll succeeds in
    /// <see cref="InitialiseServer"/>, this mutant will head toward the target instead of patrolling.
    /// </summary>
    public void SetAggroTarget(Transform target)
    {
        aggroTarget = target;
    }

    /// <summary>
    /// Forces this mutant into aggro mode on spawn, bypassing the <see cref="MutantEnemyData.aggroChance"/> roll.
    /// Must be called before <see cref="NetworkObject.Spawn"/> so <see cref="InitialiseServer"/> reads it.
    /// Requires a valid aggro target — pair with <see cref="SetAggroTarget"/>.
    /// </summary>
    public void SetForceAggro(bool forceAggro)
    {
        _forceAggro = forceAggro;
    }

    /// <summary>
    /// Enables/disables breach charge mode — see <see cref="_breachChargeMode"/>.
    /// Safe to call before or after <see cref="NetworkObject.Spawn"/>; takes effect on the very
    /// next <see cref="ChaseLoop"/> tick.
    /// </summary>
    public void SetBreachChargeMode(bool chargeMode)
    {
        _breachChargeMode = chargeMode;
    }

    /// <summary>
    /// Freezes/unfreezes this mutant — see <see cref="_isHeld"/>. Safe to call before or after
    /// <see cref="NetworkObject.Spawn"/>; takes effect on the very next <see cref="ChaseLoop"/> tick.
    /// </summary>
    public void SetHeld(bool held)
    {
        if (held) EndSignatureAttack();
        _isHeld = held;
    }

    /// <summary>
    /// Stops all running coroutines (e.g. an auto-started ChaseLoop) so that
    /// <see cref="MutantSuspectBehaviour"/> can take exclusive control during a lineup sequence.
    /// Called by <see cref="MutantSuspectBehaviour.BeginLineup"/> before the lineup coroutine starts.
    /// Does NOT disable this component — see the comment on <see cref="Awake"/> for why this
    /// component's Unity-level enabled flag must never be toggled. <see cref="Update"/> already
    /// no-ops while <see cref="_isActive"/> is false and while the NavMeshAgent is disabled
    /// (both true for the duration of the lineup sequence), so leaving the component enabled is
    /// safe and is required for its Grounded/Speed animator sync to resume automatically once
    /// the mutant breaks through and <see cref="InitialiseServer"/> re-activates it.
    /// </summary>
    public void SuspendForLineup()
    {
        EndSignatureAttack();
        StopAllCoroutines();
    }

    /// <summary>
    /// Finds the nearest valid target overall — a living player or a living guard soldier
    /// (<see cref="SoldierMutantResponder"/>), whichever is closer. Guard soldiers are treated
    /// exactly like players as attack targets: if a soldier is standing closer than every
    /// player, the mutant chases and attacks the soldier instead.
    /// </summary>
    /// <param name="ignoreDetectionRadius">See <see cref="FindNearestLivingPlayer"/>.</param>
    private Transform FindNearestTarget(bool ignoreDetectionRadius = false)
    {
        Transform nearestPlayer = FindNearestLivingPlayer(ignoreDetectionRadius);
        Transform nearestSoldier = FindNearestLivingSoldier(ignoreDetectionRadius);
        Transform nearestExtra = FindNearestRegisteredTarget(ignoreDetectionRadius);

        Transform best = null;
        float bestSqrDist = float.MaxValue;
        ConsiderTarget(nearestPlayer, ref best, ref bestSqrDist);
        ConsiderTarget(nearestSoldier, ref best, ref bestSqrDist);
        ConsiderTarget(nearestExtra, ref best, ref bestSqrDist);
        return best;
    }

    private void ConsiderTarget(Transform candidate, ref Transform best, ref float bestSqrDist)
    {
        if (candidate == null) return;
        float sqrDist = (candidate.position - transform.position).sqrMagnitude;
        if (sqrDist < bestSqrDist)
        {
            bestSqrDist = sqrDist;
            best = candidate;
        }
    }

    /// <summary>
    /// Finds the nearest living <see cref="IMutantTarget"/> registered in
    /// <see cref="MutantTargetRegistry"/> (e.g. Day 5's escorted procession villagers) within
    /// detection radius. Mirrors <see cref="FindNearestLivingSoldier"/>.
    /// </summary>
    private Transform FindNearestRegisteredTarget(bool ignoreDetectionRadius = false)
    {
        var targets = MutantTargetRegistry.Targets;
        if (targets.Count == 0) return null;

        Transform nearest = null;
        float nearestSqrDist = ignoreDetectionRadius
            ? float.MaxValue
            : data.detectionRadius * data.detectionRadius;

        for (int i = 0; i < targets.Count; i++)
        {
            IMutantTarget target = targets[i];
            if (target == null || !target.IsMutantTargetAlive) continue;

            Transform t = target.MutantTargetTransform;
            if (t == null) continue;

            float sqrDist = (t.position - transform.position).sqrMagnitude;
            if (sqrDist < nearestSqrDist && !IsIgnoredLostInterestTarget(t, sqrDist))
            {
                nearestSqrDist = sqrDist;
                nearest = t;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Finds the nearest living guard soldier (a <see cref="SoldierMutantResponder"/> that is
    /// still alive) within detection radius. Mirrors <see cref="FindNearestLivingPlayer"/>.
    /// </summary>
    /// <param name="ignoreDetectionRadius">
    /// When true, finds the globally nearest living soldier with no distance cap at all.
    /// </param>
    private Transform FindNearestLivingSoldier(bool ignoreDetectionRadius = false)
    {
        Transform nearest = null;
        float nearestSqrDist = ignoreDetectionRadius
            ? float.MaxValue
            : data.detectionRadius * data.detectionRadius;

        SoldierMutantResponder[] soldiers = FindObjectsByType<SoldierMutantResponder>(FindObjectsSortMode.None);
        foreach (SoldierMutantResponder soldier in soldiers)
        {
            if (soldier == null || !soldier.IsAlive)
                continue;

            float sqrDist = (soldier.transform.position - transform.position).sqrMagnitude;
            if (sqrDist < nearestSqrDist && !IsIgnoredLostInterestTarget(soldier.transform, sqrDist))
            {
                nearestSqrDist = sqrDist;
                nearest = soldier.transform;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Finds the nearest player that is alive (PlayerHealth not dead) within detection radius.
    /// Iterates all connected NetworkClients so it works in multiplayer.
    /// Players who are inside a scripted dialogue cutscene are excluded — they cannot be
    /// aggroed while the cutscene holds their controls.
    /// </summary>
    /// <param name="ignoreDetectionRadius">
    /// When true, finds the globally nearest living player with no distance cap at all —
    /// used by <see cref="_breachChargeMode"/> so breach mutants are always aware of the
    /// closest player regardless of <see cref="MutantEnemyData.detectionRadius"/>.
    /// </param>
    private Transform FindNearestLivingPlayer(bool ignoreDetectionRadius = false)
    {
        Transform nearest = null;
        float nearestSqrDist = ignoreDetectionRadius
            ? float.MaxValue
            : data.detectionRadius * data.detectionRadius;

        foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject == null)
                continue;

            PlayerHealth health = client.PlayerObject.GetComponent<PlayerHealth>();
            if (health == null || health.IsDead)
                continue;

            // Do not target players who are locked inside a scripted dialogue cutscene.
            // IsInCutscene is set by the owning client via DialogueChoiceSystem and replicated
            // to the server through a NetworkVariable, so this check is server-authoritative.
            PlayerInstance pi = client.PlayerObject.GetComponent<PlayerInstance>();
            // Also covers players viewing the end-of-shift report (IsProtectedFromHarm).
            if (pi != null && pi.IsProtectedFromHarm)
                continue;

            float sqrDist = (client.PlayerObject.transform.position - transform.position).sqrMagnitude;
            if (sqrDist < nearestSqrDist
                && !IsIgnoredLostInterestTarget(client.PlayerObject.transform, sqrDist))
            {
                nearestSqrDist = sqrDist;
                nearest = client.PlayerObject.transform;
            }
        }

        return nearest;
    }

    // ── Door Interaction ───────────────────────────────────────────────────────

    /// <summary>
    /// Searches for an <see cref="IMutantPassable"/> obstacle within <see cref="doorDetectionRadius"/>
    /// that lies roughly between the mutant and its current target, and forces it open.
    /// Returns true when an unlocked door was found and opened; false otherwise.
    /// Applies a cooldown to prevent spam.
    /// </summary>
    private bool TryOpenBlockingDoor()
    {
        if (_currentTarget == null) return false;

        Vector3 toTarget = (_currentTarget.position - transform.position).normalized;
        Collider[] nearby = Physics.OverlapSphere(transform.position, doorDetectionRadius);

        foreach (Collider col in nearby)
        {
            // Walk up the hierarchy in case the collider is on a child of the door/gate.
            IMutantPassable passable = col.GetComponentInParent<IMutantPassable>();
            if (passable == null || !passable.IsBlockingMutant)
                continue;

            // Only open obstacles that are in the general direction of the target.
            Vector3 toObstacle = (col.transform.position - transform.position).normalized;
            if (Vector3.Dot(toTarget, toObstacle) <= 0f)
                continue;

            passable.OpenForMutant();
            _doorOpenCooldownTimer = Time.time + doorOpenCooldownDuration;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Searches for any unlocked <see cref="IMutantPassable"/> obstacle within
    /// <see cref="doorDetectionRadius"/>, regardless of direction, and forces it open. Used while
    /// fleeing, where there is no single chase target to bias the search toward — the mutant
    /// just needs to get past whatever closed door (e.g. the booth door) is carving the NavMesh
    /// and blocking its escape route. Applies the same cooldown as <see cref="TryOpenBlockingDoor"/>
    /// to avoid spamming the open call every tick.
    /// </summary>
    private void TryOpenNearbyBlockingDoor()
    {
        if (Time.time < _doorOpenCooldownTimer) return;

        Collider[] nearby = Physics.OverlapSphere(transform.position, doorDetectionRadius);
        foreach (Collider col in nearby)
        {
            IMutantPassable passable = col.GetComponentInParent<IMutantPassable>();
            if (passable == null || !passable.IsBlockingMutant)
                continue;

            passable.OpenForMutant();
            _doorOpenCooldownTimer = Time.time + doorOpenCooldownDuration;
            return;
        }
    }

    /// <summary>
    /// Flee-only breakout. If there's no complete NavMesh path to <paramref name="fleeDestination"/>
    /// (the mutant is boxed in, e.g. inside the locked booth after climbing through the window, or
    /// behind a closed gate), it heads for the nearest closed <see cref="IMutantPassable"/> door or
    /// gate within <see cref="fleeBreakoutDoorRadius"/>. Once in reach it bashes the obstacle open,
    /// ignoring any lock. Returns true when this tick's movement is handled here, false when there's
    /// a clear escape route or nothing to force.
    /// When <paramref name="stuck"/> is true (the mutant has barely moved — typically pinned against a
    /// fence inside a gated lane, where the away-from-player point snaps to a reachable spot inside the
    /// lane so the path reads as "complete"), the path check is skipped and the search widens to
    /// <see cref="fleeStuckGateSearchRadius"/>.
    /// Gates are burst open on the run (no swing) and the mutant commits to running out through them;
    /// doors still get the stop-and-bash treatment.
    /// </summary>
    private bool TryFleeBreakoutThroughDoor(Vector3 fleeDestination, bool stuck)
    {
        if (_fleeBreakoutPending || !_agent.isOnNavMesh)
            return false;

        float radius = stuck ? Mathf.Max(fleeBreakoutDoorRadius, fleeStuckGateSearchRadius) : fleeBreakoutDoorRadius;
        if (radius <= 0f)
            return false;

        if (!stuck)
        {
            _fleePath ??= new NavMeshPath();
            if (_agent.CalculatePath(fleeDestination, _fleePath) && _fleePath.status == NavMeshPathStatus.PathComplete)
                return false;
        }

        IMutantPassable obstacle = FindNearestClosedPassableWithin(radius, out Component obstacleComponent, out float obstacleDistance, out Vector3 obstacleCenter);
        if (obstacle == null)
            return false;

        if (obstacleComponent is GateController)
        {
            // Generous reach so a sprinting mutant bursts the gate before it ever has to slow down —
            // the flee loop only re-evaluates every FleeTickSeconds.
            float passReach = Mathf.Max(data.attackRange * 1.5f, 2.5f, _agent.speed * FleeTickSeconds * 2f);
            if (obstacleDistance <= passReach)
            {
                RunThroughGate(obstacle, obstacleCenter);
            }
            else
            {
                _agent.SetDestination(obstacleCenter); // partial path ends at the carved gate
                BeginFleeApproachCommit();
            }
            return true;
        }

        float reach = Mathf.Max(data.attackRange * 1.5f, 2f);
        if (obstacleDistance <= reach)
        {
            _fleeApproachUntil = 0f;
            _hasFleeDestination = false;
            StartCoroutine(FleeBreakoutDoorRoutine(obstacle, obstacleComponent));
        }
        else
        {
            _agent.SetDestination(obstacleComponent.transform.position); // partial path ends at the carved obstacle
            BeginFleeApproachCommit();
        }

        return true;
    }

    /// <summary>
    /// Forces a gate open without stopping (lock ignored) and commits the fleeing mutant to a point
    /// just past it for <see cref="fleeThroughGateCommitSeconds"/>, so it actually runs out through
    /// the gap instead of immediately turning back toward the fenced-in "away from player" spot.
    /// </summary>
    private void RunThroughGate(IMutantPassable gate, Vector3 gateCenter)
    {
        // Direction is captured before the gate swings (the leaf's colliders move once open).
        Vector3 through = gateCenter - transform.position;
        through.y = 0f;
        if (through.sqrMagnitude < 0.25f)
            through = transform.forward;
        through.Normalize();

        gate.ForceOpenForFleeingMutant(transform.position);

        Vector3 exit = gateCenter + through * fleeThroughGateExitDistance;
        var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = NavMesh.AllAreas };
        if (NavMesh.SamplePosition(exit, out NavMeshHit hit, fleeThroughGateExitDistance * 0.5f, filter))
            exit = hit.position;

        _fleeCommitTarget = exit;
        _fleeCommitUntil = Time.time + fleeThroughGateCommitSeconds;
        _fleeApproachUntil = 0f;
        _hasFleeDestination = false; // pick a fresh escape route once out the other side

        // Keep running at the gate now; the gate's NavMeshObstacle un-carves next frame and the
        // flee loop re-paths to the committed exit point on its next tick.
        _agent.SetDestination(gateCenter);
        ResetFleeStuckAnchor();
    }

    /// <summary>
    /// Once the fleeing mutant starts heading for a door/gate to break out, it keeps that plan for
    /// <see cref="FleeApproachCommitSeconds"/>. Without this, the first metre of progress cleared the
    /// "stuck" flag and it immediately turned back toward the away-from-player point, then got
    /// pinned again — the start/stop flip-flop.
    /// </summary>
    private void BeginFleeApproachCommit()
    {
        if (Time.time >= _fleeApproachUntil)
            _fleeApproachUntil = Time.time + FleeApproachCommitSeconds;
        _hasFleeDestination = false;
    }

    private void ResetFleeStuckAnchor()
    {
        _fleeStuckAnchorPos = transform.position;
        _fleeStuckAnchorTime = Time.time;
    }

    /// <summary>
    /// True once the fleeing mutant has covered less than <see cref="fleeStuckMinDistance"/> over
    /// <see cref="fleeStuckSeconds"/>. Moving far enough re-anchors the check.
    /// </summary>
    private bool IsFleeStuck()
    {
        Vector3 delta = transform.position - _fleeStuckAnchorPos;
        delta.y = 0f;
        if (delta.sqrMagnitude >= fleeStuckMinDistance * fleeStuckMinDistance)
        {
            ResetFleeStuckAnchor();
            return false;
        }

        return Time.time - _fleeStuckAnchorTime >= fleeStuckSeconds;
    }

    /// <summary>
    /// Nearest spawned, physically closed door or gate (locked or not) whose solid colliders come
    /// within <paramref name="radius"/>. <paramref name="distance"/> is measured to the closest
    /// collider surface, not the pivot (often at the hinge).
    /// </summary>
    private IMutantPassable FindNearestClosedPassableWithin(float radius, out Component component, out float distance)
        => FindNearestClosedPassableWithin(radius, out component, out distance, out _);

    /// <inheritdoc cref="FindNearestClosedPassableWithin(float, out Component, out float)"/>
    /// <param name="center">World-space bounds centre of the nearest collider (a walkable aim point,
    /// unlike the hinge pivot).</param>
    private IMutantPassable FindNearestClosedPassableWithin(float radius, out Component component, out float distance, out Vector3 center)
    {
        distance = float.MaxValue;
        component = null;
        center = transform.position;
        IMutantPassable nearest = null;

        Collider[] nearby = Physics.OverlapSphere(transform.position, radius, ~0, QueryTriggerInteraction.Ignore);
        foreach (Collider col in nearby)
        {
            IMutantPassable passable = col.GetComponentInParent<IMutantPassable>();
            if (passable == null || !passable.IsClosedToMutant)
                continue;
            if (passable is not NetworkBehaviour behaviour || !behaviour.IsSpawned)
                continue;

            float d = Vector3.Distance(transform.position, col.ClosestPoint(transform.position));
            if (d < distance)
            {
                distance = d;
                nearest = passable;
                component = behaviour;
                center = col.bounds.center;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Stops, faces the door/gate, plays one attack swing, then on the impact frame plays the bang
    /// (doors) and forces it open (lock ignored). Holds off flee re-pathing until it's open.
    /// </summary>
    private IEnumerator FleeBreakoutDoorRoutine(IMutantPassable obstacle, Component obstacleComponent)
    {
        _fleeBreakoutPending = true;

        if (_agent.isOnNavMesh)
            _agent.ResetPath();

        Vector3 look = obstacleComponent.transform.position - transform.position;
        look.y = 0f;
        if (look.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(look);

        yield return new WaitForSeconds(PlayAttackAnimation());

        if (obstacleComponent != null && obstacleComponent is NetworkBehaviour nb && nb.IsSpawned && obstacle.IsClosedToMutant)
        {
            if (obstacleComponent is DoorController door)
                door.PlayMutantBangClientRpc();
            obstacle.ForceOpenForFleeingMutant(transform.position);
        }

        // Give the obstacle's NavMeshObstacle a frame to un-carve before the flee loop re-paths.
        yield return null;
        _fleeBreakoutPending = false;
    }

    /// <summary>
    /// Searches within <see cref="doorDetectionRadius"/> for any physically-closed
    /// <see cref="DoorController"/> (locked or not) in the direction of <paramref name="target"/>,
    /// and bangs on it at the standard attack rate. Used when the chase path is blocked by a
    /// door that cannot be forced open.
    /// </summary>
    private void TryBangBlockingDoorTowardTarget(Transform target)
    {
        if (target == null) return;

        Vector3 toTarget = (target.position - transform.position).normalized;
        Collider[] nearby = Physics.OverlapSphere(transform.position, doorDetectionRadius);

        foreach (Collider col in nearby)
        {
            DoorController door = col.GetComponentInParent<DoorController>();
            if (door == null || !door.IsSpawned || !door.IsDoorClosed)
                continue;

            Vector3 toObstacle = (col.transform.position - transform.position).normalized;
            if (Vector3.Dot(toTarget, toObstacle) <= 0f)
                continue;

            TryBangDoor(door);
            return;
        }
    }

    /// <summary>
    /// Returns the nearest spawned <see cref="DoorController"/> that is physically closed,
    /// regardless of lock state. Used as a fallback when the aggro path is blocked and no
    /// non-passable perimeter fence remains.
    /// </summary>
    private DoorController FindNearestBlockingDoor()
    {
        DoorController[] allDoors = UnityEngine.Object.FindObjectsByType<DoorController>(FindObjectsSortMode.None);

        DoorController nearest = null;
        float nearestSqrDist = float.MaxValue;

        foreach (DoorController door in allDoors)
        {
            if (door == null || !door.IsSpawned || !door.IsDoorClosed)
                continue;

            float sqrDist = (door.transform.position - transform.position).sqrMagnitude;
            if (sqrDist < nearestSqrDist)
            {
                nearestSqrDist = sqrDist;
                nearest = door;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Triggers an attack animation against <paramref name="door"/> and schedules the bang
    /// sound at the melee impact frame. Uses the same attack-cooldown timer as player attacks
    /// so the mutant cannot simultaneously pummel both.
    /// </summary>
    private void TryBangDoor(DoorController door)
    {
        if (Time.time < _attackCooldownTimer || door == null)
            return;

        _attackCooldownTimer = Time.time + data.attackCooldown;

        float hitDelay = PlayAttackAnimation();
        StartCoroutine(DelayedDoorBang(door, hitDelay));
    }

    /// <summary>
    /// Waits for the melee impact frame, then plays the door-bang sound on all clients.
    /// Validates proximity at impact time so a stale coroutine does not trigger remotely.
    /// </summary>
    private IEnumerator DelayedDoorBang(DoorController door, float hitDelay)
    {
        yield return new WaitForSeconds(hitDelay);

        if (_isDead || door == null || !door.IsSpawned)
            yield break;

        float distToDoor = Vector3.Distance(transform.position, door.transform.position);
        if (distToDoor <= data.attackRange * 1.5f)
            door.PlayMutantBangClientRpc();
    }

    // ── Attack ─────────────────────────────────────────────────────────────────

    // Server-only attack state. Replicate the start time so that late joiners can
    // enter the correct part of the clip without repeating an impact.
    private FullMutantAttack _signature;
    // Keep the timing and variant atomic, including on a client joining mid-windup.
    internal struct AttackCue : INetworkSerializeByMemcpy, IEquatable<AttackCue>
    {
        public double Start;
        public FullMutantStyle Style;
        public bool Delayed;
        public bool Drawing;
        public float LashHitAt; // Clip time of a blocked lash. Zero lets a miss reach full extension.
        public ulong CaughtPlayerPlusOne; // Zero means no catch. Network object zero is valid.
        public bool Equals(AttackCue other) =>
            Start.Equals(other.Start) && Style == other.Style && Delayed == other.Delayed && Drawing == other.Drawing &&
            LashHitAt.Equals(other.LashHitAt) && CaughtPlayerPlusOne == other.CaughtPlayerPlusOne;
    }

    private readonly NetworkVariable<AttackCue> _attackCue =
        new NetworkVariable<AttackCue>(new AttackCue { Start = -1d });
    private bool InSignatureAttack => _attackCue.Value.Start >= 0d;
    private bool _shuffleLeft;
    private bool _preferSideBlock;
    private RuntimeAnimatorController _primaryController;
    private AnimatorOverrideController _alternateController;
    private AnimatorOverrideController _drawController;
    private bool _headingLocked;
    private bool _contactResolved;
    private Vector3 _rushHeading;
    private float _rushLength;
    private float _rushProgress;
    private Vector3 _lastRamHeading;
    private float _straightRun;
    private float _lastRunSample;
    private bool _chargeStopped;
    private float _lastSweepSample;
    private int _resolvedSwipes;

    internal bool HasClearMeleePath(Transform target)
    {
        if (DemoTarget != null && target != DemoTarget) return false;
        return !IsLineBlockedByGeometry(transform.position + Vector3.up, target.position + Vector3.up, target);
    }

    private void OnSignatureChanged(AttackCue previous, AttackCue current)
    {
        if (animator == null) return;
        // Publishing contact must not restart the attack animation.
        if (previous.Start == current.Start && (previous.CaughtPlayerPlusOne != current.CaughtPlayerPlusOne ||
            previous.LashHitAt != current.LashHitAt)) return;
        if (_drawController != null && _primaryController != null)
        {
            bool armed = current.Style == FullMutantStyle.AxeChop && !current.Drawing;
            var selected = armed ? _primaryController : _drawController;
            if (animator.runtimeAnimatorController != selected)
                animator.runtimeAnimatorController = selected;
            if (previous.Drawing && armed && animator.isActiveAndEnabled && !_isDead)
                animator.Play("Idle", 0, 0f);
        }
        else if (_alternateController != null && _primaryController != null)
        {
            bool alternate = current.Delayed || current.Style == FullMutantStyle.Advance;
            RuntimeAnimatorController selected = alternate ? _alternateController : _primaryController;
            if (animator.runtimeAnimatorController != selected)
                animator.runtimeAnimatorController = selected;
        }
        if (current.Style == FullMutantStyle.LiftSlash) return;
        if (IsBoss && current.Start >= 0 && transform.Find("Chair restraints"))
            GoodCopBadCop.Broadcast.OperatorKit.BindAttack(animator, current.Style);
        if (current.Start < 0d || !animator.isActiveAndEnabled) return;

        float elapsed = Mathf.Max(0f, (float)(NetworkManager.ServerTime.Time - current.Start));
        if (elapsed < (current.Drawing ? FullMutantAttack.DrawDuration : new FullMutantAttack(current.Style, current.Delayed).Duration))
            animator.CrossFadeInFixedTime(PrimaryAttackStateName, 0.07f, 0, elapsed);
    }

    private Transform _sampledTarget;
    private Vector3 _sampledPosition;
    private float _sampleTime;
    private Vector3 _targetVelocity;

    private Vector3 PredictCrossing(float elapsed)
    {
        Vector3 current = _currentTarget.position;
        float dt = Time.time - _sampleTime;
        // Sample across multiple server ticks so interpolated targets don't alternate
        // between standing still and jumping forward during the short windup.
        bool reset = _sampledTarget != _currentTarget || dt > 0.75f;
        if (reset || dt >= 0.06f)
        {
            _targetVelocity = reset ? Vector3.zero : (current - _sampledPosition) / dt;
            _sampledTarget = _currentTarget;
            _sampledPosition = current;
            _sampleTime = Time.time;
        }

        Vector3 crossing = _signature.PredictPosition(current, _targetVelocity, elapsed);
        if (crossing == current || _agent.Raycast(crossing, out _) ||
            IsLineBlockedByGeometry(transform.position + Vector3.up, crossing + Vector3.up, _currentTarget))
            return current;
        return crossing;
    }

    private PlayerHealth _pulseTarget;
    private float _pulseHealth;
    private float _pulseUntil;
    private float _pulseReady;
    private bool _snipFromLeft;
    private Vector3 _sideStepTravel;
    private bool _sideStepHit;
    private bool _sideStepBlocked;

    // Sample on the server chase tick. Acquiring an injured player is not a new hit.
    private float PulseChaseSpeed()
    {
        var target = _currentTarget.GetComponent<PlayerHealth>();
        if (target != _pulseTarget || target == null)
            _pulseUntil = 0f;
        else if (target.Health < _pulseHealth && Time.time >= _pulseReady)
        {
            _pulseUntil = Time.time + 1f;
            _pulseReady = Time.time + 4f;
        }
        _pulseTarget = target;
        _pulseHealth = target != null ? target.Health : 0f;
        return Time.time < _pulseUntil ? 6.4f : 4.25f;
    }

    private void BeginSignatureAttack(bool drawing = false)
    {
        _agent.isStopped = true;
        _agent.updateRotation = false;
        _agent.ResetPath();
        // Stopping the path alone leaves braking velocity on top of the authored lunge.
        if (_signature.BrakesForStrike) _agent.velocity = Vector3.zero;
        InvalidateDestination();
        ResetStuckWatchdog();
        _headingLocked = false;
        _contactResolved = false;
        _rushProgress = 0f;
        _chargeStopped = false;
        _sideStepTravel = Vector3.zero;
        _sideStepHit = _sideStepBlocked = false;
        _resolvedSwipes = 0;
        _lastSweepSample = _signature.ContactTime;
        _straightRun = 0f;
        _rushLength = 0f;
        if (drawing)
        {
            _attackCue.Value = new AttackCue { Start = NetworkManager.ServerTime.Time, Style = _signature.Style, Drawing = true };
            return;
        }
        // Pick once per swing so the decision doesn't flicker on each chase update.
        if (_signature.Blocks || _signature.Advances)
            _preferSideBlock = _signature.Advances && UnityEngine.Random.value < 0.4f;
        bool delayed = _signature.Deals && _alternateController != null && UnityEngine.Random.value < 0.5f;
        _signature = new FullMutantAttack(_signature.Style, delayed);
        _attackCooldownTimer = Time.time + Mathf.Max(data.attackCooldown, _signature.Duration);
        _attackCue.Value = new AttackCue { Start = NetworkManager.ServerTime.Time, Style = _signature.Style, Delayed = delayed };
    }

    private void TickSignatureAttack()
    {
        if (!_agent.isOnNavMesh || _isHeld || _knockbackCoroutine != null)
        {
            EndSignatureAttack();
            return;
        }

        float elapsed = (float)(NetworkManager.ServerTime.Time - _attackCue.Value.Start);
        if (_attackCue.Value.Drawing)
        {
            if (elapsed >= FullMutantAttack.DrawDuration) EndSignatureAttack();
            return;
        }
        if (!_headingLocked)
        {
            if (_currentTarget == null)
            {
                EndSignatureAttack();
                return;
            }

            Vector3 aim = _signature.Predicts ? PredictCrossing(elapsed) : _currentTarget.position;
            Vector3 offset = Vector3.ProjectOnPlane(aim - transform.position, Vector3.up);
            if (_signature.Passes) offset = _signature.PassHeading(offset);
            // Centre the left-handed downswing on the locked target.
            if (_signature.Chops) offset = Quaternion.AngleAxis(9f, Vector3.up) * offset;
            // The barrier extends to his left. Turn the torso to put that arm over the target.
            if (_signature.Blocks) offset = Quaternion.AngleAxis(45f, Vector3.up) * offset;
            if (offset.sqrMagnitude > 0.001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation,
                    Quaternion.LookRotation(offset), data.angularSpeed * Time.deltaTime);

            if (elapsed < _signature.LockTime) return;
            _headingLocked = true;
            _rushHeading = transform.forward;
            _rushLength = _signature.RushDistance(offset.magnitude);
            if (_signature.Lifts)
            {
                float skip = .8f - FullMutantAttack.LiftRunTime(_rushLength);
                if (skip > .001f)
                {
                    var cue = _attackCue.Value;
                    cue.Start -= skip;
                    _attackCue.Value = cue;
                    elapsed += skip;
                }
            }
        }

        if (_signature.Lifts)
        {
            TickLiftSlash(elapsed);
            return;
        }
        if (_signature.Pounces)
        {
            TickPounce(elapsed);
            return;
        }
        if (_signature.CommandsBees)
        {
            TickSwarm(elapsed);
            return;
        }
        if (_signature.Bites)
        {
            TickBite(elapsed);
            return;
        }
        if (_signature.Charges)
        {
            TickCharge(elapsed);
            return;
        }

        if (_signature.Jabs || _signature.Snips)
        {
            TickSideStepAttack(elapsed);
            return;
        }

        if (!_contactResolved || _signature.Slashes)
        {
            float travel = _signature.Slashes ? _signature.SlashTravel(elapsed, _rushLength)
                : _rushLength * _signature.TravelFraction(elapsed);
            if (travel > _rushProgress)
            {
                float step = travel - _rushProgress;
                if (_signature.Slashes && _currentTarget != null)
                {
                    // Don't run through a player who stays directly in the lane.
                    Vector3 toTarget = Vector3.ProjectOnPlane(_currentTarget.position - transform.position, Vector3.up);
                    float ahead = Vector3.Dot(toTarget, _rushHeading);
                    if (ahead >= 0f && (toTarget - ahead * _rushHeading).sqrMagnitude < 0.64f)
                        step = Mathf.Min(step, Mathf.Max(0f, ahead - 0.8f));
                }
                Vector3 end = transform.position + _rushHeading * (step + _agent.radius);
                // Never steer around a newly closed door or slide down a NavMesh boundary.
                if (_agent.Raycast(end, out _) ||
                    IsLineBlockedByGeometry(transform.position + Vector3.up, end + Vector3.up))
                    _rushLength = 0f;
                else
                    _agent.Move(_rushHeading * step);
                _rushProgress = travel;
            }

            if (!_contactResolved && elapsed >= _signature.ContactTime)
            {
                if (_signature.Sweeps)
                {
                    // A slow tick can cross several windows. Never sweep between hands.
                    var sweep = _signature;
                    for (int i = 0; i < _resolvedSwipes; i++) sweep = sweep.ReturnSwipe;
                    while (elapsed >= sweep.ContactTime)
                    {
                        if (!ResolveSweep(sweep, elapsed)) return;
                        if (++_resolvedSwipes == _signature.SwipeCount)
                        {
                            _contactResolved = true;
                            break;
                        }
                        sweep = sweep.ReturnSwipe;
                        _lastSweepSample = sweep.ContactTime;
                    }
                }
                else
                {
                    _contactResolved = true;
                    if (attackHitbox != null)
                        attackHitbox.PerformContact(this, _signature, data.damagePerHit);
                }
            }
        }

        if (elapsed >= _signature.Duration)
            EndSignatureAttack();
    }

    private bool ResolveSweep(FullMutantAttack sweep, float elapsed)
    {
        bool hit = attackHitbox != null && animator != null &&
            attackHitbox.SweepContact(this, animator.transform, sweep, _lastSweepSample, elapsed, data.damagePerHit);
        _lastSweepSample = elapsed;
        return hit || elapsed >= sweep.SweepEnd;
    }

    private void TickSideStepAttack(float elapsed)
    {
        // On a hit, blend from the retract into the end of the wrist check.
        // Reusing the replicated start time keeps remote and late observers in sync.
        if (_signature.Jabs && _sideStepHit && elapsed >= 1f && elapsed < FullMutantAttack.JabReset)
        {
            elapsed = FullMutantAttack.JabReset;
            _attackCue.Value = new AttackCue { Style = _signature.Style,
                Start = NetworkManager.ServerTime.Time - elapsed };
        }

        float lateral = _signature.Snips
            ? _signature.SnipSideStep(elapsed) * (_snipFromLeft ? -1f : 1f)
            : _signature.JabSideStep(elapsed, _sideStepHit);
        Vector3 travel = _rushHeading * (_rushLength * _signature.TravelFraction(elapsed))
            + Vector3.Cross(Vector3.up, _rushHeading) * lateral;
        Vector3 step = travel - _sideStepTravel;
        if (!_sideStepBlocked && step.sqrMagnitude > 0.000001f)
        {
            Vector3 end = transform.position + step + step.normalized * _agent.radius;
            _sideStepBlocked = _agent.Raycast(end, out _) ||
                IsLineBlockedByGeometry(transform.position + Vector3.up, end + Vector3.up);
            if (!_sideStepBlocked)
            {
                _agent.Move(step);
                _sideStepTravel = travel;
            }
        }

        if (!_sideStepHit && elapsed >= _signature.ContactTime && _lastSweepSample <= _signature.SweepEnd &&
            attackHitbox != null && animator != null)
        {
            _sideStepHit = attackHitbox.SweepContact(this, animator.transform, _signature,
                _lastSweepSample, elapsed, data.damagePerHit);
            _lastSweepSample = elapsed;
        }
        if (elapsed >= _signature.Duration)
        {
            if (_signature.Snips && !_sideStepHit) _snipFromLeft = !_snipFromLeft;
            EndSignatureAttack();
        }
    }

    // Keep flight updates separate from AttackCue so they never restart the dispatch clip.
    internal enum BeePhase : byte { Off, Orbit, Flying, Stinging, Spent }
    internal struct SwarmState : INetworkSerializeByMemcpy, IEquatable<SwarmState>
    {
        public Vector3 Center;
        public BeePhase Phase;
        public double StingStart;
        public ulong VictimPlusOne;
        public bool Equals(SwarmState other) => Phase == other.Phase && Center.Equals(other.Center) &&
            StingStart.Equals(other.StingStart) && VictimPlusOne == other.VictimPlusOne;
    }

    private readonly NetworkVariable<SwarmState> _swarm = new NetworkVariable<SwarmState>();
    internal SwarmState Swarm => _swarm.Value;
    internal float DispatchAge => InSignatureAttack ? (float)(NetworkManager.ServerTime.Time - _attackCue.Value.Start) : -1f;

    internal static bool TryGetSting(NetworkBehaviour player, out float age)
    {
        age = 0f;
        if (!player.IsSpawned) return false;
        foreach (var enemy in s_activeInstances)
        {
            if (!enemy.IsSpawned || enemy.NetworkManager != player.NetworkManager) continue;
            var state = enemy.Swarm;
            if (state.Phase != BeePhase.Stinging || state.VictimPlusOne != player.NetworkObjectId + 1) continue;
            age = (float)(enemy.NetworkManager.ServerTime.Time - state.StingStart);
            if (age >= 0f && age < FullMutantAttack.StingDuration) return true;
        }
        return false;
    }

    private void TickSwarm(float elapsed)
    {
        if (elapsed >= _signature.Duration)
        {
            EndSignatureAttack();
            return;
        }
        if (elapsed < _signature.ContactTime || Swarm.Phase == BeePhase.Spent) return;
        var state = Swarm;
        bool caught = state.Phase == BeePhase.Stinging;
        double now = NetworkManager.ServerTime.Time;
        var target = _currentTarget;
        if (target == null || !target.gameObject.activeInHierarchy ||
            (caught ? now - state.StingStart >= FullMutantAttack.StingDuration :
                elapsed >= _signature.ContactTime + FullMutantAttack.PursuitDuration))
        {
            Disperse();
            return;
        }

        var health = target.GetComponent<PlayerHealth>();
        if (health != null && (!health.IsSpawned || health.IsDead ||
            !target.TryGetComponent<PlayerInstance>(out var player) || player.IsProtectedFromHarm))
        {
            Disperse();
            return;
        }

        var goal = target.position + Vector3.up * 1.9f;
        if (target.TryGetComponent<CharacterController>(out var body) && body.enabled)
            goal = body.bounds.center + Vector3.up * (body.bounds.extents.y * 0.65f);

        if (state.Phase == BeePhase.Orbit)
        {
            var origin = transform.position + Vector3.up * 1.7f;
            var hand = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.RightHand) : null;
            state.Center = hand != null ? hand.position : origin;
            if (IsLineBlockedByGeometry(origin, state.Center, target))
            {
                Disperse();
                return;
            }
            state.Phase = BeePhase.Flying;
        }

        var next = caught ? goal : FullMutantAttack.AdvanceSwarm(state.Center, goal, elapsed - _lastSweepSample);
        _lastSweepSample = elapsed;
        bool contact = !caught && (goal - next).sqrMagnitude <= _signature.HalfWidth * _signature.HalfWidth;
        if (IsLineBlockedByGeometry(state.Center, next, target) ||
            (contact && IsLineBlockedByGeometry(next, goal, target)))
        {
            Disperse();
            return;
        }
        state.Center = next;
        if (!contact)
        {
            _swarm.Value = state;
            return;
        }

        state.Phase = BeePhase.Stinging;
        state.StingStart = now;
        state.Center = goal;
        if (health != null) state.VictimPlusOne = health.NetworkObjectId + 1;
        _swarm.Value = state;
        if (health != null)
            health.TakeDamage(data.damagePerHit, GoodCopBadCop.Effects.EffectKeys.MutantMeleeDamage);
        else if (target.TryGetComponent<SoldierMutantResponder>(out var soldier) && soldier.IsAlive)
            soldier.TakeDamage(data.damagePerHit, target.position);
        else if (target.TryGetComponent<IMutantTarget>(out var extra) && extra.IsMutantTargetAlive)
            extra.TakeMutantHit(data.damagePerHit, target.position);
        else Disperse();

        void Disperse() => _swarm.Value = new SwarmState { Phase = BeePhase.Spent };
    }

    // Read the replicated attack directly so a despawn, interruption or timeout
    // releases the owner without changing any other system's control flags.
    internal static bool TryGetBite(NetworkBehaviour player, out float elapsed, out Vector3 toward)
    {
        elapsed = 0f;
        toward = Vector3.zero;
        if (!player.IsSpawned) return false;
        foreach (var enemy in s_activeInstances)
        {
            if (!enemy.IsSpawned || enemy.NetworkManager != player.NetworkManager) continue;
            var cue = enemy._attackCue.Value;
            if (cue.CaughtPlayerPlusOne != player.NetworkObjectId + 1) continue;
            elapsed = (float)(enemy.NetworkManager.ServerTime.Time - cue.Start);
            if (!new FullMutantAttack(cue.Style).Holding(elapsed)) continue;
            toward = -enemy.transform.forward;
            return true;
        }
        return false;
    }

    private bool _bitten;
    private Transform _biteTarget;

    private void MissBite()
    {
        _contactResolved = true;
        _biteTarget = null;
        _rushProgress = 1.8f;
        _attackCue.Value = new AttackCue { Style = _signature.Style,
            Start = NetworkManager.ServerTime.Time - FullMutantAttack.Landing };
    }

    private void TickPounce(float elapsed)
    {
        if (elapsed >= _signature.Duration)
        {
            EndSignatureAttack();
            return;
        }
        if (_chargeStopped) return;

        // The heading and distance were captured at the head tilt. Only the
        // animation leaves the ground, keeping the server on the NavMesh.
        if (!_contactResolved)
        {
            if (!MoveAlongHeading(_rushHeading, _rushLength * _signature.TravelFraction(elapsed)))
            {
                _chargeStopped = true;
                return;
            }
            if (elapsed < _signature.ContactTime) return;
            _contactResolved = true;
            _chargeStopped = attackHitbox != null &&
                attackHitbox.PerformContact(this, _signature, data.damagePerHit);
            return;
        }

        if (!MoveAlongHeading(_rushHeading, _rushLength + _signature.PounceSlide(elapsed)))
            _chargeStopped = true;
    }

    private bool MoveAlongHeading(Vector3 heading, float distance)
    {
        float step = distance - _rushProgress;
        if (step <= 0f) return true;
        Vector3 end = transform.position + heading * (step + _agent.radius);
        if (_agent.Raycast(end, out _) ||
            IsLineBlockedByGeometry(transform.position + Vector3.up, end + Vector3.up)) return false;
        _agent.Move(heading * step);
        _rushProgress = distance;
        return true;
    }

    private void TickBite(float elapsed)
    {
        if (elapsed >= _signature.Duration)
        {
            EndSignatureAttack();
            return;
        }
        if (!_contactResolved)
        {
            _biteTarget = _currentTarget;
            _bitten = false;
            if (!MoveAlongHeading(_rushHeading, _rushLength * _signature.TravelFraction(elapsed)))
            {
                MissBite();
                return;
            }
            if (elapsed < _signature.ContactTime) return;
            _contactResolved = true;
            _rushProgress = 0f;
            if (_biteTarget == null || !_signature.Holding(elapsed) ||
                !_signature.Contains(_biteTarget.position - transform.position, _rushHeading))
            {
                MissBite();
                return;
            }
        }

        if (_signature.Holding(elapsed))
        {
            if (_biteTarget == null || (_biteTarget.position - transform.position).sqrMagnitude > 1.44f ||
                !HasClearMeleePath(_biteTarget))
            {
                MissBite();
                return;
            }
            var health = _biteTarget.GetComponent<PlayerHealth>();
            if (health != null)
            {
                var cue = _attackCue.Value;
                var player = _biteTarget.GetComponent<PlayerInstance>();
                if (!health.IsSpawned || health.IsDead || player == null || player.IsProtectedFromHarm ||
                    (cue.CaughtPlayerPlusOne == 0 && (TryGetBite(health, out _, out _) || TryGetLift(health, out _, out _))))
                {
                    MissBite();
                    return;
                }
                if (cue.CaughtPlayerPlusOne == 0)
                {
                    cue.CaughtPlayerPlusOne = health.NetworkObjectId + 1;
                    _attackCue.Value = cue;
                }
            }
            if (_bitten || elapsed < FullMutantAttack.BiteTime) return;
            _bitten = true;
            if (health != null)
            {
                health.TakeDamage(data.damagePerHit, GoodCopBadCop.Effects.EffectKeys.MutantMeleeDamage);
                if (health == null || health.IsDead) MissBite();
            }
            else if (_biteTarget.TryGetComponent<SoldierMutantResponder>(out var soldier) && soldier.IsAlive)
                soldier.TakeDamage(data.damagePerHit, _biteTarget.position);
            else if (_biteTarget.TryGetComponent<IMutantTarget>(out var extra) && extra.IsMutantTargetAlive)
                extra.TakeMutantHit(data.damagePerHit, _biteTarget.position);
            return;
        }

        if (!MoveAlongHeading(-_rushHeading, _signature.JumpBack(elapsed))) _rushProgress = 1.8f;
    }

    private void TickCharge(float elapsed)
    {
        if (elapsed >= _signature.Duration)
        {
            EndSignatureAttack();
            return;
        }
        if (_chargeStopped || elapsed < _signature.ChargeStart) return;

        float contactEnd = _signature.ChargeContactEnd;
        // A slow tick can span impact and the harmless slide. Only sweep the airborne distance.
        float activeTravel = _rushLength * _signature.TravelFraction(Mathf.Min(elapsed, contactEnd));
        float travel = _rushLength * _signature.TravelFraction(elapsed);
        if (_signature.Rams)
        {
            float skid = Mathf.InverseLerp(contactEnd, contactEnd + 0.6f, elapsed);
            travel += 0.9f * skid * (2f - skid);
        }
        float step = Mathf.Max(0f, travel - _rushProgress);
        if (_contactResolved && step <= 0f) return;
        Vector3 end = transform.position + _rushHeading * (step + _agent.radius);
        bool blocked = _agent.Raycast(end, out _) ||
            IsLineBlockedByGeometry(transform.position + Vector3.up, end + Vector3.up);
        // Shota starts moving before the claws drop to player height. On a
        // slow tick exclude that high part of the approach from the sweep.
        float contactFrom = _signature.Flies
            ? Mathf.Max(_rushProgress, _rushLength * _signature.TravelFraction(_signature.ContactTime))
            : _rushProgress;
        bool hit = !_contactResolved && elapsed >= _signature.ContactTime && attackHitbox != null &&
            (!_signature.Flies || !blocked) &&
            attackHitbox.PerformContact(this, _signature, data.damagePerHit,
                blocked ? 0f : Mathf.Max(0f, activeTravel - contactFrom),
                Mathf.Max(0f, contactFrom - _rushProgress));
        _contactResolved = elapsed >= contactEnd || hit || blocked;
        if (blocked || hit)
        {
            _chargeStopped = true;
            // Jump directly to the landing or recoil on every peer, including late joiners.
            if (elapsed < contactEnd)
                _attackCue.Value = new AttackCue { Style = _signature.Style,
                    Start = NetworkManager.ServerTime.Time - contactEnd };
            return;
        }
        _agent.Move(_rushHeading * step);
        _rushProgress += step;
    }

    private void EndSignatureAttack()
    {
        if (!IsServer || !InSignatureAttack) return;
        _liftVictim = null;
        _slashLanded = false;
        if (_signature.CommandsBees && !_isDead) _swarm.Value = new SwarmState { Phase = BeePhase.Orbit };
        // Keep the drawn state across target changes and for late joiners.
        _attackCue.Value = new AttackCue { Start = -1d, Style = _signature.Chops ? _signature.Style : default };
        OperatorStrikeEnded();
        if (_agent == null) return;
        _agent.updateRotation = true;
        if (!_isDead && _agent.isActiveAndEnabled && _agent.isOnNavMesh && _knockbackCoroutine == null)
            _agent.isStopped = false;
    }

    private void TryAttack()
    {
        if (Time.time < _attackCooldownTimer)
            return;

        if (_signature.Enabled && (_knockbackCoroutine != null || _agent.isStopped ||
            _currentTarget == null || Vector3.Dot(transform.forward,
                (_currentTarget.position - transform.position).normalized) < 0.6f))
            return;

        if (_currentTarget == null)
            return;

        PlayerHealth targetHealth = _currentTarget.GetComponent<PlayerHealth>();
        if (_signature.Lifts && targetHealth == null &&
            (_currentTarget.position - transform.position).sqrMagnitude > data.attackRange * data.attackRange)
            return;
        _attackCooldownTimer = Time.time + data.attackCooldown;
        if (targetHealth != null)
        {
            if (targetHealth.IsDead)
                return;

            // Do not attack a player who has entered a cutscene since the last ChaseLoop tick
            // (guards the window between FindNearestTarget clearing the target and the
            // next retarget interval, since _currentTarget can briefly outlive the exclusion).
            PlayerInstance targetPlayer = _currentTarget.GetComponent<PlayerInstance>();
            if (targetPlayer != null && targetPlayer.IsProtectedFromHarm)
                return;
        }
        else
        {
            // Not a player — must be a guard soldier (see FindNearestLivingSoldier) or a
            // registered extra target such as an escorted villager (see MutantTargetRegistry).
            SoldierMutantResponder targetSoldier = _currentTarget.GetComponent<SoldierMutantResponder>();
            if (targetSoldier != null)
            {
                if (!targetSoldier.IsAlive)
                    return;
            }
            else
            {
                IMutantTarget extraTarget = _currentTarget.GetComponent<IMutantTarget>();
                if (extraTarget == null || !extraTarget.IsMutantTargetAlive)
                    return;
            }
        }

        if (_signature.Enabled && (!_signature.Lifts || targetHealth != null))
        {
            BeginSignatureAttack();
            return;
        }

        float hitDelay = PlayAttackAnimation();

        // Freeze movement for the swing's windup so the mutant plants its feet and actually
        // swings instead of continuing to slide toward the player mid-animation. DelayedHitScan
        // releases the lock once the swing connects. Skip this while a knockback shove is in
        // progress — KnockbackCoroutine already owns isStopped for its duration, and letting the
        // attack windup and the knockback fight over it is what let attacks silently cancel
        // knockback (isStopped flips back to false mid-shove, letting the agent's autopilot
        // immediately override the manual Move() displacement).
        if (_knockbackCoroutine == null)
            _agent.isStopped = true;

        // Schedule the sphere-cast to fire at the melee impact frame on the server.
        StartCoroutine(DelayedHitScan(data.damagePerHit, hitDelay));
    }

    /// <summary>
    /// Waits for the attack animation to finish (approximated by the cooldown duration),
    /// then clears the Attack bool on all clients so the animator transitions back to locomotion.
    /// </summary>
    private IEnumerator ResetAttackBoolAfterDelay(float delay)
    {
        yield return new WaitForSeconds(delay);
        ResetAttackAnimationClientRpc();
    }

    [ClientRpc]
    private void ResetAttackAnimationClientRpc()
    {
        if (animator != null && !string.IsNullOrEmpty(attackBoolName))
            animator.SetBool(attackBoolName, false);
    }

    /// <summary>
    /// Waits for the animation's melee point, then runs the hitbox sphere-cast on the server.
    /// Also releases the movement lock set in <see cref="TryAttack"/> so the mutant resumes
    /// chasing right after the swing connects rather than staying frozen for the rest of the
    /// attack cooldown.
    /// </summary>
    private IEnumerator DelayedHitScan(float damage, float hitDelay)
    {
        yield return new WaitForSeconds(hitDelay);

        // Don't resume movement if a knockback shove started mid-windup (or is still running) —
        // KnockbackCoroutine is responsible for clearing isStopped itself once the shove finishes.
        if (!_isDead && _knockbackCoroutine == null)
            _agent.isStopped = false;

        if (_isDead || attackHitbox == null)
            yield break;

        attackHitbox.PerformHitScan(damage);
    }

    /// <summary>
    /// Server-only. Picks the attack state (primary, or the optional second attack), tells every
    /// client to play that exact state, and returns the real-time delay until its impact frame.
    /// Choosing on the server keeps the hit timing matched to the clip that is actually playing —
    /// previously each client rolled its own random pick while the server always used the
    /// primary attack's delay.
    /// </summary>
    private float PlayAttackAnimation()
    {
        bool useSecond = useSecondAttackAnimation
                         && !string.IsNullOrEmpty(secondAttackStateName)
                         && UnityEngine.Random.value < 0.5f;

        TriggerAttackAnimationClientRpc(useSecond);
        return GetAttackHitDelay(useSecond);
    }

    /// <summary>
    /// Converts the authored impact time (seconds of clip time) into real seconds by applying the
    /// Animator's playback speed. (All "Mutant Attack" states currently run at state speed 1.)
    /// </summary>
    private float GetAttackHitDelay(bool useSecond)
    {
        float clipTime = Mathf.Max(0f, useSecond ? secondAttackHitDelay : attackHitDelay);
        if (animator == null)
            return clipTime;

        float playbackSpeed = Mathf.Abs(animator.speed);
        return playbackSpeed > 0.01f ? clipTime / playbackSpeed : clipTime;
    }

    [ClientRpc]
    private void TriggerAttackAnimationClientRpc(bool useSecondAttack)
    {
        if (TryGetComponent<GoodCopBadCop.Enemies.MutantRoachPose>(out var roach))
            roach.Bite(GetAttackHitDelay(useSecondAttack));
        if (animator != null)
        {
            // Use CrossFade to authoritatively force the animator into the attack state.
            // This is more robust for networked one-shots than boolean parameters.
            // normalizedTimeOffset 0 starts the clip from frame 0, so the hit delay is measured
            // from the moment this RPC lands.
            string attackState = useSecondAttack ? secondAttackStateName : PrimaryAttackStateName;
            animator.CrossFade(attackState, AttackCrossFadeDuration, 0, 0f);
        }
    }

    [ClientRpc]
    private void TriggerHitAnimationClientRpc()
    {
        if (animator != null && !string.IsNullOrEmpty(hitTriggerName))
        {
            // A trigger (rather than CrossFade) so the Animator Controller's own transitions decide
            // how/when to blend into the reaction, instead of forcibly overriding whatever state
            // (attack windup, locomotion, etc.) is currently playing.
            animator.SetTrigger(hitTriggerName);
        }
    }

    // ── Immobilization ─────────────────────────────────────────────────────────

    /// <summary>
    /// Stops this enemy's NavMeshAgent for <paramref name="duration"/> seconds, then resumes
    /// movement. Server-only; has no effect if the enemy is already dead.
    /// </summary>
    /// <param name="duration">Seconds to keep the agent stopped.</param>
    public void Immobilize(float duration)
    {
        if (!IsServer || _isDead) return;
        EndSignatureAttack();
        StartCoroutine(ImmobilizeCoroutine(duration));
    }

    private IEnumerator ImmobilizeCoroutine(float duration)
    {
        _agent.isStopped = true;
        yield return new WaitForSeconds(duration);
        if (!_isDead)
            _agent.isStopped = false;
    }

    /// <summary>
    /// Shoves the mutant along <paramref name="direction"/> (horizontal plane only) over
    /// <see cref="MutantEnemyData.knockbackDuration"/> seconds, using an ease-out
    /// <see cref="NavMeshAgent.Move"/> so the shove stays clamped to the NavMesh. Interrupts
    /// pathing for the duration, then hands control straight back to <see cref="ChaseLoop"/>,
    /// which re-issues a destination on its next tick — mirroring the resume behaviour of
    /// <see cref="Immobilize"/>.
    /// </summary>
    private void ApplyKnockback(Vector3 direction)
    {
        if (!IsServer || _isDead || _agent == null || !_agent.isOnNavMesh)
            return;

        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f)
            return;
        direction.Normalize();

        EndSignatureAttack();
        if (_knockbackCoroutine != null)
            StopCoroutine(_knockbackCoroutine);
        _knockbackCoroutine = StartCoroutine(KnockbackCoroutine(direction));
    }

    private IEnumerator KnockbackCoroutine(Vector3 direction)
    {
        float distance = data.knockbackDistance;
        float duration = data.knockbackDuration;

        if (distance <= 0f || duration <= 0f)
            yield break;

        _agent.isStopped = true;

        // Ease-out shove: initial velocity chosen so total displacement over `duration`
        // equals `distance`, decaying linearly to zero.
        float initialSpeed = 2f * distance / duration;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            float t = elapsed / duration;
            float speed = initialSpeed * (1f - t);
            _agent.Move(direction * speed * Time.deltaTime);
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (!_isDead)
            _agent.isStopped = false;

        _knockbackCoroutine = null;
    }

    // ── Damage / Death ─────────────────────────────────────────────────────────

    // Residents can chip away at an attacker but cannot finish the encounter unaided.
    internal void TakeResidentCounterhit(Vector3 hitPoint)
    {
        if (!IsServer || _health <= 1f) return;
        TakeDamage(Mathf.Min(.5f, _health - 1f), hitPoint);
    }

    /// <summary>
    /// Apply damage to this enemy. Call from the server (e.g. from a weapon script).
    /// No-op when <see cref="_ignoreFriendlyFireDamage"/> is set. Dormant mutants normally
    /// ignore damage, except while a <see cref="MutantSuspectBehaviour"/> is actively banging
    /// on the booth window: that first hit immediately hands them to hostile AI, then applies
    /// the triggering damage through this same method.
    /// </summary>
    /// <param name="amount">Damage to apply.</param>
    /// <param name="hitPoint">World-space point of impact used to position the hit particle.</param>
    /// <param name="isFireDamage">
    /// True when this damage tick came from <see cref="SetOnFire"/>. Fire damage always kills
    /// permanently, even on units with <see cref="fleeInsteadOfDie"/> enabled — it's the only
    /// way to finish off a fully-mutated resident for good. Exception: units with
    /// <see cref="fireKillsPermanently"/> disabled (e.g. Ocho) still flee.
    /// </param>
    /// <param name="knockbackDirection">
    /// When provided (non-null, non-zero), shoves the mutant this direction on a survived hit.
    /// Pass this only for a real physical impact — a melee swing or a gunshot — not for damage
    /// ticks like fire or radiation, which should hurt without physically knocking the mutant
    /// around. Ignored if the hit is lethal.
    /// </param>
    public void TakeDamage(float amount, Vector3 hitPoint, bool isFireDamage = false, Vector3? knockbackDirection = null)
    {
        if (!IsServer || _isDead || _ignoreFriendlyFireDamage || !enabled)
            return;

        if (!_isActive.Value)
        {
            if (_passiveOperator.Value || _suspectBehaviour == null || !_suspectBehaviour.TryActivateFromWindowHit())
                return;
        }

        _health -= amount;
        SyncBossHealth();

        // Getting hurt re-notices any player we gave up on, at any distance, if they're reachable.
        _provokedUntil = Time.time + ProvokedDuration;

        SpawnHitParticleClientRpc(hitPoint);

        OnDamaged?.Invoke(this);

        if (_health <= 0f)
        {
            Die(isFireDamage);
            return;
        }

        // Gore no longer pops out on a survived hit — it only bursts out on death
        // (see SpawnDeathGoreBurst), so shooting an enemy that doesn't kill it leaves no
        // gore/junk/blood behind.

        if (Time.time >= _nextHurtSoundTime)
        {
            AudioClip[] pool = HasClips(_hurtSounds) ? _hurtSounds : _chaseSounds;
            if (HasClips(pool))
            {
                _nextHurtSoundTime = Time.time + _hurtSoundCooldown;
                PlayHurtSoundClientRpc(UnityEngine.Random.Range(0, pool.Length));
            }
        }

        if (_operatorOriginal)
        {
            // A shot from a teammate breaks a hold. Normal fire cannot stun-lock the boss.
            if (_attackCue.Value.CaughtPlayerPlusOne != 0) PauseOperator(1.4f, false);
            return;
        }
        if (knockbackDirection.HasValue)
        {
            if (enableHitAnimation)
                TriggerHitAnimationClientRpc();

            ApplyKnockback(knockbackDirection.Value);

            PlayLimbReactions(new[] { hitPoint }, knockbackDirection.Value, amount);
        }
    }

    // TakeDamage has already activated the ragdoll and cleared its velocities.
    // Only the host simulates the hit. RagdollPoseSync carries it to observers.
    internal void ApplyFatalShotgunImpact(Vector3 shooter, Vector3 contact, int pellets)
    {
        if (!IsServer || !DiedPermanently || !ragdollController || !ragdollController.IsRagdollActive)
            return;

        // Use the server's shooter position so the client cannot supply a launch force.
        Vector3 away = Vector3.ProjectOnPlane(transform.position - shooter, Vector3.up);
        float distance = away.magnitude;
        if (distance < .01f || pellets <= 0) return;
        float strength = Mathf.Sqrt(Mathf.Clamp01(pellets / 8f)) * Mathf.Lerp(1f, .35f, Mathf.InverseLerp(2f, 11f, distance));
        Vector3 kick = (away / distance * 5.8f + Vector3.up * 1.65f) * strength;
        foreach (var bone in ragdollController.RagdollRigidbodies)
        {
            if (!bone || bone.isKinematic) continue;
            // Drive the whole body together, with the struck limb leading the fall.
            float proximity = Mathf.Clamp01(1f - Vector3.Distance(bone.worldCenterOfMass, contact));
            bone.AddForce(kick * (.72f + .68f * proximity), ForceMode.VelocityChange);
        }
    }

    // ── Limb reactivity ───────────────────────────────────────────────────────

    private LimbHitReactor _limbReactor;
    private bool _limbReactorSearched;

    /// <summary>Optional <see cref="LimbHitReactor"/> on this mutant's hierarchy (cached).</summary>
    private LimbHitReactor LimbReactor
    {
        get
        {
            if (!_limbReactorSearched)
            {
                _limbReactor = GetComponentInChildren<LimbHitReactor>(true);
                _limbReactorSearched = true;
            }
            return _limbReactor;
        }
    }

    /// <summary>
    /// Server-side: plays a cosmetic limb reaction at each of <paramref name="hitPoints"/> on every
    /// client. Used for physical hits only (gunshots, pellets, melee) — not fire/radiation ticks.
    /// No-op when this mutant has no <see cref="LimbHitReactor"/> or is dead.
    /// </summary>
    public void PlayLimbReactions(Vector3[] hitPoints, Vector3 direction, float damagePerHit)
    {
        if (!IsServer || _isDead || hitPoints == null || hitPoints.Length == 0 || LimbReactor == null)
            return;

        PlayLimbReactionsClientRpc(hitPoints, direction, damagePerHit);
    }

    [ClientRpc]
    private void PlayLimbReactionsClientRpc(Vector3[] hitPoints, Vector3 direction, float damagePerHit)
    {
        LimbHitReactor reactor = LimbReactor;
        if (reactor == null || hitPoints == null) return;

        float strength = reactor.StrengthFromDamage(damagePerHit);
        foreach (Vector3 point in hitPoints)
            reactor.ReactToHit(point, direction, strength);
    }

    /// <summary>
    /// Spawns a burst of <see cref="deathGoreBurstCountRange"/> gore pieces popping outward from
    /// random points on <see cref="goreCollider"/>'s surface. Called once from the server on a
    /// permanent death.
    /// </summary>
    private void SpawnDeathGoreBurst()
    {
        if (goreDropPrefabs == null || goreDropPrefabs.Length == 0)
            return;

        SpawnGoreBurst(deathGoreBurstCountRange, deathGoreBurstSpeedRange);
    }

    /// <summary>
    /// Rolls a random piece count within <paramref name="countRange"/> and builds randomized
    /// spawn data for each piece. Every supported piece is spawned server-side as a real
    /// <see cref="JunkItem"/> NetworkObject so it can be bagged. The trash task independently
    /// scores only pieces that settle inside its cleanup check zones; unsupported prefabs fall
    /// back to cosmetic-only debris. Every piece also gets a server-authoritative, networked
    /// blood-splatter decal via <see cref="SpawnGoreBloodDecal"/> — purely cosmetic and mop-able,
    /// but never tracked by any cleanup task and never blocks clock-out.
    /// </summary>
    private void SpawnGoreBurst(Vector2Int countRange, Vector2 speedRange)
    {
        int count = UnityEngine.Random.Range(countRange.x, countRange.y + 1);
        if (count <= 0)
            return;

        if (!dropGoreChunksOnDeath)
        {
            for (int i = 0; i < count; i++)
                SpawnGoreBloodDecal(GetRandomGoreSpawnPosition());
            return;
        }

        List<Vector3> cosmeticPositions = new List<Vector3>();
        List<int> cosmeticPrefabIndices = new List<int>();
        List<Vector3> cosmeticVelocities = new List<Vector3>();

        for (int i = 0; i < count; i++)
        {
            Vector3 position = GetRandomGoreSpawnPosition();
            int prefabIndex = UnityEngine.Random.Range(0, goreDropPrefabs.Length);
            float speed = UnityEngine.Random.Range(speedRange.x, speedRange.y);
            Vector3 velocity = GetRandomPopVelocity(position, speed);

            SpawnGoreBloodDecal(position);

            if (SpawnGoreJunkItem(position, prefabIndex, velocity))
            {
                continue;
            }

            cosmeticPositions.Add(position);
            cosmeticPrefabIndices.Add(prefabIndex);
            cosmeticVelocities.Add(velocity);
        }

        if (cosmeticPositions.Count > 0)
            SpawnGoreBurstClientRpc(cosmeticPositions.ToArray(), cosmeticPrefabIndices.ToArray(), cosmeticVelocities.ToArray());
    }

    /// <summary>
    /// Server-side spawn for a gore piece from a killed mutant. Every supported gore prefab is
    /// instantiated as a real NetworkObject and enabled as a <see cref="JunkItem"/> so players can
    /// bag it wherever it lands. <see cref="TakeOutTrashTask"/> independently decides whether its
    /// position is inside a cleanup check zone and therefore task-scored.
    ///
    /// Requires the gore prefab to already have a NetworkObject (registered as a Network Prefab
    /// in the NetworkManager) and a disabled <see cref="JunkItem"/> component, matching the same
    /// pre-attached-but-disabled pattern documented on <see cref="JunkItem"/> for SuspectCharacter
    /// bodies. Returns false (and destroys the instantiated piece) if either is missing, so the
    /// caller can fall back to spawning it as ordinary cosmetic debris instead.
    /// </summary>
    private bool SpawnGoreJunkItem(Vector3 position, int prefabIndex, Vector3 velocity)
    {
        if (!IsServer)
            return false;

        if (goreDropPrefabs == null || prefabIndex < 0 || prefabIndex >= goreDropPrefabs.Length)
            return false;

        GameObject prefab = goreDropPrefabs[prefabIndex];
        if (prefab == null)
            return false;

        GameObject piece = Instantiate(prefab, position, UnityEngine.Random.rotation);
        NetworkObject netObj = piece.GetComponent<NetworkObject>();
        JunkItem junk = piece.GetComponent<JunkItem>();

        if (netObj == null || junk == null)
        {
            Debug.LogWarning("[MutantEnemy] Gore prefab is missing a NetworkObject " +
                              "and/or a disabled JunkItem component — it must have both to count toward the " +
                              "Trash Task. Falling back to cosmetic debris instead.");
            Destroy(piece);
            return false;
        }

        Rigidbody rb = piece.GetComponent<Rigidbody>();
        if (rb == null)
            rb = piece.AddComponent<Rigidbody>();

        rb.linearVelocity = velocity;
        rb.angularVelocity = UnityEngine.Random.insideUnitSphere * UnityEngine.Random.Range(2f, 6f);

        // The blood splatter for this piece is already spawned by the caller (see
        // SpawnGoreBurst's unconditional SpawnGoreBloodDecal call) — it despawns on its own the
        // next day starts, independent of whether this gore piece gets bagged up as junk.
        junk.enabled = true;
        netObj.Spawn(destroyWithScene: true);

        // Gore pops out of the body right as the ragdoll activates; without this the pieces shove
        // the corpse (enough to push it through thin booth walls). Clients mirror it via RPC.
        if (ragdollController != null)
            ragdollController.IgnoreCollisionsWith(piece);
        IgnoreGoreRagdollCollisionClientRpc(netObj);

        TakeOutTrashTask.Instance?.RegisterExternalJunkItem(netObj);

        // This piece was registered based on the position it was launched from, before physics
        // has had a chance to settle it — the pop velocity/gravity can carry it past the yard
        // boundary by the time it comes to rest. Once it settles, re-check its final position
        // and drop it from the task if it ended up outside every yard SpawnZone. Also guards
        // against it clipping through the floor and falling forever (e.g. spawned underground) —
        // if it ever drops too far below its launch height it is despawned immediately so it
        // can never soft-lock the player by being both required and unreachable.
        StartCoroutine(MonitorGoreJunkItem(netObj, rb, position.y - goreMaxFallDistance));

        return true;
    }

    /// <summary>
    /// Server-only watchdog for a networked gore <see cref="JunkItem"/> spawned by
    /// <see cref="SpawnGoreJunkItem"/>. Every frame, despawns it immediately if it has fallen
    /// below <paramref name="minY"/> (e.g. it clipped through the floor and is falling forever,
    /// out of reach — this piece is unregistered from the task first so it never soft-locks the
    /// player by staying required-but-unreachable). Otherwise, once its Rigidbody settles (or a
    /// timeout elapses), the piece's settled position is re-evaluated. A piece inside a
    /// <see cref="CheckpointCleanupArea"/> is registered with the trash task; one outside is
    /// unregistered from scoring but remains baggable and highlighted. The outside piece is switched
    /// to kinematic once settled. No-op once the item is collected (despawned) before either check
    /// fires.
    /// </summary>
    private IEnumerator MonitorGoreJunkItem(NetworkObject netObj, Rigidbody rb, float minY)
    {
        const float settleTimeout = 5f;
        float elapsed = 0f;
        bool settled = false;

        while (true)
        {
            if (netObj == null || !netObj.IsSpawned)
                yield break;

            if (netObj.transform.position.y < minY)
            {
                TakeOutTrashTask.Instance?.UnregisterExternalJunkItem(netObj);
                netObj.Despawn(destroy: true);
                yield break;
            }

            if (!settled)
            {
                if (rb == null || rb.IsSleeping() || elapsed >= settleTimeout)
                    settled = true;
                else
                    elapsed += Time.deltaTime;
            }

            if (settled)
                break;

            yield return null;
        }

        if (netObj == null || !netObj.IsSpawned)
            yield break;

        TakeOutTrashTask task = TakeOutTrashTask.Instance;
        if (task == null)
            yield break;

        // Re-evaluate at the settled position. Registration is idempotent, so this retains an
        // in-zone launch that stayed in-zone while also catching a piece launched outside that
        // bounced into a check zone. A piece that settled outside is removed from task scoring but
        // remains collectible.
        if (task.CountsTowardCleanup(netObj.transform.position))
        {
            task.RegisterExternalJunkItem(netObj);
            yield break;
        }

        task.UnregisterExternalJunkItem(netObj);

        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }
    }

    /// <summary>
    /// Server-side spawn of a networked blood-decal splatter under a gore piece the instant it's
    /// dropped, raycast downward from just above <paramref name="originPosition"/> to find the
    /// ground. Every splatter is handed to <see cref="CleanBloodTask.RegisterBloodSplatter"/>,
    /// which treats it as cosmetic (mop-able, never counted, swept on day start). Called for every
    /// gore piece in a death burst
    /// (see <see cref="SpawnGoreBurst"/>). No-op when <see cref="yardBloodDecalPrefabs"/> is empty.
    /// </summary>
    private void SpawnGoreBloodDecal(Vector3 originPosition)
    {
        if (yardBloodDecalPrefabs == null || yardBloodDecalPrefabs.Length == 0)
            return;

        // originPosition is a random point on the mutant's OWN body-collider surface (torso/
        // shoulder/head height), not a ground point, so the downward raycast below is required to
        // snap it onto the floor. That first raycast can miss near walls, doorway gaps, or stair
        // edges (originPosition is offset sideways from the mutant's actual footprint), so retry
        // once from the mutant's own root position — which is reliably standing on the floor —
        // before giving up. If both miss (e.g. killed mid-air over a gap), skip the decal entirely
        // rather than spawning it floating at body height.
        if (!TryFindGroundBelow(originPosition, out Vector3 groundPoint, out Vector3 groundNormal) &&
            !TryFindGroundBelow(transform.position, out groundPoint, out groundNormal))
        {
            Debug.LogWarning("[MutantEnemy] SpawnGoreBloodDecal: no ground found below the mutant — skipping blood splatter instead of spawning it in the air.");
            return;
        }

        GameObject prefab = yardBloodDecalPrefabs[UnityEngine.Random.Range(0, yardBloodDecalPrefabs.Length)];
        if (prefab == null)
            return;

        // TODO: BloodDecalUtility.GetGroundDecalRotation(groundNormal) was producing incorrect
        // orientations on landing; forcing identity rotation for now until that's fixed.
        Quaternion rotation = Quaternion.identity;
        GameObject decalGo = Instantiate(prefab, groundPoint, rotation);
        NetworkObject decalNetObj = decalGo.GetComponent<NetworkObject>();

        if (decalNetObj == null)
        {
            Debug.LogWarning("[MutantEnemy] yardBloodDecalPrefabs entry is missing a NetworkObject component — skipping blood splatter registration.");
            Destroy(decalGo);
            return;
        }

        decalNetObj.Spawn(destroyWithScene: true);

        // Hand to CleanBloodTask so it claims the scrub callback (otherwise mopping would credit
        // graffiti) and sweeps the decal on the next day start. Blood is cosmetic — never counted.
        CleanBloodTask.Instance?.RegisterBloodSplatter(decalNetObj);

        SpawnBloodParticleClientRpc(groundPoint, rotation);
    }

    /// <summary>
    /// Raycasts downward from 5 units above <paramref name="fromPosition"/> against
    /// <see cref="goreGroundLayer"/> to find the floor directly below it. Used by
    /// <see cref="SpawnGoreBloodDecal"/> to snap a blood-splatter decal onto the ground instead of
    /// leaving it floating at the height it was cast from.
    /// </summary>
    private bool TryFindGroundBelow(Vector3 fromPosition, out Vector3 groundPoint, out Vector3 groundNormal)
    {
        Vector3 castOrigin = fromPosition + Vector3.up * 5f;
        if (Physics.Raycast(castOrigin, Vector3.down, out RaycastHit hit, 20f, goreGroundLayer, QueryTriggerInteraction.Ignore))
        {
            groundPoint = hit.point;
            groundNormal = hit.normal;
            return true;
        }

        groundPoint = default;
        groundNormal = Vector3.up;
        return false;
    }

    /// <summary>
    /// Spawns <see cref="bloodParticlePrefab"/> on every client at the same position/rotation as
    /// a just-spawned yard blood-splatter decal (see <see cref="SpawnGoreBloodDecal"/>), so the
    /// cosmetic spray effect appears everywhere the networked decal does. No-op when
    /// <see cref="bloodParticlePrefab"/> is unassigned.
    /// </summary>
    [ClientRpc]
    private void SpawnBloodParticleClientRpc(Vector3 position, Quaternion rotation)
    {
        BloodDecalUtility.SpawnAlignedParticle(bloodParticlePrefab, position, rotation, bloodParticleLifetime);
    }

    /// <summary>
    /// Picks a random point on the surface of <see cref="goreCollider"/>. Falls back to this
    /// mutant's position when no collider is assigned.
    /// </summary>
    private Vector3 GetRandomGoreSpawnPosition()
    {
        if (goreCollider == null)
            return transform.position;

        Bounds bounds = goreCollider.bounds;
        Vector3 outsidePoint = bounds.center + Vector3.Scale(UnityEngine.Random.onUnitSphere, bounds.extents) * 2f;
        return goreCollider.ClosestPoint(outsidePoint);
    }

    /// <summary>
    /// Builds a velocity vector pointing outward from this mutant's body (with a bit of upward
    /// bias and random jitter), scaled to the given speed — used to make gore pieces look like
    /// they're popping out of the mutant rather than just falling in place. The upward bias is
    /// re-clamped AFTER jitter is applied so a piece can never end up launched downward — that
    /// previously let some pieces punch straight into the floor and fall through it forever.
    /// </summary>
    private Vector3 GetRandomPopVelocity(Vector3 spawnPosition, float speed)
    {
        Vector3 direction = spawnPosition - transform.position;
        direction.y = Mathf.Max(direction.y, 0.3f);

        if (direction.sqrMagnitude < 0.0001f)
            direction = UnityEngine.Random.onUnitSphere;

        direction = direction.normalized + UnityEngine.Random.insideUnitSphere * 0.5f;

        // Random jitter above can drag the y component back down (even negative) despite the
        // upward bias already applied — re-clamp it so every gore piece always pops at least
        // partly upward, never straight down into the floor.
        direction.y = Mathf.Max(direction.y, 0.3f);

        return direction.normalized * speed;
    }

    /// <summary>
    /// Disables every Collider on this mutant (and its children) so the corpse stops blocking
    /// navigation, physics, and weapon hit detection after death.
    /// </summary>
    private void DisableColliders()
    {
        // Stop limb reactions and restore limb collider sizes before the ragdoll (if any) reuses them.
        LimbReactor?.Shutdown();

        foreach (Collider col in GetComponentsInChildren<Collider>(true))
        {
            // Excluded so a persisting corpse (PlayAnimation death behaviour) can still be
            // interacted with/collected as junk after death — see EnableCorpseJunkPickup.
            if (col == corpseJunkInteractionCollider)
                continue;

            col.enabled = false;
        }
    }

    [ClientRpc]
    private void DisableCollidersClientRpc()
    {
        DisableColliders();
    }

    /// <summary>
    /// Disables every <see cref="LegsAnimator"/> on this mutant (and its children) so procedural
    /// leg IK stops driving the rig once the corpse should go limp/play its death animation.
    /// </summary>
    private void DisableLegsAnimators()
    {
        foreach (LegsAnimator legsAnimator in GetComponentsInChildren<LegsAnimator>(true))
        {
            legsAnimator.enabled = false;
        }
    }

    [ClientRpc]
    private void DisableLegsAnimatorsClientRpc()
    {
        DisableLegsAnimators();
    }

    /// <summary>
    /// Disables this mutant's <see cref="lookAnimator"/> on death so it stops procedurally
    /// turning the head/spine toward the (now irrelevant) chase target on a corpse.
    /// </summary>
    private void DisableLookAnimator()
    {
        if (lookAnimator != null)
            lookAnimator.enabled = false;
    }

    [ClientRpc]
    private void DisableLookAnimatorClientRpc()
    {
        DisableLookAnimator();
    }

    /// <summary>
    /// Switches this mutant's ragdoll on (ragdoll colliders enabled, Animator disabled) via the
    /// assigned <see cref="ragdollController"/>. No-op if none is assigned. Only the server
    /// simulates it: on clients the ragdoll is a kinematic network proxy whose bones follow the
    /// server's pose through <see cref="RagdollPoseSync"/>, so every peer sees the same corpse.
    /// </summary>
    private void EnableRagdoll()
    {
        if (ragdollController == null)
            return;

        if (IsSpawned && !IsServer)
            ragdollController.SetNetworkProxy(true); // before activating, so it never simulates here

        ragdollController.ActivateRagdoll();

        if (IsSpawned)
            RagdollPoseSync.Attach(NetworkObject, ragdollController);
    }

    [ClientRpc]
    private void EnableRagdollClientRpc()
    {
        if (IsServer) return; // host already ran EnableRagdoll() in Die()
        EnableRagdoll();
    }

    /// <summary>
    /// Client-side rebuild of everything <see cref="Die"/> does to the body on a permanent kill
    /// (colliders, procedural IK, ragdoll/death pose). Used for late joiners, who never received
    /// the individual death ClientRpcs. Idempotent.
    /// </summary>
    private void ApplyCorpseStateLocal()
    {
        DisableColliders();
        DisableLegsAnimators();
        DisableLookAnimator();
        EnableRagdoll();

        if (ragdollController == null && deathBehaviour == DeathBehaviour.PlayAnimation &&
            animator != null && !string.IsNullOrEmpty(deathBoolName))
            animator.SetBool(deathBoolName, true);
    }

    /// <summary>
    /// Client mirror of the server's gore/ragdoll collision ignore for a networked gore piece
    /// (see <see cref="SpawnGoreJunkItem"/>). Physics.IgnoreCollision is local-only, so every peer
    /// that simulates this corpse's ragdoll needs it.
    /// </summary>
    [ClientRpc]
    private void IgnoreGoreRagdollCollisionClientRpc(NetworkObjectReference goreRef)
    {
        if (IsServer || ragdollController == null)
            return;

        if (goreRef.TryGet(out NetworkObject goreObj) && goreObj != null)
            ragdollController.IgnoreCollisionsWith(goreObj.gameObject);
    }

    [ClientRpc]
    private void SpawnGoreBurstClientRpc(Vector3[] positions, int[] prefabIndices, Vector3[] velocities)
    {
        for (int i = 0; i < positions.Length; i++)
        {
            SpawnGorePiece(positions[i], prefabIndices[i], velocities[i]);
        }
    }

    private void SpawnGorePiece(Vector3 position, int prefabIndex, Vector3 velocity)
    {
        if (goreDropPrefabs == null || prefabIndex < 0 || prefabIndex >= goreDropPrefabs.Length)
            return;

        GameObject prefab = goreDropPrefabs[prefabIndex];
        if (prefab == null)
            return;

        GameObject piece = Instantiate(prefab, position, UnityEngine.Random.rotation);
        if (ragdollController != null)
            ragdollController.IgnoreCollisionsWith(piece);

        Rigidbody rb = piece.GetComponent<Rigidbody>();
        if (rb == null)
            rb = piece.AddComponent<Rigidbody>();

        rb.linearVelocity = velocity;
        rb.angularVelocity = UnityEngine.Random.insideUnitSphere * UnityEngine.Random.Range(2f, 6f);

        AttachGoreLandingDecalSpawner(piece);

        GoreFallSafety fallSafety = piece.AddComponent<GoreFallSafety>();
        fallSafety.Initialize(position.y - goreMaxFallDistance);

        GoreKinematicSettler kinematicSettler = piece.AddComponent<GoreKinematicSettler>();
        kinematicSettler.Initialize(rb, goreKinematicDelay);

        Destroy(piece, goreLifetime);
    }

    /// <summary>
    /// Adds a <see cref="GoreLandingDecalSpawner"/> to a physics-driven gore piece so a blood
    /// decal (and landing "splat" sound) appears where it first lands. No-op when both
    /// <see cref="bloodDecalPrefabs"/> and <see cref="goreLandingSound"/> are unassigned.
    /// </summary>
    private void AttachGoreLandingDecalSpawner(GameObject piece)
    {
        bool hasDecals = bloodDecalPrefabs != null && bloodDecalPrefabs.Length > 0;
        if (!hasDecals && goreLandingSound == null)
            return;

        GoreLandingDecalSpawner spawner = piece.AddComponent<GoreLandingDecalSpawner>();
        spawner.Initialize(bloodDecalPrefabs, goreGroundLayer, bloodDecalLifetime, bloodParticlePrefab, bloodParticleLifetime, goreLandingSound);
    }

    [ClientRpc]
    private void SpawnHitParticleClientRpc(Vector3 position)
    {
        if (hitParticlePrefab == null)
            return;

        GameObject fx = Instantiate(hitParticlePrefab, position, Quaternion.identity);

        if (fx.GetComponentInChildren<AutoDestroy>() == null)
            fx.AddComponent<AutoDestroy>();
    }

    /// <summary>
    /// SERVER ONLY. Cosmetic blood spray when a player weapon strikes this mutant's corpse — the
    /// same hit particle it bled while alive. No damage, knockback, sound or state change. No-op
    /// unless permanently dead. A resurrected player corpse whose mutant has no hit particle of its
    /// own falls back to the player's blood effect.
    /// </summary>
    public void PlayCorpseHitEffect(Vector3 hitPoint)
    {
        if (!IsServer || !_isDead || !DiedPermanently)
            return;

        if (hitParticlePrefab != null)
            SpawnHitParticleClientRpc(hitPoint);
        else
            GetComponent<PlayerHealth>()?.PlayCorpseHitEffect(hitPoint);
    }

    /// <summary>
    /// Resolves the killing blow. Fire damage (<paramref name="killedByFire"/>) always results in a
    /// permanent death, even when <see cref="fleeInsteadOfDie"/> is set — otherwise a
    /// fleeInsteadOfDie unit flees and survives to be re-encountered later. Units with
    /// <see cref="fireKillsPermanently"/> disabled always flee, fire or not.
    /// </summary>
    private void Die(bool killedByFire)
    {
        // _isDead is set first and makes every later TakeDamage a no-op and ends ChaseLoop. So
        // nothing after this line may abort the death: a mid-sequence exception used to leave a
        // "zombie" — dead on the server (unhittable, counted as cleared by the breach) but still
        // standing, solid and un-ragdolled on every screen. Core corpse state therefore runs
        // first, and every side effect is isolated through RunDeathStep.
        _isDead = true;
        _swarm.Value = default;
        EndSignatureAttack();
        RunDeathStep("zero boss health", SyncBossHealth);
        RunDeathStep("stop agent", () =>
        {
            if (_agent.isOnNavMesh)
                _agent.ResetPath();
            _agent.enabled = false;
        });
        _networkSpeed.Value = 0f;

        bool permanentDeath = !fleeInsteadOfDie || (killedByFire && fireKillsPermanently);
        DiedPermanently = permanentDeath;

        if (!permanentDeath)
        {
            // Restore health so IsDead stays true (flee path) but the unit remains functional
            // long enough to run the flee coroutine. _isDead prevents re-entry from TakeDamage.
            _agent.enabled = true;
            StartCoroutine(FleeAndDespawn());
            return;
        }

        // ── Core corpse state (must always happen) ─────────────────────────────

        // Stop chase music on all clients before the death sequence plays.
        RunDeathStep("stop chase music", StopChaseMusicClientRpc);

        // Disable this mutant's colliders on death so the corpse no longer blocks movement,
        // navigation, or weapon hits. Applied locally (server) and broadcast to all clients.
        RunDeathStep("disable colliders", () => { DisableColliders(); DisableCollidersClientRpc(); });

        // Disable this mutant's leg animator(s) on death so procedural leg IK stops fighting
        // the death pose/ragdoll. Applied locally (server) and broadcast to all clients.
        RunDeathStep("disable legs animators", () => { DisableLegsAnimators(); DisableLegsAnimatorsClientRpc(); });

        // Disable this mutant's FLookAnimator on death so it stops turning its head/spine
        // toward the chase target once dead. Applied locally (server) and broadcast to all clients.
        RunDeathStep("disable look animator", () => { DisableLookAnimator(); DisableLookAnimatorClientRpc(); });

        // Enable ragdoll physics (and disable the Animator driving the rig) on death so the
        // corpse falls naturally instead of playing a canned death animation. Only the server
        // simulates; clients follow its pose via RagdollPoseSync (see EnableRagdoll). Runs after
        // DisableColliders() above so the ragdoll's own colliders end up enabled again.
        RunDeathStep("enable ragdoll", () => { EnableRagdoll(); EnableRagdollClientRpc(); });

        // Replicated so clients that join later still see the corpse (see OnNetworkSpawn).
        RunDeathStep("corpse state", () => _isPermanentCorpse.Value = true);

        if (deathBehaviour == DeathBehaviour.PlayAnimation)
            RunDeathStep("death animation", TriggerDeathAnimationClientRpc);

        RunDeathStep("death sound", () => PlayDeathSoundClientRpc(PickDeathFallbackIndex()));

        // ── Side effects (isolated — a failure here must not resurrect a zombie) ─

        // Nest pests count toward their own wave, without mutant loot or bounty credit.
        if (TryGetComponent<GoodCopBadCop.Enemies.MutantRoachPose>(out var roach) && roach.IsNestPest)
        {
            RunDeathStep("OnRemovedFromPlay", () => OnRemovedFromPlay?.Invoke());
            return;
        }

        // Notify any scripted task systems (e.g. KillMutantTask) that this enemy died.
        RunDeathStep("OnAnyMutantKilled", () => OnAnyMutantKilled?.Invoke());
        RunDeathStep("OnRemovedFromPlay", () => OnRemovedFromPlay?.Invoke());

        // Attempt to drop a MutantBit if the night phase is active.
        RunDeathStep("mutant bit drop", () => MutantThreat.Instance?.TryDropBitAt(transform.position));

        // Ambient roaches also leave only their timed splatter, never invisible collectible junk.
        if (roach) return;

        // Leave blood splatters on a permanent kill. Chunk drops are opt-in.
        RunDeathStep("gore burst", SpawnDeathGoreBurst);

        if (deathBehaviour == DeathBehaviour.PlayAnimation)
        {
            // The corpse persists (never despawned — see DespawnAfterDelay comment below),
            // so let it be collected as junk.
            RunDeathStep("corpse junk pickup", EnableCorpseJunkPickup);
            //StartCoroutine(DespawnAfterDelay(deathAnimationDuration));
        }
        else if (IsSpawned)
        {
            NetworkObject.Despawn();
        }
    }

    /// <summary>
    /// Runs one step of <see cref="Die"/>, logging (instead of propagating) any exception so a
    /// single failing subsystem can't abort the rest of the death sequence.
    /// </summary>
    private void RunDeathStep(string label, Action step)
    {
        try
        {
            step();
        }
        catch (Exception e)
        {
            Debug.LogError($"[MutantEnemy] Die() step '{label}' failed on '{name}': {e}", this);
        }
    }

    /// <summary>
    /// Enables this corpse as a collectible <see cref="JunkItem"/> so it can be picked up by a player
    /// holding a TrashBag. Called on a permanent death when <see cref="deathBehaviour"/>
    /// is <see cref="DeathBehaviour.PlayAnimation"/> (the corpse persists in the scene instead of
    /// despawning immediately). No-op if <see cref="corpseJunkItem"/> isn't assigned. Mirrors
    /// <c>SuspectCharacter.EnableJunkPickup</c>/<c>ApplyJunkPickupState</c> for a body that becomes
    /// pickable trash once its owner is confirmed dead.
    ///
    /// Every permanently-dead body becomes collectible after settling. The cleanup zone determines
    /// whether it is registered as required task work, not whether a player may put it in a bag.
    /// </summary>
    private void EnableCorpseJunkPickup()
    {
        if (corpseJunkItem == null)
            return;

        StartCoroutine(EnableCorpseJunkPickupAfterSettle());
    }

    /// <summary>
    /// Waits for the just-activated ragdoll to come to rest (or a timeout) before enabling corpse
    /// pickup. Its settled position is then passed to <see cref="TakeOutTrashTask"/>, which decides
    /// whether the corpse counts toward cleanup. This split keeps every corpse baggable without
    /// allowing out-of-zone bodies to alter task progress.
    /// </summary>
    private IEnumerator EnableCorpseJunkPickupAfterSettle()
    {
        const float settleTimeout = 5f;
        float elapsed = 0f;

        Rigidbody corpseRb = corpseJunkItem.GetComponent<Rigidbody>();
        if (corpseRb == null)
            corpseRb = corpseJunkItem.GetComponentInParent<Rigidbody>();

        while (corpseRb != null && !corpseRb.IsSleeping() && elapsed < settleTimeout)
        {
            elapsed += Time.deltaTime;
            yield return null;
        }

        // Fail open when there's no task in the scene at all: without a region to test against,
        // treat the body as ordinary collectible gore rather than silently making corpses inert.
        if (TakeOutTrashTask.Instance == null)
        {
            ApplyCorpseJunkPickupState();
            _isCorpseJunkCollectible.Value = true;
            EnableCorpseJunkPickupClientRpc();
            yield break;
        }

        ApplyCorpseJunkPickupState();
        _isCorpseJunkCollectible.Value = true;
        EnableCorpseJunkPickupClientRpc();

        // RegisterExternalJunkItem owns the zone check. An out-of-zone corpse stays baggable but
        // is left out of the task total.
        TakeOutTrashTask.Instance.RegisterExternalJunkItem(NetworkObject);
    }

    [ClientRpc]
    private void EnableCorpseJunkPickupClientRpc()
    {
        if (IsServer) return; // already applied on the server above
        ApplyCorpseJunkPickupState();
    }

    private void ApplyCorpseJunkPickupState()
    {
        if (corpseJunkItem == null)
            return;

        corpseJunkItem.enabled = true;

        if (corpseJunkInteractionCollider != null)
            corpseJunkInteractionCollider.enabled = true;

        if (fitCorpseColliderToPose && corpseJunkInteractionCollider != null)
        {
            // Runs on every peer (server + EnableCorpseJunkPickupClientRpc). The interact ray is
            // local, so each client fits to the pose it actually renders.
            GameObject colliderOwner = corpseJunkInteractionCollider.gameObject;
            if (!colliderOwner.TryGetComponent(out CorpseInteractionColliderFitter fitter))
                fitter = colliderOwner.AddComponent<CorpseInteractionColliderFitter>();

            BoxCollider fitted = fitter.Begin(corpseJunkInteractionCollider, corpseColliderPadding);
            if (fitted != null)
                corpseJunkInteractionCollider = fitted; // keeps DisableColliders() excluding the live collider
        }
    }

    /// <summary>
    /// Flee-and-despawn sequence for fully-mutated civilian mutants that cannot be permanently
    /// killed. The mutant breaks off from its current target, sprints away from the nearest
    /// player at <see cref="fleeSpeed"/>, and despawns after <see cref="fleeDespawnTimeout"/>
    /// seconds regardless of distance. No kill event is fired and no MutantBit is dropped.
    /// </summary>
    private IEnumerator FleeAndDespawn()
    {
        if (!IsServer) yield break;

        DiedPermanently = false;
        _fleeBreakoutPending = false;
        _fleeApproachUntil = 0f;
        _hasFleeDestination = false;

        // Hand the agent entirely to the flee. A shove, attack windup or immobilize that was in
        // progress when the killing blow landed leaves isStopped = true (their "resume" steps skip
        // once _isDead is set), and a still-running knockback keeps calling Move() against the path.
        if (_knockbackCoroutine != null)
        {
            StopCoroutine(_knockbackCoroutine);
            _knockbackCoroutine = null;
        }
        _currentTarget = null;
        _fenceTarget = null;
        _doorTarget = null;

        // Boost speed, stop any attack animation, and stop chase music on all clients.
        // No braking at waypoints and snappier turning so it sprints instead of easing in and out.
        _agent.speed = fleeSpeed;
        _agent.acceleration = Mathf.Max(data.acceleration, fleeSpeed * 3f);
        _agent.angularSpeed = Mathf.Max(data.angularSpeed, 540f);
        _agent.stoppingDistance = 0f;
        _agent.autoBraking = false;
        if (_agent.isOnNavMesh)
        {
            _agent.isStopped = false;
            _agent.ResetPath();
        }
        SetAttackAnimClientRpc(false);
        SetFleeingClientRpc(true);
        StopChaseMusicClientRpc();

        // Keep the pained scream for ferals and when a line would interrupt dialogue.
        if (!_isFullMutant || !TryGetComponent(out SuspectCharacter resident) || !resident.TrySayFullMutantEscapeLine())
            PlayDeathSoundClientRpc(PickDeathFallbackIndex());

        // Fire immediately — before the despawn timeout — so listeners can react to the flee
        // itself (e.g. ending a scripted finale encounter) without waiting for the mutant to
        // actually leave the scene.
        OnFleeStarted?.Invoke();

        float elapsed = 0f;
        _fleeCommitUntil = 0f;
        ResetFleeStuckAnchor();

        while (elapsed < fleeDespawnTimeout)
        {
            // A closed door (e.g. the booth door) blocking the escape route carves a NavMesh
            // obstacle that the agent cannot path through on its own — force it open first so
            // the flee path isn't stuck waiting on a player to open it manually.
            TryOpenNearbyBlockingDoor();

            if (!_agent.isOnNavMesh)
            {
                TryRecoverOntoNavMesh();
            }
            else if (!_fleeBreakoutPending)
            {
                if (_agent.isStopped)
                    _agent.isStopped = false;

                if (_isFullMutant && IsFleeStuck() && TryStepAroundBlockage(_agent))
                {
                    _fleeApproachUntil = 0;
                    _fleeCommitTarget = _agent.destination;
                    _fleeCommitUntil = Time.time + Mathf.Clamp(3f / Mathf.Max(.1f, _agent.speed), .65f, 1.6f);
                    _hasFleeDestination = false;
                    ResetFleeStuckAnchor();
                    elapsed += FleeTickSeconds;
                    yield return new WaitForSeconds(FleeTickSeconds);
                    continue;
                }
                if (Time.time < _fleeCommitUntil)
                    _agent.SetDestination(_fleeCommitTarget); // just burst through a gate — keep running out
                else
                    UpdateFleeSteering();
            }

            elapsed += FleeTickSeconds;
            yield return new WaitForSeconds(FleeTickSeconds);
        }

        SetFleeingClientRpc(false);
        OnRemovedFromPlay?.Invoke();

        if (IsSpawned)
            NetworkObject.Despawn();
    }

    /// <summary>
    /// One flee tick. Holds a single committed escape destination and only re-picks when it's
    /// nearly reached, its path broke, or the player now stands closer to it than the mutant does.
    /// Pinned mutants commit to a door/gate breakout instead of flip-flopping back each tick.
    /// </summary>
    private void UpdateFleeSteering()
    {
        // Mid-approach to a door/gate breakout — stay on it until reached or the window lapses.
        if (Time.time < _fleeApproachUntil)
        {
            if (TryFleeBreakoutThroughDoor(transform.position, true))
                return;
            _fleeApproachUntil = 0f;
        }

        if (IsFleeStuck())
        {
            _hasFleeDestination = false;
            if (TryFleeBreakoutThroughDoor(transform.position, true))
                return;
            ResetFleeStuckAnchor(); // nothing to force — don't re-trigger every tick
        }

        Transform threat = FindNearestFleeThreat();
        Vector3 awayDir = threat != null ? transform.position - threat.position : transform.forward;
        awayDir.y = 0f;
        if (awayDir.sqrMagnitude < 0.0001f)
            awayDir = transform.forward;
        awayDir.Normalize();

        if (_hasFleeDestination && !NeedsNewFleeDestination(threat))
            return;

        if (TryPickFleeDestination(awayDir, threat, out Vector3 destination) ||
            (_signature.Lifts && TryPickFleeDestination(awayDir, threat, out destination, 12f)))
        {
            _fleeDestination = destination;
            _hasFleeDestination = true;
            if (!_agent.SetPath(_fleeCandidatePath))
                _agent.SetDestination(destination);
            return;
        }

        // No complete escape route (boxed in — e.g. inside the locked booth after a window climb):
        // head for the nearest closed door/gate and force it, else run at the best partial point.
        _hasFleeDestination = false;
        Vector3 fallback = transform.position + awayDir * FleeDestinationDistance;
        if (NavMesh.SamplePosition(fallback, out NavMeshHit hit, 15f, NavMesh.AllAreas))
        {
            if (!TryFleeBreakoutThroughDoor(hit.position, false))
            {
                if (!_signature.Lifts) _agent.SetDestination(hit.position);
                else if (_agent.CalculatePath(hit.position, _fleeCandidatePath) &&
                         !FenceOnRoute(_fleeCandidatePath.corners, float.PositiveInfinity))
                    _agent.SetPath(_fleeCandidatePath);
                else if (!TryFleeBreakoutThroughDoor(transform.position, true))
                    _agent.ResetPath();
            }
        }
        else
        {
            TryFleeBreakoutThroughDoor(transform.position, true);
        }
    }

    // Recalculating the same path can send a turned resident straight back into
    // the same obstruction. Take a short clear lateral step before routing again.
    private static readonly float[] EscapeAngles = { 75f, -75f, 120f, -120f, 180f };
    internal static bool TryStepAroundBlockage(NavMeshAgent agent, Vector3? exit = null)
    {
        Vector3 forward = agent.desiredVelocity;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.01f) forward = agent.transform.forward;
        var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
        var path = new NavMeshPath();
        Vector3 best = default;
        float bestScore = float.NegativeInfinity;
        // Allow backing out of a narrow fence lane before trying another lateral turn.
        foreach (float angle in EscapeAngles)
        {
            Vector3 step = Quaternion.AngleAxis(angle, Vector3.up) * forward.normalized * 3f;
            if (!NavMesh.SamplePosition(agent.nextPosition + step, out var hit, 1f, filter) ||
                agent.Raycast(hit.position, out _) ||
                !NavMesh.FindClosestEdge(hit.position, out var edge, filter)) continue;
            float score = Mathf.Min(edge.distance, 2f);
            if (exit.HasValue)
            {
                if (!NavMesh.CalculatePath(hit.position, exit.Value, filter, path) ||
                    path.status != NavMeshPathStatus.PathComplete) continue;
                score -= Vector3.Distance(hit.position, exit.Value) * .2f;
            }
            if (score <= bestScore) continue;
            bestScore = score;
            best = hit.position;
        }
        return bestScore > float.NegativeInfinity && agent.SetDestination(best);
    }

    /// <summary>True when the committed flee destination should be replaced.</summary>
    private bool NeedsNewFleeDestination(Transform threat)
    {
        if (_agent.pathPending)
            return false;
        if (!_agent.hasPath || _agent.pathStatus != NavMeshPathStatus.PathComplete)
            return true;
        if (_agent.remainingDistance <= FleeRepickRemainingDistance)
            return true;

        if (threat != null)
        {
            // The player cut across toward our goal — it now leads back toward them.
            Vector3 selfToDest = _fleeDestination - transform.position;
            Vector3 threatToDest = _fleeDestination - threat.position;
            selfToDest.y = threatToDest.y = 0f;
            if (threatToDest.sqrMagnitude < selfToDest.sqrMagnitude * 0.64f)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Fans out from straight-away-from-the-player and returns the first NavMesh point with a
    /// complete path whose first leg doesn't run back toward a nearby player. The path is left in
    /// <see cref="_fleeCandidatePath"/> so it can be applied without waiting on async pathing.
    /// </summary>
    private bool TryPickFleeDestination(Vector3 awayDir, Transform threat, out Vector3 destination, float distance = FleeDestinationDistance)
    {
        destination = default;
        _fleeCandidatePath ??= new NavMeshPath();
        var filter = new NavMeshQueryFilter { agentTypeID = _agent.agentTypeID, areaMask = _agent.areaMask };
        bool threatClose = threat != null && (threat.position - transform.position).sqrMagnitude < 12f * 12f;

        foreach (float angle in FleeCandidateAngles)
        {
            Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * awayDir;
            Vector3 candidate = transform.position + dir * distance;

            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 8f, filter))
                continue;

            // Must actually gain distance — rejects snaps back onto ground right next to us.
            Vector3 gained = hit.position - transform.position;
            gained.y = 0f;
            if (gained.sqrMagnitude < FleeRepickRemainingDistance * FleeRepickRemainingDistance * 2f)
                continue;

            if (!NavMesh.CalculatePath(_agent.nextPosition, hit.position, filter, _fleeCandidatePath)
                || _fleeCandidatePath.status != NavMeshPathStatus.PathComplete)
                continue;

            Vector3[] corners = _fleeCandidatePath.corners;
            if (corners.Length < 2 || (_signature.Lifts && FenceOnRoute(corners, float.PositiveInfinity)))
                continue;

            if (threatClose)
            {
                Vector3 firstLeg = corners[1] - corners[0];
                firstLeg.y = 0f;
                if (firstLeg.sqrMagnitude > 0.01f && Vector3.Dot(firstLeg.normalized, awayDir) < -0.3f)
                    continue;
            }

            destination = hit.position;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Nearest living player at ANY distance — no detection radius, cutscene or lost-interest
    /// filtering. A fleeing mutant must keep running from the player even after it outpaces its
    /// chase detection radius (the old radius-capped lookup made it stop dead, then bolt again
    /// once the player caught up).
    /// </summary>
    private Transform FindNearestFleeThreat()
    {
        if (NetworkManager.Singleton == null)
            return null;

        Transform nearest = null;
        float nearestSqrDist = float.MaxValue;
        foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject == null)
                continue;

            PlayerHealth health = client.PlayerObject.GetComponent<PlayerHealth>();
            if (health == null || health.IsDead)
                continue;

            float sqrDist = (client.PlayerObject.transform.position - transform.position).sqrMagnitude;
            if (sqrDist < nearestSqrDist)
            {
                nearestSqrDist = sqrDist;
                nearest = client.PlayerObject.transform;
            }
        }

        return nearest;
    }

    [ClientRpc]
    private void SetAttackAnimClientRpc(bool attacking)
    {
        if (animator != null && !string.IsNullOrEmpty(attackBoolName))
            animator.SetBool(attackBoolName, attacking);
    }

    [ClientRpc]
    private void SetFleeingClientRpc(bool fleeing)
    {
        // Reuse the Speed parameter — the animator reads it for locomotion blend.
        // Optionally, set a dedicated "Fleeing" bool if the animator has one.
        if (HasLocomotionParameter("Fleeing", AnimatorControllerParameterType.Bool))
            animator.SetBool("Fleeing", fleeing);
    }

    [ClientRpc]
    private void TriggerDeathAnimationClientRpc()
    {
        if (animator != null && !string.IsNullOrEmpty(deathBoolName))
            animator.SetBool(deathBoolName, true);
    }

    private static bool HasClips(AudioClip[] clips) => clips != null && clips.Length > 0;

    /// <summary>
    /// Server-side. Returns -1 when a dedicated <see cref="deathSound"/> is assigned, otherwise a
    /// random index into <see cref="_chaseSounds"/> to reuse as a low-pitched death cry. Chosen on
    /// the server so every client plays the same clip.
    /// </summary>
    private int PickDeathFallbackIndex()
    {
        if (deathSound != null || !HasClips(_chaseSounds)) return -1;
        return UnityEngine.Random.Range(0, _chaseSounds.Length);
    }

    private float RandomVocalPitch(float basePitch)
        => basePitch * (1f + UnityEngine.Random.Range(-_vocalPitchRandomness, _vocalPitchRandomness));

    private void PlayVocal(AudioClip clip, float pitch, float minDistance, float maxDistance)
    {
        if (clip == null || SFXController.Instance == null) return;
        SFXController.Instance.PlayAtPosition(clip, transform.position, _vocalVolume, pitch,
            maxDistance, minDistance, _vocalPriority);
    }

    [ClientRpc]
    private void PlayDeathSoundClientRpc(int fallbackIndex)
    {
        if (deathSound != null)
        {
            PlayVocal(deathSound, RandomVocalPitch(1f), _deathMinDistance, _deathMaxDistance);
            return;
        }

        if (!HasClips(_chaseSounds) || fallbackIndex < 0 || fallbackIndex >= _chaseSounds.Length) return;
        PlayVocal(_chaseSounds[fallbackIndex], RandomVocalPitch(_deathFallbackPitch), _deathMinDistance, _deathMaxDistance);
    }

    [ClientRpc]
    private void PlayHurtSoundClientRpc(int index)
    {
        bool useHurt = HasClips(_hurtSounds);
        AudioClip[] pool = useHurt ? _hurtSounds : _chaseSounds;
        if (!HasClips(pool) || index < 0 || index >= pool.Length) return;

        PlayVocal(pool[index], RandomVocalPitch(useHurt ? 1f : _hurtFallbackPitch), _vocalMinDistance, _vocalMaxDistance);
    }

    [ClientRpc]
    private void PlayFenceBreakScreamClientRpc()
    {
        if (data) PlayVocal(data.fenceBreakScream, RandomVocalPitch(.68f), _vocalMinDistance, _vocalMaxDistance);
    }

    [ClientRpc]
    private void PlayChaseSoundClientRpc(int index)
    {
        if (!HasClips(_chaseSounds) || index < 0 || index >= _chaseSounds.Length) return;
        PlayVocal(_chaseSounds[index], RandomVocalPitch(1f), _vocalMinDistance, _vocalMaxDistance);
    }

    [ClientRpc]
    private void PlayFootstepClientRpc(bool outside, int index)
    {
        AudioClip[] clips = outside ? _outsideFootstepClips : _insideFootstepClips;
        if (clips == null || index < 0 || index >= clips.Length) return;
        AudioClip clip = clips[index];
        if (clip == null) return;

        float pitch = 1f + UnityEngine.Random.Range(-_footstepPitchRandomness, _footstepPitchRandomness);
        if (_footstepAudioSource != null)
        {
            _footstepAudioSource.pitch = pitch;
            _footstepAudioSource.PlayOneShot(clip, _footstepVolume);
            return;
        }

        SFXController.Instance?.PlayAtPosition(clip, transform.position, _footstepVolume, pitch, _footstepMaxDistance, _footstepMinDistance);
    }

    /// <summary>Fades out and stops the looping chase music on all clients.</summary>
    [ClientRpc]
    private void StopChaseMusicClientRpc()
    {
        MusicManager.Instance?.FadeOut(_chaseMusicFadeOutSeconds);
    }

    private IEnumerator DespawnAfterDelay(float delay)
    {
        yield return new WaitForSeconds(delay);

        if (IsSpawned)
            NetworkObject.Despawn();
    }

    // ── Animation Sync ─────────────────────────────────────────────────────────

    private void OnNetworkSpeedChanged(float oldValue, float newValue)
    {
        ApplyAnimatorSpeed(newValue);
    }

    // Animal and humanoid controllers expose different subsets of the locomotion inputs.
    // Cache by controller so the network speed callback doesn't allocate every frame.
    private RuntimeAnimatorController _locomotionController;
    private AnimatorControllerParameter[] _locomotionParameters;

    private bool HasLocomotionParameter(string parameter, AnimatorControllerParameterType type)
    {
        if (!animator || !animator.isActiveAndEnabled || !animator.runtimeAnimatorController ||
            string.IsNullOrEmpty(parameter)) return false;
        if (_locomotionController != animator.runtimeAnimatorController)
        {
            _locomotionController = animator.runtimeAnimatorController;
            _locomotionParameters = animator.parameters;
        }
        foreach (var entry in _locomotionParameters)
            if (entry.type == type && entry.name == parameter) return true;
        return false;
    }

    private void ApplyAnimatorSpeed(float speed)
    {
        if (animator == null) return;

        if (HasLocomotionParameter(speedParameterName, AnimatorControllerParameterType.Float))
            animator.SetFloat(speedParameterName, speed);

        if (HasLocomotionParameter(runningBoolName, AnimatorControllerParameterType.Bool))
            animator.SetBool(runningBoolName, speed > 0.1f);
    }

    private void OnNetworkGroundedChanged(bool oldValue, bool newValue)
    {
        ApplyAnimatorGrounded(newValue);
    }

    private void ApplyAnimatorGrounded(bool grounded)
    {
        if (HasLocomotionParameter(groundedParameterName, AnimatorControllerParameterType.Bool))
            animator.SetBool(groundedParameterName, grounded);
    }

    // ── Look At Sync ───────────────────────────────────────────────────────────

    /// <summary>
    /// Server-only. Re-evaluates whether the mutant should aim its <see cref="lookAnimator"/> at the
    /// player it is currently chasing, and syncs the result to clients via <see cref="_networkLookTargetId"/>.
    /// Called every frame from <see cref="Update"/>, which already early-returns on non-server instances.
    /// </summary>
    private void UpdateLookAtTarget()
    {
        if (lookAnimator == null) return;

        ulong newLookTargetId = 0;

        if (_currentTarget != null
            && ((data.smashFenceInOneHit && _fenceTarget != null) || Vector3.Distance(transform.position, _currentTarget.position) <= lookAtRange))
        {
            NetworkObject targetNetObj = _currentTarget.GetComponent<NetworkObject>();
            if (targetNetObj != null)
                newLookTargetId = targetNetObj.NetworkObjectId + 1;
        }

        if (_networkLookTargetId.Value != newLookTargetId)
            _networkLookTargetId.Value = newLookTargetId;
    }

    protected override void OnNetworkSessionSynchronized()
    {
        base.OnNetworkSessionSynchronized();
        // A late joiner can spawn the mutant before the player it is chasing.
        if (_networkLookTargetId.Value != 0) ApplyLookTarget(_networkLookTargetId.Value);
    }

    private void OnNetworkLookTargetChanged(ulong oldValue, ulong newValue)
    {
        ApplyLookTarget(newValue);
    }

    /// <summary>
    /// Resolves a synced NetworkObjectId into a local Transform and assigns/clears it on the
    /// look animator. Runs on every client (including the server) so head-tracking is visible
    /// consistently regardless of who is watching.
    /// </summary>
    private void ApplyLookTarget(ulong targetId)
    {
        if (lookAnimator == null) return;

        if (targetId == 0)
        {
            if (lookAnimator.ObjectToFollow != null)
                lookAnimator.SetLookTarget(null);
            return;
        }

        if (NetworkManager.Singleton != null
            && NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(targetId - 1, out NetworkObject targetObj)
            && targetObj != null)
        {
            // A player's root is at their feet. The body head follows crouching and is
            // available on remote players even when their first-person camera is disabled.
            Transform focus = targetObj.transform;
            if (targetObj.TryGetComponent<PlayerInstance>(out var player))
            {
                var head = player.PlayerAnimationController?.GetBoneTransform(HumanBodyBones.Head);
                if (head != null) focus = head;
                else if (player.CameraTransform != null) focus = player.CameraTransform;
            }
            if (lookAnimator.ObjectToFollow != focus)
                lookAnimator.SetLookTarget(focus);
        }
    }
}
