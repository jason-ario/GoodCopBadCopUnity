using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Camera that lives on the X-ray monitor and renders the X-ray feed into a RenderTexture.
///
/// The look comes from <see cref="_xRayRenderer"/> (XRay_Renderer): it draws no regular geometry
/// (black background). <see cref="XRayBodyFeature"/> draws what this component collects from
/// nearby suspects, using the current scan mode's materials:
///   - body renderers (any layer)                      -> <see cref="Mode.BodyMaterial"/>
///   - <see cref="XRayInternalPart"/> skeleton parts   -> <see cref="Mode.SkeletonMaterial"/>
///   - <see cref="XRayInternalPart"/> organ parts      -> <see cref="Mode.OrganMaterial"/> (tinted per organ)
///   - <see cref="XRayInternalPart"/> parasite parts   -> <see cref="ParasiteMaterial"/> (every mode, tinted per part)
/// Internal parts sit on the XRaySkeleton layer, which normal renderers exclude, so only the
/// X-ray feed shows them. In Play Mode, suspects without authored internals get
/// <see cref="XRayAnatomy"/> automatically.
///
/// Scan modes (<see cref="Mode"/>) also set the feed background and monitor tint.
/// <see cref="CycleMode"/> / <see cref="SetMode"/> are driven (and network-synced) by
/// <see cref="XRayJoystickController"/>.
/// </summary>
[ExecuteAlways]
[RequireComponent(typeof(Camera))]
public class XRayCamera : MonoBehaviour
{
    /// <summary>Layer for bones/organs/parasites: hidden from normal cameras, drawn only on the X-ray.</summary>
    public const string SkeletonLayer = "XRaySkeleton";

    public struct Target
    {
        public Renderer Renderer;
        // Anatomy uses direct draws so other cameras, shadows and interaction rays never see it.
        public Mesh Mesh;
        public Transform Joint;
        public Matrix4x4 Local;
        public int SubMeshCount;
        public Color Color;
        public RottingOrgansAnomaly.Site Site;
        public Vector4 Lesion;
    }

    /// <summary>One scan mode of the machine (e.g. Skeletal, Organs).</summary>
    [System.Serializable]
    public class Mode
    {
        public string Name = "Mode";

        [Tooltip("Material for suspect bodies in this mode. Null = the XRayBodyFeature's default material.")]
        public Material BodyMaterial;

        [Tooltip("Material for skeleton parts (XRayInternalPart, Skeleton). Null = skeleton hidden.")]
        public Material SkeletonMaterial;

        [Tooltip("Material for organ parts (XRayInternalPart, Organ), tinted per organ. Null = organs hidden.")]
        public Material OrganMaterial;

        [Tooltip("Clear color of the X-ray feed.")]
        public Color FeedBackground = Color.black;

        [Tooltip("Monitor tint (_Tint on the screen shader).")]
        public Color ScreenTint = new Color(0.8f, 0.92f, 1f, 1f);

        [Tooltip("Monitor background glow (_BackgroundColor on the screen shader).")]
        public Color ScreenBackground = new Color(0f, 0.008f, 0.02f, 1f);
    }

    private static readonly int TintId = Shader.PropertyToID("_Tint");
    private static readonly int ScreenBackgroundId = Shader.PropertyToID("_BackgroundColor");

    [Header("Modes")]
    [Tooltip("Scan modes, cycled in order by CycleMode(). The first entry is the default.")]
    [SerializeField] private List<Mode> _modes = new List<Mode>();

    [Tooltip("Monitor screen renderer (XRay Screen shader). Receives each mode's tint via a MaterialPropertyBlock.")]
    [SerializeField] private Renderer _screenRenderer;

    [Header("Internals")]
    [Tooltip("Anatomy fitted to each scanned humanoid unless the rig supplies its own internal parts.")]
    [SerializeField] private XRayAnatomy _anatomy;

    [Tooltip("Material for parasite parts (XRayInternalPart, Parasite — e.g. the subdermal worm), tinted per part. " +
             "Drawn on top in EVERY scan mode so internal anomalies are always readable. Null = parasites hidden.")]
    [SerializeField] private Material _parasiteMaterial;

    [Header("Feed")]
    [Tooltip("The URP renderer used for the X-ray look. Must be in the active URP asset's Renderer List.")]
    [SerializeField] private ScriptableRendererData _xRayRenderer;

    [Tooltip("Render texture shown on the X-ray monitor.")]
    [SerializeField] private RenderTexture _targetTexture;

    [Tooltip("Suspects further than this from the camera are ignored.")]
    [SerializeField] private float _scanRadius = 15f;

    [Tooltip("Seconds between rescans for suspects / their renderers.")]
    [SerializeField] private float _refreshInterval = 0.5f;

    private Camera _camera;
    private readonly List<Target> _bodyTargets = new List<Target>();
    private readonly List<Target> _skeletonTargets = new List<Target>();
    private readonly List<Target> _organTargets = new List<Target>();
    private readonly List<Target> _parasiteTargets = new List<Target>();
    private readonly List<Renderer> _rendererBuffer = new List<Renderer>();
    private float _nextRefreshTime;
    private int _modeIndex;
    private MaterialPropertyBlock _screenBlock;

