using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Server-authoritative combat reaction for guard soldiers. While idle at their post, scans for
/// nearby hostile <see cref="MutantEnemy"/> instances; when one comes within <see cref="_detectionRadius"/>,
/// navigates to within <see cref="_engageDistance"/> of it using the existing <see cref="NavMeshAgent"/>,
/// stops, aims the rifle, and fires — damaging the mutant exactly like a player's shot
/// (<see cref="MutantEnemy.TakeDamage"/>). Returns to its original post position/rotation and resumes
/// idling once no hostile mutant remains nearby.
///
/// Requires: NavMeshAgent, SuspectCharacter (for the shared Animator and death state) on the same
/// GameObject. Reuses the "Walking", "Aiming Rifle", and "FiringRifle" Animator parameters that
/// already drive the soldier's rifle animations.
/// </summary>
[RequireComponent(typeof(NavMeshAgent))]
[RequireComponent(typeof(SuspectCharacter))]
public partial class SoldierMutantResponder : NetworkBehaviour
{
    private enum State { Idle, Pursuing, Engaging, Returning, Working }

    [Header("Detection")]
    [Tooltip("Hostile mutants within this range of the soldier are noticed.")]
    [SerializeField] private float _detectionRadius = 30f;

    [Tooltip("How often (seconds) to rescan for the nearest hostile mutant.")]
    [SerializeField] private float _scanInterval = 0.5f;

    [Header("Engagement")]
    [Tooltip("Distance the soldier stops at from the mutant before firing.")]
    [SerializeField] private float _engageDistance = 20f;

    [Tooltip("Extra distance beyond _engageDistance the mutant must move before the soldier " +
             "resumes chasing instead of holding position and firing.")]
    [SerializeField] private float _reengageBuffer = 3f;

    [Tooltip("Seconds to steady the rifle before each shot.")]
    [SerializeField] private float _aimDelay = 0.5f;

    [Tooltip("How long the 'FiringRifle' animation plays for a single shot.")]
    [SerializeField] private float _fireAnimDuration = 0.25f;

    [Tooltip("Seconds to hold aim after recoil before steadying the next shot.")]
    [SerializeField] private float _pauseBetweenShots = 2.5f;

    [Tooltip("Damage dealt per shot, applied via MutantEnemy.TakeDamage just like a player's shot.")]
    [SerializeField] private float _damagePerShot = 10f;

    [Header("Movement")]
    [SerializeField] private float _moveSpeed = 3f;
    [SerializeField] private float _angularSpeed = 360f;
    [Tooltip("Degrees/second the soldier turns to face its target or its post.")]
    [SerializeField] private float _turnSpeed = 480f;

    [Header("Muzzle VFX / SFX")]
    [Tooltip("Particle system at the rifle's muzzle, played on every shot — same VFX used by the Pistol prefab.")]
    [SerializeField] private ParticleSystem _shootVFX;

    [Tooltip("Gunshot sound played on every shot — same clip used by the Pistol prefab.")]
    [SerializeField] private AudioClip _shootSound;

    [Tooltip("Volume the gunshot sound plays at.")]
    [SerializeField] private float _shootSoundVolume = 1f;

    [Tooltip("Dedicated AudioSource (child of this soldier) the gunshot sound is played through via PlayOneShot.")]
    [SerializeField] private AudioSource _shootAudioSource;

    [Header("Health")]
    [Tooltip("Health this soldier has against mutant attacks (separate from the interrogation-flow health on SuspectCharacter, which is gated to the booth).")]
    [SerializeField] private float _maxHealth = 100f;

    [Header("Guard Purchase Point")]
    [Tooltip("Optional link for standalone scene guards (e.g. a default standing guard present " +
             "from Day 1). Once this guard's corpse is collected as trash, that purchase point is " +
             "unlocked (even if no day script has unlocked it yet) so it can be bought as a " +
             "replacement. Leave empty on the guard prefab — guards spawned by a " +
             "GuardPurchasePoint are linked at runtime via AssignPurchasePoint.")]
    [SerializeField] private GuardPurchasePoint _associatedPurchasePoint;

