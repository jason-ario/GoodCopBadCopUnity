using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Internal anomaly: a worm crawling under the suspect's skin, wandering across the face and neck.
///
/// Naked eye: a bruised ridge pushes up the skin and snakes along a random path — driven by the
/// Character Shader's subdermal-worm block (a chain of skin points), fed per-renderer through a
/// MaterialPropertyBlock (no keyword, so suspects without the anomaly pay nothing).
///
/// X-ray: a procedural tube mesh follows the same path just beneath the skin, on the XRaySkeleton
/// layer with an <see cref="XRayInternalPart"/> of kind Parasite, so the machine shows the worm itself.
///
/// How the path works: on activation the head/neck skin is measured once into a cylindrical radius
/// grid around the neck→head axis. A seeded random generator then lays Catmull-Rom waypoints across
/// the face (favouring side-to-side crossings) and keeps extending them while the worm crawls. Skin
/// points are bound to the head and neck bones, so the worm follows head turns and nods.
///
/// Every activation uses a new seed. In a networked game the server picks it
/// (<see cref="ISeededAnomaly"/>, relayed in the anomaly snapshot) so every peer sees the same path.
/// Sizes scale with the rig's hips-to-head height (suspect rigs vary wildly in scale).
/// </summary>
[DisallowMultipleComponent]
public class SubdermalWormAnomaly : InternalAnomaly, ISeededAnomaly
{
    private const int Segments = 8;          // Must match WORM_MAX_SEGMENTS in Character Shader.
    private const int TubeRings = 18;
    private const int TubeSides = 8;
    private const int GridHeights = 32;
    private const int GridAngles = 48;
    private const string CharacterShaderName = "Character Shader";

    private static readonly int WormPointsId = Shader.PropertyToID("_WormPoints");
    private static readonly int WormSidesId  = Shader.PropertyToID("_WormSides");
    private static readonly int WormParamsId = Shader.PropertyToID("_WormParams");
    private static readonly int WormTintId   = Shader.PropertyToID("_WormTint");
    private static readonly int WormShadeId  = Shader.PropertyToID("_WormShade");

    [Header("Region (where the worm may wander)")]
    [Tooltip("Lowest point, as a fraction of the neck bone → head bone distance (0 = neck bone, 1 = head bone).")]
    [SerializeField, Range(0f, 1f)] private float _neckStart = 0.35f;
    [Tooltip("Highest point, in hips-to-head units above the head bone (roughly the forehead).")]
    [SerializeField] private float _faceTop = 0.24f;
    [Tooltip("How far around from the face's forward the worm may go, in degrees. Keep under ~80 to stay off the ears.")]
    [SerializeField, Range(20f, 150f)] private float _faceAngle = 75f;
    [Tooltip("Max distance from the neck→head axis that still counts as skin, in hips-to-head units.")]
    [SerializeField] private float _maxReach = 0.25f;

    [Header("Worm Shape (hips-to-head units)")]
    [SerializeField] private float _length = 0.1f;
    [SerializeField] private float _bulgeHeight = 0.012f;
    [Tooltip("Width of the ridge (Gaussian sigma).")]
    [SerializeField] private float _bulgeWidth = 0.011f;
    [Tooltip("How far in or out of the measured skin surface the ridge still applies. Covers small differences between the measured surface and the animated mesh.")]
    [SerializeField] private float _depthTolerance = 0.05f;
    [Tooltip("How far beneath the skin the X-ray worm sits.")]
    [SerializeField] private float _xRayDepth = 0.012f;
    [SerializeField] private float _xRayThickness = 0.014f;

    [Header("Motion")]
    [Tooltip("Crawl speed in hips-to-head units per second (modulated by a stop-and-go noise).")]
    [SerializeField] private float _crawlRate = 0.07f;
    [Tooltip("Distance between random waypoints, hips-to-head units (min, max).")]
    [SerializeField] private Vector2 _legLength = new Vector2(0.08f, 0.22f);
    [Tooltip("Chance that the next waypoint crosses to the other side of the face.")]
    [SerializeField, Range(0f, 1f)] private float _crossFaceBias = 0.7f;
    [Tooltip("Side-to-side snaking of the body, hips-to-head units.")]
    [SerializeField] private float _wiggleAmplitude = 0.005f;
    [SerializeField] private float _wiggleFrequency = 5f;
    [Tooltip("Peristaltic wave travelling down the body.")]
    [SerializeField] private float _pulseFrequency = 3.5f;
    [SerializeField, Range(0f, 1f)] private float _pulseAmount = 0.35f;
    [SerializeField] private float _fadeDuration = 1.5f;

