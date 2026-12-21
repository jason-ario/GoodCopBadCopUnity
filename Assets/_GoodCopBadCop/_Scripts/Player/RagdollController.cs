using FIMSpace.FProceduralAnimation;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Rendering;

public class RagdollController : MonoBehaviour
{
    [SerializeField] private Animator animator;
    [SerializeField] private Rigidbody[] ragdollRigidbodies;
    [SerializeField] private Collider[] ragdollColliders;
    [SerializeField] private Vector3 forceToApplyOnActivate;
    [SerializeField] private bool activateOnAwake = false;

    [Header("Activation Stability")]
    [Tooltip("Max speed (m/s) PhysX may use to push a ragdoll body out of geometry it overlaps when the ragdoll " +
             "activates. Unity's default (10) violently launches limbs posed inside walls/desks (e.g. a mutant killed " +
             "inside the booth) and can tunnel them through thin walls. Low values resolve overlaps gently.")]
    [SerializeField, Min(0.01f)] private float maxDepenetrationVelocity = 1f;
    [Tooltip("Switch ragdoll bodies to ContinuousSpeculative collision detection on activation so fast-moving limbs " +
             "can't tunnel through thin walls.")]
    [SerializeField] private bool continuousCollisionOnActivate = true;

    [Header("Settle Freeze (Performance)")]
    [Tooltip("After the ragdoll activates and comes to rest, switch every bone Rigidbody to kinematic so the " +
             "corpse stops costing physics simulation. Colliders stay enabled so the body can still be hit/interacted with.")]
    [SerializeField] private bool freezeWhenSettled = true;
    [Tooltip("Minimum seconds of live ragdoll simulation before the body may be frozen.")]
    [SerializeField, Min(0f)] private float freezeDelay = 3f;
    [Tooltip("The body is considered settled once every bone moves slower than this (m/s).")]
    [SerializeField, Min(0f)] private float settleSpeedThreshold = 0.2f;
    [Tooltip("Seconds after Freeze Delay to wait for the body to settle; after this it is frozen regardless " +
             "(handles ragdolls that jitter forever and never sleep).")]
    [SerializeField, Min(0f)] private float maxSettleWait = 5f;

    [Header("Death Visuals")]
    [SerializeField] private Transform headTransform;
    [SerializeField] private GameObject bodyArmsMesh;
    [SerializeField] private GameObject firstPersonArms;

    [Header("Underwater Settings")]
    [Tooltip("Linear damping applied to all ragdoll Rigidbodies when inside an underwater zone.")]
    [SerializeField] private float underwaterLinearDamping = 4f;
    [Tooltip("Angular damping applied to all ragdoll Rigidbodies when inside an underwater zone.")]
    [SerializeField] private float underwaterAngularDamping = 4f;

    private LayerMask[] _originalLimbExclusions;
    private PlayerHealth _playerHealth;
    private CharacterController _characterController;
    private NetworkTransform _networkTransform;
    private NetworkAnimator _networkAnimator;
    private PlayerAnimationController _playerAnimationController;
    private NetworkObject _networkObject;

    private float[] _originalLinearDamping;
    private float[] _originalAngularDamping;
    private bool _isUnderwater;

    private CollisionDetectionMode[] _originalCollisionModes;
    private Coroutine _freezeRoutine;
    private bool _isFrozen;
    private bool _isNetworkProxy;

    private const int DefaultLayer = 0;
    private const float SettleCheckInterval = 0.25f;

    /// <summary>True once an active ragdoll has settled and its bodies were switched to kinematic.</summary>
    public bool IsFrozen => _isFrozen;

    /// <summary>True while ragdoll mode is on (last <see cref="SetRagdollActive"/> call was true).</summary>
    public bool IsRagdollActive { get; private set; }

    /// <summary>
    /// True on a client whose ragdoll pose is driven by the server (<see cref="RagdollPoseSync"/>):
    /// ragdoll mode still switches the Animator/colliders, but bodies stay kinematic so this peer
    /// never runs its own divergent simulation.
    /// </summary>
    public bool IsNetworkProxy => _isNetworkProxy;

    /// <summary>
    /// Enables/disables network-proxy mode (see <see cref="IsNetworkProxy"/>). Enabling it on an
    /// already-active ragdoll freezes it in place immediately. Cleared by SetRagdollActive(false).
    /// </summary>
    public void SetNetworkProxy(bool proxy)
    {
        _isNetworkProxy = proxy;
        if (proxy && IsRagdollActive)
            FreezeRagdoll();
    }

    /// <summary>Bone rigidbodies driven by this ragdoll (resolved in Awake when not assigned).</summary>
    public System.Collections.Generic.IReadOnlyList<Rigidbody> RagdollRigidbodies => ragdollRigidbodies;

