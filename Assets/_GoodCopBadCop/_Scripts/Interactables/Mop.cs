using System.Collections;
using Unity.Netcode;
using UnityEngine;

// All PickableObject, Interactable, and NetworkBehaviour base types are in the project's global
// using declarations, so no additional using directives are required for those namespaces.

/// <summary>
/// A mop the player can pick up and use to scrub graffiti off checkpoint walls.
///
/// Hold LMB while holding the Mop to enter the "UsingTool" animation state and begin
/// scrubbing. An overlap CAPSULE running the full length of the mop (derived from
/// <see cref="_scrubBounds"/>, the mop's own box collider) detects any
/// <see cref="GraffitiInteractable"/> within <see cref="_scrubRadius"/> of the shaft; while
/// overlap is maintained the graffiti's progress advances on the server until it is fully removed.
///
/// The capsule — rather than a sphere at the pivot — is what makes floor mopping work. The mop's
/// pivot sits on the mop-head end and the bounds box runs from there up the handle, so a sphere at
/// the pivot only ever covered a bubble around the head and nothing past it. The capsule spans the
/// whole mop and, more importantly, pushes <see cref="_scrubHeadReach"/> further out past the head
/// so a floor surface stays in range when the player looks down and the head is angled away.
///
/// Prefab requirements:
///   - NetworkObject
///   - NetworkTransform
///   - HighlightEffect  (required by Interactable base)
///   - ParentConstraint (required by PickableObject)
///   - Collider on the Interactable layer
///   - <see cref="PickableItemData"/> ScriptableObject assigned in the "Item Data" field
///   - <see cref="_graffitiLayerMask"/> set to the Interactable layer in the Inspector
/// Must be registered as a Network Prefab in the NetworkManager.
/// </summary>
public class Mop : PickableObject
{
    private readonly Unity.Netcode.NetworkVariable<bool> _guardTool = new();
    internal bool GuardTool { get => _guardTool.Value; set => _guardTool.Value = value; }
    public override bool IsPersistedInSave => !GuardTool && base.IsPersistedInSave;

    private const string UsingToolAnimBool = "UsingTool";

    [Header("Scrub Detection")]
    [Tooltip("Radius of the overlap capsule swept along the mop's length to detect graffiti.")]
    [SerializeField] private float _scrubRadius = 0.6f;

    [Tooltip("Box collider whose longest axis defines the mop's length. The scrub capsule runs " +
             "end to end along that axis, so the mop head reaches the floor when looking down. " +
             "Leave empty to auto-use the BoxCollider on this GameObject.")]
    [SerializeField] private BoxCollider _scrubBounds;

    [Tooltip("Extra reach added past the MOP HEAD end (the pivot end), in metres. This is the " +
             "knob to turn if the mop still feels short when mopping the floor.")]
    [SerializeField] private float _scrubHeadReach = 0.35f;

    [Tooltip("Extra reach added past the HANDLE end. Keep at 0 — the handle end points back at " +
             "the player, so padding it only lets you scrub things behind you.")]
    [SerializeField] private float _scrubHandleReach = 0f;

    [Tooltip("Layer mask for the graffiti collider. Must include the Interactable layer.")]
    [SerializeField] private LayerMask _graffitiLayerMask;

    [Header("Suspect Poke")]
    [Tooltip("Minimum seconds between flinches while the mop stays in contact with the same suspect. " +
             "A fresh contact (touching a different suspect, or re-touching after pulling away) flinches immediately.")]
    [SerializeField] private float _suspectFlinchInterval = 0.8f;

    [Header("VFX")]
    [Tooltip("Particle system played while the mop is in use and touching any surface. " +
             "Repositioned each frame to the closest point on the contacted collider.")]
    [SerializeField] private ParticleSystem _scrubParticles;

    [Tooltip("Layers the mop can trigger scrub particles against (walls, floors, props, etc.). " +
             "Keep this broader than _graffitiLayerMask.")]
    [SerializeField] private LayerMask _surfaceLayerMask;

