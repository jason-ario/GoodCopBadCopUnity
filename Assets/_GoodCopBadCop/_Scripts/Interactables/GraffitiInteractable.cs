using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A piece of graffiti on a checkpoint wall that is gradually scrubbed off by a <see cref="Mop"/>.
///
/// Scrubbing begins when a <see cref="Mop"/> detects this collider via its overlap sphere while
/// the owner holds LMB. Progress is accumulated server-side and replicated via
/// <see cref="_scrubProgress"/>, which all clients use to drive the renderer's dissolve shader,
/// remapped so that an unfinished scrub always still looks dirty (see <see cref="ApplyScrubVisual"/>).
/// When progress reaches <see cref="_completionThreshold"/> the server notifies the
/// completion callback and despawns.
///
/// Multiple players can scrub simultaneously — each active mop increases the scrub rate.
/// Progress persists if scrubbing is interrupted and resumes from where it left off.
///
/// Prefab requirements:
///   - NetworkObject
///   - Collider (any layer detectable by the Mop's <c>_graffitiLayerMask</c>)
///   - <see cref="_graffitiRenderer"/>: Renderer using a URP material with Transparent surface type
///   - Optional: ParticleSystem child assigned to <see cref="_scrubParticles"/>
/// Must be registered as a Network Prefab in the NetworkManager.
/// </summary>
[RequireComponent(typeof(NetworkObject))]
public class GraffitiInteractable : NetworkBehaviour
{
    [Header("Scrub Settings")]
    [Tooltip("Seconds required to fully scrub this graffiti when a single mop is active.")]
    [SerializeField] private float _scrubDuration = 3f;

    [Tooltip("Scrub progress [0, 1] at which the graffiti is considered cleaned and despawns. " +
             "Lower than 1 so completion fires before requiring a slow final sliver of progress. " +
             "The visual fade is remapped against this value (see Max Visual Dissolve), so an " +
             "unfinished scrub always still looks dirty.")]
    [Range(0.1f, 1f)]
    [SerializeField] private float _completionThreshold = 0.8f;

    [Tooltip("How dissolved this can LOOK at most, right before it completes and despawns. The " +
             "visual is remapped so reaching Completion Threshold shows exactly this much dissolve " +
             "— keeping it well below 1 guarantees a partly-scrubbed splatter still reads as dirty " +
             "instead of looking finished while it still counts against the task. Raise it for a " +
             "smoother finish, lower it if players still walk away from unfinished blood.")]
    [Range(0.1f, 1f)]
    [SerializeField] private float _maxVisualDissolve = 0.65f;

    [Header("Visual")]
    [Tooltip("Renderer whose material alpha is faded as scrub progress increases. " +
             "Assign a material using a URP Lit or Unlit shader with Transparent surface type.")]
    [SerializeField] private Renderer _graffitiRenderer;

    [Header("Compass")]
    [Tooltip("This component is shared by both wall graffiti (CleanGraffitiTask) and purely cosmetic " +
             "blood decals — set this per-prefab so each shows the right colored pip on the " +
             "bottom-of-screen compass while unscrubbed.")]
    [SerializeField] private CompassMarkerCategory _compassCategory = CompassMarkerCategory.Graffiti;

    // ── Networked state ────────────────────────────────────────────────────────

    /// <summary>
    /// Scrub progress in [0, 1]. Written by the server; all clients drive the renderer fade from it.
    /// </summary>
    private NetworkVariable<float> _scrubProgress = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>
    /// When true, this instance's UV-light fluorescent glow is switched off (per-renderer
    /// <c>_UVGlowIntensity</c> = 0 via the MaterialPropertyBlock), so a blood decal reads as plain
    /// red even under the UV flashlight. Server-written — set it BEFORE <c>Spawn()</c> via
    /// <see cref="SetSuppressUVGlow"/> so the value ships in the spawn payload to every peer,
    /// late joiners included. Used for the Follow Trail end-of-trail splatters so they don't look
    /// like the UV-only trail blood.
    /// </summary>
    private NetworkVariable<bool> _suppressUVGlow = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    /// <summary>Server only. Call before spawning to make this instance ignore UV light.</summary>
    public void SetSuppressUVGlow(bool suppress)
    {
        if (NetworkManager != null && NetworkManager.IsListening && !NetworkManager.IsServer) return;
        _suppressUVGlow.Value = suppress;
    }

    /// <summary>Current replicated scrub progress for persistence and late restoration.</summary>
    public float ScrubProgress => _scrubProgress.Value;

    /// <summary>Sets an unfinished piece's progress while rebuilding an authoritative save snapshot.</summary>
    public void RestoreScrubProgress(float progress)
    {
        if (!IsServer) return;
        _scrubProgress.Value = Mathf.Clamp01(progress);
    }

