using System.Collections.Generic;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

/// <summary>One seeded infestation per suspect. Each worm has its own surface, crawl and X-ray tube.</summary>
[DisallowMultipleComponent]
public class SubdermalWormAnomaly : InternalAnomaly, ISeededAnomaly
{
    private const int Segments = 8;          // Must match WORM_MAX_SEGMENTS in Character Shader.
    private const int TubeRings = 32;
    private const int TubeSides = 8;
    private const int GridHeights = 32;
    private const int GridAngles = 48;
    private const string CharacterShaderName = "Character Shader";

    private static readonly int WormPointsId = Shader.PropertyToID("_WormPoints");
    private static readonly int WormSidesId  = Shader.PropertyToID("_WormSides");
    private static readonly int WormParamsId = Shader.PropertyToID("_WormParams");
    private static readonly int WormTintId   = Shader.PropertyToID("_WormTint");
    private static readonly int WormShadeId  = Shader.PropertyToID("_WormShade");

    [Header("Head and neck region")]
    [Tooltip("Lowest point, as a fraction of the neck bone → head bone distance (0 = neck bone, 1 = head bone).")]
    [SerializeField, Range(0f, 1f)] private float _neckStart = 0.35f;
    [Tooltip("Highest point, in hips-to-head units above the head bone (roughly the forehead).")]
    [SerializeField] private float _faceTop = 0.24f;
    [Tooltip("How far around from the face's forward the worm may go, in degrees. Keep under ~80 to stay off the ears.")]
    [SerializeField, Range(20f, 150f)] private float _faceAngle = 75f;
    [Tooltip("Max distance from the head axis that still counts as skin, in hips-to-head units.")]
    [SerializeField] private float _maxReach = 0.25f;

    [Header("Worm Shape (hips-to-head units)")]
    [SerializeField] private float _length = 0.18f;
    [SerializeField] private float _bulgeHeight = 0.0058f;
    [Tooltip("Width of the ridge (Gaussian sigma).")]
    [SerializeField] private float _bulgeWidth = 0.0086f;
    [Tooltip("How far in or out of the measured skin surface the ridge still applies. Covers small differences between the measured surface and the animated mesh.")]
    [SerializeField] private float _depthTolerance = 0.039f;
    [Tooltip("How far beneath the skin the X-ray worm sits.")]
    [SerializeField] private float _xRayDepth = 0.012f;
    [SerializeField] private float _xRayThickness = 0.026f;

    [Header("Motion")]
    [Tooltip("Crawl speed in hips-to-head units per second (modulated by a stop-and-go noise).")]
    [SerializeField] private float _crawlRate = 0.07f;
    [Tooltip("Distance between random waypoints, hips-to-head units (min, max).")]
    [SerializeField] private Vector2 _legLength = new Vector2(0.08f, 0.22f);
    [Tooltip("Chance that the next waypoint crosses to the other side of the region.")]
    [SerializeField, Range(0f, 1f)] private float _crossFaceBias = 0.7f;
    [Tooltip("Side-to-side snaking of the body, hips-to-head units.")]
    [SerializeField] private float _wiggleAmplitude = 0.016f;
    [SerializeField] private float _wiggleFrequency = 5f;
    [Tooltip("Peristaltic wave travelling down the body.")]
    [SerializeField] private float _pulseFrequency = 3.5f;
    [SerializeField, Range(0f, 1f)] private float _pulseAmount = 0.35f;
    [SerializeField] private float _fadeDuration = 0.48f;

    [Header("Look")]
    [Tooltip("Multiplied into the skin albedo over the bulge (bruised, stretched skin).")]
    [SerializeField, ColorUsage(false, true)] private Color _bruiseTint = new Color(1.61f, 0.52f, 0.41f, 1f);
    [SerializeField, Range(0f, 1f)] private float _bruiseStrength = 0.94f;
    [Tooltip("How strongly the ridge bends the skin's shading normal (per pixel). This is what makes the bulge read under toon lighting on low-poly meshes.")]
    [SerializeField, Range(0f, 8f)] private float _bumpStrength = 1.02f;
    [Tooltip("Darkening along the flanks of the ridge, where the skin folds in beside the worm.")]
    [SerializeField, Range(0f, 1f)] private float _creaseStrength = 0.5f;
    [SerializeField] private Color _xRayColor = new Color(1f, 0.84f, 0.29f, 1f);

