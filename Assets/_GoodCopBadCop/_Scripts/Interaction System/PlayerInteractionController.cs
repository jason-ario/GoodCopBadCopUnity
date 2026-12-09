using System;
using System.Linq;
using GoodCopBadCop.Input;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public class PlayerInteractionController : NetworkBehaviour
{
    public Camera cam;
    public float interactDistance = 3f;

    [Tooltip("Extra reach added to interactDistance only when the interact ray has passed through the perimeter fence to reach collectible junk. The fence keeps the player ~0.6 m back and gore lies on the ground, so without this, gore more than ~2 m past the fence is out of reach even though it's right there.")]
    public float fencePassthroughExtraReach = 2f;

    /// <summary>True when the most recent interact-ray resolution reached junk through the fence.</summary>
    private bool _lastHitReachedThroughFence;

    /// <summary>Reach to compare against the hit returned by the most recent <see cref="TryGetBestInteractHit"/>.</summary>
    private float CurrentInteractReach =>
        _lastHitReachedThroughFence ? interactDistance + fencePassthroughExtraReach : interactDistance;

    [Tooltip("Max distance at which the player can drop a held object using right-click. Independent of interact distance.")]
    public float placementDistance = 5f;

    public LayerMask interactLayer;

    [Header("Combat Targeting")]
    [Tooltip("Max distance at which a held melee weapon can hurt an enemy under the reticle. Drives the reticle's enemy-in-range red color.")]
    public float weaponRange = 2.5f;

    [Tooltip("Max distance to detect a living enemy under the reticle at all (for the out-of-range translucent red hint). Independent of weaponRange.")]
    public float enemyDetectionDistance = 30f;

    [Tooltip("Layers that count as valid free-placement surfaces (floors, desks, world geometry, etc.)")]
    public LayerMask placementLayer;

    [Tooltip("When the placement raycast doesn't land exactly on a PlacementBoard's own collider (e.g. it hits the desk/mat right next to a thin board trigger), search within this radius of the hit point for a nearby PlacementBoard and snap to it instead. This makes tutorial hand-off points (like HandOffPoint) register even when the free-placement surface swallows the raycast.")]
    [SerializeField] private float placementBoardSnapRadius = 0.15f;

    public PlayerPickupController pickupController;
    public PlayerMovementController playerMovementController;
    public ReticleController reticle;
    public PlayerAnimationController playerAnimationController; 
    Interactable lastInteractable;
    private PlayerPickupController _playerPickupController;
    private ThrowController _throwController;
    [SerializeField] float objectPlacerLerpSpeed = 10f;

    /// <summary>
    /// Surface collider / normal the placement ghost was last aimed at. When the aim moves to a
    /// different collider or a differently-angled face, the ghost snaps instead of lerping — a
    /// straight-line lerp between two such surfaces cuts through the collider volume, so the
    /// ghost (and any drop released mid-lerp) would sit inside the collider.
    /// </summary>
    private Collider _lastPlacementSurface;
    private Vector3 _lastPlacementNormal;
    private const float PlacementSnapNormalAngle = 1f;

    /// <summary>
    /// Maximum surface slope angle (in degrees from vertical-up) that allows free placement.
    /// Surfaces steeper than this will show the ghost red and block the drop.
    /// Hanging placement boards are exempt from this check.
    /// </summary>
    private const float MaxPlacementSlopeAngle = 30f;
    private bool _placerBlocked;
    private bool _canInteract = true;
    public bool CanInteract => _canInteract && !_suspectCamActive;

    /// <summary>
    /// True when the Interact key would currently act on a world object: interaction is allowed
    /// and the reticle is on an in-range interactable that shows an Interact prompt. Used by
    /// <see cref="ScriptedDialogueRunner"/> so an unlocked (free-movement) sequence doesn't also
    /// treat that same press as a "advance line" input.
    /// </summary>
    public bool HasWorldInteractTarget =>
        CanInteract && lastInteractable != null && lastInteractable.IsInteractable &&
        (lastInteractable.ShowsInteractPrompt(this) || AppliesHeldItemOnInteract(lastInteractable));

    /// <summary>
    /// Verb LMB / RT would perform by applying the held item to the targeted interactable this frame
    /// (tool-style targets such as "Stamp", or E deposit/insert targets such as "Throw away", which
    /// LMB also accepts), or null when LMB would use the item in place. Read by <see cref="HeldItemUsePrompt"/>.
    /// </summary>
    public string TargetItemUseVerb { get; private set; }

    /// <summary>True when the held item can be applied to <paramref name="target"/> and that action is on the given key.</summary>
    private bool AppliesHeldItemOn(Interactable target, HeldItemTargetKey key)
    {
        PickableObject held = _playerPickupController != null ? _playerPickupController.HeldObject : null;
        return target != null && held != null && target.CanInteractWithItem(held)
            && target.GetItemTargetKey(this, held) == key;
    }

    private bool AppliesHeldItemOnInteract(Interactable target) => AppliesHeldItemOn(target, HeldItemTargetKey.Interact);

    private static string IncompatibleItemMessage => Loc.T("Not compatible");
    private const float IncompatibleItemCooldown = 1f;
    private float _nextIncompatibleItemMessageTime;

    /// <summary>True when the player holds an item that <paramref name="target"/> takes items but rejects this one.</summary>
    private bool IsHeldItemIncompatibleWith(Interactable target)
    {
        PickableObject held = _playerPickupController != null ? _playerPickupController.HeldObject : null;
        return target != null && held != null && target.AcceptsHeldItems && !target.CanInteractWithItem(held);
    }

    /// <summary>Local-only "Not compatible" error notification, rate-limited so repeated presses don't stack toasts.</summary>
    private void ShowIncompatibleItemMessage()
    {
        if (Time.unscaledTime < _nextIncompatibleItemMessageTime) return;
        _nextIncompatibleItemMessageTime = Time.unscaledTime + IncompatibleItemCooldown;
        UIController.Instance?.ShowErrorNotification(IncompatibleItemMessage);
    }

    // â”€â”€ Controller trigger helpers â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
    // RT  (rightTrigger)  = LMB — use the held item, incl. applying it to a target (never a target's own Interact)
    // LT  (leftTrigger)   = RMB â€” placement mode hold
    // RB  (rightShoulder) = MMB â€” throw charge / release
    // X / Square (buttonWest) = Interact key (E) â€” ALL world interaction; see IInteractable.cs
    // InputSystem's default press-point (0.5) converts the analog axes to the
    // wasPressedThisFrame / isPressed / wasReleasedThisFrame digital events we need.
    // Gamepad controls are the current (rebindable) bindings from RebindableInput; the defaults are listed above.
    private bool LmbDown => Input.GetMouseButtonDown(0) || RebindableInput.GetGamepadDown(GameAction.UseItem);
    private bool LmbHeld => Input.GetMouseButton(0)     || RebindableInput.GetGamepadHeld(GameAction.UseItem);
    private bool RmbHeld => RebindableInput.GetMouseButtonHeld(GameAction.PlaceObject) || RebindableInput.GetGamepadHeld(GameAction.PlaceObject);
    private bool RmbUp   => RebindableInput.GetMouseButtonUp(GameAction.PlaceObject)   || RebindableInput.GetGamepadUp(GameAction.PlaceObject);
    private bool MmbDown => RebindableInput.GetMouseButtonDown(GameAction.ThrowObject) || RebindableInput.GetGamepadDown(GameAction.ThrowObject) || DebugThrowKeyDown;
    private bool MmbUp   => RebindableInput.GetMouseButtonUp(GameAction.ThrowObject)   || RebindableInput.GetGamepadUp(GameAction.ThrowObject)   || DebugThrowKeyUp;

    [Header("Debug")]
    [Tooltip("Editor/development-build only: keyboard key that mirrors the Throw input (hold to aim, release to throw). Useful when no mouse is available. Set to None to disable.")]
    [SerializeField] private KeyCode debugThrowKey = KeyCode.Y;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private bool DebugThrowKeyDown => debugThrowKey != KeyCode.None && Input.GetKeyDown(debugThrowKey);
    private bool DebugThrowKeyUp   => debugThrowKey != KeyCode.None && Input.GetKeyUp(debugThrowKey);
#else
    private bool DebugThrowKeyDown => false;
    private bool DebugThrowKeyUp   => false;
#endif
    private bool InteractDown => RebindableInput.GetKeyDown(GameAction.Interact) || RebindableInput.GetGamepadDown(GameAction.Interact);
    private bool InteractHeld => RebindableInput.GetKeyHeld(GameAction.Interact) || RebindableInput.GetGamepadHeld(GameAction.Interact);

    [Header("Hold Interact")]
    [Tooltip("Seconds the Interact key must be held to trigger an object's secondary hold action (Interactable.InteractHold). Releasing earlier counts as a tap (Interactable.Interact).")]
    public float holdInteractDuration = 0.5f;

    /// <summary>Object whose hold action is being charged by the currently held Interact key (null when idle).</summary>
    private Interactable _holdTarget;
    private float _holdElapsed;
    public Interactable onlyAllowedInteractable;
    bool reticleActive = false;
    public bool ReticleActive => reticleActive;

    private bool _suspectCamActive = false;

    /// <summary>
    /// Suppresses all interaction and hides the reticle while the suspect camera is active.
    /// This lock is independent of the base gameplay interaction permission, so UI or gameplay
    /// state changes cannot re-enable item pickup while a dialogue cutscene is still active.
    /// Safe to call before the reticle reference is assigned â€” the guard in HandleReticle
    /// will enforce the hidden state as soon as the reference is populated.
    /// </summary>
    public void SetSuspectCamMode(bool active)
    {
        _suspectCamActive = active;
        if (reticle != null)
        {
            if (active)
                reticle.DisableReticle();
            else
                reticle.EnableReticle();
        }
    }
    
    private PlayerHealth _playerHealth;
    private Unity.Cinemachine.CinemachineBrain _brain;

    // After a (re)spawn the physical camera's CinemachineBrain can still be rendering — or blending
    // away from — a spectated teammate's vcam, so `cam` points along that teammate's view for a few
    // frames. Hover raycasts are suppressed until the brain has settled on this player's own view.
    private const int SpawnSettleMinFrames = 2;
    private const float SpawnSettleMaxSeconds = 3f;
    private bool _spawnViewSettling;
    private int _spawnSettleFrame;
    private float _spawnSettleStartTime;

    private void Awake()
    {
        playerAnimationController = GetComponent<PlayerAnimationController>();
        playerMovementController = GetComponent<PlayerMovementController>();
        _playerPickupController = GetComponent<PlayerPickupController>();
        _throwController = GetComponent<ThrowController>();
        _playerHealth = GetComponent<PlayerHealth>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (IsLocalPlayer)
        {
            _spawnViewSettling = true;
            _spawnSettleFrame = Time.frameCount;
            _spawnSettleStartTime = Time.unscaledTime;
        }
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        ClearHoverState();
    }

    /// <summary>Releases the current hover highlight / placement-slot preview and any pending hold.</summary>
    private void ClearHoverState()
    {
        CancelHoldInteract();
        TargetItemUseVerb = null;

        if (lastInteractable == null) return;

        lastInteractable.Highlight(false);
        PlaceObjectSlot slot = lastInteractable.GetComponent<PlaceObjectSlot>();
        if (slot != null) slot.HidePlacedVisual();
        lastInteractable = null;
    }

    /// <summary>
    /// True while `cam` is not looking through this player's own eyes: the local player is dead or
    /// spectating (the brain renders the watched teammate's vcam), or a fresh spawn's brain is still
    /// cutting/blending back from the spectated view. Hover raycasts in that state would highlight
    /// whatever the teammate is looking at.
    /// </summary>
    private bool IsViewNotOwn()
    {
        if (_playerHealth != null && _playerHealth.IsDead) return true;
        if (SpectateManager.Instance != null && SpectateManager.Instance.IsSpectating) return true;

        if (!_spawnViewSettling) return false;

        if (Time.frameCount - _spawnSettleFrame < SpawnSettleMinFrames) return true;

        if (_brain == null && cam != null) _brain = cam.GetComponent<Unity.Cinemachine.CinemachineBrain>();
        bool stillBlending = _brain != null && _brain.IsBlending;
        if (stillBlending && Time.unscaledTime - _spawnSettleStartTime < SpawnSettleMaxSeconds) return true;

        _spawnViewSettling = false;
        return false;
    }
    
    public void SetCanInteract(bool value, string interactText)
    {
        _canInteract = value;

        // The player object can spawn before the scene-owned reticle/HUD has initialized,
        // particularly when replacing a dead player over the network. Update() will acquire
        // the reticle and apply the current interaction state on its first valid frame.
        if (reticle == null)
            reticle = GameObject.FindFirstObjectByType<ReticleController>();

        if (reticle == null)
            return;

        if (!CanInteract)
        {
            if (lastInteractable != null)
            {
                lastInteractable.Highlight(false);
                reticle.SetInteractState(false, interactText);
            }
        }
        else
        {
            reticle.SetInteractState(true, interactText);
        }
    }

    void Update()
    {
        if (IsLocalPlayer == false)
        {
            // A revived player's old body is demoted to a corpse mid-hover; release its
            // highlight instead of freezing it on whatever it last targeted.
            if (lastInteractable != null) ClearHoverState();
            return;
        }

        if (IsViewNotOwn())
        {
            ClearHoverState();
            return;
        }

        if (reticle == null)
        {
            reticle = GameObject.FindFirstObjectByType<ReticleController>();
            if (reticle == null)
            {
                return;
            }
        }

        if (UIController.Instance == null || UIController.Instance.IsPaused)
        {
            CancelHoldInteract();
            return;
        }

        // The guidebook freezes the player and hides the held item, but world interaction and
        // placement used to stay live under the frozen crosshair — E / RMB would drop or place the
        // hidden item (e.g. leaving a folder floating at the hand pose). Block all of it while open.
        if (GuidebookController.IsLocalGuidebookOpen)
        {
            CancelHoldInteract();
            ClearHoverState();
            if (ObjectPlacer.Instance != null && ObjectPlacer.Instance.IsActive)
                ObjectPlacer.Instance.DeactivatePlacer();
            return;
        }

        HandleReticle();

        // TEMP [StampDiag]: "stamp after hotbar swap does nothing" repro.
        if (LmbDown && _playerPickupController.HeldObject is InkStampPickup diagStamp)
        {
            Debug.Log($"[StampDiag] LMB with '{diagStamp.name}': canInteract={_canInteract} suspectCam={_suspectCamActive} " +
                      $"postDialogueBlock={DialogueChoiceSystem.IsPostDialogueInputBlocked} cursorVisible={Cursor.visible} " +
                      $"active={diagStamp.gameObject.activeInHierarchy} isOwner={diagStamp.IsOwner} holder={diagStamp.HolderClientId} " +
                      $"onlyAllowed={(onlyAllowedInteractable != null ? onlyAllowedInteractable.name : "none")}", diagStamp);
        }
        
        if (CanInteract == false)
        {
            CancelHoldInteract();
            return;
        }

        // Brief lockout after a dialogue hands control back, so presses spammed through the
        // exit can't start a held-item use or interaction while the arms are being restored.
        if (DialogueChoiceSystem.IsPostDialogueInputBlocked)
        {
            CancelHoldInteract();
            return;
        }
        
        if (RmbUp)
        {
            // Place (RMB / LT release) onto a placement-slot target (IPickupSlot, e.g. the ink
            // stamp holder) puts the held item into it, same as E / LMB. Checked before the
            // _placerBlocked reset so an LMB-cancelled placement stays cancelled.
            if (!LmbHeld && !_placerBlocked)
                TryPlaceIntoTargetSlot();

            _placerBlocked = false;
        }


        // LMB / RT is ONLY for using the held item (including applying it to a target via
        // InteractWithItem — tool targets and E deposit/insert targets alike). Empty-handed it
        // does nothing — world interaction is the Interact key.
        // Exception: when the cursor is visible (e.g. notebook draw mode), LMB belongs to the
        // ClickDetector â€” skip TryItemUse so it doesn't double-fire and call OnStartUse again.
        if (LmbDown && _playerPickupController.HeldObject != null && !Cursor.visible)
        {
            TryItemUse();
        }

        // Interact key (E / West) â€” every world-object interaction, held item or not.
        if (InteractDown && _holdTarget == null)
        {
            TryWorldInteract();
        }

        UpdateHoldInteract();

        HandleThrowInput();
    }

    /// <summary>
    /// Advances a pending hold-to-interact (started in <see cref="TryWorldInteract"/> on an object
    /// with a <see cref="Interactable.GetHoldInteractVerb"/>). Released early → tap
    /// (<see cref="Interactable.Interact"/>). Held for <see cref="holdInteractDuration"/> →
    /// <see cref="Interactable.InteractHold"/>. Looking away, leaving range, or the hold action
    /// becoming unavailable cancels without firing either.
    /// </summary>
    private void UpdateHoldInteract()
    {
        if (_holdTarget == null) return;

        Interactable target = _holdTarget;

        // lastInteractable is the in-range, highlighted target resolved by HandleReticle this frame.
        bool stillTargeted = target != null && target == lastInteractable && target.IsInteractable;
        if (!stillTargeted)
        {
            CancelHoldInteract();
            return;
        }

        if (!InteractHeld)
        {
            CancelHoldInteract();
            target.Interact(this);
            ClearReticlePromptAfterInteract();
            return;
        }

        if (target.GetHoldInteractVerb(this) == null)
        {
            CancelHoldInteract();
            return;
        }

        _holdElapsed += Time.deltaTime;
        float duration = Mathf.Max(0.01f, holdInteractDuration);

        if (_holdElapsed >= duration)
        {
            CancelHoldInteract();
            target.InteractHold(this);
            ClearReticlePromptAfterInteract();
            return;
        }

        if (reticle != null)
            reticle.SetHoldProgress(_holdElapsed / duration);
    }

    private void CancelHoldInteract()
    {
        _holdTarget = null;
        _holdElapsed = 0f;
        if (reticle != null)
            reticle.SetHoldProgress(0f);
    }

    private void ClearReticlePromptAfterInteract()
    {
        if (reticle == null) return;
        reticle.SetInteractState(false);
        reticle.SetTooFarState(false);
    }
    
    /// <summary>
    /// Routes F key input to <see cref="ThrowController"/>. Automatically cancels
    /// any in-progress charge when the player is no longer holding an item
    /// (e.g. item was snatched by another player or dropped via other means).
    /// </summary>
    private void HandleThrowInput()
    {
        if (_throwController == null) return;

        if (!_playerPickupController.IsHoldingObject)
        {
            if (_throwController.IsCharging) _throwController.CancelCharge();
            return;
        }

        // Blocked while pickup/place input is locked (e.g. exam notebook inspection mode,
        // dialogue, cutscene) so the held item can't be thrown out of the player's hand
        // while they're focused on an inspection UI.
        if (!_playerPickupController.CanPickUpAndPlace)
        {
            if (_throwController.IsCharging) _throwController.CancelCharge();
            return;
        }

        if (MmbDown)
            _throwController.StartCharge();

        if (_throwController.IsCharging)
            _throwController.UpdateCharge(Time.deltaTime);

        if (MmbUp)
            _throwController.ReleaseThrow();
    }

    private void ShowEnemyReticle(bool inRange)
    {
        if (lastInteractable != null)
        {
            lastInteractable.Highlight(false);
            lastInteractable = null;
        }

        reticle.SetEnemyState(true, inRange);
    }

    /// <summary>
    /// Mirrors the gun hitscan rules in <see cref="Pistol"/>/<see cref="Shotgun"/>: active mutants
    /// are hit even through their trigger limb hitboxes, other triggers and perimeter fences are
    /// transparent, and any other solid collider blocks the shot. Returns the distance to the
    /// first living, active mutant along the ray, if nothing solid is in front of it.
    /// </summary>
    private static bool TryGetGunEnemyHit(Ray ray, float maxDistance, out float distance)
    {
        distance = 0f;
        RaycastHit[] hits = Physics.RaycastAll(ray, maxDistance, Physics.AllLayers, QueryTriggerInteraction.Collide);
        if (hits.Length == 0) return false;

        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (RaycastHit hit in hits)
        {
            MutantEnemy enemy = hit.collider.GetComponentInParent<MutantEnemy>();
            if (enemy != null && enemy.CanBeDamagedByPlayers)
            {
                if (enemy.IsDead) return false;
                distance = hit.distance;
                return true;
            }

            if (hit.collider.isTrigger) continue;
            if (CombatHitUtility.IsBulletPassthrough(hit.collider)) continue;

            return false;
        }

        return false;
    }

    void HandleReticle()
    {
        TargetItemUseVerb = null;

        if (_suspectCamActive)
        {
            // Reticle ref may be null on first entry (early game) â€” hide it as soon as it's available.
            reticle?.DisableReticle();

            // Clear any highlight that was active before the view was entered.
            if (lastInteractable != null)
            {
                lastInteractable.Highlight(false);
                lastInteractable = null;
            }

            return;
        }

        if (_playerPickupController.CanPickUpAndPlace == false && CanInteract == false)
        {
            return;
        }
        
        if (reticle == null)
        {
            reticle = GameObject.FindFirstObjectByType<ReticleController>();
        }
        
        Ray ray = new Ray(cam.transform.position, cam.transform.forward);

        // Weapon-targeting: only takes over the reticle when a living enemy is under the
        // crosshair AND the player is holding a weapon capable of hurting it (melee, pistol, or
        // shotgun). Aiming at an enemy while empty-handed (or holding a non-weapon item) falls
        // through to the normal interactable logic below, which shows the plain "nothing
        // interactable" state.
        PickableObject held = _playerPickupController.HeldObject;
        bool holdingMelee = held != null && held.GetComponent<MeleeWeaponDurability>() != null;
        float gunRange = held is Pistol pistol ? pistol.BulletRange
                       : held is Shotgun shotgun ? shotgun.BulletRange
                       : 0f;
        bool holdingGun = gunRange > 0f;

        if (holdingMelee
            && RaycastTransparentBlocker.Raycast(ray, out RaycastHit enemyHit, enemyDetectionDistance, ~0, QueryTriggerInteraction.Ignore))
        {
            MutantEnemy enemy = enemyHit.collider.GetComponentInParent<MutantEnemy>();
            if (enemy != null && !enemy.IsDead)
            {
                ShowEnemyReticle(enemyHit.distance <= weaponRange);
                return;
            }
        }
        else if (holdingGun
            && TryGetGunEnemyHit(ray, Mathf.Max(enemyDetectionDistance, gunRange), out float gunHitDistance))
        {
            ShowEnemyReticle(gunHitDistance <= gunRange);
            return;
        }

        reticle.SetEnemyState(false);

        // Increase distance significantly to detect "Too Far" objects
        bool hasInteractHit = TryGetBestInteractHit(ray, out RaycastHit hit);
        Interactable hitInteractable = hasInteractHit ? ResolveTargetInteractable(hit.collider) : null;

        // Don't switch the hover highlight off and back on for the same target every frame: each
        // off->on restarts HighlightEffect's fade and forces UpdateMaterialProperties over every
        // renderer it covers (a dead player's corpse covered hundreds), tanking FPS while aimed at.
        // Mirrors the conditions under which the branch below re-highlights the target.
        bool keepHover = lastInteractable != null
                         && hitInteractable == lastInteractable
                         && hitInteractable != _playerPickupController.HeldObject
                         && !IsControlledByOtherPlayer(hitInteractable)
                         && (onlyAllowedInteractable == null || hitInteractable == onlyAllowedInteractable)
                         && hitInteractable.IsInteractable
                         && hit.distance <= CurrentInteractReach;

        if (lastInteractable != null)
        {
            if (!keepHover) lastInteractable.Highlight(false);
            if (lastInteractable.TryGetComponent(out PlaceObjectSlot lastSlot)) lastSlot.HidePlacedVisual();
        }

        if (hasInteractHit)
        {
            Interactable interactable = hitInteractable;

            // The local player's held object keeps its colliders active during the server
            // round-trip after pickup. Treat it as non-interactable immediately so the
            // tooltip doesn't re-appear on the very next frame after picking something up.
            if (interactable != null && interactable == _playerPickupController.HeldObject)
            {
                interactable = null;
                lastInteractable = null;
            }

            if (IsControlledByOtherPlayer(interactable))
                return;

            if (onlyAllowedInteractable != null && interactable != onlyAllowedInteractable)
            {
                return;
            }
            
            bool inRange = hit.distance <= CurrentInteractReach;
            // Search children too â€” a PlacementSlot used purely for ghosting/snap-pose is often
            // authored on a dedicated child Transform (e.g. a mail cubby's snap point) separate
            // from the GameObject that carries the trigger collider the raycast actually hits.
            PlacementBoard placementBoard = hit.collider.GetComponentInChildren<PlacementBoard>();
            if (placementBoard == null)
                placementBoard = FindNearbyPlacementBoard(hit.point);

            if (interactable != null && interactable.IsInteractable)
            {
                // Aiming at a genuine Interactable (e.g. a locker door leaf) always wins over any
                // stale placement ghost left active from aiming at a nearby PlacementSlot/board
                // moments earlier (see FindNearbyPlacementBoard) â€” every other branch below
                // explicitly deactivates the placer when its conditions aren't met, but this one
                // used to fall straight into its own logic and `return` without ever touching the
                // placer. That left ObjectPlacer.Instance.IsActive/IsInRange true from the last
                // frame the player aimed at the slot, so TryPlaceHeldObjectAtGhost() (checked
                // first on the Interact key) would commit-drop the held package instead of
                // forwarding the press to the interactable â€” e.g. a locker door would silently
                // never open while holding a package.
                if (ObjectPlacer.Instance.IsActive)
                    ObjectPlacer.Instance.DeactivatePlacer();

                if (inRange)
                {
                    // Prompt rows (see ReticleController.SetInteractState):
                    //   [E]   {verb}         — applying the held item on the Interact key (deposit /
                    //                          insert, e.g. "Insert fuse") wins over the target's own
                    //                          Interact verb; otherwise the Interact verb when pressing
                    //                          Interact does something for this player right now.
                    //   [LMB] {item verb}    — the held item's tool action on this target ("Stamp").
                    //   Hold to {holdVerb}   — secondary hold action (not when E applies the item:
                    //                          that press never starts a hold, see TryWorldInteract).
                    string holdVerb = interactable.GetHoldInteractVerb(this);

                    PickableObject heldForUse = _playerPickupController.HeldObject;
                    bool canApplyHeldItem = heldForUse != null && interactable.CanInteractWithItem(heldForUse);
                    bool applyOnInteract = canApplyHeldItem && interactable.GetItemTargetKey(this, heldForUse) == HeldItemTargetKey.Interact;
                    string itemVerb = canApplyHeldItem ? interactable.GetItemUseVerb(this, heldForUse) : null;

                    bool showKey = applyOnInteract || interactable.ShowsInteractPrompt(this);
                    string actionVerb = applyOnInteract ? itemVerb : interactable.GetInteractVerb(this);
                    string useVerb = canApplyHeldItem && !applyOnInteract ? itemVerb : null;
                    if (applyOnInteract) holdVerb = null;

                    // HUD "[LMB/RT] {verb}" covers both keys' item actions: LMB also applies the
                    // held item on E (deposit/insert) targets (see TryItemUse).
                    // Items that opt out of LMB-on-E-targets fall back to their own use verb (null here).
                    TargetItemUseVerb = canApplyHeldItem && (!applyOnInteract || heldForUse.UseItemAppliesToInteractTargets) ? itemVerb : null;

                    // Reticle shows "[E] {verb}" only; LMB on E-targets is surfaced by the HUD prompt above.
                    reticle.SetInteractState(true, interactable.interactText, showKey, true, interactable.ShowInteractHint && !applyOnInteract, holdVerb, useVerb, actionVerb);
                    interactable.Highlight(true);
                    lastInteractable = interactable;
                }
                else
                {
                    reticle.SetTooFarState(true);
                    lastInteractable = null;
                }

                PlaceObjectSlot placeObjectSlot = hit.collider.GetComponent<PlaceObjectSlot>();

                //Placement Slot?
                if (inRange && _playerPickupController.IsHoldingObject && placeObjectSlot != null && !placeObjectSlot.IsPlaced && placeObjectSlot.itemThatCanBePlaced.ItemData == _playerPickupController.HeldObject)
                {
                    reticle.SetInteractState(true, interactable.interactText);
                    placeObjectSlot.ShowPlaceObjectVisual();
                    ObjectPlacer.Instance.DeactivatePlacer();
                }
                else
                {
                    if (placeObjectSlot != null) placeObjectSlot.HidePlacedVisual();
                }
                
                // Return so the reset logic at the bottom doesn't run
                return;
            }
            
            // Handle non-interactable placement surfaces (like PlacementBoard) and free placement
            bool placerInRange = hit.distance <= placementDistance;

            // Boards opted into ShowGhostWhileAiming (e.g. a mail cubby's PlacementSlot) show the
            // ghost â€” and put the reticle into its interact/hover state â€” as soon as the player
            // aims at them while holding an item, without needing to hold RMB first.
            bool aimGhostRequested = placementBoard != null && placementBoard.ShowGhostWhileAiming && _playerPickupController.IsHoldingObject && placementBoard.AcceptsItem(_playerPickupController.HeldObject.ItemData);

            if (placerInRange)
            {
                if (LmbDown && RmbHeld)
                {
                    _placerBlocked = true;
                }

                if ((aimGhostRequested || (RmbHeld && !LmbHeld && !_placerBlocked)) && pickupController.CanPickUpAndPlace)
                {
                    CheckActivatePlacer(placementBoard, hit, true);
                }
                else
                {
                    if (ObjectPlacer.Instance.IsActive) ObjectPlacer.Instance.DeactivatePlacer();
                }
                
                if (_playerPickupController.IsHoldingObject)
                {
                    // Aim-shown ghost commits on the Interact key (see TryPlaceHeldObjectAtGhost) â€” show its icon.
                    if (aimGhostRequested)
                        reticle.SetInteractState(true, placementBoard.AimHoverText, true, actionVerb: Loc.N("Place"));
                    else
                        reticle.SetInteractState(false);
                    reticle.SetTooFarState(false);
                    return;
                }
            }
            else
            {
                // Out of placement range â€” keep the placer visible but tint it red so the player knows they can't drop here
                if ((aimGhostRequested || (RmbHeld && !LmbHeld && !_placerBlocked)) && pickupController.CanPickUpAndPlace && _playerPickupController.IsHoldingObject)
                {
                    CheckActivatePlacer(placementBoard, hit, false);
                }
                else if (ObjectPlacer.Instance.IsActive)
                {
                    ObjectPlacer.Instance.DeactivatePlacer();
                }

                if (_playerPickupController.IsHoldingObject)
                {
                    reticle.SetInteractState(false);
                    reticle.SetTooFarState(false);
                    return;
                }
            }
            
            lastInteractable = null;
        }
        else if (RaycastTransparentBlocker.Raycast(ray, out RaycastHit surfaceHit, placementDistance, placementLayer, QueryTriggerInteraction.Ignore))
        {
            // No interactable hit but we did hit a placement surface â€” handle free placement.
            // The surface itself usually isn't a PlacementBoard, but a tutorial hand-off
            // board may sit right on top of it, so snap to one nearby if present.
            PlacementBoard nearbyBoard = FindNearbyPlacementBoard(surfaceHit.point);
            bool nearbyAimGhostRequested = nearbyBoard != null && nearbyBoard.ShowGhostWhileAiming && _playerPickupController.IsHoldingObject && nearbyBoard.AcceptsItem(_playerPickupController.HeldObject.ItemData);

            if (LmbDown && RmbHeld)
            {
                _placerBlocked = true;
            }

            if ((nearbyAimGhostRequested || (RmbHeld && !LmbHeld && !_placerBlocked)) && pickupController.CanPickUpAndPlace)
            {
                CheckActivatePlacer(nearbyBoard, surfaceHit, true);
            }
            else
            {
                if (ObjectPlacer.Instance.IsActive) ObjectPlacer.Instance.DeactivatePlacer();
            }

            if (_playerPickupController.IsHoldingObject)
            {
                if (nearbyAimGhostRequested)
                    reticle.SetInteractState(true, nearbyBoard.AimHoverText, true, actionVerb: Loc.N("Place"));
                else
                    reticle.SetInteractState(false);
                reticle.SetTooFarState(false);
                return;
            }
        }
        else
        {
            // Nothing hit â€” keep the placer visible but red if it is already active
            if (RmbHeld && !LmbHeld && !_placerBlocked && pickupController.CanPickUpAndPlace && _playerPickupController.IsHoldingObject && ObjectPlacer.Instance.IsActive)
            {
                ObjectPlacer.Instance.SetInRange(false);
            }
            else if (ObjectPlacer.Instance.IsActive)
            {
                ObjectPlacer.Instance.DeactivatePlacer();
            }
        }

        // Reset both states if no valid target was found or returned early
        reticle.SetInteractState(false);
        reticle.SetTooFarState(false);
    }

    /// <summary>
    /// Resolves the <see cref="Interactable"/> associated with a hit collider, following
    /// <see cref="InteractableCollider"/> indirection when present and enabled (belt-and-suspenders
    /// guard for late network re-enables of the underlying physics Collider).
    /// </summary>
    private Interactable ResolveInteractable(Collider collider)
    {
        Interactable interactable = collider.GetComponent<Interactable>();
        InteractableCollider interactableCollider = collider.GetComponent<InteractableCollider>();

        if (interactableCollider != null && interactableCollider.enabled)
        {
            interactable = interactableCollider.Interactable;
        }

        return interactable;
    }

    /// <summary>
    /// <see cref="ResolveInteractable"/> plus the held-item folder redirect: while holding an item
    /// the folder accepts (stamp, exam page, notebook, ID card, evidence…), a document filed in an
    /// open folder resolves to the folder itself. Filed documents cover most of an open folder, so
    /// without this the player had to hunt for a sliver of exposed folder to stamp / file. The
    /// folder then gets the highlight and the press. Empty-handed (or holding something the folder
    /// doesn't take) documents resolve normally so they can be picked up.
    /// Used by the reticle, LMB and Interact paths so the highlighted target is always the one acted on.
    /// </summary>
    private Interactable ResolveTargetInteractable(Collider collider)
    {
        Interactable interactable = ResolveInteractable(collider);
        if (interactable == null) return null;

        PickableObject held = _playerPickupController != null ? _playerPickupController.HeldObject : null;
        if (held == null || interactable == held) return interactable;

        FolderController folder = GetContainingFolder(interactable);
        if (folder == null || folder == held || !folder.IsInteractable) return interactable;

        return folder.CanInteractWithItem(held) ? folder : interactable;
    }

    /// <summary>
    /// The folder a filed document is sitting in, or null. <see cref="FolderItem.insideThisFolder"/>
    /// is only set on the client that filed it, so fall back to the document's active
    /// <see cref="SocketFollow"/> slot (a child of the folder) — same resolution FolderItem.OnEquipped uses.
    /// </summary>
    private static FolderController GetContainingFolder(Interactable interactable)
    {
        if (interactable is FolderItem folderItem && folderItem.insideThisFolder != null)
            return folderItem.insideThisFolder;

        SocketFollow socketFollow = interactable.GetComponent<SocketFollow>();
        if (socketFollow != null && socketFollow.enabled && socketFollow.Target != null)
            return socketFollow.Target.GetComponentInParent<FolderController>();

        return null;
    }

    /// <summary>
    /// Resolves the interaction target under the reticle: the natural nearest-blocking hit
    /// (see <see cref="TryGetNearestInteractHit"/>), refined by
    /// <see cref="TryFindThinPickableAlongRay"/> so thin pickables resting on surfaces are
    /// selected reliably at any view angle.
    ///
    /// The natural hit performs the interact-layer raycast and returns the single closest collider
    /// the ray is physically blocked by, resolving through <see cref="ResolveInteractable"/> to
    /// decide whether to keep looking.
    ///
    /// The ray always stops at the first solid (non-trigger) collider it hits, exactly like a
    /// real raycast would be blocked by physical geometry â€” regardless of whether an
    /// Interactable is attached. It only ever continues past a hit when that collider is BOTH
    /// a trigger AND has no Interactable attached (e.g. a decorative/overlap-only trigger
    /// volume that isn't meant to intercept interaction) â€” that is the sole exception allowing
    /// the ray to pass through to whatever is behind it.
    ///
    /// Previously this preferred a PickableObject within a "near-tie" distance window of the
    /// closest hit (to stabilize a pickup resting directly on top of another interactable, e.g. a
    /// fax paper on a mini fridge lid). That broke container interactables that are themselves a
    /// PickableObject (e.g. <see cref="SupplyBox"/>): its own always-enabled interact collider
    /// sits closer along the ray than an item resting further inside/behind it, so it was
    /// incorrectly preferred over the item every time the two weren't within the tie window â€”
    /// e.g. you could no longer grab a second item out of an open supply box once a nearer item
    /// had already been taken out. Honoring the nearest blocking hit fixes that without needing
    /// a tie window.
    ///
    /// One deliberate exception to "solid geometry blocks the ray": the perimeter fence, which the
    /// ray may cross to reach collectible junk on the far side (see <see cref="AllowsJunkPassthrough"/>).
    /// Mutants die wherever they're shot â€” frequently just outside the fence â€” and their corpses are
    /// collectible (they credit as bonus junk, see <c>TakeOutTrashTask</c>), but the fence's own
    /// collider swallowed the interaction ray, so a body a metre away through the chain-link was
    /// visibly glowing and completely untouchable.
    /// </summary>
    private bool TryGetBestInteractHit(Ray ray, out RaycastHit bestHit)
    {
        return TryGetNearestInteractHit(ray, out bestHit);
    }

    private bool TryGetNearestInteractHit(Ray ray, out RaycastHit bestHit)
    {
        _lastHitReachedThroughFence = false;
        RaycastHit[] hits = Physics.RaycastAll(ray, 10f, interactLayer);

        if (hits.Length == 0)
        {
            bestHit = default;
            return false;
        }

        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        bool junkPassthroughAllowed = AllowsJunkPassthrough();
        PickableObject heldObject = _playerPickupController != null ? _playerPickupController.HeldObject : null;

        // Set once the ray has been let through the fence. From that point on it may only resolve to
        // collectible junk; anything else means the fence is the real answer, so we fall back to the
        // fence hit and every other system (placement, aim, tooltips) behaves exactly as before.
        bool crossedFence = false;
        RaycastHit fenceHit = default;

        // Set once the ray has been let through an interrogation-room glass pane. Unlike the fence,
        // crossing glass places no restriction on what may be resolved behind it â€” the whole point is
        // to let the player interact with the suspect standing on the other side of the window â€” so
        // this only supplies a fallback hit (treating the glass as the wall) if nothing interactable
        // turns out to be back there.
        bool crossedGlass = false;
        RaycastHit glassHit = default;

        // Set once the ray has entered a container's trigger volume (see
        // Interactable.LetsInteractionRayReachContents, e.g. dumpsters). Anything interactable
        // found inside wins; solid geometry (the bin walls) or nothing at all falls back to the
        // container itself, so it stays targetable exactly as before.
        Interactable crossedContainer = null;
        RaycastHit containerHit = default;

        // Set once the ray has been let through the checkpoint gate's colliders (see
        // IsCheckpointGate). Like glass, nothing is restricted behind it — it only supplies a
        // fallback hit (treating the gate as solid) if nothing interactable is back there.
        bool crossedGate = false;
        RaycastHit gateHit = default;

        // First hit that isn't the local player's own held item (see the skip in the loop).
        int firstEligibleHit = -1;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider collider = hits[i].collider;

            // The local player's own held item is never a target and never blocks the ray. Its
            // colliders can still be live for a moment (server round-trip after pickup, held-state
            // replication); resolving to it fed its midair hit point into free placement, so the
            // ghost and the dropped item floated in front of the player instead of reaching the
            // surface being aimed at.
            if (heldObject != null && collider.GetComponentInParent<PickableObject>() == heldObject)
                continue;

            if (firstEligibleHit < 0) firstEligibleHit = i;

            Interactable candidate = ResolveInteractable(collider);

            // Objects that opt out of targeting entirely (e.g. ink stamp pickups in their holder)
            // are transparent to the ray — including child colliders with no Interactable of
            // their own — so the ray reaches the holder behind them.
            Interactable owner = candidate != null ? candidate : collider.GetComponentInParent<Interactable>();
            if (owner != null && owner.PassesInteractionRayThrough)
                continue;

            // An attached Interactable always stops the ray, whether the collider is a
            // trigger or solid â€” this is a legitimate interaction target either way.
            if (candidate != null && candidate.IsInteractable)
            {
                // Container trigger volume (e.g. dumpster): look inside it first.
                if (!crossedFence && crossedContainer == null && collider.isTrigger
                    && candidate.LetsInteractionRayReachContents(heldObject))
                {
                    crossedContainer = candidate;
                    containerHit = hits[i];
                    continue;
                }

                // Another collider of the same container resolves to the container itself.
                if (crossedContainer != null && candidate == crossedContainer)
                {
                    bestHit = containerHit;
                    return true;
                }

                if (crossedFence && !IsPassthroughEligibleJunk(candidate))
                {
                    bestHit = fenceHit;
                    return true;
                }

                _lastHitReachedThroughFence = crossedFence;
                bestHit = hits[i];
                return true;
            }

            // A solid (non-trigger) collider physically blocks the ray even with no
            // Interactable attached (e.g. a desk surface or placement board) â€” the caller
            // resolves no interactable for it and falls through to its own placement/aim
            // handling, but the ray must not continue past solid geometry to whatever is
            // standing behind it.
            if (!collider.isTrigger)
            {
                // A fence is usually several colliders deep along a downward ray (panel, base rail,
                // posts, adjacent segments, damage-stage meshes) — let the ray through all of them,
                // not just the first, so gore lying at the foot of the fence stays reachable.
                if (junkPassthroughAllowed && IsPerimeterFence(collider))
                {
                    if (!crossedFence)
                    {
                        crossedFence = true;
                        fenceHit = hits[i];
                    }
                    continue;
                }

                if (!crossedGlass && crossedContainer == null && IsGlassBarrier(collider) && IsBoothWindowOpen())
                {
                    crossedGlass = true;
                    glassHit = hits[i];
                    continue;
                }

                // The checkpoint gate's tall movement-blocker box (and its boom) would otherwise
                // swallow the ray for anything standing beside it, e.g. the gate bell post.
                if (!crossedFence && crossedContainer == null && IsCheckpointGate(collider))
                {
                    if (!crossedGate)
                    {
                        crossedGate = true;
                        gateHit = hits[i];
                    }
                    continue;
                }

                bestHit = crossedFence ? fenceHit
                        : crossedContainer != null ? containerHit
                        : crossedGlass ? glassHit
                        : (crossedGate ? gateHit : hits[i]);
                return true;
            }

            // Trigger collider with no Interactable attached: the sole case where the ray
            // passes through to check what's behind it.
        }

        if (crossedFence) { bestHit = fenceHit; return true; }
        if (crossedContainer != null) { bestHit = containerHit; return true; }
        if (crossedGlass) { bestHit = glassHit; return true; }
        if (crossedGate) { bestHit = gateHit; return true; }
        if (firstEligibleHit < 0)
        {
            // Only the held item was hit: report nothing so free placement falls back to its own
            // placement-layer surface raycast.
            bestHit = default;
            return false;
        }

        bestHit = hits[firstEligibleHit];
        return true;
    }

    /// <summary>The item this player is currently holding, or null.</summary>
    public PickableObject HeldObject => _playerPickupController != null ? _playerPickupController.HeldObject : null;

    /// <summary>
    /// Whether the interaction ray is currently permitted to cross the perimeter fence.
    ///
    /// Gated on holding a trash bag: reaching through a solid fence is a targeted concession to
    /// clean-up (junk outside the fence is collectible but unreachable), so it is only granted while
    /// the player is actually equipped to clean up. Every other interaction â€” and the fence's own
    /// hammer repair, which doesn't use this ray â€” keeps treating it as the solid obstacle it is.
    /// Bag fullness is intentionally not checked; a full bag still shows the prompt, exactly as it
    /// does for junk on this side of the fence.
    /// </summary>
    private bool AllowsJunkPassthrough()
    {
        return _playerPickupController != null && _playerPickupController.HeldObject is TrashBag;
    }

    /// <summary>
    /// True when <paramref name="collider"/> belongs to a <see cref="PerimiterFence"/> â€” checked on
    /// parents too, since damage-state meshes carry their own colliders on child objects.
    /// </summary>
    private static bool IsPerimeterFence(Collider collider)
    {
        return collider.GetComponentInParent<PerimiterFence>() != null;
    }

    /// <summary>
    /// The only thing allowed to be interacted with through the fence: junk that is genuinely
    /// collectible right now. Anything else behind the fence (another player, a mutant, world
    /// geometry) must stay unreachable.
    /// </summary>
    private static bool IsPassthroughEligibleJunk(Interactable candidate)
    {
        return candidate is JunkItem junk && junk.CanBeCollected;
    }

    /// <summary>
    /// True when <paramref name="collider"/> belongs to a <see cref="BreakableGlassController"/> pane
    /// (checked on parents, since the glass mesh's collider(s) live on a child of the controller).
    /// Interrogation-room windows are meant to be seen and talked through, so â€” unlike the fence â€”
    /// this passthrough is unrestricted while the booth shutter is open (see <see cref="IsBoothWindowOpen"/>):
    /// whatever Interactable is standing behind
    /// the glass (e.g. the suspect) resolves normally, while the glass itself still blocks movement
    /// and still shows up as the aim/tooltip target when nothing interactable is back there.
    /// </summary>
    private static bool IsGlassBarrier(Collider collider)
    {
        return collider.GetComponentInParent<BreakableGlassController>() != null;
    }

    /// <summary>
    /// True when <paramref name="collider"/> belongs to the <see cref="CheckpointGateController"/>
    /// (its root movement-blocker box or the boom on a child). The gate is not interactable itself,
    /// so the interaction ray passes through it to reach whatever is behind or beside it (e.g. the
    /// gate bell post); it still blocks movement and is the fallback aim hit when nothing is there.
    /// </summary>
    private static bool IsCheckpointGate(Collider collider)
    {
        return collider.GetComponentInParent<CheckpointGateController>() != null;
    }

    /// <summary>
    /// The glass passthrough is only granted while the booth's rolling shutter is open. The shutter
    /// has no collider of its own (it is a purely animated visual), so without this gate a closed
    /// shutter would still let the ray reach — and start dialogue with — the suspect behind it.
    /// When closed, the glass is treated as the solid wall it visually is. Scenes without a
    /// shutter keep the unconditional passthrough.
    /// </summary>
    private static bool IsBoothWindowOpen()
    {
        ShutterController shutter = ShutterController.Instance;
        return shutter == null || shutter.IsOpen;
    }

    /// <summary>
    /// Searches within <see cref="placementBoardSnapRadius"/> of a placement point for the closest
    /// PlacementBoard (measured to each candidate collider's closest surface point, not its center).
    /// Used to make thin/small PlacementBoard triggers (e.g. tutorial hand-off points) register even
    /// when the free-placement raycast lands on the surface right next to them instead of on the
    /// board's own collider directly.
    /// </summary>
    PlacementBoard FindNearbyPlacementBoard(Vector3 point)
    {
        Collider[] nearbyColliders = Physics.OverlapSphere(point, placementBoardSnapRadius, ~0, QueryTriggerInteraction.Collide);

        PlacementBoard closestBoard = null;
        float closestDistance = float.MaxValue;

        foreach (Collider col in nearbyColliders)
        {
            // Search children too â€” see the matching comment above where placementBoard is
            // first resolved from the raycast hit.
            PlacementBoard board = col.GetComponentInChildren<PlacementBoard>();
            if (board == null) continue;

            // A temporarily blocked board (e.g. a mail cubby slot behind its closed locker door)
            // must not be snapped to through the overlap sphere — skip it so nearby free
            // placement behaves as if it weren't there.
            if (board.IsPlacementBlocked) continue;

            float distance = Vector3.Distance(point, col.ClosestPoint(point));
            if (distance < closestDistance)
            {
                closestDistance = distance;
                closestBoard = board;
            }
        }

        return closestBoard;
    }

    /// <summary>
    /// Activates the ObjectPlacer toward the current hit point.
    /// When placementBoard is null, the object is placed freely on the surface at hit.point,
    /// oriented by the surface normal. When a PlacementBoard is provided, its transform
    /// orientation is used instead.
    /// </summary>
    /// <summary>
    /// Commits the held object into the currently active placement ghost via the Interact key,
    /// without needing to hold-then-release RMB first. Normal free-surface/board placement
    /// only ever commits on RMB release (see <see cref="PlayerPickupController"/>'s Update), which
    /// is fine there since the ghost only appears while RMB is held. Boards that opted into
    /// <see cref="PlacementBoard.ShowGhostWhileAiming"/> (e.g. a mail cubby's <see cref="PlacementSlot"/>)
    /// show their ghost passively just from aiming â€” the player may never hold RMB at all â€” so
    /// this gives them an equivalent commit path via the Interact key instead (placing into a slot is
    /// world interaction, not item use). Returns true if the placement was committed, so the caller
    /// skips its normal world-interact handling for this press.
    /// </summary>
    private bool TryPlaceHeldObjectAtGhost()
    {
        if (!_playerPickupController.IsHoldingObject) return false;
        if (!_playerPickupController.HeldObject.CanBePlacedByPlayer) return false;
        if (!ObjectPlacer.Instance.IsActive || !ObjectPlacer.Instance.IsInRange) return false;

        PlacementBoard board = ObjectPlacer.Instance.PlacementBoard;
        if (board == null || !board.ShowGhostWhileAiming) return false;

        // Board became blocked since the ghost was shown (e.g. a mail cubby's locker door was
        // closed) — drop the stale ghost and let the press fall through to normal world interact.
        if (board.IsPlacementBlocked)
        {
            ObjectPlacer.Instance.DeactivatePlacer();
            return false;
        }

        _playerPickupController.DropObject();
        return true;
    }

    void CheckActivatePlacer(PlacementBoard placementBoard, RaycastHit hit, bool inRange)
    {
        if (!_playerPickupController.IsHoldingObject) return;

        // Per-item opt-out
        if (!_playerPickupController.HeldObject.CanBePlacedByPlayer)
        {
            reticle.SetInteractState(false);
            if (ObjectPlacer.Instance.IsActive) ObjectPlacer.Instance.DeactivatePlacer();
            lastInteractable = null;
            return;
        }

        // Board-specific item restriction (e.g. a mail slot should only accept the Small Package
        // item, not any pickable) â€” see PlacementBoard.AcceptsItem.
        if (placementBoard != null && !placementBoard.AcceptsItem(_playerPickupController.HeldObject.ItemData))
        {
            reticle.SetInteractState(false);
            if (ObjectPlacer.Instance.IsActive) ObjectPlacer.Instance.DeactivatePlacer();
            lastInteractable = null;
            return;
        }

        // Hanging items need a hanging board
        if (placementBoard != null && placementBoard.IsHanging && _playerPickupController.HeldObject.ItemData.canBeHung == false)
        {
            reticle.SetInteractState(false);
            if (ObjectPlacer.Instance.IsActive) ObjectPlacer.Instance.DeactivatePlacer();
            lastInteractable = null;
            return;
        }

        // A PlacementSlot forces the object into an exact fixed pose (e.g. a mail bin's opening
        // or a mail cubby slot) instead of following the raycast hit point / surface normal â€”
        // this stops the ghost from appearing to stick to the side of the receptacle when the
        // player's aim lands slightly off-center.
        PlacementSlot placementSlot = placementBoard as PlacementSlot;

        // Slope check â€” hanging boards and exact placement slots are exempt (a slot's own pose
        // is authoritative regardless of what surface normal the raycast happened to hit).
        bool isHangingBoard = placementBoard != null && placementBoard.IsHanging;
        if (!isHangingBoard && placementSlot == null)
        {
            float slopeAngle = Vector3.Angle(hit.normal, Vector3.up);
            if (slopeAngle > MaxPlacementSlopeAngle)
                inRange = false;
        }

        // Determine placement pose: an exact PlacementSlot pose takes priority, then a generic
        // board's rotation (still following the hit point for position), otherwise align to the
        // surface normal at the raycast hit point for freeform placement.
        Quaternion targetRotation = placementSlot != null
            ? placementSlot.SnapPoint.rotation
            : placementBoard != null
                ? placementBoard.transform.rotation
                : Quaternion.FromToRotation(Vector3.up, hit.normal);

        Vector3 targetPosition = placementSlot != null ? placementSlot.SnapPoint.position : hit.point;
        ObjectPlacer.Instance.SetPendingTargetPose(targetPosition, targetRotation);

        // Lerping is only safe while sliding along the same flat face. Jumping to another
        // collider or face (desk → raised tray/board, top → side) snaps so the interpolated
        // path never passes through the collider's interior.
        bool surfaceChanged = hit.collider != _lastPlacementSurface
            || Vector3.Angle(hit.normal, _lastPlacementNormal) > PlacementSnapNormalAngle;
        _lastPlacementSurface = hit.collider;
        _lastPlacementNormal = hit.normal;

        reticle.SetInteractState(false);

        if (!ObjectPlacer.Instance.IsActive)
        {
            ObjectPlacer.Instance.SetItem(_playerPickupController.HeldObject.ItemData);

            // Move the placer to the target pose BEFORE activating it. ActivatePlacer spawns
            // the ghost clone (SpawnClone), which snaps to its pose relative to this transform
            // right there and then â€” activating first left the clone's pose baked against
            // whatever stale position/rotation the placer had left over from its previous use
            // (e.g. another mail slot, or wherever it last sat), so the ghost for a PlacementSlot
            // receptacle (no per-item PlacementAnchor, like the mail package) could appear stuck
            // at the parent trigger's pose (e.g. the cubby's "Mail Slot") instead of snapping to
            // the intended child PlacementSlot pose.
            ObjectPlacer.Instance.transform.rotation = targetRotation;
            ObjectPlacer.Instance.transform.position = targetPosition;
            ObjectPlacer.Instance.ActivatePlacer(placementBoard);
        }

        if (surfaceChanged)
        {
            ObjectPlacer.Instance.transform.SetPositionAndRotation(targetPosition, targetRotation);
        }
        else
        {
            ObjectPlacer.Instance.transform.rotation = Quaternion.Lerp(ObjectPlacer.Instance.transform.rotation, targetRotation, Time.deltaTime * objectPlacerLerpSpeed);
            ObjectPlacer.Instance.transform.position = Vector3.Lerp(ObjectPlacer.Instance.transform.position, targetPosition, Time.deltaTime * objectPlacerLerpSpeed);
        }
        ObjectPlacer.Instance.SetInRange(inRange);
    }
    

    public void SetReticleActive(bool value)
    {
        if (reticle == null) return;
        reticle.gameObject.SetActive(value);
        reticleActive = value;
    }

    /// <summary>
    /// Handles LMB / RT while holding an item: applies it to the targeted interactable when that
    /// target accepts it on either key — deposit / insert targets (<see cref="HeldItemTargetKey.Interact"/>,
    /// also reachable with E) or tool actions (<see cref="HeldItemTargetKey.UseItem"/>, e.g. stamp a
    /// folder) — otherwise uses it in place. Never triggers a target's own Interact / hold action;
    /// that is the Interact key's job (see <see cref="TryWorldInteract"/>).
    /// </summary>
    void TryItemUse()
    {
        Ray ray = new Ray(cam.transform.position, cam.transform.forward);

        // Same tie-break/sticky resolution as the reticle highlight â€” see TryWorldInteract.
        if (!TryGetBestInteractHit(ray, out RaycastHit hit) || hit.distance > CurrentInteractReach)
        {
            if (_playerPickupController.HeldObject is InkStampPickup)
                Debug.Log("[StampDiag] TryItemUse: no interact hit in reach — using stamp in place.");
            _playerPickupController.TryUseObject();
            return;
        }

        Interactable interactable = ResolveTargetInteractable(hit.collider);

        // TEMP [StampDiag]
        if (_playerPickupController.HeldObject is InkStampPickup)
        {
            PickableObject h = _playerPickupController.HeldObject;
            Debug.Log($"[StampDiag] TryItemUse hit='{hit.collider.name}' target='{(interactable != null ? interactable.name : "null")}' " +
                      $"interactable={(interactable != null && interactable.IsInteractable)} otherPlayer={IsControlledByOtherPlayer(interactable)} " +
                      $"canUseItem={(interactable != null && interactable.CanInteractWithItem(h))} " +
                      $"key={(interactable != null ? interactable.GetItemTargetKey(this, h).ToString() : "-")}");
        }

        if (IsControlledByOtherPlayer(interactable)) return;
        if (onlyAllowedInteractable != null && interactable != onlyAllowedInteractable) return;

        // No valid interactable under the cursor (e.g. hovering a placement board) â€”
        // fall through to using the held item in place, same as when nothing is hit.
        if (interactable == null || !interactable.IsInteractable)
        {
            _playerPickupController.TryUseObject();
            return;
        }

        // Deposit / insert targets (HeldItemTargetKey.Interact — put the stamp back in the ink pad,
        // bag junk, throw away…) also accept LMB / RT, so E and LMB both apply the held item there.
        // Only the target action fires: the item is not also used in place.
        // Items that opt out (UseItemAppliesToInteractTargets == false, e.g. the exam notebook)
        // keep LMB for their own use; the deposit stays on E only.
        if (AppliesHeldItemOnInteract(interactable))
        {
            if (!_playerPickupController.HeldObject.UseItemAppliesToInteractTargets)
            {
                _playerPickupController.TryUseObject();
                return;
            }

            interactable.InteractWithItem(this, _playerPickupController.HeldObject);
            ClearReticlePromptAfterInteract();
            return;
        }

        if (interactable.CanInteractWithItem(pickupController.HeldObject)
            && interactable.GetItemTargetKey(this, pickupController.HeldObject) == HeldItemTargetKey.UseItem)
        {
            interactable.InteractWithItem(this, pickupController.HeldObject);

            // The target opened a confirmation popup (e.g. TrashCan) — don't also start using
            // the held item underneath it (documents would enter inspect/zoom).
            if (UIController.Instance != null && UIController.Instance.IsGameplayConfirmationOpen)
                return;

            _playerPickupController.TryUseObject();
        }
        else
        {
            // Item-taking target (fire pit, fuse slot, post box…) that rejects this item, and the item
            // has no use of its own (weapons, food… keep working): tell the player instead of doing nothing.
            if (IsHeldItemIncompatibleWith(interactable) && pickupController.HeldObject.GetHeldUseVerb() == null)
            {
                ShowIncompatibleItemMessage();
                return;
            }

            // Not a target for this item — use it in place. World interaction is the Interact key's job.
            _playerPickupController.TryUseObject();
        }
    }

    /// <summary>
    /// Place (RMB / LT release) while aiming at a placement-slot interactable (<see cref="IPickupSlot"/>)
    /// that takes the held item on the Interact key: applies it via <see cref="Interactable.InteractWithItem"/>
    /// (e.g. returning the stamp to its <see cref="InkStamp"/> holder). Raycasts fresh with the same
    /// resolution as <see cref="TryWorldInteract"/> (lastInteractable can be stale while holding an item).
    /// Returns true when it fired.
    /// </summary>
    private bool TryPlaceIntoTargetSlot()
    {
        if (!_playerPickupController.IsHoldingObject || !_playerPickupController.CanPickUpAndPlace) return false;

        Ray ray = new Ray(cam.transform.position, cam.transform.forward);
        if (!TryGetBestInteractHit(ray, out RaycastHit hit) || hit.distance > CurrentInteractReach) return false;

        Interactable target = ResolveTargetInteractable(hit.collider);
        if (target == null || !(target is IPickupSlot) || !target.IsInteractable) return false;
        if (IsControlledByOtherPlayer(target)) return false;
        if (onlyAllowedInteractable != null && target != onlyAllowedInteractable) return false;
        if (!AppliesHeldItemOnInteract(target)) return false;

        target.InteractWithItem(this, _playerPickupController.HeldObject);
        ClearReticlePromptAfterInteract();
        return true;
    }

    /// <summary>
    /// Handles the Interact key (E / gamepad West) â€” every world-object interaction, whether or
    /// not the player is holding an item. In order:
    ///   1. Holding an item with an aim-shown placement ghost (e.g. a mail cubby's PlacementSlot)
    ///      in range â†’ commit the placement.
    ///   2. Target has a hold action (<see cref="Interactable.GetHoldInteractVerb"/>) â†’ start
    ///      charging it; <see cref="UpdateHoldInteract"/> resolves tap vs hold.
    ///   3. Otherwise â†’ <see cref="Interactable.Interact"/> immediately (so press-and-hold drags
    ///      like levers and drawers grab on the press frame).
    /// </summary>
    void TryWorldInteract()
    {
        if (TryPlaceHeldObjectAtGhost())
            return;

        Ray ray = new Ray(cam.transform.position, cam.transform.forward);

        // Use the same tie-break/sticky resolution as the reticle highlight (TryGetBestInteractHit)
        // instead of a plain single-hit Raycast. Otherwise a click can resolve to a different
        // collider than the one currently highlighted whenever two interactables (e.g. a pickup
        // resting on top of a piece of furniture) sit at near-equal ray distances.
        if (!TryGetBestInteractHit(ray, out RaycastHit hit) || hit.distance > CurrentInteractReach)
        {
            // TEMP DIAGNOSTIC (Day 1 exam notebook not re-pickable) — remove once fixed.
            Debug.Log($"[PickupDiag] Interact pressed: no hit in reach (hit={(hit.collider != null ? hit.collider.name : "none")}, dist={hit.distance:0.00}, reach={CurrentInteractReach:0.00})");
            return;
        }

        Interactable interactable = ResolveTargetInteractable(hit.collider);

        // TEMP DIAGNOSTIC (Day 1 exam notebook not re-pickable) — remove once fixed.
        if (interactable == null || !interactable.IsInteractable || IsControlledByOtherPlayer(interactable) ||
            (onlyAllowedInteractable != null && interactable != onlyAllowedInteractable))
        {
            Debug.Log($"[PickupDiag] Interact pressed: hit collider '{hit.collider.name}' (go='{hit.collider.gameObject.name}', layer={LayerMask.LayerToName(hit.collider.gameObject.layer)}, trig={hit.collider.isTrigger}, dist={hit.distance:0.00}) " +
                      $"→ interactable={(interactable != null ? interactable.name + "/" + interactable.GetType().Name : "null")} " +
                      $"isInteractable={(interactable != null && interactable.IsInteractable)} otherPlayer={IsControlledByOtherPlayer(interactable)} onlyAllowed={(onlyAllowedInteractable != null ? onlyAllowedInteractable.name : "none")}");
        }

        if (IsControlledByOtherPlayer(interactable)) return;
        if (onlyAllowedInteractable != null && interactable != onlyAllowedInteractable) return;
        if (interactable == null || !interactable.IsInteractable) return;

        // Holding an item this target takes on the Interact key (insert fuse, deposit letter,
        // throw away, bag junk…): apply it instead of the target's own Interact / hold action.
        if (AppliesHeldItemOnInteract(interactable))
        {
            interactable.InteractWithItem(this, _playerPickupController.HeldObject);
            ClearReticlePromptAfterInteract();
            return;
        }

        if (interactable.GetHoldInteractVerb(this) != null)
        {
            _holdTarget = interactable;
            _holdElapsed = 0f;
            return;
        }

        // Item-only target (no Interact action of its own) that rejects the held item.
        if (!interactable.ShowsInteractPrompt(this) && IsHeldItemIncompatibleWith(interactable))
            ShowIncompatibleItemMessage();

        interactable.Interact(this);

        reticle.SetInteractState(false);
        reticle.SetTooFarState(false);
    }

    /// <summary>
    /// Returns true when the resolved interactable is already under another player's control â€”
    /// either because that player is holding the object itself, or because the object is a
    /// document sitting inside a folder that another player is holding. In both cases the local
    /// player's interaction controller should treat the object as invisible.
    /// </summary>
    private bool IsControlledByOtherPlayer(Interactable interactable)
    {
        if (interactable == null)
            return false;

        if (interactable is FolderItem folderItem)
        {
            // Document inside a held folder â€” block regardless of who holds the folder.
            if (folderItem.insideThisFolder != null && folderItem.insideThisFolder.IsHeldByOtherPlayer)
                return true;
        }

        if (interactable is PickableObject pickable)
            return pickable.IsHeldByOtherPlayer;

        return false;
    }
}
