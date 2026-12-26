using Unity.Netcode;
using System.Collections.Generic;
using UnityEngine;

public class ExamPage : FolderItem
{
    // Built dynamically at runtime by BuildChecklistFromCategory — no longer wired in the
    // Inspector. Kept as a plain (non-serialized) field so all existing index-based logic
    // (sorting, bitmask, lock states) works unchanged against whatever was just spawned.
    private ChecklistItem[] _checklistItems;
    private ExamNotebook notebook;
    private int pageIndex;
    public Animator pageAnimator;
    public bool IsChecking => notebook.IsChecking;
    public bool isRippedOut;
    [SerializeField] private GameObject container;

    /// <summary>
    /// Pages are runtime children of an <see cref="ExamNotebook"/>, which saves their used/remaining
    /// state itself. Every page also shares the same "Name(Clone)" save id, so persisting them made
    /// a filed page's despawn write a tombstone that despawned a random fresh page on load.
    /// </summary>
    public override bool IsPersistedInSave => false;

    [Header("Dynamic Checklist Item Spawning")]
    /// <summary>The base "Checklist Item" prefab instantiated per anomaly at runtime.</summary>
    [SerializeField] private ChecklistItem checklistItemPrefab;

    /// <summary>Parent transform new checklist items are instantiated under (the page's "Exam Notebook Contents" child).</summary>
    [SerializeField] private Transform checklistItemsParent;

    /// <summary>Local position of the first (top-most) checklist item slot, just below the header.</summary>
    [SerializeField] private Vector3 checklistItemStartLocalPosition = new Vector3(-0.016f, -0.478f, 0.019f);

    /// <summary>Distance in local space, per slot, moving from one checklist item to the next one down the page.</summary>
    [SerializeField] private float checklistItemSpacingY = 0.1397143f;

    /// <summary>
    /// Total number of printed checklist lines on the page artwork (the largest anomaly
    /// category size across the progression asset — currently Documentation/Vitals/Behavior/
    /// Supernatural all have 7). No longer used to compute slot positions (items now fill
    /// straight down from checklistItemStartLocalPosition), but kept for reference/tooling.
    /// </summary>
    [SerializeField] private int checklistTotalSlotCount = 7;

    /// <summary>Local rotation (Euler, degrees) applied to every spawned checklist item.</summary>
    [SerializeField] private Vector3 checklistItemLocalRotationEuler = new Vector3(0f, 0f, 90f);

    /// <summary>Local scale applied to every spawned checklist item.</summary>
    [SerializeField] private Vector3 checklistItemLocalScale = new Vector3(0.08675341f, 0.930651f, 0.09206503f);

    // ── RenderTexture overlay system ─────────────────────────────────────────
    /// <summary>
    /// Visual-side checklist items, resolved from _checklistItems at Awake.
    /// Each ChecklistVisual lives on the same GameObject as its ChecklistItem.
    /// </summary>
    private ChecklistVisual[] _visualItems;

    /// <summary>The orthographic camera inside Exam Notebook Contents that renders to the RT.</summary>
    [SerializeField] private Camera _checklistCamera;

    /// <summary>The MeshRenderer on Plane.002 whose material exposes _OverlayMap.</summary>
    [SerializeField] private SkinnedMeshRenderer _paperRenderer;

    /// <summary>
    /// Project-asset RenderTexture used as a descriptor template. A runtime clone is created
    /// per page instance so each page gets a unique RT with the exact same GPU flags as the
    /// asset (depth format, color format, MSAA, etc.) — avoiding URP DBuffer assertion failures
    /// that occur when descriptor properties are incomplete on hand-constructed RenderTextures.
    /// </summary>
    [SerializeField] private RenderTexture _renderTextureTemplate;

    /// <summary>
    /// How long the checklist camera stays active after a checkbox state change.
    /// Must cover Checkbox.WaitAndShowCheckmark's 0.15 s delay before the checkmark GameObject
    /// is even activated, PLUS the full "Cross Drawn In" Animator clip length (~0.5167 s) that
    /// starts playing once it is — i.e. at least ~0.667 s end-to-end from the click — plus a
    /// small margin so the last frames of the draw are never cut off (see Checkbox.cs and
    /// X.controller's "Cross Drawn In" state).
    /// </summary>
    [SerializeField] private float _drawAnimationDuration = 0.85f;

    private static readonly int OverlayMapProperty = Shader.PropertyToID("_OverlayMap");

    private RenderTexture _renderTexture;
    private Material _paperMaterialInstance;
    private Coroutine _snapshotCoroutine;

    /// <summary>
    /// All currently-enabled ExamPage instances, used by <see cref="SnapshotRoutine"/> to
    /// temporarily hide sibling pages' checklist artwork so this page's checklist camera —
    /// which culls by the shared HiddenUI layer only, not by which page owns the content —
    /// never picks up a neighboring page's checklist items when pages are physically close
    /// together (stacked in a notebook, or two players standing near each other). Only
    /// renderers are toggled here, never colliders or transforms, so click raycasting on
    /// checkboxes is completely unaffected.
    /// </summary>
    private static readonly List<ExamPage> _activePages = new List<ExamPage>();