    [Header("Overrides (optional)")]
    [Tooltip("Optional meshes to measure instead of the active skinned body.")]
    [SerializeField] private Renderer[] _renderers;

    private const int MaxWorms = 2; // Matches WORM_MAX_COUNT in Character Shader.
    private static readonly int WormBoundsId = Shader.PropertyToID("_WormBounds");
    private readonly List<Renderer> _targets = new();
    private MaterialPropertyBlock _block;
    private Animator _animator;
    private float _h;
    private float _strength;
    private bool _active;
    private Coroutine _editorLoop;
    private Worm[] _worms;
    private int _count;
    private Vector4[] _points, _sides, _bounds;

    // Sample without replacement. The last value is the expected skin radius in torso units
    // when a region has no skinned geometry (for example a rigid boot).
    private static readonly (Bone Start, Bone End, float Radius)[] Regions =
    {
        (Bone.Neck, Bone.Head, .14f),
        (Bone.Chest, Bone.Neck, .19f),
        (Bone.Hips, Bone.Chest, .18f),
        (Bone.LeftUpperArm, Bone.LeftLowerArm, .066f),
        (Bone.RightUpperArm, Bone.RightLowerArm, .066f),
        (Bone.LeftLowerArm, Bone.LeftHand, .055f),
        (Bone.RightLowerArm, Bone.RightHand, .055f),
        (Bone.LeftHand, Bone.LeftMiddleDistal, .042f),
        (Bone.RightHand, Bone.RightMiddleDistal, .042f),
        (Bone.LeftUpperLeg, Bone.LeftLowerLeg, .10f),
        (Bone.RightUpperLeg, Bone.RightLowerLeg, .10f),
        (Bone.LeftLowerLeg, Bone.LeftFoot, .075f),
        (Bone.RightLowerLeg, Bone.RightFoot, .075f),
        (Bone.LeftFoot, Bone.LeftToes, .065f),
        (Bone.RightFoot, Bone.RightToes, .065f)
    };

    public override void ActivateAnomaly() => ActivateWithSeed(PickSeed());

    public int PickSeed() => Random.Range(1, int.MaxValue);

    public void ActivateWithSeed(int seed)
    {
        InitializeDisabled();
        base.ActivateAnomaly();
        Transform root = GetSuspectRoot();
        _animator = FindActiveHumanoid(root);
        if (_animator == null) return;
        Transform Joint(Bone id) => _animator.GetBoneTransform(id);
        _h = Vector3.Distance(Joint(Bone.Hips).position, Joint(Bone.Head).position);
        if (_h < .001f) return;

        var random = new System.Random(seed == 0 ? PickSeed() : seed);
        int desired = random.Next(1, MaxWorms + 1);
        var available = new List<int>();
        for (int i = 0; i < Regions.Length; i++)
        {
            var region = Regions[i];
            var a = Joint(region.Start);
            var b = Joint(region.End);
            if (a != null && b != null && Vector3.Distance(a.position, b.position) > .025f * _h)
                available.Add(i);
        }

        _worms ??= new Worm[MaxWorms];
        _points ??= new Vector4[Segments * MaxWorms];
        _sides ??= new Vector4[Segments * MaxWorms];
        _bounds ??= new Vector4[MaxWorms];
        // Prefer a readable cheek on exposed faces. A second worm still uses the
        // seeded body path. Masks and unsupported skin shaders keep the original scan.
        float cheekSide = (seed & 2) == 0 ? -1f : 1f;
        var skin = BakeSkin(root, out var exposed, cheekSide, out float cheekDepth);
        bool onFace = cheekDepth > 0f && available.Contains(0);
        while (_count < desired && available.Count > 0)
        {
            int index = onFace && _count == 0 ? available.IndexOf(0) : random.Next(available.Count);
            var region = Regions[available[index]];
            available.RemoveAt(index);
            var worm = _worms[_count] ??= new Worm(this);
            worm.Begin(root, Joint(region.Start), Joint(region.End), region.End == Bone.Head,
                region.Radius, skin, exposed, random.Next(), cheekSide, onFace && _count == 0 ? cheekDepth : 0f);
            _count++;
        }
        _active = _count > 0;
        if (_active) StartEditorLoop();
    }