    /// <summary>Bone colliders driven by this ragdoll (resolved in Awake when not assigned).</summary>
    public System.Collections.Generic.IReadOnlyList<Collider> RagdollColliders => ragdollColliders;

    private void Awake()
    {
        if (animator == null) animator = GetComponent<Animator>();
        if (ragdollRigidbodies == null || ragdollRigidbodies.Length == 0)
            ragdollRigidbodies = GetComponentsInChildren<Rigidbody>();
        if (ragdollColliders == null || ragdollColliders.Length == 0)
            ragdollColliders = GetComponentsInChildren<Collider>();

        _originalLimbExclusions = new LayerMask[ragdollColliders.Length];
        for (int i = 0; i < ragdollColliders.Length; i++)
            if (ragdollColliders[i] != null)
                _originalLimbExclusions[i] = ragdollColliders[i].excludeLayers;

        _characterController = GetComponent<CharacterController>();
        _networkTransform = GetComponent<NetworkTransform>();
        _networkAnimator = GetComponent<NetworkAnimator>();
        _playerAnimationController = GetComponent<PlayerAnimationController>();
        _networkObject = GetComponent<NetworkObject>();
        _playerHealth = GetComponent<PlayerHealth>();
        if (_playerHealth != null)
            _playerHealth.OnDeath += OnDeath;

        // Cache original damping values so they can be restored on zone exit
        _originalLinearDamping = new float[ragdollRigidbodies.Length];
        _originalAngularDamping = new float[ragdollRigidbodies.Length];
        _originalCollisionModes = new CollisionDetectionMode[ragdollRigidbodies.Length];
        for (int i = 0; i < ragdollRigidbodies.Length; i++)
        {
            if (ragdollRigidbodies[i] == null) continue;
            _originalLinearDamping[i] = ragdollRigidbodies[i].linearDamping;
            _originalAngularDamping[i] = ragdollRigidbodies[i].angularDamping;
            _originalCollisionModes[i] = ragdollRigidbodies[i].collisionDetectionMode;
        }

        SetRagdollActive(activateOnAwake);
    }

    private void OnEnable()
    {
        GoodCopBadCop.EnvironmentSystem.UnderwaterZone.OnPlayerBodyUnderwaterStateChanged += HandleUnderwaterStateChanged;
    }

    private void OnDisable()
    {
        GoodCopBadCop.EnvironmentSystem.UnderwaterZone.OnPlayerBodyUnderwaterStateChanged -= HandleUnderwaterStateChanged;

        // Coroutines die with the component; clear the handle so a later activation restarts it.
        _freezeRoutine = null;
    }

    private void OnDestroy()
    {
        if (_playerHealth != null)
            _playerHealth.OnDeath -= OnDeath;
    }

    private void HandleUnderwaterStateChanged(bool isUnderwater)
    {
        // Only apply to the local player's ragdoll
        if (_networkObject != null && !_networkObject.IsOwner)
            return;

        _isUnderwater = isUnderwater;
        ApplyUnderwaterPhysics(isUnderwater);
    }

    private void ApplyUnderwaterPhysics(bool underwater)
    {
        for (int i = 0; i < ragdollRigidbodies.Length; i++)
        {
            if (ragdollRigidbodies[i] == null) continue;
            ragdollRigidbodies[i].linearDamping  = underwater ? underwaterLinearDamping  : _originalLinearDamping[i];
            ragdollRigidbodies[i].angularDamping = underwater ? underwaterAngularDamping : _originalAngularDamping[i];
        }
    }

    private void OnDeath()
    {
        ActivateRagdoll();

        if (headTransform != null)
            headTransform.localScale = Vector3.one;

        if (bodyArmsMesh != null)
        {
            bodyArmsMesh.layer = DefaultLayer;

            if (bodyArmsMesh.TryGetComponent<SkinnedMeshRenderer>(out var smr))
                smr.shadowCastingMode = ShadowCastingMode.On;
        }

        if (firstPersonArms != null)
            firstPersonArms.SetActive(false);

        DisableLegsAnimators();
    }

    /// <summary>
    /// Disables every <see cref="LegsAnimator"/> on this player (and its children) so
    /// procedural leg IK stops fighting the ragdoll once the player has died.
    /// </summary>
    private void DisableLegsAnimators()
    {
        foreach (LegsAnimator legsAnimator in GetComponentsInChildren<LegsAnimator>(true))
        {
            legsAnimator.enabled = false;
        }
    }