    /// <summary>
    /// The single page currently allowed to have its checklist camera open, or null if none.
    /// Every checklist camera on every page culls by the SAME shared "HiddenUI" layer — a
    /// page's own camera has no way to distinguish its own checklist items from a sibling's
    /// except by that sibling's renderers being temporarily disabled (see BeginSnapshot below).
    /// ExamNotebook.SnapshotAllPages already sequences captures within one notebook, but a page
    /// already filed into a folder, or a page belonging to a completely different notebook, is
    /// never part of that sequencing — and both stay "active" (isActiveAndEnabled) indefinitely
    /// once filed, so they remain forever eligible to start their own capture at any time (e.g.
    /// a bitmask replication, ExamNotebook.OnDayStarted's daily re-render, or another checkbox
    /// click elsewhere). If two such unrelated pages' capture windows ever overlapped even
    /// briefly, each one's camera could bake a few frames of the OTHER's checklist items into
    /// its own RenderTexture — showing up as random parts of the page, or whole items, going
    /// blank or wrong for a moment. This gate makes "only one page's checklist camera is ever
    /// open at a time" a scene-wide invariant instead of a per-notebook one, closing that race
    /// regardless of which two pages happen to collide.
    /// </summary>
    private static ExamPage _currentlyCapturing;

    /// <summary>True while this page's checklist camera is actively capturing a snapshot.</summary>
    private bool _isSnapshotting;

    /// <summary>Peers this page's current/most-recent snapshot has requested be hidden.</summary>
    private readonly List<ExamPage> _peersHiddenByThisSnapshot = new List<ExamPage>();

    /// <summary>
    /// How many other pages currently want THIS page's checklist renderers hidden. Reference
    /// counted (rather than a plain bool) so overlapping hide requests from multiple
    /// simultaneously-snapshotting peers can never restore visibility early.
    /// </summary>
    private int _hideRequestCount;
    private Renderer[] _checklistRenderersCache;
    private bool[] _preHideRendererEnabledStates;

    /// <summary>
    /// Original local positions of each checklist item captured at Awake.
    /// Used as the position pool when re-sorting by lock state so repeated
    /// calls to RefreshLockStates always produce a consistent result.
    /// </summary>
    private Vector3[] _originalItemPositions;