    [Header("Audio")]
    [Tooltip("Looping AudioSource played in sync with the scrub particles. " +
             "Set the AudioSource clip, loop = true, and Play On Awake = false in the Inspector.")]
    [SerializeField] private AudioSource _scrubAudio;

    [Tooltip("Target volume of the scrub loop while the mop is touching a surface.")]
    [Range(0f, 1f)]
    [SerializeField] private float _scrubVolume = 1f;

    [Tooltip("Distance (m) within which the scrub loop plays at full volume. The listener sits on " +
             "the player's head ~1.5-2 m from the mop head, so this must cover that gap or the " +
             "holder hears their own mop attenuated.")]
    [SerializeField] private float _scrubAudioMinDistance = 3f;

    [Tooltip("Distance (m) at which the scrub loop fades to silence (linear rolloff).")]
    [SerializeField] private float _scrubAudioMaxDistance = 15f;

    [Tooltip("Seconds to fade the loop in when contact starts.")]
    [SerializeField] private float _scrubAudioFadeIn = 0.05f;

    [Tooltip("Seconds to fade the loop out after contact ends. Also bridges brief contact " +
             "flicker during strokes so the loop isn't constantly cut and restarted.")]
    [SerializeField] private float _scrubAudioFadeOut = 0.25f;

    /// <summary>Volume the scrub loop is currently fading toward (0 = silent / stopping).</summary>
    private float _scrubAudioTargetVolume;

    private Coroutine _scrubRoutine;
    private GraffitiInteractable _activeGraffiti;

    /// <summary>Suspect currently touched by the mop (owner only), and when it last flinched.</summary>
    private SuspectCharacter _touchedSuspect;
    private float _lastSuspectFlinchTime = float.NegativeInfinity;

    /// <summary>Sanity bound (m) the server applies to owner-reported suspect pokes.</summary>
    private const float MaxSuspectPokeDistance = 5f;

    private static readonly Collider[] SuspectOverlapBuffer = new Collider[16];

    /// <summary>Cached fallback for <see cref="_scrubBounds"/> when it is not assigned.</summary>
    private BoxCollider _autoScrubBounds;
    private bool _autoScrubBoundsResolved;

    /// <summary>
    /// Authoritative "is this mop currently being scrubbed" flag, owner-writable so it can be
    /// set directly without a round trip through the server. Watched by non-owning clients so
    /// they mirror the scrub particles/audio locally — the owner's <see cref="_scrubParticles"/>
    /// and <see cref="_scrubAudio"/> are plain unnetworked components, so without this every other
    /// player only ever sees the mop move with no VFX/SFX.
    /// </summary>
    private readonly NetworkVariable<bool> _isScrubbing = new(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner);

    /// <summary>Mirror loop run on non-owning clients while <see cref="_isScrubbing"/> is true.</summary>
    private Coroutine _remoteScrubVisualRoutine;

    // ── Unity lifecycle ────────────────────────────────────────────────────────

    protected override void Awake()
    {
        base.Awake();

        if (_scrubAudio != null)
        {
            // Networked positional loop (mirrored on every client via _isScrubbing), so keep it
            // short-range 3D — but with a min distance large enough that the holder hears it at
            // full volume. Doppler off: the mop swings fast during strokes and would warble.
            SpatialAudioUtility.ConfigureShortRange3D(_scrubAudio, _scrubAudioMinDistance, _scrubAudioMaxDistance);
            _scrubAudio.loop        = true;
            _scrubAudio.playOnAwake = false;
            _scrubAudio.priority    = 64;
            _scrubAudio.volume      = 0f;
        }
    }

    private void Update()
    {
        if (_scrubAudio == null) return;

        float current = _scrubAudio.volume;
        if (Mathf.Approximately(current, _scrubAudioTargetVolume))
        {
            if (_scrubAudioTargetVolume <= 0f && _scrubAudio.isPlaying)
                _scrubAudio.Pause();
            return;
        }

        float fade = _scrubAudioTargetVolume > current ? _scrubAudioFadeIn : _scrubAudioFadeOut;
        float step = fade > 0f ? (_scrubVolume / fade) * Time.deltaTime : 1f;
        _scrubAudio.volume = Mathf.MoveTowards(current, _scrubAudioTargetVolume, step);
    }