    [ContextMenu("Activate")]
    public void ActivateRagdoll()
    {
        if (_characterController != null)
            _characterController.enabled = false;

        // Stop NetworkTransform from overwriting the root position with
        // stale server updates, which would drag the ragdoll across the ground.
        if (_networkTransform != null)
            _networkTransform.enabled = false;

        // Stop NetworkAnimator from pushing stale animation state to proxy bones
        // while ragdoll physics is trying to take over.
        if (_networkAnimator != null)
            _networkAnimator.enabled = false;

        // Stop PlayerAnimationController from writing bone transforms in LateUpdate,
        // which would fight ragdoll physics every frame and cause violent shaking.
        // Uses an internal flag rather than this NetworkBehaviour's own 'enabled' flag —
        // see PlayerAnimationController.SetActiveForRagdoll for why.
        if (_playerAnimationController != null)
            _playerAnimationController.SetActiveForRagdoll(false);

        ApplyActivationStability();
        SetRagdollActive(true);

        // Zero inherited velocity from the CharacterController's positional delta,
        // then explicitly wake each rigidbody so gravity begins immediately on all clients.
        foreach (var rb in ragdollRigidbodies)
        {
            if (rb == null || rb.isKinematic) continue; // network proxy: bodies stay kinematic
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.WakeUp();
        }

        // If already inside an underwater zone, apply buoyancy damping immediately
        if (_isUnderwater)
            ApplyUnderwaterPhysics(true);
    }

    /// <summary>
    /// Caps depenetration speed and enables continuous collision on every ragdoll body, so limbs that
    /// start overlapping world geometry (e.g. a corpse posed against booth walls) are eased out instead
    /// of being launched through the wall.
    /// </summary>
    private void ApplyActivationStability()
    {
        for (int i = 0; i < ragdollRigidbodies.Length; i++)
        {
            var rb = ragdollRigidbodies[i];
            if (rb == null) continue;
            rb.maxDepenetrationVelocity = maxDepenetrationVelocity;
            rb.collisionDetectionMode = continuousCollisionOnActivate
                ? CollisionDetectionMode.ContinuousSpeculative
                : _originalCollisionModes[i];
        }
    }

    private void StartFreezeTimer()
    {
        StopFreezeTimer();
        _isFrozen = false;
        if (freezeWhenSettled && isActiveAndEnabled)
            _freezeRoutine = StartCoroutine(FreezeWhenSettledRoutine());
    }

    private void StopFreezeTimer()
    {
        if (_freezeRoutine != null)
        {
            StopCoroutine(_freezeRoutine);
            _freezeRoutine = null;
        }
    }

    /// <summary>
    /// Waits <see cref="freezeDelay"/>, then until every bone is slower than <see cref="settleSpeedThreshold"/>
    /// (or <see cref="maxSettleWait"/> elapses), then freezes the ragdoll in its current pose.
    /// </summary>
    private System.Collections.IEnumerator FreezeWhenSettledRoutine()
    {
        if (freezeDelay > 0f)
            yield return new WaitForSeconds(freezeDelay);

        var wait = new WaitForSeconds(SettleCheckInterval);
        float waited = 0f;
        while (waited < maxSettleWait && !IsSettled())
        {
            yield return wait;
            waited += SettleCheckInterval;
        }

        _freezeRoutine = null;
        FreezeRagdoll();
    }

    private bool IsSettled()
    {
        float sqrThreshold = settleSpeedThreshold * settleSpeedThreshold;
        foreach (var rb in ragdollRigidbodies)
        {
            if (rb == null || rb.isKinematic || rb.IsSleeping()) continue;
            if (rb.linearVelocity.sqrMagnitude > sqrThreshold) return false;
        }
        return true;
    }

    /// <summary>
    /// Locks the ragdoll in its current pose: every bone Rigidbody becomes kinematic (removed from
    /// the physics solver), joints stop solving, and colliders stay enabled as static-ish geometry so
    /// raycasts, interaction and corpse pickup still hit the body. Animator stays disabled, so the
    /// pose holds. Re-running <see cref="ActivateRagdoll"/> / <see cref="SetRagdollActive"/> unfreezes it.
    /// </summary>
    public void FreezeRagdoll()
    {
        StopFreezeTimer();
        foreach (var rb in ragdollRigidbodies)
        {
            if (rb == null || rb.isKinematic) continue;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            // Continuous/ContinuousDynamic aren't valid on kinematic bodies; Discrete is also cheapest.
            rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
            rb.isKinematic = true;
        }
        _isFrozen = true;
    }

    /// <summary>
    /// Makes every collider on <paramref name="other"/> ignore this ragdoll's colliders (e.g. death gore
    /// pieces spawned inside/around the body, which would otherwise shove the freshly activated ragdoll).
    /// Must be called while the ragdoll colliders are enabled; the ignore resets if either side deactivates.
    /// </summary>
    public void IgnoreCollisionsWith(GameObject other)
    {
        if (other == null || ragdollColliders == null) return;

        Collider[] otherColliders = other.GetComponentsInChildren<Collider>();
        foreach (var ragdollCol in ragdollColliders)
        {
            if (ragdollCol == null || !ragdollCol.enabled || !ragdollCol.gameObject.activeInHierarchy) continue;
            foreach (var otherCol in otherColliders)
            {
                if (otherCol == null || !otherCol.enabled) continue;
                Physics.IgnoreCollision(ragdollCol, otherCol, true);
            }
        }
    }