    [Header("Look")]
    [Tooltip("Multiplied into the skin albedo over the bulge (bruised, stretched skin).")]
    [SerializeField] private Color _bruiseTint = new Color(0.62f, 0.42f, 0.5f, 1f);
    [SerializeField, Range(0f, 1f)] private float _bruiseStrength = 0.75f;
    [Tooltip("How strongly the ridge bends the skin's shading normal (per pixel). This is what makes the bulge read under toon lighting on low-poly meshes.")]
    [SerializeField, Range(0f, 8f)] private float _bumpStrength = 3f;
    [Tooltip("Darkening along the flanks of the ridge, where the skin folds in beside the worm.")]
    [SerializeField, Range(0f, 1f)] private float _creaseStrength = 0.35f;
    [SerializeField] private Color _xRayColor = new Color(0.85f, 1f, 0.35f, 1f);

    [Header("Overrides (optional)")]
    [Tooltip("Leave empty to use every active SkinnedMeshRenderer on the suspect that uses the Character Shader.")]
    [SerializeField] private Renderer[] _renderers;

    // ── Runtime ──────────────────────────────────────────────────────────────
    private readonly List<Renderer> _targets = new List<Renderer>();
    private readonly Vector4[] _points = new Vector4[Segments];
    private readonly Vector4[] _sides = new Vector4[Segments];
    private MaterialPropertyBlock _block;

    private Animator _animator;
    private Transform _neck, _head;
    private float _h = 1f;

    // Rest frame, captured at activation (world space at that moment).
    private Vector3 _restOrigin, _restAxis, _restForward;
    private Matrix4x4 _neckRestInverse, _headRestInverse;
    private Matrix4x4 _neckDelta, _headDelta;
    private float _headT;                       // neck → head bone distance at rest
    private float _gridTMin, _gridTMax;
    private readonly float[] _radius = new float[GridHeights * GridAngles];
    private float _regionTMin, _regionTMax, _regionXMax, _rRef;

    // Path in param space: x = angle (radians) * _rRef (≈ arc length), y = height t along the axis.
    private System.Random _rng;
    private int _seed;
    private float _noiseSeed;
    private readonly List<Vector2> _waypoints = new List<Vector2>();
    private readonly List<Vector2> _path = new List<Vector2>();
    private readonly List<float> _pathS = new List<float>();
    private float _headS;

    private float _clock;
    private float _strength;   // fade 0..1
    private bool _active;
    private Coroutine _editorLoop;

    private GameObject _xRayWorm;
    private Mesh _tubeMesh;
    private Vector3[] _tubeVerts;
    private Vector3[] _tubeNormals;
    private readonly Vector3[] _centers = new Vector3[TubeRings];
    private readonly Vector3[] _ringNormals = new Vector3[TubeRings];

    // ── Anomaly API ──────────────────────────────────────────────────────────

    /// <summary>Unseeded activation (Anomaly Lab, older hosts): a fresh random path every time.</summary>
    public override void ActivateAnomaly() => ActivateWithSeed(PickSeed());

    public int PickSeed() => Random.Range(1, int.MaxValue);

    public void ActivateWithSeed(int seed)
    {
        base.ActivateAnomaly();
        _seed = seed != 0 ? seed : PickSeed();

        if (!Setup())
        {
            Debug.LogWarning($"[SubdermalWormAnomaly] '{name}': no humanoid neck/head or Character Shader renderers found — anomaly not visible.", this);
            return;
        }

        _active = true;
        _strength = 0f;
        if (_xRayWorm != null) _xRayWorm.SetActive(true);
        StartEditorLoop();
    }

    public override void DeactivateAnomaly()
    {
        base.DeactivateAnomaly();
        _active = false; // Tick fades out, then clears.
    }

    public override void InitializeDisabled()
    {
        _active = false;
        _strength = 0f;
        StopEditorLoop();
        ClearShaderData();
        if (_xRayWorm != null) _xRayWorm.SetActive(false);
    }

    private void OnDisable()
    {
        _strength = 0f;
        StopEditorLoop();
        ClearShaderData();
        if (_xRayWorm != null) _xRayWorm.SetActive(false);
    }

    private void OnDestroy()
    {
        if (_tubeMesh != null) SafeDestroy(_tubeMesh);
        if (_xRayWorm != null) SafeDestroy(_xRayWorm);
    }

    /// <summary>Destroy works only in Play Mode; editor previews (Anomaly Lab) need DestroyImmediate.</summary>
    private static void SafeDestroy(UnityEngine.Object obj)
    {
        if (Application.isPlaying) Destroy(obj);
        else DestroyImmediate(obj);
    }

    // ── Setup ────────────────────────────────────────────────────────────────