    /// <summary>
    /// Server-only. The GuardPurchasePoint that spawned this guard, set by
    /// <see cref="AssignPurchasePoint"/> before the NetworkObject spawns. Its death and corpse
    /// collection are reported back to that point so the post frees up.
    /// </summary>
    private GuardPurchasePoint _spawnedByPurchasePoint;

    private bool _deploying;
    private Vector3? _approach;
    private float _retryAt;
    private GateStartShiftController _passage;
    private Vector3 _gateExit;
    private bool _closeAfterCrossing;
    private float _health;

    private bool Equipped(GuardPurchasePoint.Gear item) =>
        _spawnedByPurchasePoint != null && (_spawnedByPurchasePoint.Equipment & item) != 0;

    /// <summary>
    /// Server-authoritative "has this standalone guard's corpse been disposed of" flag.
    /// <see cref="HandleCorpseCollected"/> used to hide the corpse by calling
    /// <c>gameObject.SetActive(false)</c> directly, which only ever ran on the server —
    /// a client that joined afterward loaded a fresh copy of the scene where this guard was
    /// still active, so the already-disposed-of corpse reappeared for them. Being a
    /// NetworkVariable, its current value is applied to every client — including late
    /// joiners — the same way <see cref="GuardPurchasePoint"/> already does for guards that
    /// live under a purchase point.
    /// </summary>
    private readonly NetworkVariable<bool> _isDisposed = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>
    /// Server-written "this guard was killed in combat and is now a ragdoll corpse" flag. Every
    /// peer (late joiners included, via <see cref="OnNetworkSpawn"/>) ragdolls its local copy
    /// through <see cref="SuspectCharacter.ApplyCorpseRagdoll"/>, which enables the bone colliders
    /// so any limb can be targeted to bag/burn the body.
    /// </summary>
    private readonly NetworkVariable<bool> _isRagdollCorpse = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>
    /// True (on every peer) once this guard has been killed by mutants. Its corpse is checkpoint
    /// gore: <see cref="TakeOutTrashTask"/> counts it even in gore-only sweeps that skip other
    /// NPC bodies (Day 1 Soldier, Vlad).
    /// </summary>
    public bool IsCombatCorpse => _isRagdollCorpse.Value;

    [Header("Corpse")]
    [Tooltip("Max seconds to wait for the ragdoll to come to rest before the corpse is registered " +
             "with the cleanup (gore) task.")]
    [SerializeField] private float _corpseSettleTimeout = 5f;

    private NavMeshAgent _agent;
    private SuspectCharacter _suspect;
    private MutantEnemy _selfMutantEnemy;

    private Vector3 _postPosition;
    private Quaternion _postRotation;

    private State _state = State.Idle;
    private MutantEnemy _currentTarget;
    private Coroutine _combatRoutine;
    private float _scanTimer;
    private bool _isWalkingAnim;