    /// <summary>Enables or disables ragdoll physics, toggling the animator and rigidbody/collider states.</summary>
    public void SetRagdollActive(bool active)
    {
        if (animator != null) animator.enabled = !active;

        IsRagdollActive = active;
        if (!active)
            _isNetworkProxy = false;

        // Symmetric counterpart to ActivateRagdoll()'s disable: this is the only place the
        // root CharacterController gets re-enabled after death. Without it, a corpse that is
        // later resurrected into a MutantEnemy (see CorpseResurrectionController.ResurrectClientRpc)
        // is left with no enabled collider anywhere on it — every ragdoll bone collider below is
        // switched off by the loop further down, and the root CharacterController was disabled by
        // ActivateRagdoll() and never re-enabled — so weapon raycasts/OverlapSpheres (which resolve
        // hits via GetComponentInParent<MutantEnemy>()) can never find a collider to hit it with.
        if (_characterController != null)
            _characterController.enabled = !active;

        // Leaving ragdoll mode or (re-)entering it always cancels a pending/finished settle freeze.
        StopFreezeTimer();
        _isFrozen = false;

        foreach (var rb in ragdollRigidbodies)
        {
            // Restore the authored detection mode before toggling kinematic (a frozen body is Discrete).
            if (!active && rb.collisionDetectionMode != CollisionDetectionMode.Discrete)
                rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
            rb.isKinematic = !active;
        }

        // A network proxy never simulates: hold the current pose (kinematic) and let
        // RagdollPoseSync drive the bones from the server.
        if (active && _isNetworkProxy)
            FreezeRagdoll();
        else if (active)
            StartFreezeTimer();

        int playerMask = LayerMask.GetMask("Player");
        for (int i = 0; i < ragdollColliders.Length; i++)
        {
            Collider col = ragdollColliders[i];
            if (col != null && col.gameObject != gameObject)
            {
                // Keep world contacts and interaction rays, even after the corpse freezes.
                // Restore the authored mask for living hitboxes on revival.
                col.excludeLayers = _originalLimbExclusions[i].value | (active ? playerMask : 0);
                col.enabled = active;

                // Real ragdoll physics needs solid (non-trigger) colliders to collide with the
                // world. SetLimbHitboxesActive() below flips these to triggers so weapon hit-scans
                // can register per-limb hits while the resurrected mutant walks under
                // Animator/CharacterController control; restore the solid flag here whenever we
                // (re-)enter true ragdoll physics (e.g. a permanent kill re-ragdolls the corpse).
                if (active)
                    col.isTrigger = false;
            }
        }
    }

    /// <summary>
    /// Enables/disables the ragdoll bone colliders as non-physical trigger hitboxes so weapon
    /// hit-scans (pistol/shotgun raycasts with QueryTriggerInteraction.Collide, melee's
    /// OverlapSphere) can register hits on individual limbs/body parts — head, arms, legs, etc. —
    /// instead of only the single root CharacterController capsule. Rigidbodies are left kinematic
    /// (as set by <see cref="SetRagdollActive"/>) so the colliders passively follow the animated
    /// bones without simulating physics or pushing anything. Intended for use once a corpse has
    /// resurrected into a MutantEnemy (see CorpseResurrectionController.Resurrect/ResurrectClientRpc),
    /// walking under CharacterController + Animator control rather than full ragdoll physics.
    /// Call SetLimbHitboxesActive(false) (or let SetRagdollActive(true) reset isTrigger) before
    /// re-entering true ragdoll physics.
    /// </summary>
    public void SetLimbHitboxesActive(bool active)
    {
        foreach (var col in ragdollColliders)
        {
            if (col == null || col.gameObject == gameObject)
                continue;

            col.enabled = active;
            col.isTrigger = active;
        }
    }

    /// <summary>Activates the ragdoll and applies the pre-configured force.</summary>
    public void ActivateRagdollWithForce()
    {
        ActivateRagdollWithForce(forceToApplyOnActivate);
    }

    /// <summary>Activates the ragdoll and applies a custom force to the root rigidbody.</summary>
    public void ActivateRagdollWithForce(Vector3 force, ForceMode mode = ForceMode.Impulse)
    {
        SetRagdollActive(true);

        if (ragdollRigidbodies.Length > 0 && !ragdollRigidbodies[0].isKinematic)
            ragdollRigidbodies[0].AddForce(force, mode);
    }
}