    private bool Setup()
    {
        Transform root = GetSuspectRoot();
        _animator = FindActiveHumanoid(root);
        if (_animator == null) return false;

        Transform hips = _animator.GetBoneTransform(HumanBodyBones.Hips);
        _neck = _animator.GetBoneTransform(HumanBodyBones.Neck);
        _head = _animator.GetBoneTransform(HumanBodyBones.Head);
        if (hips == null || _head == null) return false;
        if (_neck == null) _neck = _head.parent;
        if (_neck == null) return false;

        _h = Mathf.Max(1e-3f, Vector3.Distance(hips.position, _head.position));

        CollectRenderers(root);
        if (_targets.Count == 0) return false;

        CaptureRestFrame();
        if (!MeasureSkin()) return false;
        EnsureXRayWorm(root);

        _rng = new System.Random(_seed);
        _noiseSeed = (float)(_rng.NextDouble() * 1000.0);
        InitPath();
        _clock = 0f;
        return true;
    }

    private Transform GetSuspectRoot()
    {
        var suspect = GetComponentInParent<SuspectCharacter>(true);
        return suspect != null ? suspect.transform : transform.root;
    }

    private static Animator FindActiveHumanoid(Transform root)
    {
        foreach (var anim in root.GetComponentsInChildren<Animator>(false))
            if (anim != null && anim.isHuman && anim.isActiveAndEnabled) return anim;
        return null;
    }