    private void Awake()
    {
        // The source VFX prefab (shared with the Pistol) has stopAction = Destroy, which would
        // destroy the muzzle flash GameObject after its first shot. Override it to None so the
        // same particle system can be replayed on every shot, exactly like Pistol.Awake does.
        if (_shootVFX != null)
        {
            ParticleSystem.MainModule main = _shootVFX.main;
            main.stopAction = ParticleSystemStopAction.None;

            // The Animator evaluates before the final hand IK. Keep the short muzzle
            // burst on the barrel through that correction, including on observers.
            foreach (var burst in _shootVFX.GetComponentsInChildren<ParticleSystem>(true))
            {
                var settings = burst.main;
                settings.simulationSpace = ParticleSystemSimulationSpace.Local;
            }
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        BindWorkPose();
        _isDisposed.OnValueChanged += OnIsDisposedChanged;
        _isRagdollCorpse.OnValueChanged += OnIsRagdollCorpseChanged;

        if (!IsServer)
        {
            // Client LateUpdate animates the replicated work pose. Update remains server-only.

            // Apply the current disposal state immediately for a late-joining client — a
            // standalone guard already disposed of before this client connected must load in
            // hidden, not reappear until the next time _isDisposed happens to change.
            if (_isDisposed.Value)
            {
                gameObject.SetActive(false);
                return;
            }

            // Late joiner: a guard that died before this client connected must load as a
            // lying, targetable ragdoll rather than standing.
            if (_isRagdollCorpse.Value)
                ApplyCorpseRagdollLocal();

            return;
        }

        _agent = GetComponent<NavMeshAgent>();
        _suspect = GetComponent<SuspectCharacter>();
        _selfMutantEnemy = GetComponent<MutantEnemy>();

        _health = _maxHealth;

        if (_spawnedByPurchasePoint == null)
        {
            _postPosition = transform.position;
            _postRotation = transform.rotation;
        }

        _agent.speed = _moveSpeed;
        _agent.angularSpeed = _angularSpeed;
        _agent.stoppingDistance = _engageDistance;
        _agent.updateRotation = false;
        _agent.enabled = true;
        if (_spawnedByPurchasePoint != null) ConfigureWorkRoute();
        if (_deploying) BeginReturning();
    }

    public override void OnNetworkDespawn()
    {
        _workPose.OnValueChanged -= ApplyWorkPose;
        _isDisposed.OnValueChanged -= OnIsDisposedChanged;
        _isRagdollCorpse.OnValueChanged -= OnIsRagdollCorpseChanged;
        StopCombatRoutine();
        if (IsServer) StopDuty();
        base.OnNetworkDespawn();
    }

    /// <summary>Hides the corpse on every client (server included) the instant it becomes disposed.</summary>
    private void OnIsDisposedChanged(bool previousValue, bool newValue)
    {
        if (newValue)
            gameObject.SetActive(false);
    }

    /// <summary>Ragdolls the local copy on every peer (server included) when the guard dies.</summary>
    private void OnIsRagdollCorpseChanged(bool previousValue, bool newValue)
    {
        if (newValue && !previousValue)
            ApplyCorpseRagdollLocal();
    }

    private void ApplyCorpseRagdollLocal()
    {
        SuspectCharacter suspect = _suspect != null ? _suspect : GetComponent<SuspectCharacter>();
        if (suspect != null)
            suspect.ApplyCorpseRagdoll();
    }

    /// <summary>
    /// Links this guard to the GuardPurchasePoint that spawned it. Called by the point on the
    /// server, before the NetworkObject spawns.
    /// </summary>
    public void AssignPurchasePoint(GuardPurchasePoint purchasePoint, Vector3 post,
        Quaternion facing, Vector3? approach, bool deploying, GateStartShiftController passage, Vector3 exit)
    {
        _spawnedByPurchasePoint = purchasePoint;
        _postPosition = post;
        _postRotation = facing;
        _approach = approach;
        _deploying = deploying;
        _passage = passage;
        _gateExit = exit;
    }

    /// <summary>True while this soldier can still be targeted/damaged by mutants.</summary>
    public bool IsAlive => _suspect != null && !_suspect.IsDead;

    /// <summary>
    /// Damages this soldier exactly like a mutant's attack on the player. Server-only.
    /// Kills the soldier (reusing <see cref="SuspectCharacter.KillAsGuard"/> for death visuals)
    /// once health reaches zero, then turns the corpse into collectible trash.
    /// </summary>
    public void TakeDamage(float amount, Vector3 hitPoint)
    {
        if (!IsServer || !IsAlive)
            return;

        _health -= Equipped(GuardPurchasePoint.Gear.Armor) ? amount * 0.65f : amount;

        if (_health <= 0f)
            Die();
    }

    /// <summary>
    /// Plays death visuals and turns the corpse into a collectible <see cref="JunkItem"/> (just
    /// like a player-killed suspect or a dead mutant) instead of despawning automatically. The
    /// body stays put independently of any replacement guard until a player
    /// actually picks it up with a TrashBag; see <see cref="HandleCorpseCollected"/>.
    /// </summary>
    private void Die()
    {
        StopDuty();
        StopCombatRoutine();

        FinishGatePassage();
        if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
        {
            _agent.isStopped = true;
            _agent.enabled = false;
        }

        _suspect.KillAsGuard();

        // Ragdoll on every peer (replicated so late joiners see the body lying down too). This
        // enables the bone colliders, each of which routes the interact ray to the corpse.
        _isRagdollCorpse.Value = true;

        _suspect.EnableJunkPickup();

        // Persist the now-empty slot immediately so a reload can't resurrect this guard,
        // even if the corpse is never bagged before the next day-start checkpoint.
        if (_spawnedByPurchasePoint != null)
            _spawnedByPurchasePoint.NotifyGuardDied(this);

        JunkItem junkItem = _suspect.JunkItem;
        if (junkItem != null)
        {
            junkItem.OnCollected = HandleCorpseCollected;
            StartCoroutine(RegisterCorpseAsGoreAfterSettle(junkItem));
        }
        else
            Debug.LogWarning("[SoldierMutantResponder] No JunkItem on this guard's SuspectCharacter " +
                "— corpse will not be collectible as trash.", this);
    }

    /// <summary>
    /// Server-only. Waits for the ragdoll to come to rest (or <see cref="_corpseSettleTimeout"/>),
    /// then hands the corpse to <see cref="TakeOutTrashTask.RegisterExternalJunkItem"/> — the same
    /// path mutant corpses use. That call owns the <see cref="CheckpointCleanupArea"/> test: inside
    /// the region the body is counted gore (and starts the cleanup task if none is running),
    /// outside it stays baggable but uncounted.
    /// </summary>
    private IEnumerator RegisterCorpseAsGoreAfterSettle(JunkItem junkItem)
    {
        // Let the bodies turn dynamic and start falling before testing for rest.
        yield return new WaitForFixedUpdate();
        yield return new WaitForFixedUpdate();

        RagdollController ragdoll = GetComponent<RagdollController>();
        float elapsed = 0f;
        while (elapsed < _corpseSettleTimeout && ragdoll != null && !IsRagdollAtRest(ragdoll))
        {
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (!IsSpawned || _isDisposed.Value || junkItem == null || !junkItem.CanBeCollected)
            yield break;

        TakeOutTrashTask.Instance?.RegisterExternalJunkItem(NetworkObject);
    }

    private static bool IsRagdollAtRest(RagdollController ragdoll)
    {
        var bodies = ragdoll.RagdollRigidbodies;
        if (bodies == null || bodies.Count == 0)
            return true;

        const float restSpeedSqr = 0.05f * 0.05f;
        foreach (Rigidbody rb in bodies)
        {
            if (rb == null || rb.isKinematic || rb.IsSleeping()) continue;
            if (rb.linearVelocity.sqrMagnitude > restSpeedSqr) return false;
        }
        return true;
    }

    /// <summary>
    /// Fired once this guard's corpse has actually been thrown away in a TrashBag (or burned).
    /// A purchased guard releases the post on death, so collection only removes this corpse.
    /// Otherwise (a standalone default guard) <see cref="_isDisposed"/> is flipped, which hides this guard's GameObject
    /// on every client via <see cref="OnIsDisposedChanged"/> — including clients that join after
    /// this fires, since the current value is re-applied on <see cref="OnNetworkSpawn"/>. Its
    /// optional <see cref="_associatedPurchasePoint"/> is also unlocked so it can be bought as a
    /// replacement — even if no day script has ever unlocked it before (e.g. a Day 1 default guard).
    /// </summary>
    private void HandleCorpseCollected()
    {
        if (_spawnedByPurchasePoint != null)
        {
            if (IsSpawned) NetworkObject.Despawn();
            return;
        }

        _isDisposed.Value = true;

        if (_associatedPurchasePoint != null)
            _associatedPurchasePoint.SetUnlocked(true);
    }

    private void Update()
    {
        if (!IsServer || _agent == null || !_agent.isActiveAndEnabled || !_agent.isOnNavMesh)
            return;

        if (_suspect != null && _suspect.IsDead)
        {
            if (_state != State.Idle)
            {
                StopCombatRoutine();
                _agent.isStopped = true;
                _state = State.Idle;
            }
            return;
        }

        _scanTimer -= Time.deltaTime;
        if (_scanTimer <= 0f)
        {
            _scanTimer = _scanInterval;
            ScanForTarget();
        }

        if (_spawnedByPurchasePoint != null && !_deploying)
            UpdateDuty();

        switch (_state)
        {
            case State.Pursuing:
                HandlePursuing();
                break;
            case State.Engaging:
                HandleEngaging();
                break;
            case State.Returning:
                HandleReturning();
                break;
        }

        if (_agent.enabled) UpdateWalkingAnim();
    }

    /// <summary>Finds the nearest active, living hostile mutant within range and drives state transitions.</summary>
    private void ScanForTarget()
    {
        MutantEnemy best = null;
        float bestSqr = _detectionRadius * _detectionRadius;
        Vector3 origin = transform.position;

        IReadOnlyList<MutantEnemy> mutants = MutantEnemy.ActiveInstances;
        for (int i = 0; i < mutants.Count; i++)
        {
            MutantEnemy m = mutants[i];
            if (m == null || m == _selfMutantEnemy || m.IsDead || !m.IsActive)
                continue;

            // Cheap range reject before the component lookup below.
            float sqr = (m.transform.position - origin).sqrMagnitude;
            if (sqr > bestSqr)
                continue;

            // Mutants currently standing at the booth window are mid-interrogation (a scripted,
            // contained encounter) — ignore them so soldiers don't rush the booth and interrupt it.
            SuspectCharacter mutantSuspect = m.GetComponent<SuspectCharacter>();
            if (mutantSuspect != null && mutantSuspect.IsAtBooth)
                continue;

            bestSqr = sqr;
            best = m;
        }

        _currentTarget = best;
        if (_state == State.Engaging && best != null)
            _aimTarget.Value = best.NetworkObjectId;

        if (_currentTarget == null)
        {
            if (_state == State.Pursuing || _state == State.Engaging)
            {
                StopCombatRoutine();
                BeginReturning();
            }
        }
        else if (_state == State.Idle || _state == State.Returning || _state == State.Working)
        {
            if (_state == State.Working) ReleaseWork();
            _agent.stoppingDistance = _engageDistance;
            _agent.isStopped = false;
            _state = State.Pursuing;
        }
    }

    private void HandlePursuing()
    {
        if (_currentTarget == null)
        {
            BeginReturning();
            return;
        }

        _agent.SetDestination(_currentTarget.transform.position);
        FaceDirection(_currentTarget.transform.position);

        float dist = Vector3.Distance(transform.position, _currentTarget.transform.position);
        if (dist <= _engageDistance + 1f)
        {
            _agent.isStopped = true;
            _state = State.Engaging;
            if (_combatRoutine == null)
                _combatRoutine = StartCoroutine(EngageRoutine());
        }
    }

    private void HandleEngaging()
    {
        if (_currentTarget == null || _currentTarget.IsDead)
        {
            StopCombatRoutine();
            BeginReturning();
            return;
        }

        FaceDirection(_currentTarget.transform.position);

        float dist = Vector3.Distance(transform.position, _currentTarget.transform.position);
        if (dist > _engageDistance + _reengageBuffer)
        {
            StopCombatRoutine();
            _agent.isStopped = false;
            _state = State.Pursuing;
        }
    }

    /// <summary>Sends the agent back toward its original post position/rotation and enters State.Returning.</summary>
    private void BeginReturning()
    {
        _currentTarget = null;
        _agent.stoppingDistance = 0.15f;
        _agent.isStopped = false;
        _agent.SetDestination(ReturnPoint);
        _retryAt = Time.time + 1f;
        _state = State.Returning;
    }

    private void HandleReturning()
    {
        if (_currentTarget != null)
        {
            _agent.stoppingDistance = _engageDistance;
            _agent.isStopped = false;
            _state = State.Pursuing;
            return;
        }

        if (_agent.pathPending) return;
        Vector3 destination = ReturnPoint;
        if ((_deploying || _crossings.Count > 0) && (destination - transform.position).sqrMagnitude > 0.36f)
        {
            if (_agent.velocity.sqrMagnitude > 0.01f)
                FaceDirection(transform.position + _agent.velocity);
            if ((!_agent.hasPath || _agent.pathStatus != NavMeshPathStatus.PathComplete)
                && Time.time >= _retryAt)
                BeginReturning();
            return;
        }

        if (_agent.remainingDistance <= _agent.stoppingDistance + 0.2f &&
            _agent.velocity.sqrMagnitude < 0.02f)
        {
            if (_region > 0)
            {
                StartWorkCrossing();
                return;
            }
            if (_approach.HasValue)
            {
                _approach = null;
                if (_passage != null) StartCoroutine(CrossShiftGate());
                else BeginReturning();
                return;
            }
            transform.rotation = Quaternion.RotateTowards(transform.rotation, _postRotation, _turnSpeed * Time.deltaTime);
            if (Quaternion.Angle(transform.rotation, _postRotation) < 1f)
            {
                transform.rotation = _postRotation;
                _state = State.Idle;
                if (_deploying)
                {
                    _deploying = false;
                    _spawnedByPurchasePoint.NotifyGuardArrived(this);
                }
            }
        }
    }

    private IEnumerator CrossShiftGate(int regionStep = 0)
    {
        // Walk the short unbaked doorway without adding a public path through the locked gate.
        _agent.enabled = false;
        if (_passage != null)
        {
            _closeAfterCrossing = !_passage.IsOpen;
            if (_closeAfterCrossing) _passage.OpenGate();
            yield return new WaitForSeconds(0.65f);
        }
        if (!IsAlive) yield break;

        _isWalkingAnim = true;
        if (_suspect.animator != null) _suspect.animator.SetBool("Walking", true);
        while (IsAlive && Vector3.Distance(transform.position, _gateExit) > 0.01f)
        {
            FaceDirection(_gateExit);
            transform.position = Vector3.MoveTowards(transform.position, _gateExit, _moveSpeed * Time.deltaTime);
            yield return null;
        }
        if (!IsAlive) yield break;
        FinishGatePassage();
        _agent.enabled = true;
        if (regionStep != 0)
        {
            _region += regionStep;
            _approach = _region == 0 ? _homeVia : null;
            if (_state == State.Working && Available(_work))
            {
                StartWorkWalk();
                yield break;
            }
            ReleaseWork();
        }
        BeginReturning();
    }

    private void FinishGatePassage()
    {
        if (_closeAfterCrossing && _passage != null && _passage.IsSpawned && _passage.IsOpen)
            _passage.CloseGate();
        _closeAfterCrossing = false;
        _passage = null;
    }

    /// <summary>Rotates smoothly toward <paramref name="worldPoint"/> on the horizontal plane.</summary>
    private void FaceDirection(Vector3 worldPoint)
    {
        Vector3 dir = worldPoint - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f)
            return;

        Quaternion look = Quaternion.LookRotation(dir);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, look, _turnSpeed * Time.deltaTime);
    }