    // ── Scrub completion callback ──────────────────────────────────────────────

    /// <summary>
    /// Optional server-side callback fired when this piece is fully scrubbed.
    /// When assigned, this fires instead of the default <see cref="GraffitiThreat.OnGraffitiScrubbed"/> call,
    /// allowing non-threat systems (e.g. CleanBoothMessTask) to own their own blood splatters.
    /// Set this immediately after spawning the object on the server.
    /// </summary>
    [System.NonSerialized] public System.Action OnScrubCompleted;

    // ── Server-only state ──────────────────────────────────────────────────────

    private int _activeScrubbers;
    private Coroutine _progressCoroutine;

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    private void Awake()
    {
        if (_graffitiRenderer == null)
            Debug.LogWarning($"[GraffitiInteractable] No renderer assigned on '{name}'. Visual fade will not work.", this);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _scrubProgress.OnValueChanged += OnScrubProgressChanged;
        // Apply initial visual in case of a late-joining client.
        ApplyScrubVisual(_scrubProgress.Value);

        // Unscrubbed the moment it exists — every peer registers locally, so a late joiner still
        // sees the compass pip even though it missed the spawn moment on other clients.
        CompassMarkerRegistry.Register(transform, _compassCategory);
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        _scrubProgress.OnValueChanged -= OnScrubProgressChanged;
        CompassMarkerRegistry.Unregister(transform);
    }

    // ── Scrub control (called from Mop) ───────────────────────────────────────

    /// <summary>
    /// Registers one more active mop. Starts the server-side progress coroutine if not already
    /// running and broadcasts the scrub effect to all clients.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void StartScrubServerRpc()
    {
        _activeScrubbers++;

        if (_progressCoroutine == null)
            _progressCoroutine = StartCoroutine(ProgressRoutine());
    }

    /// <summary>
    /// Deregisters one active mop. Stops the progress coroutine when no mops remain active.
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void StopScrubServerRpc()
    {
        _activeScrubbers = Mathf.Max(0, _activeScrubbers - 1);

        if (_activeScrubbers == 0 && _progressCoroutine != null)
        {
            StopCoroutine(_progressCoroutine);
            _progressCoroutine = null;
        }
    }

    // ── Progress coroutine (server only) ──────────────────────────────────────

    private IEnumerator ProgressRoutine()
    {
        while (_scrubProgress.Value < _completionThreshold)
        {
            // Progress rate scales with the number of active mops.
            float rate = _activeScrubbers / _scrubDuration;
            _scrubProgress.Value = Mathf.Clamp01(_scrubProgress.Value + rate * Time.deltaTime);
            yield return null;
        }

        _progressCoroutine = null;

        if (OnScrubCompleted != null)
            OnScrubCompleted.Invoke();
        else
            GraffitiThreat.Instance?.OnGraffitiScrubbed();

        NetworkObject.Despawn(destroy: true);
    }

    // ── Visual ─────────────────────────────────────────────────────────────────

    private const string ScrubProgressProperty = "_ScrubProgress";
    private const string UVGlowIntensityProperty = "_UVGlowIntensity";

    private void OnScrubProgressChanged(float previous, float current)
    {
        ApplyScrubVisual(current);
    }

    /// <summary>
    /// Pushes the current scrub progress into the renderer's <see cref="MaterialPropertyBlock"/>.
    /// The graffiti material must use the <c>GoodCopBadCop/GraffitiScrub</c> shader,
    /// which dissolves the texture in organic chunks as <c>_ScrubProgress</c> rises from 0 to 1.
    ///
    /// Progress is remapped so that <see cref="_completionThreshold"/> displays as
    /// <see cref="_maxVisualDissolve"/>: an abandoned scrub can therefore never look finished. This
    /// used to pass the raw value straight through, which meant a splatter left at 70% progress
    /// looked 70% gone — players read that as clean, walked away, and reported that cleaning blood
    /// hadn't registered when the task still (correctly) required it.
    /// </summary>
    private void ApplyScrubVisual(float progress)
    {
        if (_graffitiRenderer == null) return;

        float visual = _completionThreshold > 0f
            ? Mathf.Clamp01(progress / _completionThreshold) * _maxVisualDissolve
            : progress;

        // MaterialPropertyBlock avoids creating a new material instance per renderer.
        MaterialPropertyBlock block = new MaterialPropertyBlock();
        _graffitiRenderer.GetPropertyBlock(block);
        block.SetFloat(ScrubProgressProperty, visual);
        if (_suppressUVGlow.Value)
            block.SetFloat(UVGlowIntensityProperty, 0f);
        _graffitiRenderer.SetPropertyBlock(block);
    }

    // ── Effects ────────────────────────────────────────────────────────────────
    // Scrub VFX and audio are driven locally by the Mop component.
}