    private void CollectRenderers(Transform root)
    {
        _targets.Clear();
        if (_renderers != null && _renderers.Length > 0)
        {
            foreach (var r in _renderers)
                if (r != null && r.gameObject.activeInHierarchy) _targets.Add(r);
            return;
        }

        int xRayLayer = LayerMask.NameToLayer(XRayCamera.SkeletonLayer);
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(false))
        {
            if (smr.gameObject.layer == xRayLayer) continue;
            foreach (var mat in smr.sharedMaterials)
            {
                if (mat != null && mat.shader != null && mat.shader.name.Contains(CharacterShaderName))
                {
                    _targets.Add(smr);
                    break;
                }
            }
        }
    }

    private void CaptureRestFrame()
    {
        _restOrigin = _neck.position;
        Vector3 dir = _head.position - _restOrigin;
        _headT = dir.magnitude;
        _restAxis = _headT > 1e-5f ? dir / _headT : Vector3.up;

        // Face forward = the character's facing at rest, flattened onto the axis plane.
        Vector3 fwd = Vector3.ProjectOnPlane(_animator.transform.forward, _restAxis);
        if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(_animator.transform.up, _restAxis);
        _restForward = fwd.normalized;

        _neckRestInverse = _neck.worldToLocalMatrix;
        _headRestInverse = _head.worldToLocalMatrix;
        _neckDelta = Matrix4x4.identity;
        _headDelta = Matrix4x4.identity;

        _regionTMin = _headT * _neckStart;
        _regionTMax = _headT + _faceTop * _h;
        float margin = 0.06f * _h;
        _gridTMin = _regionTMin - margin;
        _gridTMax = _regionTMax + margin;
    }

    /// <summary>
    /// Bakes the skinned meshes once and records the outermost skin radius around the neck→head
    /// axis per (height, angle) cell, so path points can be placed on any head shape.
    /// </summary>
    private bool MeasureSkin()
    {
        for (int i = 0; i < _radius.Length; i++) _radius[i] = -1f;

        float maxReach = _maxReach * _h;
        var baked = new Mesh();
        var verts = new List<Vector3>();
        int hits = 0;

        foreach (var r in _targets)
        {
            if (r is not SkinnedMeshRenderer smr || smr.sharedMesh == null) continue;
            smr.BakeMesh(baked, true);
            baked.GetVertices(verts);
            // BakeMesh(useScale: true) already applies the renderer's scale; only position/rotation remain.
            Matrix4x4 m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);

            for (int v = 0; v < verts.Count; v++)
            {
                Vector3 d = m.MultiplyPoint3x4(verts[v]) - _restOrigin;
                float t = Vector3.Dot(d, _restAxis);
                if (t < _gridTMin || t > _gridTMax) continue;
                Vector3 radial = d - t * _restAxis;
                float rd = radial.magnitude;
                if (rd < 1e-5f || rd > maxReach) continue;

                float angle = Vector3.SignedAngle(_restForward, radial, _restAxis);
                int ti = Mathf.Clamp(Mathf.RoundToInt(Mathf.InverseLerp(_gridTMin, _gridTMax, t) * (GridHeights - 1)), 0, GridHeights - 1);
                int idx = ti * GridAngles + AngleCell(angle);
                if (rd > _radius[idx]) _radius[idx] = rd; // outermost surface (skin over teeth/eyes/mouth)
                hits++;
            }
        }

        SafeDestroy(baked);
        if (hits == 0) return false;

        FillGridGaps();
        SmoothGrid();

        // Reference radius (face average) converts angles to arc length for even path spacing.
        float sum = 0f; int count = 0;
        for (int ti = 0; ti < GridHeights; ti++)
        {
            float t = Mathf.Lerp(_gridTMin, _gridTMax, ti / (float)(GridHeights - 1));
            if (t < _regionTMin || t > _regionTMax) continue;
            for (int ai = 0; ai < GridAngles; ai++)
            {
                float angle = (ai + 0.5f) / GridAngles * 360f - 180f;
                if (Mathf.Abs(angle) > _faceAngle) continue;
                sum += _radius[ti * GridAngles + ai];
                count++;
            }
        }
        _rRef = count > 0 && sum > 0f ? sum / count : 0.07f * _h;
        _regionXMax = _faceAngle * Mathf.Deg2Rad * _rRef;
        return true;
    }

    private static int AngleCell(float angle)
    {
        int ai = Mathf.FloorToInt((angle + 180f) / 360f * GridAngles);
        return ((ai % GridAngles) + GridAngles) % GridAngles;
    }

    private void FillGridGaps()
    {
        var next = new float[_radius.Length];
        for (int pass = 0; pass < GridHeights + GridAngles; pass++)
        {
            bool anyEmpty = false;
            System.Array.Copy(_radius, next, _radius.Length);
            for (int ti = 0; ti < GridHeights; ti++)
            {
                for (int ai = 0; ai < GridAngles; ai++)
                {
                    int idx = ti * GridAngles + ai;
                    if (_radius[idx] > 0f) continue;
                    float s = 0f; int n = 0;
                    Accumulate(ti - 1, ai, ref s, ref n);
                    Accumulate(ti + 1, ai, ref s, ref n);
                    Accumulate(ti, ai - 1, ref s, ref n);
                    Accumulate(ti, ai + 1, ref s, ref n);
                    if (n > 0) next[idx] = s / n;
                    else anyEmpty = true;
                }
            }
            System.Array.Copy(next, _radius, _radius.Length);
            if (!anyEmpty) return;
        }

        for (int i = 0; i < _radius.Length; i++)
            if (_radius[i] <= 0f) _radius[i] = 0.07f * _h;
    }

    private void Accumulate(int ti, int ai, ref float sum, ref int count)
    {
        if (ti < 0 || ti >= GridHeights) return;
        ai = ((ai % GridAngles) + GridAngles) % GridAngles;
        float r = _radius[ti * GridAngles + ai];
        if (r > 0f) { sum += r; count++; }
    }

    private void SmoothGrid()
    {
        var copy = (float[])_radius.Clone();
        for (int ti = 0; ti < GridHeights; ti++)
        {
            for (int ai = 0; ai < GridAngles; ai++)
            {
                float s = copy[ti * GridAngles + ai] * 2f;
                float w = 2f;
                for (int dt = -1; dt <= 1; dt++)
                {
                    for (int da = -1; da <= 1; da++)
                    {
                        if (dt == 0 && da == 0) continue;
                        int t2 = ti + dt;
                        if (t2 < 0 || t2 >= GridHeights) continue;
                        int a2 = ((ai + da) % GridAngles + GridAngles) % GridAngles;
                        s += copy[t2 * GridAngles + a2];
                        w += 1f;
                    }
                }
                _radius[ti * GridAngles + ai] = s / w;
            }
        }
    }

    private float SampleRadius(float t, float angleDeg)
    {
        float ft = Mathf.Clamp01(Mathf.InverseLerp(_gridTMin, _gridTMax, t)) * (GridHeights - 1);
        int t0 = Mathf.Min((int)ft, GridHeights - 2);
        float wt = ft - t0;

        float fa = (angleDeg + 180f) / 360f * GridAngles - 0.5f;
        int a0 = Mathf.FloorToInt(fa);
        float wa = fa - a0;
        int a1 = ((a0 + 1) % GridAngles + GridAngles) % GridAngles;
        a0 = ((a0 % GridAngles) + GridAngles) % GridAngles;

        float r00 = _radius[t0 * GridAngles + a0], r01 = _radius[t0 * GridAngles + a1];
        float r10 = _radius[(t0 + 1) * GridAngles + a0], r11 = _radius[(t0 + 1) * GridAngles + a1];
        return Mathf.Lerp(Mathf.Lerp(r00, r01, wa), Mathf.Lerp(r10, r11, wa), wt);
    }

    /// <summary>Rest-pose world point on the skin for a param-space point.</summary>
    private Vector3 RestPoint(Vector2 p)
    {
        float angle = p.x / _rRef * Mathf.Rad2Deg;
        Vector3 side = Quaternion.AngleAxis(angle, _restAxis) * _restForward;
        return _restOrigin + _restAxis * p.y + side * SampleRadius(p.y, angle);
    }

    /// <summary>
    /// Current world point, outward skin normal, and outward ray (from the neck→head axis through
    /// the point — the direction it was placed along) for a param-space point, following the bones.
    /// </summary>
    private void SkinPoint(Vector2 p, out Vector3 position, out Vector3 normal, out Vector3 ray)
    {
        Vector3 rest = RestPoint(p);
        float e = 0.008f * _h;
        Vector3 dx = RestPoint(p + new Vector2(e, 0f)) - RestPoint(p - new Vector2(e, 0f));
        Vector3 dy = RestPoint(p + new Vector2(0f, e)) - RestPoint(p - new Vector2(0f, e));
        Vector3 restNormal = Vector3.Cross(dy, dx);
        Vector3 outward = rest - (_restOrigin + _restAxis * p.y);
        if (restNormal.sqrMagnitude < 1e-12f) restNormal = outward;
        if (Vector3.Dot(restNormal, outward) < 0f) restNormal = -restNormal;
        restNormal.Normalize();
        Vector3 restRay = outward.sqrMagnitude > 1e-12f ? outward.normalized : restNormal;

        // Above the head bone the skin follows the head; below, the neck. Blend across the joint.
        float wHead = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_headT * 0.6f, _headT * 1.1f, p.y));
        position = Vector3.Lerp(_neckDelta.MultiplyPoint3x4(rest), _headDelta.MultiplyPoint3x4(rest), wHead);
        normal = Vector3.Lerp(_neckDelta.MultiplyVector(restNormal), _headDelta.MultiplyVector(restNormal), wHead).normalized;
        ray = Vector3.Lerp(_neckDelta.MultiplyVector(restRay), _headDelta.MultiplyVector(restRay), wHead).normalized;
    }

    private void EnsureXRayWorm(Transform root)
    {
        if (_xRayWorm == null)
        {
            int layer = LayerMask.NameToLayer(XRayCamera.SkeletonLayer);
            _xRayWorm = new GameObject("Subdermal Worm (X-ray)") { layer = layer < 0 ? 0 : layer };
            _xRayWorm.SetActive(false);

            _tubeMesh = new Mesh { name = "Subdermal Worm Tube" };
            _tubeMesh.MarkDynamic();
            BuildTubeTopology();

            _xRayWorm.AddComponent<MeshFilter>().sharedMesh = _tubeMesh;
            var mr = _xRayWorm.AddComponent<MeshRenderer>();
            mr.sharedMaterials = System.Array.Empty<Material>(); // drawn only by XRayBodyFeature
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            mr.allowOcclusionWhenDynamic = false;
            _xRayWorm.AddComponent<XRayInternalPart>().Configure(XRayInternalPart.PartKind.Parasite, _xRayColor);
        }

        // Child of the suspect (so XRayCamera finds it) but outside the rig, so it never
        // suppresses XRayPlaceholderInternals or follows a deactivated base/mutant version.
        _xRayWorm.transform.SetParent(root, false);
        _xRayWorm.transform.localPosition = Vector3.zero;
        _xRayWorm.transform.localRotation = Quaternion.identity;
        _xRayWorm.transform.localScale = Vector3.one;
    }

    private void BuildTubeTopology()
    {
        int vertCount = TubeRings * TubeSides + 2;
        _tubeVerts = new Vector3[vertCount];
        _tubeNormals = new Vector3[vertCount];
        var tris = new List<int>((TubeRings - 1) * TubeSides * 6 + TubeSides * 6);

        for (int r = 0; r < TubeRings - 1; r++)
        {
            for (int s = 0; s < TubeSides; s++)
            {
                int a = r * TubeSides + s;
                int b = r * TubeSides + (s + 1) % TubeSides;
                int c = a + TubeSides;
                int d = b + TubeSides;
                tris.Add(a); tris.Add(c); tris.Add(b);
                tris.Add(b); tris.Add(c); tris.Add(d);
            }
        }

        int capHead = vertCount - 2, capTail = vertCount - 1;
        int last = (TubeRings - 1) * TubeSides;
        for (int s = 0; s < TubeSides; s++)
        {
            int n = (s + 1) % TubeSides;
            tris.Add(capHead); tris.Add(n); tris.Add(s);
            tris.Add(capTail); tris.Add(last + s); tris.Add(last + n);
        }

        _tubeMesh.vertices = _tubeVerts;
        _tubeMesh.normals = _tubeNormals;
        _tubeMesh.SetTriangles(tris, 0);
    }

    // ── Random path ──────────────────────────────────────────────────────────

    private float Rand01() => (float)_rng.NextDouble();

    private void InitPath()
    {
        _waypoints.Clear();
        _path.Clear();
        _pathS.Clear();

        // Start on a random side, somewhere between the neck and the cheek, then wander.
        float side = Rand01() < 0.5f ? -1f : 1f;
        var start = new Vector2(side * Mathf.Lerp(0.5f, 1f, Rand01()) * _regionXMax,
                                Mathf.Lerp(_regionTMin, _headT + 0.08f * _h, Rand01()));
        start = ClampToRegion(start);

        _waypoints.Add(start); // duplicated as the first Catmull-Rom control point
        _waypoints.Add(start);
        AppendPathPoint(start);
        _headS = 0f; // body starts bunched up at one spot and stretches out as it emerges
    }

    private Vector2 ClampToRegion(Vector2 p)
    {
        p.x = Mathf.Clamp(p.x, -_regionXMax, _regionXMax);
        p.y = Mathf.Clamp(p.y, _regionTMin, _regionTMax);
        return p;
    }

    private Vector2 NextWaypoint(Vector2 last, Vector2 previous)
    {
        Vector2 lastDir = last - previous;
        bool haveDir = lastDir.sqrMagnitude > 1e-10f;
        if (haveDir) lastDir.Normalize();
        bool crossFace = Rand01() < _crossFaceBias;

        Vector2 best = last;
        float bestScore = float.NegativeInfinity;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            float angle = Rand01() * Mathf.PI * 2f;
            float len = Mathf.Lerp(_legLength.x, _legLength.y, Rand01()) * _h;
            Vector2 candidate = ClampToRegion(last + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * len);
            Vector2 step = candidate - last;
            if (step.sqrMagnitude < 1e-10f) continue;

            float score = step.magnitude / (_legLength.y * _h);                  // prefer real moves, not corners
            if (haveDir) score += 0.8f * Vector2.Dot(step.normalized, lastDir);  // avoid doubling back
            if (crossFace && Mathf.Abs(last.x) > 0.15f * _regionXMax && Mathf.Sign(candidate.x) != Mathf.Sign(last.x))
                score += 1f;                                                      // cross to the other cheek
            score += 0.3f * Rand01();
            if (score > bestScore) { bestScore = score; best = candidate; }
        }
        return best;
    }

    /// <summary>Appends one Catmull-Rom leg (between waypoints 1 and 2) to the dense path.</summary>
    private void ExtendPath()
    {
        while (_waypoints.Count < 4)
        {
            int n = _waypoints.Count;
            _waypoints.Add(NextWaypoint(_waypoints[n - 1], _waypoints[n - 2]));
        }

        Vector2 p0 = _waypoints[0], p1 = _waypoints[1], p2 = _waypoints[2], p3 = _waypoints[3];
        float step = 0.004f * _h;
        int steps = Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(p1, p2) / step), 2, 256);
        for (int i = 1; i <= steps; i++)
            AppendPathPoint(ClampToRegion(CatmullRom(p0, p1, p2, p3, i / (float)steps)));

        _waypoints.RemoveAt(0);
    }

    private static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3);
    }

    private void AppendPathPoint(Vector2 p)
    {
        if (_path.Count == 0)
        {
            _path.Add(p);
            _pathS.Add(0f);
            return;
        }

        float d = Vector2.Distance(_path[_path.Count - 1], p);
        if (d < 1e-6f) return;
        _path.Add(p);
        _pathS.Add(_pathS[_pathS.Count - 1] + d);
    }

    private Vector2 SamplePath(float s)
    {
        int count = _path.Count;
        if (count == 0) return Vector2.zero;
        if (s <= _pathS[0]) return _path[0];
        if (s >= _pathS[count - 1]) return _path[count - 1];

        int lo = 0, hi = count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_pathS[mid] <= s) lo = mid; else hi = mid;
        }
        float span = _pathS[hi] - _pathS[lo];
        return Vector2.Lerp(_path[lo], _path[hi], span > 1e-8f ? (s - _pathS[lo]) / span : 0f);
    }

    private void PrunePath(float keepFromS)
    {
        int remove = 0;
        while (remove < _path.Count - 2 && _pathS[remove + 1] < keepFromS) remove++;
        if (remove <= 0) return;
        _path.RemoveRange(0, remove);
        _pathS.RemoveRange(0, remove);
    }

    // ── Per frame ────────────────────────────────────────────────────────────

    private void LateUpdate()
    {
        // Play Mode / builds: after animation, so the ridge tracks the posed bones exactly.
        if (Application.isPlaying) Tick();
    }

    /// <summary>
    /// Outside Play Mode (Anomaly Lab preview) Unity never calls LateUpdate on this component, so
    /// the crawl is stepped by the lab's clock through <see cref="AnomalyRoutines"/> instead.
    /// </summary>
    private void StartEditorLoop()
    {
        if (Application.isPlaying || _editorLoop != null || !isActiveAndEnabled) return;
        _editorLoop = AnomalyRoutines.Start(this, EditorLoop());
    }

    private void StopEditorLoop()
    {
        if (_editorLoop == null) return;
        Coroutine loop = _editorLoop;
        _editorLoop = null;
        AnomalyRoutines.Stop(this, loop);
    }

    private System.Collections.IEnumerator EditorLoop()
    {
        while (_active || _strength > 0f)
        {
            Tick();
            if (_editorLoop == null) yield break; // stopped from inside Tick
            yield return null;
        }
        _editorLoop = null;
    }

    private void Tick()
    {
        if (_rng == null || _targets.Count == 0 || _path.Count == 0) return;
        if (!_active && _strength <= 0f) return;

        // Base/mutant version swap or despawned bones: go quiet instead of throwing.
        if (_animator == null || !_animator.isActiveAndEnabled || _neck == null || _head == null)
        {
            InitializeDisabled();
            return;
        }

        float dt = AnomalyRoutines.DeltaTime;
        _clock += dt;

        float fadeStep = _fadeDuration > 0f ? dt / _fadeDuration : 1f;
        _strength = Mathf.Clamp01(_strength + (_active ? fadeStep : -fadeStep));
        if (!_active && _strength <= 0f)
        {
            ClearShaderData();
            if (_xRayWorm != null) _xRayWorm.SetActive(false);
            return;
        }

        _neckDelta = _neck.localToWorldMatrix * _neckRestInverse;
        _headDelta = _head.localToWorldMatrix * _headRestInverse;

        float wormLength = _length * _h;
        AdvanceCrawl(dt, wormLength);

        for (int i = 0; i < Segments; i++)
        {
            float f = i / (float)(Segments - 1);
            SampleBody(f, wormLength, out Vector3 p, out _, out Vector3 ray);
            float taper = Mathf.Sqrt(Mathf.Sin(Mathf.PI * (0.15f + 0.7f * f)));
            float wave = 1f - _pulseAmount * 0.5f * (1f + Mathf.Sin(_clock * _pulseFrequency - i * 1.1f));
            _points[i] = new Vector4(p.x, p.y, p.z, taper * wave);
            _sides[i] = new Vector4(ray.x, ray.y, ray.z, 0f);
        }

        PushShaderData();
        UpdateXRayWorm(wormLength);
    }

    private void AdvanceCrawl(float dt, float wormLength)
    {
        // Stop-and-go: the worm surges, then lingers.
        float surge = Mathf.PerlinNoise(_clock * 0.6f, _noiseSeed);
        float speed = _crawlRate * _h * Mathf.Lerp(0.05f, 1.6f, Mathf.SmoothStep(0.25f, 0.75f, surge));
        _headS += speed * dt;

        float lookAhead = 0.02f * _h;
        for (int guard = 0; guard < 8 && _pathS[_pathS.Count - 1] < _headS + lookAhead; guard++)
            ExtendPath();

        PrunePath(_headS - wormLength - 0.05f * _h);
    }

    /// <summary>World point, skin normal and outward ray for body point f (0 = head, 1 = tail).</summary>
    private void SampleBody(float f, float wormLength, out Vector3 position, out Vector3 normal, out Vector3 ray)
    {
        float s = _headS - f * wormLength;
        Vector2 p = SamplePath(s);

        Vector2 tangent = SamplePath(s + 0.004f * _h) - SamplePath(s - 0.004f * _h);
        if (tangent.sqrMagnitude > 1e-12f)
        {
            tangent.Normalize();
            float envelope = Mathf.Sin(Mathf.PI * Mathf.Clamp01(0.1f + f * 0.9f));
            float wiggle = _wiggleAmplitude * _h * Mathf.Sin(_clock * _wiggleFrequency - f * 6.5f) * envelope;
            p += new Vector2(-tangent.y, tangent.x) * wiggle;
        }

        SkinPoint(p, out position, out normal, out ray);
    }

    private void PushShaderData()
    {
        _block ??= new MaterialPropertyBlock();
        var paramsV = new Vector4(_bulgeHeight * _h * _strength, _bulgeWidth * _h, _depthTolerance * _h, Segments);
        var tintV = new Vector4(_bruiseTint.r, _bruiseTint.g, _bruiseTint.b, _bruiseStrength * _strength);
        var shadeV = new Vector4(_bumpStrength, _creaseStrength * _strength, 0f, 0f);

        // Read-modify-write: other anomalies (lesions, veins, black eyes) share these blocks.
        foreach (var r in _targets)
        {
            if (r == null) continue;
            r.GetPropertyBlock(_block);
            _block.SetVectorArray(WormPointsId, _points);
            _block.SetVectorArray(WormSidesId, _sides);
            _block.SetVector(WormParamsId, paramsV);
            _block.SetVector(WormTintId, tintV);
            _block.SetVector(WormShadeId, shadeV);
            r.SetPropertyBlock(_block);
        }
    }

    private void ClearShaderData()
    {
        if (_targets.Count == 0) return;
        _block ??= new MaterialPropertyBlock();
        foreach (var r in _targets)
        {
            if (r == null) continue;
            r.GetPropertyBlock(_block);
            _block.SetVector(WormParamsId, Vector4.zero);
            _block.SetVector(WormTintId, Vector4.zero);
            _block.SetVector(WormShadeId, Vector4.zero);
            r.SetPropertyBlock(_block);
        }
    }

    private void UpdateXRayWorm(float wormLength)
    {
        if (_xRayWorm == null || _tubeMesh == null) return;
        if (!_xRayWorm.activeSelf) _xRayWorm.SetActive(true);

        Transform t = _xRayWorm.transform;
        float depth = _xRayDepth * _h;
        float thickness = _xRayThickness * _h * Mathf.Lerp(0.3f, 1f, _strength);

        for (int r = 0; r < TubeRings; r++)
        {
            float f = r / (float)(TubeRings - 1);
            SampleBody(f, wormLength, out Vector3 p, out Vector3 n, out _);
            _centers[r] = p - n * depth;
            _ringNormals[r] = n;
        }

        for (int r = 0; r < TubeRings; r++)
        {
            Vector3 tangent = r == 0 ? _centers[1] - _centers[0]
                            : r == TubeRings - 1 ? _centers[r] - _centers[r - 1]
                            : _centers[r + 1] - _centers[r - 1];
            if (tangent.sqrMagnitude < 1e-10f) tangent = Vector3.Cross(_ringNormals[r], Vector3.right);
            if (tangent.sqrMagnitude < 1e-10f) tangent = Vector3.forward;
            tangent.Normalize();
            Vector3 n1 = Vector3.ProjectOnPlane(_ringNormals[r], tangent).normalized;
            if (n1.sqrMagnitude < 1e-6f) n1 = Vector3.Cross(tangent, Vector3.up).normalized;
            Vector3 n2 = Vector3.Cross(tangent, n1);

            float f = r / (float)(TubeRings - 1);
            // Blunt head, tapering tail, with segment ridges.
            float profile = Mathf.Sqrt(Mathf.Sin(Mathf.PI * Mathf.Lerp(0.08f, 0.92f, f))) * Mathf.Lerp(1f, 0.55f, f);
            float ridge = 1f + 0.12f * Mathf.Sin(f * 40f - _clock * 8f);
            float ringRadius = thickness * 0.5f * profile * ridge;

            for (int k = 0; k < TubeSides; k++)
            {
                float a = k / (float)TubeSides * Mathf.PI * 2f;
                Vector3 nrm = n1 * Mathf.Cos(a) + n2 * Mathf.Sin(a);
                int idx = r * TubeSides + k;
                _tubeVerts[idx] = t.InverseTransformPoint(_centers[r] + nrm * ringRadius);
                _tubeNormals[idx] = t.InverseTransformDirection(nrm);
            }
        }

        Vector3 headDir = _centers[0] - _centers[1];
        Vector3 tailDir = _centers[TubeRings - 1] - _centers[TubeRings - 2];
        headDir = headDir.sqrMagnitude > 1e-12f ? headDir.normalized : Vector3.up;
        tailDir = tailDir.sqrMagnitude > 1e-12f ? tailDir.normalized : Vector3.down;
        int capHead = _tubeVerts.Length - 2, capTail = _tubeVerts.Length - 1;
        _tubeVerts[capHead] = t.InverseTransformPoint(_centers[0] + headDir * thickness * 0.3f);
        _tubeNormals[capHead] = t.InverseTransformDirection(headDir);
        _tubeVerts[capTail] = t.InverseTransformPoint(_centers[TubeRings - 1] + tailDir * thickness * 0.15f);
        _tubeNormals[capTail] = t.InverseTransformDirection(tailDir);

        _tubeMesh.vertices = _tubeVerts;
        _tubeMesh.normals = _tubeNormals;
        _tubeMesh.RecalculateBounds();
    }
}