    /// <summary>
    /// Keeps the rifle shouldered through recoil, then pauses for
    /// <see cref="_pauseBetweenShots"/> before repeating — until the target dies, flees out of
    /// range, or disappears.
    /// </summary>
    private IEnumerator EngageRoutine()
    {
        Animator animator = _suspect.animator;
        _aimTarget.Value = _currentTarget.NetworkObjectId;
        if (animator != null)
            animator.SetBool("Aiming Rifle", true);

        while (_state == State.Engaging && _currentTarget != null && !_currentTarget.IsDead)
        {
            yield return new WaitForSeconds(_aimDelay);
            // A scan may switch to a different mutant behind us during the windup.
            while (_currentTarget != null && !_currentTarget.IsDead && !FacingTarget())
                yield return null;

            if (_state != State.Engaging || _currentTarget == null || _currentTarget.IsDead)
                break;

            if (animator != null)
                animator.SetBool("FiringRifle", true);

            FireAtCurrentTarget();

            yield return new WaitForSeconds(_fireAnimDuration);

            if (animator != null)
                animator.SetBool("FiringRifle", false);

            yield return new WaitForSeconds(_pauseBetweenShots);
        }

        if (animator != null)
        {
            animator.SetBool("FiringRifle", false);
            animator.SetBool("Aiming Rifle", false);
        }

        _combatRoutine = null;
    }