    private void OnDisable()
    {
        StopScrubAudioImmediate();
    }

    // ── Network lifecycle ───────────────────────────────────────────────────────

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        _isScrubbing.OnValueChanged += OnIsScrubbingChanged;

        // Late-join sync: a non-owner who spawns in mid-scrub needs to start the mirror loop
        // immediately instead of waiting for the next OnValueChanged (which may never fire again
        // if scrubbing was already in progress before this client connected).
        if (!IsOwner && _isScrubbing.Value)
            StartRemoteScrubVisuals();
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();

        _isScrubbing.OnValueChanged -= OnIsScrubbingChanged;
    }

    private void OnIsScrubbingChanged(bool previous, bool current)
    {
        // The owner drives its own particles/audio directly from ScrubRoutine for instant,
        // lag-free feedback — this callback only ever mirrors the effect for everyone else.
        if (IsOwner) return;

        if (current)
            StartRemoteScrubVisuals();
        else
            StopRemoteScrubVisuals();
    }

    private void StartRemoteScrubVisuals()
    {
        if (_remoteScrubVisualRoutine == null)
            _remoteScrubVisualRoutine = StartCoroutine(RemoteScrubVisualRoutine());
    }

    private void StopRemoteScrubVisuals()
    {
        if (_remoteScrubVisualRoutine != null)
        {
            StopCoroutine(_remoteScrubVisualRoutine);
            _remoteScrubVisualRoutine = null;
        }

        StopScrubVisuals();
    }

    /// <summary>
    /// Runs on non-owning clients only. Repeats the same local detection/placement the owner
    /// uses (see <see cref="ScrubRoutine"/>) against this mop's NetworkTransform-replicated
    /// position, so every client independently renders the splash under its own copy of the
    /// mop with no extra position traffic. Never touches graffiti scrub progress — that
    /// remains solely the owner's responsibility via <see cref="GraffitiInteractable"/> RPCs.
    /// </summary>
    private IEnumerator RemoteScrubVisualRoutine()
    {
        while (_isScrubbing.Value)
        {
            FindGraffitiInRange(out Collider hitCollider);
            Collider particleCollider = hitCollider ?? FindSurfaceInRange();
            UpdateScrubVisuals(particleCollider);

            yield return null;
        }

        StopScrubVisuals();
        _remoteScrubVisualRoutine = null;
    }

    // ── PickableObject overrides ───────────────────────────────────────────────

    /// <summary>
    /// Called by <see cref="PlayerPickupController"/> when the owner presses LMB.
    /// Activates the UsingTool animation and starts the overlap-sphere scrub loop.
    /// Only runs on the owning client.
    /// </summary>
    /// <summary>LMB scrubs with the mop.</summary>
    public override string GetHeldUseVerb() => Loc.N("Mop");

    public override void OnStartUse()
    {
        base.OnStartUse();

        playerPickupController?.PlayerAnimationController.SetAnimBool(UsingToolAnimBool, true);
        _scrubRoutine = StartCoroutine(ScrubRoutine());

        if (IsOwner) _isScrubbing.Value = true;
    }

    /// <summary>
    /// Called when the owner releases LMB or drops the mop while scrubbing.
    /// Deactivates the animation and stops any active scrub contribution.
    /// </summary>
    public override void OnStopUse()
    {
        base.OnStopUse();

        playerPickupController?.PlayerAnimationController.SetAnimBool(UsingToolAnimBool, false);

        if (_scrubRoutine != null)
        {
            StopCoroutine(_scrubRoutine);
            _scrubRoutine = null;
        }

        StopScrubVisuals();

        // Notify the graffiti that this mop is no longer contributing.
        NotifyStopScrubbing();

        if (IsOwner) _isScrubbing.Value = false;
    }

    // ── Scrub loop ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Failsafe hook from <see cref="PickableObject"/>. <see cref="ScrubRoutine"/> loops on
    /// <c>isUsing</c> and is destroyed outright if this GameObject is deactivated mid-scrub
    /// (stow to inventory, day transition), so its trailing cleanup never runs. Tear the scrub
    /// down here so the mop always comes back to hand in a clean, usable state.
    /// </summary>
    public override void ForceClearUseState()
    {
        base.ForceClearUseState();

        if (_scrubRoutine != null)
        {
            StopCoroutine(_scrubRoutine);
            _scrubRoutine = null;
        }

        StopScrubVisuals();
        NotifyStopScrubbing();

        if (IsOwner) _isScrubbing.Value = false;

        if (playerPickupController != null)
            playerPickupController.PlayerAnimationController.SetAnimBool(UsingToolAnimBool, false);
    }

    private IEnumerator ScrubRoutine()
    {
        while (isUsing)
        {
            Collider hitCollider;
            GraffitiInteractable found = FindGraffitiInRange(out hitCollider);

            // Unity's == operator treats destroyed MonoBehaviours as null, so comparing
            // a destroyed _activeGraffiti against a null found will evaluate correctly.
            if (found != _activeGraffiti)
            {
                // Left the range of the previous graffiti or switched to a different one.
                NotifyStopScrubbing();

                _activeGraffiti = found;

                if (_activeGraffiti != null)
                    _activeGraffiti.StartScrubServerRpc();
            }

            // Position particles at the closest surface point — graffiti takes priority,
            // but any surface collider in range will do.
            Collider particleCollider = hitCollider ?? FindSurfaceInRange();
            UpdateScrubVisuals(particleCollider);

            UpdateSuspectPoke();

            yield return null;
        }

        // Clean up after the loop exits (isUsing became false).
        StopScrubVisuals();
        NotifyStopScrubbing();
        _touchedSuspect = null;
        _scrubRoutine = null;
    }

    // ── Suspect poke ───────────────────────────────────────────────────────────

    /// <summary>
    /// Owner only. If the scrub capsule touches a living suspect, asks the server to play a
    /// cosmetic flinch — no damage, no gore. New contact flinches immediately; sustained contact
    /// re-flinches every <see cref="_suspectFlinchInterval"/> seconds.
    /// </summary>
    private void UpdateSuspectPoke()
    {
        if (!IsOwner) return;

        SuspectCharacter suspect = FindSuspectInRange();
        if (suspect == null)
        {
            _touchedSuspect = null;
            return;
        }

        bool newContact = suspect != _touchedSuspect;
        _touchedSuspect = suspect;

        if (!newContact && Time.time - _lastSuspectFlinchTime < _suspectFlinchInterval)
            return;

        if (suspect.NetworkObject == null) return;

        _lastSuspectFlinchTime = Time.time;
        FlinchSuspectServerRpc(new NetworkObjectReference(suspect.NetworkObject), transform.position);
    }

    private SuspectCharacter FindSuspectInRange()
    {
        if (!IsHeld) return null;

        GetScrubSegment(out Vector3 pointA, out Vector3 pointB);

        int count = (pointB - pointA).sqrMagnitude > 0.000001f
            ? Physics.OverlapCapsuleNonAlloc(pointA, pointB, _scrubRadius, SuspectOverlapBuffer,
                Physics.AllLayers, QueryTriggerInteraction.Collide)
            : Physics.OverlapSphereNonAlloc(pointA, _scrubRadius, SuspectOverlapBuffer,
                Physics.AllLayers, QueryTriggerInteraction.Collide);

        for (int i = 0; i < count; i++)
        {
            Collider col = SuspectOverlapBuffer[i];
            if (col == null || col.transform.IsChildOf(transform)) continue;

            SuspectCharacter suspect = col.GetComponentInParent<SuspectCharacter>();
            if (suspect != null && !suspect.IsDead && !suspect.HasFled)
                return suspect;
        }

        return null;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void FlinchSuspectServerRpc(NetworkObjectReference suspectRef, Vector3 mopPosition)
    {
        if (!suspectRef.TryGet(out NetworkObject suspectObj) || suspectObj == null) return;

        if (Vector3.Distance(suspectObj.transform.position, mopPosition) > MaxSuspectPokeDistance) return;

        SuspectCharacter suspect = suspectObj.GetComponent<SuspectCharacter>();
        if (suspect == null) suspect = suspectObj.GetComponentInChildren<SuspectCharacter>();
        if (suspect != null)
            suspect.PlayFlinch();
    }

    /// <summary>
    /// Repositions/plays (or stops) <see cref="_scrubParticles"/> and <see cref="_scrubAudio"/>
    /// against <paramref name="particleCollider"/>. Shared by the owner's <see cref="ScrubRoutine"/>
    /// and the non-owner <see cref="RemoteScrubVisualRoutine"/> mirror so both compute the exact
    /// same placement logic from their own locally-replicated view of the mop.
    /// </summary>
    private void UpdateScrubVisuals(Collider particleCollider)
    {
        if (particleCollider == null)
        {
            StopScrubVisuals();
            return;
        }

        if (_scrubParticles == null) return;

        // Origin is the point on the mop shaft nearest the contacted surface, so the
        // splash lands under the mop head instead of at the pivot in the player's hand.
        Vector3 origin       = GetShaftContactOrigin(particleCollider);
        Vector3 closestPoint = particleCollider.ClosestPoint(origin);
        Vector3 toSurface    = closestPoint - origin;
        float   dist         = toSurface.magnitude;

        // Raycast from the shaft toward the surface to get the real normal.
        // This correctly handles angled contact (e.g. mopping the floor while
        // holding the handle at an angle), unlike the mop-to-surface approximation.
        // Physics.Raycast alone can return a hit on the mop's OWN collider (_scrubBounds sits
        // right next to — sometimes overlapping — the shaft-to-surface ray, and both layer masks
        // default to "Everything"), which pins the splash to the mop instead of the target
        // surface. RaycastAll + skipping anything under this transform mirrors the same
        // self-filtering FindGraffitiInRange/FindSurfaceInRange already do for the overlap query.
        Vector3 hitPoint      = closestPoint;
        Vector3 surfaceNormal = dist > 0.001f ? -toSurface.normalized : Vector3.up;
        if (dist > 0.001f)
        {
            RaycastHit[] hits = Physics.RaycastAll(origin, toSurface.normalized,
                                                    dist + 0.05f,
                                                    _graffitiLayerMask | _surfaceLayerMask);

            RaycastHit? closestHit = null;
            float closestHitDist = float.MaxValue;
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider.transform.IsChildOf(transform)) continue; // skip the mop itself
                if (hit.distance < closestHitDist)
                {
                    closestHitDist = hit.distance;
                    closestHit = hit;
                }
            }

            if (closestHit.HasValue)
            {
                hitPoint      = closestHit.Value.point;
                surfaceNormal = closestHit.Value.normal;
            }
        }

        _scrubParticles.transform.position = hitPoint;
        if (surfaceNormal != Vector3.zero)
            _scrubParticles.transform.rotation = Quaternion.FromToRotation(Vector3.up, surfaceNormal);
        if (!_scrubParticles.isPlaying)
            _scrubParticles.Play();

        // Audio is driven independently of the particle state: ParticleSystem.Stop() leaves
        // isPlaying true while live particles fade out, so gating audio on !isPlaying meant
        // re-contacting within that window never restarted the (already stopped) loop.
        StartScrubAudio();
    }

    /// <summary>Stops <see cref="_scrubParticles"/> and fades out <see cref="_scrubAudio"/>.</summary>
    private void StopScrubVisuals()
    {
        if (_scrubParticles != null && _scrubParticles.isPlaying)
            _scrubParticles.Stop();
        _scrubAudioTargetVolume = 0f;
    }

    /// <summary>
    /// Fades the scrub loop in. Resumes (rather than restarts) a paused loop so rapid
    /// contact on/off during strokes stays continuous instead of re-triggering the clip's attack.
    /// </summary>
    private void StartScrubAudio()
    {
        if (_scrubAudio == null) return;

        _scrubAudioTargetVolume = _scrubVolume;
        if (_scrubAudio.isPlaying) return;

        if (_scrubAudio.time > 0f)
            _scrubAudio.UnPause();
        else
            _scrubAudio.Play();
    }

    /// <summary>Hard-stops the scrub loop with no fade (used when the mop is disabled).</summary>
    private void StopScrubAudioImmediate()
    {
        _scrubAudioTargetVolume = 0f;
        if (_scrubAudio == null) return;
        _scrubAudio.Stop();
        _scrubAudio.volume = 0f;
    }

    /// <summary>
    /// Sends StopScrub to the current active graffiti and clears the reference.
    /// Null-safe: does nothing if no graffiti is active or if it has been destroyed.
    /// </summary>
    private void NotifyStopScrubbing()
    {
        if (_activeGraffiti != null)
        {
            _activeGraffiti.StopScrubServerRpc();
            _activeGraffiti = null;
        }
    }

    // ── Detection ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Resolves the world-space segment the scrub capsule is swept along: end to end of the mop,
    /// extended past the head by <see cref="_scrubHeadReach"/> and past the handle by
    /// <see cref="_scrubHandleReach"/>. Falls back to a zero-length segment at the pivot (i.e. the
    /// old sphere behaviour) when no bounds collider can be found.
    ///
    /// <paramref name="pointA"/> is always the MOP HEAD end. The head is identified as whichever
    /// end of the bounds box is nearer this transform's pivot, since the mop's pivot sits on the
    /// head — that keeps the directional reach correct no matter how the mop is rotated or which
    /// local axis the model happens to run along.
    /// </summary>
    private void GetScrubSegment(out Vector3 pointA, out Vector3 pointB)
    {
        BoxCollider bounds = ResolveScrubBounds();

        if (bounds == null)
        {
            pointA = pointB = transform.position;
            return;
        }

        Vector3 size   = bounds.size;
        Vector3 centre = bounds.center;

        // Longest local axis of the box = the mop shaft.
        Vector3 localAxis;
        float   localLength;
        if (size.y >= size.x && size.y >= size.z)      { localAxis = Vector3.up;      localLength = size.y; }
        else if (size.x >= size.z)                     { localAxis = Vector3.right;   localLength = size.x; }
        else                                           { localAxis = Vector3.forward; localLength = size.z; }

        Transform t = bounds.transform;
        Vector3 end0 = t.TransformPoint(centre - localAxis * (localLength * 0.5f));
        Vector3 end1 = t.TransformPoint(centre + localAxis * (localLength * 0.5f));

        // The end closest to the pivot is the mop head.
        Vector3 pivot = transform.position;
        bool zeroIsHead = (end0 - pivot).sqrMagnitude <= (end1 - pivot).sqrMagnitude;
        pointA = zeroIsHead ? end0 : end1;   // head
        pointB = zeroIsHead ? end1 : end0;   // handle

        Vector3 delta = pointB - pointA;
        if (delta.sqrMagnitude > 0.000001f)
        {
            Vector3 handleDir = delta.normalized;
            pointA -= handleDir * _scrubHeadReach;
            pointB += handleDir * _scrubHandleReach;
        }
    }

    private BoxCollider ResolveScrubBounds()
    {
        if (_scrubBounds != null) return _scrubBounds;

        if (!_autoScrubBoundsResolved)
        {
            _autoScrubBoundsResolved = true;
            _autoScrubBounds = GetComponent<BoxCollider>();
        }

        return _autoScrubBounds;
    }

    /// <summary>
    /// Overlaps the scrub capsule against <paramref name="layerMask"/>. Degrades to a sphere
    /// overlap when the segment has no length.
    /// </summary>
    private Collider[] OverlapScrubVolume(LayerMask layerMask, out Vector3 pointA, out Vector3 pointB)
    {
        GetScrubSegment(out pointA, out pointB);

        return (pointB - pointA).sqrMagnitude > 0.000001f
            ? Physics.OverlapCapsule(pointA, pointB, _scrubRadius, layerMask)
            : Physics.OverlapSphere(pointA, _scrubRadius, layerMask);
    }

    /// <summary>Closest point on the scrub segment to <paramref name="target"/>.</summary>
    private static Vector3 ClosestPointOnSegment(Vector3 pointA, Vector3 pointB, Vector3 target)
    {
        Vector3 delta = pointB - pointA;
        float   sqLen = delta.sqrMagnitude;
        if (sqLen <= 0.000001f) return pointA;

        float t = Mathf.Clamp01(Vector3.Dot(target - pointA, delta) / sqLen);
        return pointA + delta * t;
    }

    /// <summary>
    /// Point on the mop shaft nearest <paramref name="col"/>. Used as the origin for the contact
    /// raycast and the reference for the particle placement so VFX appear at the part of the mop
    /// actually touching the surface, not at the pivot.
    /// </summary>
    private Vector3 GetShaftContactOrigin(Collider col)
    {
        GetScrubSegment(out Vector3 pointA, out Vector3 pointB);

        // Two iterations converge well enough on the mutually closest pair. Bias from the head end
        // (pointA) so contact resolves at the business end of the mop.
        Vector3 onSegment = ClosestPointOnSegment(pointA, pointB, col.ClosestPoint(pointA));
        onSegment = ClosestPointOnSegment(pointA, pointB, col.ClosestPoint(onSegment));
        return onSegment;
    }

    private GraffitiInteractable FindGraffitiInRange(out Collider hitCollider)
    {
        hitCollider = null;
        if (!IsHeld) return null;

        Collider[] hits = OverlapScrubVolume(_graffitiLayerMask, out _, out _);

        foreach (Collider col in hits)
        {
            if (col.transform.IsChildOf(transform)) continue;

            GraffitiInteractable graffiti = col.GetComponent<GraffitiInteractable>()
                                         ?? col.GetComponentInParent<GraffitiInteractable>();
            if (graffiti != null)
            {
                hitCollider = col;
                return graffiti;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the collider in <see cref="_surfaceLayerMask"/> whose surface point is closest
    /// to the mop shaft, or null if nothing is in range. Used to drive scrub particles on
    /// any surface, not just graffiti.
    /// </summary>
    private Collider FindSurfaceInRange()
    {
        if (!IsHeld) return null;

        Collider[] hits = OverlapScrubVolume(_surfaceLayerMask, out Vector3 pointA, out Vector3 pointB);

        Collider closest = null;
        float closestSqDist = float.MaxValue;

        foreach (Collider col in hits)
        {
            if (col.transform.IsChildOf(transform)) continue;

            Vector3 reference = ClosestPointOnSegment(pointA, pointB, col.ClosestPoint(pointA));
            float sqDist = (col.ClosestPoint(reference) - reference).sqrMagnitude;
            if (sqDist < closestSqDist)
            {
                closestSqDist = sqDist;
                closest = col;
            }
        }

        return closest;
    }

    // ── Editor ─────────────────────────────────────────────────────────────────

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        GetScrubSegment(out Vector3 pointA, out Vector3 pointB);

        // Head end (pointA) in cyan, handle end in a dimmer tone.
        Gizmos.color = new Color(0f, 0.8f, 1f, 0.25f);
        Gizmos.DrawSphere(pointA, _scrubRadius);
        Gizmos.color = new Color(0f, 0.8f, 1f, 1f);
        Gizmos.DrawWireSphere(pointA, _scrubRadius);

        Gizmos.color = new Color(0.4f, 0.5f, 0.6f, 0.15f);
        Gizmos.DrawSphere(pointB, _scrubRadius);
        Gizmos.color = new Color(0.4f, 0.6f, 0.75f, 1f);
        Gizmos.DrawWireSphere(pointB, _scrubRadius);
        Gizmos.DrawLine(pointA, pointB);
    }
#endif
}