    // Editor previews (Anomaly Lab): scan only this root instead of every suspect in the open scenes.
    private bool _previewMode;
    private GameObject _previewRoot;

    /// <summary>Suspect body renderers drawn by <see cref="XRayBodyFeature"/>.</summary>
    public IReadOnlyList<Target> BodyTargets => _bodyTargets;
    public IReadOnlyList<Target> SkeletonTargets => _skeletonTargets;
    public IReadOnlyList<Target> OrganTargets => _organTargets;
    public IReadOnlyList<Target> ParasiteTargets => _parasiteTargets;

    public IReadOnlyList<Mode> Modes => _modes;
    public int ModeIndex => _modeIndex;
    public Mode CurrentMode => _modes.Count > 0 ? _modes[_modeIndex] : null;

    /// <summary>Body material for the current mode, or null to use the feature's default.</summary>
    public Material CurrentBodyMaterial => CurrentMode?.BodyMaterial;
    public Material CurrentSkeletonMaterial => CurrentMode?.SkeletonMaterial;
    public Material CurrentOrganMaterial => CurrentMode?.OrganMaterial;
    /// <summary>Parasite material — mode-independent, so internal anomalies show in every scan mode.</summary>
    public Material ParasiteMaterial => _parasiteMaterial;

    /// <summary>Raised with the new mode index whenever the mode changes.</summary>
    public event System.Action<int> ModeChanged;

    private void OnEnable()
    {
        _camera = GetComponent<Camera>();
        if (_targetTexture != null)
            _camera.targetTexture = _targetTexture;

        ApplyRenderer();
        ApplyMode();
        RefreshTargets();
    }

    // The operator sees the monitor as a window. Follow its edges with an
    // asymmetric frustum so sliding the carriage never shifts the anatomy.
    public void AlignToScreen(Transform eye)
    {
        if (!_camera || !_screenRenderer || !eye || _previewMode) return;
        Transform panel = _screenRenderer.transform;
        Bounds bounds = _screenRenderer.localBounds;
        Vector3 face = bounds.center - Vector3.forward * bounds.extents.z;
        Vector3 center = Quaternion.Inverse(panel.rotation) * (panel.TransformPoint(face) - eye.position);
        if (center.z <= _camera.nearClipPlane) return;

        Vector3 half = Vector3.Scale(bounds.extents, panel.lossyScale);
        float scale = _camera.nearClipPlane / center.z;
        transform.SetPositionAndRotation(eye.position, panel.rotation);
        _camera.projectionMatrix = Matrix4x4.Frustum(
            (center.x - half.x) * scale, (center.x + half.x) * scale,
            (center.y - half.y) * scale, (center.y + half.y) * scale,
            _camera.nearClipPlane, _camera.farClipPlane);
    }

    /// <summary>Advances to the next mode in the list (wraps around).</summary>
    public void CycleMode()
    {
        if (_modes.Count == 0) return;
        SetMode((_modeIndex + 1) % _modes.Count);
    }

    public void SetMode(int index)
    {
        if (_modes.Count == 0) return;
        index = Mathf.Clamp(index, 0, _modes.Count - 1);
        if (index == _modeIndex) return;

        _modeIndex = index;
        ApplyMode();
        ModeChanged?.Invoke(_modeIndex);
    }

    /// <summary>Rescans suspects immediately instead of waiting for the refresh interval.</summary>
    public void ForceRefresh() => RefreshTargets();

    /// <summary>
    /// For editor preview cameras (e.g. the Anomaly Lab). From now on only the preview root set by
    /// <see cref="ScanPreviewRoot"/> is scanned, and anatomy is fitted even outside Play Mode.
    /// With a <paramref name="source"/> (usually the X Ray Machine prefab's camera), its scan modes, parasite
    /// material and renderer are copied and the monitor screen is dropped (full-view feed). Without one (a copy
    /// of the machine's monitor), this camera keeps its own modes and screen.
    /// <paramref name="target"/> replaces the shared render texture so previews never draw into the scene's feed.
    /// </summary>
    public void ConfigureForPreview(XRayCamera source, RenderTexture target = null)
    {
        if (source != null && source != this)
        {
            _modes = new List<Mode>(source._modes);
            _parasiteMaterial = source._parasiteMaterial;
            _xRayRenderer = source._xRayRenderer;
            _anatomy = source._anatomy;
            _screenRenderer = null;
        }

        _targetTexture = target;
        _previewMode = true;
        _camera = GetComponent<Camera>();
        _camera.targetTexture = target;
        ApplyRenderer();
        ApplyMode();
        RefreshTargets();
    }

    /// <summary>Monitor screen renderer (null on a full-view preview camera).</summary>
    public Renderer ScreenRenderer => _screenRenderer;

    public void SetRepaired(bool repaired)
    {
        // Disable the feed object so distance-based component reactivation cannot
        // restart the camera. Black out the last frame still in the render texture.
        gameObject.SetActive(repaired);
        if (repaired || !_screenRenderer) return;
        _screenBlock ??= new MaterialPropertyBlock();
        _screenRenderer.GetPropertyBlock(_screenBlock);
        _screenBlock.SetColor(TintId, Color.black);
        _screenBlock.SetColor(ScreenBackgroundId, Color.black);
        _screenRenderer.SetPropertyBlock(_screenBlock);
    }