    /// <summary>
    /// Tracks the last interactable state applied by SetChecklistInteractable so that
    /// RefreshLockStates can re-apply the correct state rather than relying on the
    /// transient IsChecking animation flag.
    /// </summary>
    private bool _checklistInteractable;
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Master switch for the RenderTexture-camera compositing system. When true (default,
    /// existing behavior), checklist items live on a hidden culling layer and are only ever
    /// seen through <see cref="_checklistCamera"/>'s capture baked into the paper's overlay
    /// material — the whole Snapshot/BeginSnapshot/live-capture machinery in this file. When
    /// false, none of that runs: checklist items are left on their own prefab-authored layer so
    /// they render directly and normally in the world (a simple always-visible "canvas" of
    /// checklist items), and every capture/snapshot call in this file becomes a no-op. Flip this
    /// off to bypass the RT system entirely while a simpler direct-render setup is configured
    /// by hand on the prefab.
    /// </summary>
    [SerializeField] private bool _useRenderTextureSystem = true;

    protected override void Awake()
    {
        // MUST run before base.Awake(): Interactable.Awake() enables this object's HighlightEffect,
        // which immediately scans _paperRenderer.sharedMaterials and caches whatever material is
        // assigned at that moment as the "original" material to restore whenever highlighting turns
        // off (e.g. Highlight(false) when a player stops hovering/holding this page — which is
        // exactly what happens right after a page is filed into a folder). If SetupRenderTexture()
        // ran after base.Awake(), HighlightEffect would cache the paper's plain default material
        // (no RT bound yet), and every subsequent un-highlight would silently revert the renderer
        // back to that stale cached material — wiping the checklist RenderTexture overlay and
        // leaving the page looking blank, even though the RT itself still has the correct content.
        // Running this first guarantees HighlightEffect only ever sees/caches the per-instance,
        // RT-bound material, so restoring "the original" always restores the correct one.
        if (_useRenderTextureSystem)
            SetupRenderTexture();
        base.Awake();
    }

    /// <summary>
    /// Resolves each ChecklistVisual from the same GameObject as its ChecklistItem,
    /// eliminating the need for a separate serialized array.
    /// </summary>
    private void CacheVisualItems()
    {
        if (_checklistItems == null || _checklistItems.Length == 0)
        {
            _visualItems = System.Array.Empty<ChecklistVisual>();
            return;
        }

        _visualItems = new ChecklistVisual[_checklistItems.Length];
        for (int i = 0; i < _checklistItems.Length; i++)
        {
            if (_checklistItems[i] != null)
                _visualItems[i] = _checklistItems[i].GetComponent<ChecklistVisual>();
        }
    }

    /// <summary>
    /// Snapshots the initial local positions of all checklist items so that
    /// RefreshLockStates can always sort from a consistent baseline rather than
    /// operating on already-sorted positions from a previous call.
    /// </summary>
    private void CacheOriginalItemPositions()
    {
        if (_checklistItems == null)
        {
            _originalItemPositions = System.Array.Empty<Vector3>();
            return;
        }

        _originalItemPositions = new Vector3[_checklistItems.Length];
        for (int i = 0; i < _checklistItems.Length; i++)
        {
            if (_checklistItems[i] != null)
                _originalItemPositions[i] = _checklistItems[i].transform.localPosition;
        }
    }

    /// <summary>
    /// Creates a unique RenderTexture for this page instance, assigns it to the checklist
    /// camera, and stamps it onto a new material instance so pages never share RT output.
    /// </summary>
    private void SetupRenderTexture()
    {
        if (_checklistCamera == null || _paperRenderer == null)
        {
            Debug.LogWarning($"[ExamPage] SetupRenderTexture: '{name}' is missing _checklistCamera or _paperRenderer — this page will keep rendering the shared default checklist texture instead of a unique per-instance one, which can make its checklist appear to show another page's content.");
            return;
        }

        if (_paperRenderer.sharedMaterials.Length < 2)
        {
            Debug.LogWarning($"[ExamPage] SetupRenderTexture: '{name}' has fewer than 2 material slots on its paper renderer — cannot create a unique overlay material instance, so this page will keep rendering the shared default checklist texture instead of a unique per-instance one.");
            return;
        }

        // Clone the descriptor from the project-asset template so the runtime RT inherits all
        // GPU flags (depth format, color format, MSAA, etc.) that URP's DBuffer/Decal pass
        // requires. Constructing a RenderTexture with a partial descriptor (e.g. depth=0,
        // ARGB32) omits flags that the asset importer sets, causing an assertion in
        // DBufferRenderPass.Setup when the camera becomes active.
        RenderTextureDescriptor desc = _renderTextureTemplate != null
            ? _renderTextureTemplate.descriptor
            : new RenderTextureDescriptor(1024, 1024, RenderTextureFormat.Default, 24);

        _renderTexture = new RenderTexture(desc)
        {
            name = $"ChecklistRT_{GetEntityId()}",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        _renderTexture.Create();

        _checklistCamera.targetTexture = _renderTexture;

        // Create a per-instance material so pages don't share the same texture slot.
        // _OverlayMap_ST (tiling/offset) is intentionally inherited from the shared material.
        _paperMaterialInstance = new Material(_paperRenderer.sharedMaterials[1]);
        _paperMaterialInstance.SetTexture(OverlayMapProperty, _renderTexture);

        Material[] newSlots = new Material[_paperRenderer.sharedMaterials.Length];
        for (int i = 0; i < newSlots.Length; i++)
            newSlots[i] = _paperMaterialInstance;
        _paperRenderer.materials = newSlots;

        // Camera starts inactive — only enabled briefly when snapshotting.
        _checklistCamera.gameObject.SetActive(false);
    }

    /// <summary>
    /// Enables the checklist camera for one frame so it writes the current visual state
    /// into the RenderTexture, then deactivates it. Restarts if called while already running.
    /// Called by ExamNotebook after SetPagesActive(true) so the RT is populated on every
    /// client that just activated the page (e.g. picked up from a supply box).
    /// </summary>
    /// <summary>
    /// Auto-populates this page's checklist by instantiating a fresh "Checklist Item" for every
    /// anomaly in <paramref name="categoryName"/>'s progression list, instead of relying on
    /// hand-authored, pre-placed slots baked into the prefab (which drifted out of sync and could
    /// leave stray/duplicate items behind). Called by ExamNotebook right before
    /// <see cref="InitializeChecklistIndices"/> whenever a notebook spawns its pages, so every
    /// page always reflects the current category's anomaly list with exactly the items it needs —
    /// no more, no less.
    ///
    /// Any previously spawned items (e.g. from a prior call) are destroyed first so repeated
    /// calls never produce duplicates. Items are laid out top-to-bottom in the progression
    /// asset's authored order using the page's configured start position/spacing. Locked/unlocked
    /// visibility and sorting is applied afterwards by InitializeChecklistIndices → RefreshLockStates,
    /// which already reads unlocked state from AnomalyUnlockManager.
    /// </summary>
    public void BuildChecklistFromCategory(string categoryName)
    {
        ClearChecklistItems();

        if (checklistItemPrefab == null)
        {
            Debug.LogWarning($"[ExamPage] BuildChecklistFromCategory: '{name}' has no checklistItemPrefab assigned — no checklist items were spawned.");
            return;
        }

        if (string.IsNullOrEmpty(categoryName))
        {
            Debug.LogWarning($"[ExamPage] BuildChecklistFromCategory: '{name}' has no categoryName assigned on its ExamNotebook — no checklist items were spawned.");
            return;
        }

        if (AnomalyUnlockManager.Instance == null)
        {
            Debug.LogWarning($"[ExamPage] BuildChecklistFromCategory: no AnomalyUnlockManager.Instance in the scene — no checklist items were spawned on '{name}'.");
            return;
        }

        string[] anomalyNames = AnomalyUnlockManager.Instance.GetAnomalyTypeNamesForCategory(categoryName);
        Transform parent = checklistItemsParent != null ? checklistItemsParent : transform;

        _checklistItems = new ChecklistItem[anomalyNames.Length];
        for (int i = 0; i < anomalyNames.Length; i++)
        {
            ChecklistItem item = Instantiate(checklistItemPrefab, parent);
            item.name = $"Checklist Item {i}";
            // Only force onto the checklist camera's hidden culling layer when the RenderTexture
            // system is actually in use — with it disabled, items should stay on whatever layer
            // they're authored with on the prefab so they render directly and normally.
            if (_useRenderTextureSystem)
                item.gameObject.layer = parent.gameObject.layer;

            // checklistItemStartLocalPosition is the top-most printed line, shared by every
            // page regardless of category. Fill downward from there so the checklist always
            // starts right below the header (instead of bottom-anchoring and leaving a gap
            // under the header for categories with fewer than checklistTotalSlotCount
            // anomalies): the first anomaly (i == 0) goes in the top-most slot, and each
            // subsequent anomaly moves one slot down toward the bottom of the page, leaving
            // any unused slots empty at the bottom.
            Transform t = item.transform;
            t.localPosition = checklistItemStartLocalPosition + new Vector3(0f, i * checklistItemSpacingY, 0f);
            t.localRotation = Quaternion.Euler(checklistItemLocalRotationEuler);
            t.localScale = checklistItemLocalScale;

            item.SetExamPage(this);
            item.SetAnomalyTypeName(anomalyNames[i]);

            _checklistItems[i] = item;
        }

        CacheVisualItems();
        CacheOriginalItemPositions();

        // Render immediately once the checklist is populated, rather than waiting for the first
        // bitmask apply/interaction — otherwise a freshly spawned page can sit with a stale/blank
        // RenderTexture (whatever it had before ClearChecklistItems ran) until something else
        // happens to trigger a capture.
        SnapshotChecklist();
    }

    /// <summary>Destroys any checklist items previously spawned by BuildChecklistFromCategory.</summary>
    private void ClearChecklistItems()
    {
        if (_checklistItems == null) return;

        foreach (ChecklistItem item in _checklistItems)
        {
            if (item != null)
                Destroy(item.gameObject);
        }

        _checklistItems = null;
    }

    /// <summary>
    /// Fires this page's capture immediately, restarting it if one is already in flight.
    /// Used for checkbox clicks, where only the one currently-interactable page can ever be
    /// clicked, so there is no sibling to overlap with. For whole-notebook batches (init,
    /// pickup) ExamNotebook instead calls this once per page and polls <see cref="IsCapturing"/>
    /// before moving to the next, so every page's capture is strictly sequenced and none can
    /// overlap with a sibling's.
    /// </summary>
    public void SnapshotChecklist()
    {
        if (!_useRenderTextureSystem) return;
        if (_checklistCamera == null) return;
        // While this page is the live/active page a player is currently using, its camera is
        // already continuously open (see BeginLiveRender) — every frame already reflects the
        // latest state, so a one-shot burst capture would just fight the live loop for the gate.
        if (_liveCaptureRequested) return;
        RestartCapture();
    }

    /// <summary>
    /// True while this page's checklist camera has an open capture window. ExamNotebook polls
    /// this (rather than yielding on the underlying Coroutine handle directly, which would hang
    /// forever if this page were disabled mid-capture — Unity silently kills the coroutine
    /// without ever resolving a handle someone else is yielding on) to know when it's safe to
    /// start the next page's capture in a sequenced batch.
    /// </summary>
    public bool IsCapturing => _snapshotCoroutine != null;

    /// <summary>
    /// StopCoroutine aborts the coroutine immediately — any code after a "yield return"
    /// (including the restore step that un-hides peers requested by BeginSnapshot) never runs.
    /// EndSnapshot is called explicitly here so an interrupted capture can never permanently
    /// strand a peer's checklist renderers in the hidden state. Every page calls this twice
    /// during initialization (RefreshLockStates, then ApplyBitmask), so this interruption path
    /// runs routinely, not just on edge cases.
    /// </summary>
    private void RestartCapture()
    {
        if (_snapshotCoroutine != null)
        {
            StopCoroutine(_snapshotCoroutine);
            _snapshotCoroutine = null;
            if (_currentlyCapturing == this)
                _currentlyCapturing = null;
            EndSnapshot();
        }

        _snapshotCoroutine = StartCoroutine(SnapshotRoutine());
    }

    /// <summary>True while a player is actively using this page (see SetChecklistInteractable), keeping its checklist camera continuously open instead of a fixed-duration burst.</summary>
    private bool _liveCaptureRequested;
    private Coroutine _liveCaptureCoroutine;

    /// <summary>
    /// Keeps this page's checklist camera open indefinitely rather than for a fixed duration —
    /// used whenever a player has this page's notebook open on this page, since that is exactly
    /// when checkbox state can change (draws, ticks) and every change needs to reach the
    /// RenderTexture live, not just whatever the fixed _drawAnimationDuration window happened to
    /// catch. Safe to call repeatedly; a no-op while already live.
    /// </summary>
    private void BeginLiveRender()
    {
        if (!_useRenderTextureSystem) return;
        if (_checklistCamera == null || _liveCaptureRequested) return;
        _liveCaptureRequested = true;

        // A one-shot burst capture may already be mid-flight (e.g. from a bitmask update that
        // landed the instant before this page became the active page) — stop it cleanly so it
        // doesn't fight the live loop for the gate/peer-hide state.
        if (_snapshotCoroutine != null)
        {
            StopCoroutine(_snapshotCoroutine);
            _snapshotCoroutine = null;
            if (_currentlyCapturing == this)
                _currentlyCapturing = null;
            EndSnapshot();
        }

        _liveCaptureCoroutine = StartCoroutine(LiveCaptureRoutine());
    }

    /// <summary>Stops continuous live capture started by BeginLiveRender. Safe to call even if not currently live.</summary>
    private void EndLiveRender()
    {
        _liveCaptureRequested = false;

        if (_liveCaptureCoroutine != null)
        {
            StopCoroutine(_liveCaptureCoroutine);
            _liveCaptureCoroutine = null;
            if (_currentlyCapturing == this)
                _currentlyCapturing = null;
            EndSnapshot();
        }
    }

    private System.Collections.IEnumerator LiveCaptureRoutine()
    {
        float gateWaitElapsed = 0f;
        while (_currentlyCapturing != null && _currentlyCapturing != this)
        {
            gateWaitElapsed += Time.unscaledDeltaTime;
            if (gateWaitElapsed >= _gateWaitTimeoutSeconds)
            {
                Debug.LogWarning($"[ExamPage] LiveCaptureRoutine: '{name}' timed out waiting on a stuck checklist capture gate held by '{(_currentlyCapturing != null ? _currentlyCapturing.name : "null")}' — forcing it clear so this page's live capture can start.");
                _currentlyCapturing = null;
                break;
            }
            yield return null;
        }

        _currentlyCapturing = this;
        BeginSnapshot();
        _checklistCamera.gameObject.SetActive(true);

        while (_liveCaptureRequested)
            yield return null;

        EndSnapshot();
        _liveCaptureCoroutine = null;
        if (_currentlyCapturing == this)
            _currentlyCapturing = null;
    }

    /// <summary>
    /// Safety ceiling for how long a page will wait on the scene-wide <see cref="_currentlyCapturing"/>
    /// gate before forcing it clear. Comfortably longer than one full <see cref="_drawAnimationDuration"/>
    /// cycle (the longest a well-behaved holder should ever hold the gate), so it never fires during
    /// normal sequencing — only if a holder is stuck (e.g. despawned/destroyed without releasing, or a
    /// multi-notebook/late-join race left the gate pointing at a page that will never call EndSnapshot).
    /// Without this, one stuck holder silently deadlocks every checklist camera in the scene for that
    /// client forever — matching reports of later pages never rendering and a player's own checkmark
    /// draws skipping straight to the finished state (their camera opened too late or never, so only
    /// the very last frame — or none at all — ever reached the RenderTexture).
    /// </summary>
    private const float _gateWaitTimeoutSeconds = 2f;

    private System.Collections.IEnumerator SnapshotRoutine()
    {
        // Wait for the scene-wide gate — see _currentlyCapturing's doc comment above.
        float gateWaitElapsed = 0f;
        while (_currentlyCapturing != null && _currentlyCapturing != this)
        {
            gateWaitElapsed += Time.unscaledDeltaTime;
            if (gateWaitElapsed >= _gateWaitTimeoutSeconds)
            {
                Debug.LogWarning($"[ExamPage] SnapshotRoutine: '{name}' timed out waiting on a stuck checklist capture gate held by '{(_currentlyCapturing != null ? _currentlyCapturing.name : "null")}' — forcing it clear so this page's capture can proceed.");
                _currentlyCapturing = null;
                break;
            }
            yield return null;
        }

        _currentlyCapturing = this;
        BeginSnapshot();
        _checklistCamera.gameObject.SetActive(true);
        yield return new WaitForSeconds(_drawAnimationDuration);
        EndSnapshot();
        _snapshotCoroutine = null;
        if (_currentlyCapturing == this)
            _currentlyCapturing = null;
    }

    /// <summary>
    /// Requests that every OTHER active page's checklist renderers be hidden for the duration
    /// of this page's capture, so this page's checklist camera — which culls by a layer shared
    /// across all pages — can only ever see its own content. Pages already mid-snapshot are
    /// skipped so two pages capturing at the same instant never blind each other.
    /// </summary>
    private void BeginSnapshot()
    {
        // Defensive self-heal: this page is about to render its OWN checklist items, so they must
        // be visible to its own camera regardless of any prior state. If this page was ever hidden
        // as a PEER by another page's capture (see RequestHideChecklistRenderers) and that hide was
        // ever left unreleased — e.g. mismatched request/release pairing, or this page's GameObject
        // was deactivated/reactivated while hidden (OnEnable never resets _hideRequestCount or
        // restores cached renderer states) — its checklist item renderers would stay disabled
        // forever with no other code path ever noticing, since BeginSnapshot only ever hides
        // OTHER pages, never restores itself. That leaves a page whose checkbox states are all
        // correctly applied (ApplyCheckedState still runs fine) but whose checklist camera is
        // capturing nothing but disabled renderers — a blank RenderTexture with all the underlying
        // data intact, matching reports of "the elements are there but the render is blank."
        if (_hideRequestCount != 0)
        {
            Debug.LogWarning($"[ExamPage] BeginSnapshot: '{name}' had a stale hide count ({_hideRequestCount}) on itself right before capturing its own checklist — forcing it clear so its own items are visible to its own camera.");
            _hideRequestCount = 0;
            if (_checklistRenderersCache != null && _preHideRendererEnabledStates != null)
            {
                for (int i = 0; i < _checklistRenderersCache.Length; i++)
                {
                    if (_checklistRenderersCache[i] != null)
                        _checklistRenderersCache[i].enabled = _preHideRendererEnabledStates[i];
                }
            }
            _checklistRenderersCache = null;
            _preHideRendererEnabledStates = null;
        }
        else if (checklistItemsParent != null)
        {
            // Even with a "clean" count of 0, be defensive about individual renderers that may
            // have been left disabled by some other path — force every checklist renderer visible
            // right before this page captures itself.
            foreach (Renderer r in checklistItemsParent.GetComponentsInChildren<Renderer>(true))
            {
                if (r != null && !r.enabled)
                    r.enabled = true;
            }
        }

        _isSnapshotting = true;
        _peersHiddenByThisSnapshot.Clear();

        for (int i = 0; i < _activePages.Count; i++)
        {
            ExamPage peer = _activePages[i];
            if (peer == null || peer == this || peer._isSnapshotting) continue;

            peer.RequestHideChecklistRenderers();
            _peersHiddenByThisSnapshot.Add(peer);
        }

        int checklistItemCount = _checklistItems != null ? _checklistItems.Length : -1;
        Debug.Log($"[ExamPage] BeginSnapshot: '{name}' capturing. activePages={_activePages.Count} peersHidden={_peersHiddenByThisSnapshot.Count} checklistItems={checklistItemCount} cameraEnabled={(_checklistCamera != null ? _checklistCamera.gameObject.activeSelf.ToString() : "null")} rt={(_renderTexture != null ? _renderTexture.GetEntityId().ToString() : "null")}");
    }

    /// <summary>
    /// Turns this page's checklist camera off and releases every peer hide request this
    /// snapshot made. Called both on normal completion and when a new snapshot interrupts an
    /// in-flight one, so a request/release pair is guaranteed regardless of coroutine lifetime.
    /// </summary>
    private void EndSnapshot()
    {
        if (_checklistCamera != null)
            _checklistCamera.gameObject.SetActive(false);

        for (int i = 0; i < _peersHiddenByThisSnapshot.Count; i++)
        {
            if (_peersHiddenByThisSnapshot[i] != null)
                _peersHiddenByThisSnapshot[i].ReleaseHideChecklistRenderers();
        }
        _peersHiddenByThisSnapshot.Clear();

        _isSnapshotting = false;
    }

    /// <summary>
    /// Reference-counted: caches each renderer's real enabled state and disables it only on the
    /// first request, so nested/overlapping requests from multiple simultaneous peers can never
    /// restore visibility before every requester has released. Never touches colliders or
    /// transforms, so checkbox click raycasting is unaffected.
    /// </summary>
    private void RequestHideChecklistRenderers()
    {
        if (_hideRequestCount == 0)
        {
            _checklistRenderersCache = checklistItemsParent != null
                ? checklistItemsParent.GetComponentsInChildren<Renderer>(true)
                : System.Array.Empty<Renderer>();
            _preHideRendererEnabledStates = new bool[_checklistRenderersCache.Length];

            for (int i = 0; i < _checklistRenderersCache.Length; i++)
            {
                if (_checklistRenderersCache[i] == null) continue;
                _preHideRendererEnabledStates[i] = _checklistRenderersCache[i].enabled;
                _checklistRenderersCache[i].enabled = false;
            }
        }

        _hideRequestCount++;
    }

    /// <summary>Releases one hide request; only restores renderers once every requester has released.</summary>
    private void ReleaseHideChecklistRenderers()
    {
        if (_hideRequestCount <= 0) return;

        _hideRequestCount--;
        if (_hideRequestCount > 0 || _checklistRenderersCache == null) return;

        for (int i = 0; i < _checklistRenderersCache.Length; i++)
        {
            if (_checklistRenderersCache[i] != null)
                _checklistRenderersCache[i].enabled = _preHideRendererEnabledStates[i];
        }

        _checklistRenderersCache = null;
        _preHideRendererEnabledStates = null;
    }

    private void OnEnable()
    {
        AnomalyUnlockManager.OnAnomalyUnlocked += OnAnomalyUnlocked;
        _activePages.Add(this);

        // Pages are deactivated while stowed, delivered in a supply box, or hidden for the
        // guidebook, so they miss any OnAnomalyUnlocked fired in that window. Remote clients rely
        // entirely on those runtime unlocks (they never read the save), so re-sync here — but only
        // when something actually changed, to avoid an extra overlapping snapshot on every enable.
        if (HasStaleLockStates())
            RefreshLockStates();
    }

    /// <summary>True when any checklist item's applied lock state no longer matches AnomalyUnlockManager.</summary>
    private bool HasStaleLockStates()
    {
        if (_checklistItems == null || AnomalyUnlockManager.Instance == null) return false;

        foreach (ChecklistItem item in _checklistItems)
        {
            if (item == null) continue;
            bool shouldBeLocked = !AnomalyUnlockManager.Instance.IsAnomalyUnlocked(item.AnomalyTypeName);
            if (item.IsLocked != shouldBeLocked) return true;
        }
        return false;
    }

    private void OnDisable()
    {
        AnomalyUnlockManager.OnAnomalyUnlocked -= OnAnomalyUnlocked;
        _activePages.Remove(this);

        // If this page was mid-snapshot when disabled, release any peers it was hiding so they
        // don't get stranded. If other pages currently have THIS page hidden, leave that alone —
        // their own EndSnapshot will release it, and this page is inactive/invisible anyway.
        if (_snapshotCoroutine != null)
        {
            _snapshotCoroutine = null;
            if (_currentlyCapturing == this)
                _currentlyCapturing = null;
            EndSnapshot();
        }

        if (_liveCaptureCoroutine != null)
        {
            _liveCaptureRequested = false;
            _liveCaptureCoroutine = null;
            if (_currentlyCapturing == this)
                _currentlyCapturing = null;
            EndSnapshot();
        }
    }

    private void OnAnomalyUnlocked(string typeName)
    {
        // Re-evaluate all lock states and re-sort; at least one item may have changed.
        RefreshLockStates();
    }

    public override void OnDestroy()
    {
        if (_renderTexture != null)
        {
            _renderTexture.Release();
            Destroy(_renderTexture);
        }

        if (_paperMaterialInstance != null)
            Destroy(_paperMaterialInstance);
        base.OnDestroy();
    }

    // ── Lock-state management ─────────────────────────────────────────────────

    /// <summary>
    /// Queries <see cref="AnomalyUnlockManager"/> for every checklist item, applies the
    /// locked/unlocked visual state, re-sorts positions so locked items appear at the bottom,
    /// and re-applies the current exam interactable state so newly-unlocked items become
    /// clickable immediately when the exam is already active.
    /// Called on network spawn and whenever <see cref="AnomalyUnlockManager.OnAnomalyUnlocked"/> fires.
    /// </summary>
    public void RefreshLockStates()
    {
        if (_checklistItems == null || _checklistItems.Length == 0) return;

        bool[] lockedStates = new bool[_checklistItems.Length];
        for (int i = 0; i < _checklistItems.Length; i++)
        {
            if (_checklistItems[i] == null) continue;

            bool locked = AnomalyUnlockManager.Instance != null
                && !AnomalyUnlockManager.Instance.IsAnomalyUnlocked(_checklistItems[i].AnomalyTypeName);

            lockedStates[i] = locked;
            _checklistItems[i].ApplyLockState(locked);
        }

        SortChecklistByLockState(lockedStates);

        // Re-sync interactable state so newly-unlocked items can be clicked
        // if the exam is already open, and locked items remain blocked.
        // Use _checklistInteractable (last value set by ApplyCurrentPage) rather than
        // IsChecking, which is only true during the 0.5-second IK arm animation.
        SetChecklistInteractable(_checklistInteractable);

        SnapshotChecklist();
    }

    /// <summary>
    /// Redistributes checklist item positions so unlocked items occupy the top slots
    /// and locked items occupy the bottom slots, preserving relative order within each group.
    /// Uses <see cref="_originalItemPositions"/> as the authoritative slot pool so repeated
    /// calls always produce a consistent layout.
    /// </summary>
    private void SortChecklistByLockState(bool[] lockedStates)
    {
        if (_originalItemPositions == null || _originalItemPositions.Length != _checklistItems.Length)
            return;

        // Collect slot Y values from the original positions, sorted top-to-bottom (descending —
        // confirmed empirically: higher local Y renders higher on the printed page).
        float[] slotYValues = new float[_checklistItems.Length];
        for (int i = 0; i < _checklistItems.Length; i++)
            slotYValues[i] = _originalItemPositions[i].y;

        System.Array.Sort(slotYValues, (a, b) => b.CompareTo(a));

        // Build ordered lists: unlocked items first (preserving their original relative order),
        // then locked items.
        var unlockedIndices = new List<int>(_checklistItems.Length);
        var lockedIndices   = new List<int>(_checklistItems.Length);

        for (int i = 0; i < _checklistItems.Length; i++)
        {
            if (lockedStates[i]) lockedIndices.Add(i);
            else unlockedIndices.Add(i);
        }

        // Assign slots: unlocked get the top positions, locked get the bottom positions.
        int slot = 0;
        foreach (int idx in unlockedIndices)
            AssignSlotY(idx, slotYValues[slot++]);
        foreach (int idx in lockedIndices)
            AssignSlotY(idx, slotYValues[slot++]);
    }

    private void AssignSlotY(int itemIndex, float y)
    {
        if (_checklistItems[itemIndex] == null) return;
        Vector3 pos = _checklistItems[itemIndex].transform.localPosition;
        pos.y = y;
        _checklistItems[itemIndex].transform.localPosition = pos;
    }

    // ─────────────────────────────────────────────────────────────────────────

    public override void OnNetworkSpawn()    {
        base.OnNetworkSpawn();

        // PickableObject.OnNetworkSpawn calls SetInteractable(true) when no one holds the object,
        // which would re-enable the page's collider after ExamNotebook.Awake disabled it —
        // causing a race where the page could be picked up instead of the notebook.
        // Guard: a page that hasn't been ripped out is never independently interactable.
        if (!isRippedOut)
            SetInteractable(false);
    }

    public ChecklistItem[] ChecklistItems => _checklistItems;

    public void Initialize(ExamNotebook notebook)
    {
        this.notebook = notebook;
    }

    /// <summary>
    /// Called by ExamNotebook.OnNetworkSpawn to assign each checklist item its array index
    /// and record which page slot this page occupies within the notebook.
    /// Also applies initial lock states and sorts items so locked rows appear at the bottom.
    /// </summary>
    public void InitializeChecklistIndices()
    {
        if (_checklistItems == null) return;

        for (int i = 0; i < _checklistItems.Length; i++)
        {
            if (_checklistItems[i] != null)
                _checklistItems[i].SetIndex(i);
            else
                Debug.LogWarning($"[ExamPage] InitializeChecklistIndices: _checklistItems[{i}] is null on '{name}'. Check the prefab's serialized array for missing references.");
        }

        RefreshLockStates();
    }

    /// <summary>Sets which page slot this page occupies, so clicks reference the correct bitmask.</summary>
    public void SetPageIndex(int index) => pageIndex = index;

    /// <summary>
    /// Applies an authoritative bitmask to all checklist items on this page.
    /// Drives both the physical checkbox visuals and the camera-rendered visual items.
    /// Called by ExamNotebook whenever the server writes the NetworkVariable for this page.
    /// </summary>
    /// <param name="captureSnapshot">
    /// When false, skips the trailing <see cref="SnapshotChecklist"/> call. ExamNotebook's initial
    /// setup applies every page's starting bitmask synchronously in the same frame — if each one
    /// also fired its own capture, every page but the first would immediately queue on the
    /// scene-wide <see cref="_currentlyCapturing"/> gate at once. On a client that queue can span
    /// several frames of real network latency (unlike the host, where everything above resolves
    /// same-frame), which was leaving later pages' captures stuck behind one another far longer
    /// than intended and, on unlucky timing, behind a stale gate long enough to look permanently
    /// blank. ExamNotebook.SnapshotAllPages already performs one guaranteed-correct, strictly
    /// sequenced capture pass right after this seeding step — so the seed step itself only needs
    /// to apply the checkbox states, not open any cameras.
    /// </param>
    /// <param name="playSound">
    /// False when the bitmask is restored/seeded rather than ticked by a player — newly checked
    /// boxes still animate in, but without the pen "draw" sound.
    /// </param>
    public void ApplyBitmask(int bitmask, bool captureSnapshot = true, bool playSound = true)
    {
        for (int i = 0; i < _checklistItems.Length; i++)
        {
            if (_checklistItems[i] == null)
            {
                Debug.LogWarning($"[ExamPage] ApplyBitmask: _checklistItems[{i}] is null on '{name}'. Check the prefab's serialized array for missing references.");
                continue;
            }

            bool isChecked = (bitmask & (1 << i)) != 0;
            _checklistItems[i].ApplyCheckedState(isChecked, playSound);

            if (_visualItems != null && i < _visualItems.Length && _visualItems[i] != null)
                // The render-texture overlay shares the checkbox sprite. Do not
                // reveal it ahead of the pencil or restart it on another row's update.
                _visualItems[i].SetChecked(isChecked && !_checklistItems[i].PendingInk);
        }

        if (captureSnapshot)
            SnapshotChecklist();
    }

    /// <summary>
    /// Called by ChecklistItem when the local player clicks a checkbox.
    /// Routes through the notebook's NetworkObject since nested NetworkObjects cannot send RPCs.
    /// </summary>
    public void SetCheckboxChecked(int itemIndex, bool value)
    {
        notebook.SetCheckboxChecked(pageIndex, itemIndex, value);
    }

    public void AnimateCheckMark(Transform ikAnimationTarget)
    {
        notebook.AnimateCheckMark(ikAnimationTarget);
    }

    public void SetChecklistInteractable(bool b)
    {
        _checklistInteractable = b;

        // A player has this page open/active on this notebook exactly while it's interactable —
        // keep the checklist camera continuously rendering for that whole window so every
        // checkbox change (drawing, ticking) reaches the RenderTexture live rather than relying
        // on a fixed-duration burst per change, which is what made rendering inconsistent under
        // real network timing.
        if (b) BeginLiveRender(); else EndLiveRender();

        if (_checklistItems == null) return;

        foreach (ChecklistItem item in _checklistItems)
        {
            if (item == null) continue;
            item.SetInteractable(b);
        }
    }

    /// <summary>
    /// Blocks interaction when this page is slotted inside a folder that another player
    /// is currently holding. Uses the SocketFollow target to locate the owning FolderController
    /// without relying on the non-networked insideThisFolder field, so the guard works correctly
    /// on every client.
    /// </summary>
    public override void Interact(PlayerInteractionController player)
    {
        SocketFollow socketFollow = GetComponent<SocketFollow>();
        if (socketFollow != null && socketFollow.Target != null)
        {
            FolderController folder = socketFollow.Target.GetComponentInParent<FolderController>();
            if (folder != null && folder.IsPageHeldByAnotherPlayer(ItemData.name))
                return;
        }

        base.Interact(player);
    }
}