    private bool FacingTarget()
    {
        Vector3 offset = Vector3.ProjectOnPlane(_currentTarget.transform.position - transform.position, transform.up);
        return Vector3.Angle(transform.forward, offset) < 15f;
    }

    private static Vector3 AimPoint(Transform target) => target.position + Vector3.up;

    /// <summary>Hitscan shot toward the current target, damaging it exactly like a player's pistol shot, plus muzzle VFX/SFX.</summary>
    private void FireAtCurrentTarget()
    {
        if (_currentTarget == null)
            return;

        Vector3 origin = transform.position + Vector3.up * 1.5f;
        Vector3 aimPoint = AimPoint(_currentTarget.transform);
        Vector3 direction = (aimPoint - origin).normalized;

        if (Physics.Raycast(origin, direction, out RaycastHit hit, _detectionRadius + 5f))
        {
            MutantEnemy hitEnemy = hit.collider.GetComponentInParent<MutantEnemy>();
            if (hitEnemy == _currentTarget)
            {
                float damage = Equipped(GuardPurchasePoint.Gear.Rifle) ? _damagePerShot * 2f : _damagePerShot;
                hitEnemy.TakeDamage(damage, hit.point, knockbackDirection: direction);
            }
        }

        PlayShootFx();
        PlayShootFxClientRpc();
    }