    public override void DeactivateAnomaly()
    {
        base.DeactivateAnomaly();
        _active = false;
    }

    public override void InitializeDisabled()
    {
        _active = false;
        _strength = 0f;
        StopEditorLoop();
        ClearShaderData();
        _targets.Clear();
        for (int i = 0; i < _count; i++) _worms[i].Hide();
        _count = 0;
    }

    private void OnDisable() => InitializeDisabled();

    private void OnDestroy()
    {
        if (_worms == null) return;
        foreach (var worm in _worms) worm?.Dispose();
    }

    /// <summary>Destroy works only in Play Mode; editor previews (Anomaly Lab) need DestroyImmediate.</summary>
    private static void SafeDestroy(UnityEngine.Object obj)
    {
        if (Application.isPlaying) Destroy(obj);
        else DestroyImmediate(obj);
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

    // Bake once per activation. Ordinary Lit meshes can still locate a parasite in
    // the scanner, even though only Character Shader supports the raised skin effect.
    private List<Vector3> BakeSkin(Transform root, out List<Vector3> exposed, float side, out float depth)
    {
        var head = _animator.GetBoneTransform(Bone.Head);
        var toHead = Matrix4x4.TRS(head.position, head.rotation, Vector3.one * _h).inverse;
        var triangles = new List<int>();
        depth = 0f;
        var skin = new List<Vector3>();
        exposed = new List<Vector3>();
        var verts = new List<Vector3>();
        var baked = new Mesh();
        int hidden = LayerMask.NameToLayer(XRayCamera.SkeletonLayer);
        var meshes = _renderers != null && _renderers.Length > 0
            ? _renderers : root.GetComponentsInChildren<SkinnedMeshRenderer>();
        try
        {
            foreach (var r in meshes)
            {
                if (r is not SkinnedMeshRenderer smr || !smr.enabled || !smr.gameObject.activeInHierarchy ||
                    smr.sharedMesh == null || smr.gameObject.layer == hidden) continue;
                var materials = smr.sharedMaterials;
                foreach (var mat in materials)
                {
                    if (mat == null || !mat.shader.name.Contains(CharacterShaderName)) continue;
                    _targets.Add(smr);
                    break;
                }
                // Bake in renderer space, then use the full transform once. With false,
                // scaled rigs can already carry their scale in the returned vertices.
                smr.BakeMesh(baked, true);
                baked.GetVertices(verts);
                var matrix = smr.transform.localToWorldMatrix;
                bool isSkin = _targets.Contains(smr);
                if (isSkin)
                {
                    // Measure once, before creating the X-ray proxy. Skip other submeshes
                    // such as teeth and clothing, even when the renderer is shared.
                    for (int i = 0; i < Mathf.Min(materials.Length, baked.subMeshCount); i++)
                    {
                        if (!materials[i] || !materials[i].shader.name.Contains(CharacterShaderName)) continue;
                        baked.GetTriangles(triangles, i);
                        depth = Mathf.Max(depth, CheekDepth(verts, triangles, toHead * matrix, side));
                    }
                }
                foreach (var vertex in verts)
                {
                    var point = matrix.MultiplyPoint3x4(vertex);
                    skin.Add(point);
                    if (isSkin) exposed.Add(point);
                }
            }
        }
        finally { SafeDestroy(baked); }
        return skin;
    }

    // Intersect a short ray with the posed skin in head space. This works on
    // sparse faces even when there is no vertex at the center of the cheek.
    private static float CheekDepth(List<Vector3> vertices, List<int> triangles, Matrix4x4 toHead, float side)
    {
        var target = new Vector3(.067f * side, .046f, 0f);
        float front = 0f;
        for (int i = 0; i < triangles.Count; i += 3)
        {
            var a = toHead.MultiplyPoint3x4(vertices[triangles[i]]);
            var b = toHead.MultiplyPoint3x4(vertices[triangles[i + 1]]) - a;
            var c = toHead.MultiplyPoint3x4(vertices[triangles[i + 2]]) - a;
            float det = b.x * c.y - c.x * b.y;
            if (Mathf.Abs(det) < 1e-8f) continue;
            var d = target - a;
            float u = (d.x * c.y - d.y * c.x) / det;
            float v = (b.x * d.y - b.y * d.x) / det;
            if (u < 0 || v < 0 || u + v > 1) continue;
            float z = a.z + b.z * u + c.z * v;
            if (z > .065f && z < .3f) front = Mathf.Max(front, z);
        }
        return front;
    }

    // Same delayed sideways motion and blunt, segmented silhouette as the checkpoint close-up.
    public static Vector2 CheekOffset(float clock, float fraction)
    {
        float age = clock - .22f * fraction;
        float travel = .5f - .5f * Mathf.Cos(age * 2.12f);
        return new Vector2(.013f * Mathf.Sin(age * 4.5f - fraction * 3.85f)
            + .004f * Mathf.Sin(age * 6f - 1.3f * fraction), .033f * travel - .054f * fraction);
    }

    public static float SegmentScale(int index, float clock)
    {
        float swell = .5f + .5f * Mathf.Cos(13f * clock + 6f * index / (Segments - 1));
        return index switch
        {
            0 => 1.12f, 1 => .72f, 2 => .90f + .23f * swell, 3 => .76f,
            4 => .86f + .26f * swell, 5 => .65f, 6 => .84f + .13f * swell, _ => .13f
        };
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
        if (_count == 0) return;
        if (_animator == null || !_animator.isActiveAndEnabled)
        {
            InitializeDisabled();
            return;
        }

        float dt = AnomalyRoutines.DeltaTime;
        float fadeStep = _fadeDuration > 0f ? dt / _fadeDuration : 1f;
        _strength = Mathf.MoveTowards(_strength, _active ? 1f : 0f, fadeStep);
        if (!_active && _strength <= 0f)
        {
            InitializeDisabled();
            return;
        }

        for (int i = 0; i < _count; i++) _worms[i].Step(i, dt);
        PushShaderData();
    }

    private void PushShaderData()
    {
        if (_targets.Count == 0) return;
        _block ??= new MaterialPropertyBlock();
        var paramsV = new Vector4(_bulgeHeight * _h * _strength, _bulgeWidth * _h, _depthTolerance * _h, _count);
        var tintV = new Vector4(_bruiseTint.r, _bruiseTint.g, _bruiseTint.b, _bruiseStrength * _strength);
        var shadeV = new Vector4(_bumpStrength, _creaseStrength * _strength, 0f, 0f);

        // Read-modify-write: other anomalies (lesions, veins, black eyes) share these blocks.
        foreach (var r in _targets)
        {
            if (r == null) continue;
            r.GetPropertyBlock(_block);
            _block.SetVectorArray(WormBoundsId, _bounds);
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

    private sealed class Worm
    {
        private readonly SubdermalWormAnomaly _owner;
        private float _h => _owner._h;
        private Transform _start, _end;
        private float _arc;
        private float _clock;
        private float _cheekSide, _cheekDepth;
        // Rest frame, captured at activation (world space at that moment).
        private Vector3 _restOrigin, _restAxis, _restForward;
        private Matrix4x4 _startRestInverse, _endRestInverse;
        private Matrix4x4 _startDelta, _endDelta;
        private float _span;                       // region length at rest
        private float _gridTMin, _gridTMax;
        private readonly float[] _radius = new float[GridHeights * GridAngles];
        private float _regionTMin, _regionTMax, _regionXMax, _rRef;

        // Path in param space: x = angle (radians) * _rRef (≈ arc length), y = height t along the axis.
        private System.Random _rng;
        private float _noiseSeed;
        private readonly List<Vector2> _waypoints = new List<Vector2>();
        private readonly List<Vector2> _path = new List<Vector2>();
        private readonly List<float> _pathS = new List<float>();
        private float _headS;

        private GameObject _xRayWorm;
        private Mesh _tubeMesh;
        private Vector3[] _tubeVerts;
        private Vector3[] _tubeNormals;
        private readonly Vector3[] _centers = new Vector3[TubeRings];
        private readonly Vector3[] _ringNormals = new Vector3[TubeRings];

        public Worm(SubdermalWormAnomaly owner) => _owner = owner;

        public void Hide()
        {
            if (_xRayWorm != null) _xRayWorm.SetActive(false);
        }

        public void Dispose()
        {
            if (_tubeMesh != null) SafeDestroy(_tubeMesh);
            if (_xRayWorm != null) SafeDestroy(_xRayWorm);
        }

        public void Begin(Transform root, Transform start, Transform end, bool head,
            float radius, List<Vector3> skin, List<Vector3> exposed, int seed, float cheekSide, float cheekDepth)
        {
            _start = start;
            _end = end;
            _restOrigin = start.position;
            Vector3 dir = end.position - _restOrigin;
            _span = dir.magnitude;
            _restAxis = dir.normalized;
            _rng = new System.Random(seed);
            _noiseSeed = Rand01() * 1000f;
            _cheekSide = cheekSide;
            _cheekDepth = cheekDepth;
            _clock = 0f;
            if (cheekDepth > 0f)
            {
                _clock = Rand01() * 6f;
                EnsureXRayWorm(root);
                _xRayWorm.name = "Subdermal Worm (X-ray) " + end.name;
                UpdateXRayWorm(_owner._length * _h);
                return;
            }
            var rig = _owner._animator.transform;
            Vector3 forward = Vector3.ProjectOnPlane(rig.forward, _restAxis);
            if (forward.sqrMagnitude < .01f) forward = Vector3.ProjectOnPlane(rig.up, _restAxis);
            // Rotate the patch around the bone so the back and sides are eligible too.
            _restForward = Quaternion.AngleAxis(Rand01() * 360f, _restAxis) * forward.normalized;
            _startRestInverse = start.worldToLocalMatrix;
            _endRestInverse = end.worldToLocalMatrix;
            _arc = head ? _owner._faceAngle : 95f;
            _regionTMin = _span * (head ? _owner._neckStart : .09f);
            _regionTMax = head ? _span + _owner._faceTop * _h : _span * .91f;
            float margin = Mathf.Min(.045f * _h, _span * .09f);
            _gridTMin = _regionTMin - margin;
            _gridTMax = _regionTMax + margin;
            // Prefer skin over hair and clothes. Some characters use a separate
            // material for each limb, so fall back to the full skinned surface.
            float reach = (head ? _owner._maxReach : radius * 1.55f) * _h;
            System.Array.Fill(_radius, -1f);
            if (MeasureSkin(exposed, reach) < 8) MeasureSkin(skin, reach);
            FinishSurface(radius * _h);
            EnsureXRayWorm(root);
            _xRayWorm.name = "Subdermal Worm (X-ray) " + start.name;
            InitPath();
            StepGeometry(_owner._length * _h);
            _xRayWorm.SetActive(true);
        }

        private int MeasureSkin(List<Vector3> skin, float maxReach)
        {
            int hits = 0;
            foreach (var vertex in skin)
            {
                Vector3 d = vertex - _restOrigin;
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

            return hits;
        }

        private void FinishSurface(float fallback)
        {
            if (System.Array.FindIndex(_radius, r => r > 0f) < 0) System.Array.Fill(_radius, fallback);
            else
            {
                FillGridGaps();
                SmoothGrid();
            }

            // Reference radius (patch average) converts angles to arc length for even path spacing.
            float sum = 0f; int count = 0;
            for (int ti = 0; ti < GridHeights; ti++)
            {
                float t = Mathf.Lerp(_gridTMin, _gridTMax, ti / (float)(GridHeights - 1));
                if (t < _regionTMin || t > _regionTMax) continue;
                for (int ai = 0; ai < GridAngles; ai++)
                {
                    float angle = (ai + 0.5f) / GridAngles * 360f - 180f;
                    if (Mathf.Abs(angle) > _arc) continue;
                    sum += _radius[ti * GridAngles + ai];
                    count++;
                }
            }
            _rRef = count > 0 && sum > 0f ? sum / count : 0.07f * _h;
            _regionXMax = _arc * Mathf.Deg2Rad * _rRef;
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
        /// Current world point, outward skin normal, and outward ray (from the bone axis through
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

            // Blend near the distal joint to keep the tube attached as the limb bends.
            float blend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_span * 0.83f, _span * 1.12f, p.y));
            position = Vector3.Lerp(_startDelta.MultiplyPoint3x4(rest), _endDelta.MultiplyPoint3x4(rest), blend);
            normal = Vector3.Lerp(_startDelta.MultiplyVector(restNormal), _endDelta.MultiplyVector(restNormal), blend).normalized;
            ray = Vector3.Lerp(_startDelta.MultiplyVector(restRay), _endDelta.MultiplyVector(restRay), blend).normalized;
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
                _xRayWorm.AddComponent<XRayInternalPart>().Configure(XRayInternalPart.PartKind.Parasite, _owner._xRayColor);
            }

            // Child of the suspect (so XRayCamera finds it) but outside the rig, so it never
            // suppresses fitted X-ray anatomy or follows a deactivated base/mutant version.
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
                    // Wind the sides outward to match the ring normals and end caps.
                    tris.Add(a); tris.Add(b); tris.Add(c);
                    tris.Add(b); tris.Add(d); tris.Add(c);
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

            // Start on a random side, somewhere between the two joints, then wander.
            float side = Rand01() < 0.5f ? -1f : 1f;
            var start = new Vector2(side * Mathf.Lerp(0.5f, 1f, Rand01()) * _regionXMax,
                                    Mathf.Lerp(_regionTMin, _regionTMax, Rand01()));
            start = ClampToRegion(start);

            _waypoints.Add(start); // duplicated as the first Catmull-Rom control point
            _waypoints.Add(start);
            AppendPathPoint(start);
            // Seed the whole body before the first scan, even when the crawl starts at rest.
            _headS = _owner._length * _h;
            AdvanceCrawl(0f, _headS);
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
            bool crossRegion = Rand01() < _owner._crossFaceBias;

            Vector2 best = last;
            float bestScore = float.NegativeInfinity;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                float angle = Rand01() * Mathf.PI * 2f;
                float len = Mathf.Lerp(_owner._legLength.x, _owner._legLength.y, Rand01()) * _h;
                Vector2 candidate = ClampToRegion(last + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * len);
                Vector2 step = candidate - last;
                if (step.sqrMagnitude < 1e-10f) continue;

                float score = step.magnitude / (_owner._legLength.y * _h);                  // prefer real moves, not corners
                if (haveDir) score += 0.8f * Vector2.Dot(step.normalized, lastDir);  // avoid doubling back
                if (crossRegion && Mathf.Abs(last.x) > 0.15f * _regionXMax && Mathf.Sign(candidate.x) != Mathf.Sign(last.x))
                    score += 1f;                                                      // cross to the other side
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

        public void Step(int index, float dt)
        {
            _clock += dt;
            float wormLength = _owner._length * _h;
            if (_cheekDepth > 0f) UpdateXRayWorm(wormLength);
            else
            {
                AdvanceCrawl(dt, wormLength);
                StepGeometry(wormLength);
            }
            int offset = index * Segments;
            var bounds = new Bounds();
            for (int i = 0; i < Segments; i++)
            {
                float f = i / (float)(Segments - 1);
                SampleBody(f, wormLength, out Vector3 p, out _, out Vector3 ray);
                if (i == 0) bounds.center = p;
                else bounds.Encapsulate(p);
                float swell = SegmentScale(i, _clock);
                if (_cheekDepth == 0f)
                    swell *= 1f - _owner._pulseAmount * .5f * (1f + Mathf.Sin(_clock * _owner._pulseFrequency - i * 1.1f));
                _owner._points[offset + i] = new Vector4(p.x, p.y, p.z, swell);
                _owner._sides[offset + i] = new Vector4(ray.x, ray.y, ray.z, 0f);
            }

            float reach = bounds.extents.magnitude + (_owner._depthTolerance + 3f * _owner._bulgeWidth) * _h;
            var c = bounds.center;
            _owner._bounds[index] = new Vector4(c.x, c.y, c.z, reach * reach);
        }

        private void StepGeometry(float wormLength)
        {
            _startDelta = _start.localToWorldMatrix * _startRestInverse;
            _endDelta = _end.localToWorldMatrix * _endRestInverse;
            UpdateXRayWorm(wormLength);
        }

        private void AdvanceCrawl(float dt, float wormLength)
        {
            // Stop-and-go: the worm surges, then lingers.
            float surge = Mathf.PerlinNoise(_clock * 0.6f, _noiseSeed);
            float speed = _owner._crawlRate * _h * Mathf.Lerp(0.05f, 1.6f, Mathf.SmoothStep(0.25f, 0.75f, surge));
            _headS += speed * dt;

            float lookAhead = 0.02f * _h;
            for (int guard = 0; guard < 8 && _pathS[_pathS.Count - 1] < _headS + lookAhead; guard++)
                ExtendPath();

            PrunePath(_headS - wormLength - 0.05f * _h);
        }

        /// <summary>World point, skin normal and outward ray for body point f (0 = head, 1 = tail).</summary>
        private void SampleBody(float f, float wormLength, out Vector3 position, out Vector3 normal, out Vector3 ray)
        {
            if (_cheekDepth > 0f)
            {
                Vector2 offset = CheekOffset(_clock, f);
                var local = new Vector3(_cheekSide * (.067f - offset.x), .061f + offset.y * 1.12f,
                    _cheekDepth + .42f * offset.x);
                position = _end.position + _end.rotation * (local * _h);
                normal = ray = _end.rotation * new Vector3(.39f * _cheekSide, 0f, .92f);
                return;
            }

            float s = _headS - f * wormLength;
            Vector2 p = SamplePath(s);

            Vector2 tangent = SamplePath(s + 0.004f * _h) - SamplePath(s - 0.004f * _h);
            if (tangent.sqrMagnitude > 1e-12f)
            {
                tangent.Normalize();
                float envelope = Mathf.Sin(Mathf.PI * Mathf.Clamp01(0.1f + f * 0.9f));
                float wiggle = _owner._wiggleAmplitude * _h * Mathf.Sin(_clock * _owner._wiggleFrequency - f * 6.5f) * envelope;
                p += new Vector2(-tangent.y, tangent.x) * wiggle;
            }

            SkinPoint(p, out position, out normal, out ray);
        }

        private void UpdateXRayWorm(float wormLength)
        {
            if (_xRayWorm == null || _tubeMesh == null) return;
            if (!_xRayWorm.activeSelf) _xRayWorm.SetActive(true);

            Transform t = _xRayWorm.transform;
            float depth = _owner._xRayDepth * _h;
            float thickness = _owner._xRayThickness * _h * Mathf.Lerp(0.3f, 1f, _owner._strength);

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
                float profile = Mathf.Lerp(1f, 0.14f, f * f) * (0.72f + 0.28f * Mathf.SmoothStep(0f, 1f, f * 12f));
                float contraction = 1f - 0.24f * Mathf.Pow(Mathf.Max(0f, Mathf.Cos(f * 12f - _clock * _owner._pulseFrequency)), 4f);
                float ridge = 1f + 0.13f * Mathf.Sin(f * 48f);
                float ringRadius = thickness * 0.5f * profile * ridge * contraction;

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
}