    /// <summary>Preview mode only: scans <paramref name="root"/> (a suspect instance in a preview scene) right away.</summary>
    public void ScanPreviewRoot(GameObject root)
    {
        _previewRoot = root;
        RefreshTargets();
    }

    private void ApplyMode()
    {
        if (_camera == null) _camera = GetComponent<Camera>();
        _modeIndex = Mathf.Clamp(_modeIndex, 0, Mathf.Max(0, _modes.Count - 1));

        // Everything is drawn explicitly by XRayBodyFeature; the camera itself culls nothing.
        _camera.cullingMask = 0;

        Mode mode = CurrentMode;
        if (mode == null) return;
        _camera.backgroundColor = mode.FeedBackground;

        if (_screenRenderer != null)
        {
            _screenBlock ??= new MaterialPropertyBlock();
            _screenRenderer.GetPropertyBlock(_screenBlock);
            _screenBlock.SetColor(TintId, mode.ScreenTint);
            _screenBlock.SetColor(ScreenBackgroundId, mode.ScreenBackground);
            _screenRenderer.SetPropertyBlock(_screenBlock);
        }
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        // Live-preview inspector edits to the current mode.
        if (isActiveAndEnabled) ApplyMode();
    }
#endif

    private void OnDisable()
    {
        _bodyTargets.Clear();
        _skeletonTargets.Clear();
        _organTargets.Clear();
        _parasiteTargets.Clear();
    }

    private void Update()
    {
        if (Time.realtimeSinceStartup >= _nextRefreshTime)
            RefreshTargets();
    }

    private void RefreshTargets()
    {
        _nextRefreshTime = Time.realtimeSinceStartup + _refreshInterval;
        _bodyTargets.Clear();
        _skeletonTargets.Clear();
        _organTargets.Clear();
        _parasiteTargets.Clear();

        int skeletonLayer = LayerMask.NameToLayer(SkeletonLayer);
        float sqrRadius = _scanRadius * _scanRadius;
        Vector3 origin = transform.position;

        SuspectCharacter[] suspects;
        if (_previewMode)
        {
            if (_previewRoot == null) return;
            suspects = _previewRoot.GetComponentsInChildren<SuspectCharacter>(false);
        }
        else
        {
            suspects = FindObjectsByType<SuspectCharacter>(FindObjectsSortMode.None);
        }

        foreach (var suspect in suspects)
        {
            bool visibleSkin = false;
            suspect.GetComponentsInChildren(false, _rendererBuffer);
            foreach (var r in _rendererBuffer)
            {
                // Root transforms can sit far from the animated mesh, so range-check the mesh itself.
                if (!_previewMode && r.bounds.SqrDistance(origin) > sqrRadius) continue;

                int subMeshes = GetSubMeshCount(r);
                if (subMeshes == 0) continue;

                if (r.TryGetComponent(out XRayInternalPart part))
                {
                    var target = new Target { Renderer = r, SubMeshCount = subMeshes, Color = part.Color };
                    switch (part.Kind)
                    {
                        case XRayInternalPart.PartKind.Organ:    _organTargets.Add(target); break;
                        case XRayInternalPart.PartKind.Parasite: _parasiteTargets.Add(target); break;
                        default:                                 _skeletonTargets.Add(target); break;
                    }
                    continue;
                }

                if (r.gameObject.layer == skeletonLayer) continue; // untagged hidden content
                if (r is SkinnedMeshRenderer && r.enabled && !r.forceRenderingOff) visibleSkin = true;
                _bodyTargets.Add(new Target { Renderer = r, SubMeshCount = subMeshes, Color = Color.white });
            }

            // Pooled residents may still have an active root while their skin is hidden.
            if (visibleSkin && _anatomy != null && (_previewMode || Application.isPlaying))
                _anatomy.Collect(suspect, _skeletonTargets, _organTargets);
        }
        _rendererBuffer.Clear();
    }

    private static int GetSubMeshCount(Renderer r)
    {
        if (r is SkinnedMeshRenderer smr)
            return smr.sharedMesh != null ? smr.sharedMesh.subMeshCount : 0;
        if (r is MeshRenderer && r.TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
            return mf.sharedMesh.subMeshCount;
        return 0;
    }

    private void ApplyRenderer()
    {
        if (_xRayRenderer == null) return;

        var urpAsset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (urpAsset == null) return;

        var list = urpAsset.rendererDataList;
        for (int i = 0; i < list.Length; i++)
        {
            if (list[i] != _xRayRenderer) continue;

            var data = _camera.GetUniversalAdditionalCameraData();
            data.SetRenderer(i);
            data.renderPostProcessing = false;
            data.renderShadows = false;
            return;
        }

        Debug.LogWarning($"[XRayCamera] Renderer '{_xRayRenderer.name}' is not in the Renderer List of '{urpAsset.name}'. The X-ray screen will render with the default renderer.", this);
    }
}