    /// <summary>Plays the muzzle particle and gunshot sound locally.</summary>
    internal void FitSentryRifle(Animator wearer, out ParticleSystem flash, out AudioClip shot)
    {
        flash = null;
        shot = _shootSound;
        var hand = wearer.GetBoneTransform(HumanBodyBones.RightHand);
        var rifle = _shootVFX ? _shootVFX.transform : null;
        while (rifle && rifle.name != "VAL") rifle = rifle.parent;
        if (!hand || !rifle) return;
        var copy = Instantiate(rifle, hand, false);
        copy.gameObject.SetActive(true);
        // The cultist and soldier rigs bake different scales into the wrist bones.
        copy.localScale *= rifle.lossyScale.x / copy.lossyScale.x;
        Vector3 grip = hand.position + hand.rotation * new Vector3(0, .115f, .041f);
        copy.position += grip - copy.TransformPoint(1.74f, .59f, 0);
        flash = copy.GetComponentInChildren<ParticleSystem>(true);
        if (flash) flash.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    private void PlayShootFx()
    {
        if (_shootVFX != null)
        {
            _shootVFX.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            _shootVFX.Play();
        }

        if (_shootSound != null && _shootAudioSource != null)
        {
            _shootAudioSource.PlayOneShot(_shootSound, _shootSoundVolume);
        }
    }

    /// <summary>Replicates the muzzle VFX/SFX to every client (the server already played it locally above).</summary>
    [ClientRpc]
    private void PlayShootFxClientRpc()
    {
        if (IsServer) return;
        PlayShootFx();
    }

    private void StopCombatRoutine()
    {
        if (IsServer && IsSpawned && !NetworkManager.ShutdownInProgress)
            _aimTarget.Value = NoTarget;
        if (_combatRoutine != null)
        {
            StopCoroutine(_combatRoutine);
            _combatRoutine = null;
        }

        if (_suspect != null && _suspect.animator != null)
        {
            _suspect.animator.SetBool("FiringRifle", false);
            _suspect.animator.SetBool("Aiming Rifle", false);
        }
    }

    private void UpdateWalkingAnim()
    {
        bool moving = !_agent.isStopped && _agent.velocity.sqrMagnitude > 0.05f;
        if (moving == _isWalkingAnim)
            return;

        _isWalkingAnim = moving;
        if (_suspect != null && _suspect.animator != null)
            _suspect.animator.SetBool("Walking", moving);
    }
}
