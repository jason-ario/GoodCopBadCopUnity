using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Scene-level controller that makes blood seep out of the booth walls and run down them.
/// Driven by <see cref="BloodDrippingWallsAnomaly"/> through <c>IRoomService</c>.
///
/// Each bleeding spot is a URP <see cref="DecalProjector"/> whose texture is drawn procedurally on
/// the CPU: a seep band along the top edge, then individual runs that crawl downwards in a
/// stop-start motion, thin out as they lose volume, and end in a rounded bead. Everything is
/// derived from a single seed, so every peer that starts with the same seed sees the same pattern.
/// Purely local/cosmetic — call it on every peer; it isn't networked.
///
/// Time comes from <see cref="AnomalyRoutines.DeltaTime"/>, so the Anomaly Lab can drive it in Edit Mode.
/// URP never renders decal projectors for preview cameras, so the lab switches to
/// <see cref="DripRenderMode.Mesh"/>, which shows the same texture on transparent quads just off the wall.
/// </summary>
public class BoothBloodDripController : MonoBehaviour
{
    public enum DripRenderMode
    {
        /// <summary>URP decal projectors: wraps onto the real wall surface. Use in game.</summary>
        Decal,
        /// <summary>Transparent quads hovering just off the wall. For preview cameras (Anomaly Lab).</summary>
        Mesh,
    }

    private const int MaxPatchPixels = 512;

    [Header("Rendering")]
    [SerializeField] private DripRenderMode renderMode = DripRenderMode.Decal;

    [Tooltip("Material for Mesh mode (transparent; receives the drip texture and fade through the properties below).")]
    [SerializeField] private Material meshMaterial;

    [SerializeField] private string meshBaseMapProperty = "_BaseMap";
    [SerializeField] private string meshColorProperty = "_BaseColor";

    [Tooltip("Mesh mode: how far the quad sits in front of the wall surface.")]
    [SerializeField] private float meshWallOffset = 0.004f;

    [Header("Decal")]
    [Tooltip("URP decal material (Shader Graphs/Decal). Instanced per wall patch; its base map is replaced by the generated drip texture.")]
    [SerializeField] private Material decalMaterial;

    [Tooltip("Texture property on the decal material that receives the generated drip texture.")]
    [SerializeField] private string baseMapProperty = "Base_Map";

    [Tooltip("Depth of each decal projection box, centred on the wall surface.")]
    [SerializeField] private float projectionDepth = 0.3f;

    [Header("Wall Spots")]
    [Tooltip("Authored bleed origins. Place each ON a booth wall at the height the blood should seep from, " +
             "blue (forward) axis pointing INTO the wall, green (up) axis pointing up.")]
    [SerializeField] private Transform[] dripSpots;

    [Tooltip("How many spots bleed per activation (min/max, picked from the seed).")]
    [SerializeField] private Vector2Int spotsPerActivation = new Vector2Int(2, 4);

    [Header("Auto Wall Discovery (only used when no spots are authored)")]
    [Tooltip("Point inside the booth that rays are cast outward from. Defaults to this transform.")]
    [SerializeField] private Transform boothCenter;

    [Tooltip("Height above the booth center at which walls are searched and blood starts.")]
    [SerializeField] private float discoveryHeight = 0.9f;

    [SerializeField] private float discoveryRadius = 3f;
    [SerializeField] private int discoveryRayCount = 24;
    [SerializeField] private float discoveryMinSpacing = 0.7f;
    [SerializeField] private LayerMask wallLayers = ~0;

    [Header("Patch Size (meters)")]
    [SerializeField] private Vector2 patchWidthRange = new Vector2(0.5f, 1.1f);
    [SerializeField] private Vector2 patchLengthRange = new Vector2(1.0f, 1.8f);

    [Tooltip("Texture resolution of the generated drips. Higher = crisper runs, more CPU per redraw.")]
    [SerializeField] private int pixelsPerMeter = 256;

    [Header("Drips")]
    [Tooltip("Number of runs per meter of patch width (min/max).")]
    [SerializeField] private Vector2 dripsPerMeter = new Vector2(12f, 24f);

    [Tooltip("Width of a single run in millimeters (min/max).")]
    [SerializeField] private Vector2 dripWidthMm = new Vector2(9f, 24f);

    [Tooltip("Seconds a run takes to reach its full length (min/max).")]
    [SerializeField] private Vector2 runDuration = new Vector2(8f, 26f);

    [Tooltip("Max delay before an individual run starts, after its patch begins.")]
    [SerializeField] private float dripStagger = 8f;

    [Tooltip("Max delay between the first and last spot starting to bleed.")]
    [SerializeField] private float spotStagger = 5f;

    [Tooltip("Seconds the seep band along the top takes to fully soak in.")]
    [SerializeField] private float seepDuration = 3f;

    [Tooltip("Max depth of the seep band in millimeters.")]
    [SerializeField] private float seepDepthMm = 60f;

    [Tooltip("How strongly runs stall and surge (0 = smooth, ~0.9 = near stops between surges).")]
    [SerializeField] [Range(0f, 0.95f)] private float stutter = 0.8f;

    [Tooltip("Sideways wander of a run, as a multiple of its width.")]
    [SerializeField] private float wobble = 0.8f;

    [Header("Look")]
    [SerializeField] private Color32 freshColor = new Color32(130, 8, 10, 255);
    [SerializeField] private Color32 edgeColor = new Color32(52, 2, 4, 255);
    [SerializeField] private Color32 highlightColor = new Color32(190, 40, 38, 255);

    [Tooltip("Seconds between texture redraws while runs are still moving.")]
    [SerializeField] private float redrawInterval = 0.05f;

    [SerializeField] private float fadeInDuration = 0.6f;
    [SerializeField] private float fadeOutDuration = 2.5f;

    [Header("Audio")]
    [Tooltip("Optional sound played at each spot when it starts bleeding.")]
    [SerializeField] private AudioClip bleedSound;

    [SerializeField] private float bleedSoundVolume = 0.8f;

    private readonly List<Patch> _patches = new List<Patch>();
    private List<Pose> _discoveredSpots;
    private float _clock;
    private float _startTime;
    private float _nextRedrawTime;
    private bool _isActive;
    private float _fadeOutStartTime = -1f;

    /// <summary>True while blood is running or still fading out.</summary>
    public bool IsDripping => _patches.Count > 0;

    // ──────────────────────────────────────────────────────────────────────────
    // Public API
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Starts bleeding from a seed-chosen subset of the wall spots. Same seed → same spots and runs.
    /// Restarts from scratch if blood is already present.
    /// </summary>
    public void StartDripping(int seed)
    {
        Material template = renderMode == DripRenderMode.Mesh ? meshMaterial : decalMaterial;
        if (template == null)
        {
            Debug.LogWarning($"[BoothBloodDripController] No material assigned for {renderMode} mode.", this);
            return;
        }

        ClearPatches();

        var rng = new System.Random(seed);
        List<Pose> spots = PickSpots(rng);
        if (spots.Count == 0)
        {
            Debug.LogWarning("[BoothBloodDripController] No drip spots authored and no walls found around the booth center.", this);
            return;
        }

        for (int i = 0; i < spots.Count; i++)
        {
            float delay = i == 0 ? 0f : (float)rng.NextDouble() * spotStagger;
            _patches.Add(CreatePatch(spots[i], delay, rng, i));
        }

        _startTime = _clock;
        _nextRedrawTime = 0f;
        _isActive = true;
        _fadeOutStartTime = -1f;

        Debug.Log($"[BoothBloodDripController] Bleeding from {spots.Count} wall spot(s), seed {seed}.");
    }

    /// <summary>Fades the blood out, then removes it.</summary>
    public void StopDripping()
    {
        if (!_isActive)
            return;

        _isActive = false;
        _fadeOutStartTime = _clock;
        if (fadeOutDuration <= 0f)
            ClearPatches();
    }

    /// <summary>Removes all blood immediately without a fade.</summary>
    public void ClearImmediately()
    {
        _isActive = false;
        ClearPatches();
    }

    [ContextMenu("Test: Start Dripping (random seed)")]
    private void TestStart() => StartDripping(Random.Range(1, int.MaxValue));

    [ContextMenu("Test: Stop Dripping")]
    private void TestStop() => StopDripping();

    // ──────────────────────────────────────────────────────────────────────────
    // Lifecycle
    // ──────────────────────────────────────────────────────────────────────────

    private void Update()
    {
        _clock += AnomalyRoutines.DeltaTime;
        if (_patches.Count == 0)
            return;

        float now = _clock;
        float elapsed = now - _startTime;

        float fadeOut = 1f;
        if (_fadeOutStartTime >= 0f)
        {
            fadeOut = 1f - Mathf.Clamp01((now - _fadeOutStartTime) / Mathf.Max(0.01f, fadeOutDuration));
            if (fadeOut <= 0f)
            {
                ClearPatches();
                return;
            }
        }

        bool redraw = now >= _nextRedrawTime;
        if (redraw)
            _nextRedrawTime = now + redrawInterval;

        foreach (Patch patch in _patches)
        {
            float t = elapsed - patch.Delay;
            if (t < 0f)
            {
                SetPatchFade(patch, 0f);
                continue;
            }

            if (!patch.Started)
            {
                patch.Started = true;
                SetPatchVisible(patch, true);
                if (bleedSound != null && SFXController.Instance != null)
                    SFXController.Instance.PlayAtPosition(bleedSound, patch.Root.transform.position, bleedSoundVolume);
            }

            float fadeIn = fadeInDuration > 0f ? Mathf.Clamp01(t / fadeInDuration) : 1f;
            SetPatchFade(patch, Mathf.Min(fadeIn, fadeOut));

            // Freeze the texture once every run has settled (only the fade still changes).
            if (redraw && !patch.Settled)
            {
                patch.Settled = Draw(patch, t);
                patch.Texture.SetPixelData(patch.Pixels, 0);
                patch.Texture.Apply(true, false);
            }
        }
    }

    private void OnDestroy() => ClearPatches();

    // ──────────────────────────────────────────────────────────────────────────
    // Spot selection
    // ──────────────────────────────────────────────────────────────────────────

    private List<Pose> PickSpots(System.Random rng)
    {
        var candidates = new List<Pose>();
        if (dripSpots != null && dripSpots.Length > 0)
        {
            foreach (Transform spot in dripSpots)
            {
                if (spot != null)
                    candidates.Add(new Pose(spot.position, spot.rotation));
            }
        }
        else
        {
            _discoveredSpots ??= DiscoverWallSpots();
            candidates.AddRange(_discoveredSpots);
        }

        // Seeded Fisher-Yates so every peer picks the same subset in the same order.
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        int min = Mathf.Max(1, Mathf.Min(spotsPerActivation.x, spotsPerActivation.y));
        int max = Mathf.Max(min, spotsPerActivation.y);
        int count = Mathf.Min(candidates.Count, rng.Next(min, max + 1));
        return candidates.GetRange(0, count);
    }

    /// <summary>Raycasts outward from the booth center and keeps near-vertical surfaces as bleed spots.</summary>
    private List<Pose> DiscoverWallSpots()
    {
        var spots = new List<Pose>();
        Transform center = boothCenter != null ? boothCenter : transform;
        Vector3 origin = center.position + Vector3.up * discoveryHeight;
        int rays = Mathf.Max(4, discoveryRayCount);

        for (int i = 0; i < rays; i++)
        {
            Vector3 dir = Quaternion.Euler(0f, i * 360f / rays, 0f) * Vector3.forward;
            if (!Physics.Raycast(origin, dir, out RaycastHit hit, discoveryRadius, wallLayers, QueryTriggerInteraction.Ignore))
                continue;

            if (Mathf.Abs(hit.normal.y) > 0.3f)
                continue;

            bool tooClose = false;
            foreach (Pose existing in spots)
            {
                if ((existing.position - hit.point).sqrMagnitude < discoveryMinSpacing * discoveryMinSpacing)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
                continue;

            Vector3 intoWall = -Vector3.ProjectOnPlane(hit.normal, Vector3.up).normalized;
            spots.Add(new Pose(hit.point, Quaternion.LookRotation(intoWall, Vector3.up)));
        }

        return spots;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Patch construction
    // ──────────────────────────────────────────────────────────────────────────

    private sealed class Drip
    {
        public float X;           // column of the run's centre (px)
        public float StartY;      // row the run leaves the seep band (px, 0 = top)
        public float EndY;        // row the run comes to rest (px)
        public float HalfWidth;   // half width at the top (px)
        public float Delay;       // seconds after patch start
        public float Duration;    // seconds to reach EndY
        public float Cycles;      // stall/surge cycles over the run
        public float NoiseOffset; // Perlin lane for the sideways wobble
    }

    private sealed class Patch
    {
        public GameObject Root;
        public DecalProjector Projector;
        public MeshRenderer MeshRenderer;
        public Material Material;
        public Texture2D Texture;
        public Color32[] Pixels;
        public int Width;
        public int Height;
        public float Delay;
        public float SeepDepth;      // px
        public float SeepNoise;
        public Drip[] Drips;
        public bool Started;
        public bool Settled;
    }

    private Patch CreatePatch(Pose spot, float delay, System.Random rng, int index)
    {
        float widthM = Lerp(rng, patchWidthRange.x, patchWidthRange.y);
        float lengthM = Lerp(rng, patchLengthRange.x, patchLengthRange.y);
        int w = Mathf.Clamp(Mathf.RoundToInt(widthM * pixelsPerMeter), 16, MaxPatchPixels);
        int h = Mathf.Clamp(Mathf.RoundToInt(lengthM * pixelsPerMeter), 16, MaxPatchPixels);
        float pxPerMeterX = w / widthM;
        float pxPerMeterY = h / lengthM;

        var patch = new Patch
        {
            Width = w,
            Height = h,
            Delay = delay,
            SeepDepth = seepDepthMm * 0.001f * pxPerMeterY,
            SeepNoise = (float)rng.NextDouble() * 1000f,
            Pixels = new Color32[w * h],
        };

        int dripCount = Mathf.Max(1, Mathf.RoundToInt(Lerp(rng, dripsPerMeter.x, dripsPerMeter.y) * widthM));
        patch.Drips = new Drip[dripCount];
        for (int i = 0; i < dripCount; i++)
        {
            float halfWidth = Mathf.Max(0.8f, Lerp(rng, dripWidthMm.x, dripWidthMm.y) * 0.001f * pxPerMeterX * 0.5f);
            // Bias lengths so most runs stay short and a few reach far down the wall.
            float reach = Mathf.Lerp(0.15f, 0.98f, Mathf.Pow((float)rng.NextDouble(), 1.8f));
            float startY = patch.SeepDepth * Lerp(rng, 0.4f, 0.9f);

            patch.Drips[i] = new Drip
            {
                X = Lerp(rng, halfWidth * 3f, w - halfWidth * 3f),
                StartY = startY,
                EndY = Mathf.Max(startY + halfWidth * 4f, h * reach),
                HalfWidth = halfWidth,
                Delay = Mathf.Pow((float)rng.NextDouble(), 1.5f) * dripStagger + seepDuration * 0.3f,
                Duration = Lerp(rng, runDuration.x, runDuration.y) * Mathf.Lerp(0.6f, 1f, reach),
                Cycles = Lerp(rng, 3f, 7f),
                NoiseOffset = (float)rng.NextDouble() * 1000f,
            };
        }

        patch.Texture = new Texture2D(w, h, TextureFormat.RGBA32, true)
        {
            name = $"Blood Drip Texture {index}",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.DontSave,
        };
        patch.Texture.SetPixelData(patch.Pixels, 0);
        patch.Texture.Apply(true, false);

        bool meshMode = renderMode == DripRenderMode.Mesh;
        Material template = meshMode ? meshMaterial : decalMaterial;
        patch.Material = new Material(template)
        {
            name = $"{template.name} (Blood Drip {index})",
            hideFlags = HideFlags.DontSave,
        };
        patch.Material.SetTexture(meshMode ? meshBaseMapProperty : baseMapProperty, patch.Texture);

        var go = new GameObject($"Blood Drip Patch {index}");
        go.hideFlags = HideFlags.DontSave;
        go.transform.SetParent(transform, false);
        go.transform.SetPositionAndRotation(spot.position, spot.rotation);
        patch.Root = go;

        if (meshMode)
        {
            // Built-in quad faces -Z, i.e. out of the wall towards the viewer; UVs match the decal's.
            var quad = new GameObject("Quad") { hideFlags = HideFlags.DontSave };
            quad.transform.SetParent(go.transform, false);
            quad.transform.localPosition = new Vector3(0f, -lengthM * 0.5f, -meshWallOffset);
            quad.transform.localScale = new Vector3(widthM, lengthM, 1f);
            quad.AddComponent<MeshFilter>().sharedMesh = GetQuadMesh();
            var meshRenderer = quad.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = patch.Material;
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            patch.MeshRenderer = meshRenderer;
        }
        else
        {
            DecalProjector projector = go.AddComponent<DecalProjector>();
            projector.material = patch.Material;
            projector.scaleMode = DecalScaleMode.ScaleInvariant;
            // Anchor the top edge at the spot and hang the patch downwards; centre the depth on the wall.
            projector.size = new Vector3(widthM, lengthM, projectionDepth);
            projector.pivot = new Vector3(0f, -lengthM * 0.5f, 0f);
            // Don't smear onto the floor, ceiling or perpendicular walls.
            projector.startAngleFade = 50f;
            projector.endAngleFade = 75f;
            patch.Projector = projector;
        }

        SetPatchFade(patch, 0f);
        SetPatchVisible(patch, delay <= 0f);
        return patch;
    }

    private void SetPatchFade(Patch patch, float fade)
    {
        if (patch.Projector != null)
        {
            patch.Projector.fadeFactor = fade;
        }
        else if (patch.Material != null && patch.Material.HasProperty(meshColorProperty))
        {
            Color color = patch.Material.GetColor(meshColorProperty);
            color.a = fade;
            patch.Material.SetColor(meshColorProperty, color);
        }
    }

    private static void SetPatchVisible(Patch patch, bool visible)
    {
        if (patch.Projector != null)
            patch.Projector.enabled = visible;
        if (patch.MeshRenderer != null)
            patch.MeshRenderer.enabled = visible;
    }

    private static Mesh s_quadMesh;

    private static Mesh GetQuadMesh()
    {
        if (s_quadMesh != null)
            return s_quadMesh;

        // Unit quad facing -Z with UVs (0,0) bottom-left — same layout as the built-in Quad.
        s_quadMesh = new Mesh
        {
            name = "Blood Drip Quad",
            hideFlags = HideFlags.HideAndDontSave,
            vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f),
            },
            uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) },
            triangles = new[] { 0, 2, 1, 2, 3, 1 },
        };
        s_quadMesh.RecalculateNormals();
        s_quadMesh.RecalculateTangents();
        return s_quadMesh;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Procedural drawing
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>Redraws the patch at time <paramref name="t"/>. Returns true once nothing moves anymore.</summary>
    private bool Draw(Patch patch, float t)
    {
        System.Array.Clear(patch.Pixels, 0, patch.Pixels.Length);
        bool settled = DrawSeep(patch, t);

        foreach (Drip drip in patch.Drips)
        {
            float local = t - drip.Delay;
            if (local <= 0f)
            {
                settled = false;
                continue;
            }

            float u = Mathf.Clamp01(local / drip.Duration);
            if (u < 1f)
                settled = false;

            // Monotonic stall-and-surge easing: f'(u) = 1 + s·cos(2πnu) ≥ 1 - s > 0.
            float twoPiN = 2f * Mathf.PI * drip.Cycles;
            float f = Mathf.Clamp01(u + stutter * Mathf.Sin(twoPiN * u) / twoPiN);
            // Decelerate as the run loses volume.
            float eased = 1f - Mathf.Pow(1f - f, 1.6f);
            float head = Mathf.Lerp(drip.StartY, drip.EndY, eased);

            DrawRun(patch, drip, head);
        }

        return settled;
    }

    private bool DrawSeep(Patch patch, float t)
    {
        float p = seepDuration > 0f ? Mathf.Clamp01(t / seepDuration) : 1f;
        float soak = p * p * (3f - 2f * p);

        for (int x = 0; x < patch.Width; x++)
        {
            float n = Mathf.PerlinNoise(x * 0.045f, patch.SeepNoise);
            float n2 = Mathf.PerlinNoise(x * 0.17f, patch.SeepNoise + 37f);
            // Taper towards the patch sides so the band doesn't end in a hard vertical edge.
            float edge = Mathf.Clamp01(Mathf.Min(x, patch.Width - 1 - x) / (patch.Width * 0.15f));
            float depth = patch.SeepDepth * (0.25f + 0.6f * n + 0.15f * n2) * edge * soak;
            // Ragged top edge, so the band doesn't start on a ruler-straight line.
            float top = patch.SeepDepth * 0.3f * Mathf.PerlinNoise(x * 0.06f, patch.SeepNoise + 71f) * (1f - 0.6f * edge);
            float bottom = top + depth;

            int firstRow = Mathf.Max(0, Mathf.FloorToInt(top));
            int lastRow = Mathf.Min(patch.Height - 1, Mathf.CeilToInt(bottom));
            for (int y = firstRow; y <= lastRow; y++)
            {
                float coverage = Mathf.Clamp01(Mathf.Min(bottom - y, y + 1f - top));
                if (coverage <= 0f)
                    continue;
                float shade = Mathf.Clamp01(1f - (y - top) / Mathf.Max(1f, depth));
                Plot(patch, x, y, coverage, Color32.Lerp(freshColor, edgeColor, 0.35f + 0.4f * shade));
            }
        }

        return p >= 1f;
    }

    private void DrawRun(Patch patch, Drip drip, float head)
    {
        float length = Mathf.Max(1f, drip.EndY - drip.StartY);
        int top = Mathf.FloorToInt(drip.StartY);
        int bottom = Mathf.Min(patch.Height - 1, Mathf.CeilToInt(head));
        float wobbleAmp = drip.HalfWidth * 2f * wobble;

        for (int y = top; y <= bottom; y++)
        {
            // Thin out along the run.
            float s = Mathf.Clamp01((y - drip.StartY) / length);
            float halfWidth = drip.HalfWidth * Mathf.Lerp(1f, 0.55f, s);

            // Teardrop bead at the leading edge: a round cap, then a swell that tapers into the trail.
            float beadRadius = Mathf.Max(1f, halfWidth * 1.45f);
            float d = head - y;
            if (d < 0f)
                continue;
            if (d < beadRadius)
            {
                float k = beadRadius - d;
                halfWidth = Mathf.Sqrt(Mathf.Max(0f, beadRadius * beadRadius - k * k));
            }
            else if (d < beadRadius * 4f)
            {
                float k = (d - beadRadius) / (beadRadius * 3f);
                halfWidth = Mathf.Lerp(beadRadius, halfWidth, k * k * (3f - 2f * k));
            }

            halfWidth = Mathf.Max(0.5f, halfWidth);
            float cx = drip.X + (Mathf.PerlinNoise(drip.NoiseOffset, y * 0.018f) - 0.5f) * 2f * wobbleAmp;

            int x0 = Mathf.Max(0, Mathf.FloorToInt(cx - halfWidth - 1f));
            int x1 = Mathf.Min(patch.Width - 1, Mathf.CeilToInt(cx + halfWidth + 1f));
            for (int x = x0; x <= x1; x++)
            {
                float offset = (x + 0.5f - cx) / halfWidth; // -1..1 across the run
                float coverage = Mathf.Clamp01(halfWidth + 0.5f - Mathf.Abs(x + 0.5f - cx));
                if (coverage <= 0f)
                    continue;

                // Darker edges, saturated core, and a thin wet highlight just left of centre.
                float core = 1f - Mathf.Clamp01(Mathf.Abs(offset));
                Color32 color = Color32.Lerp(edgeColor, freshColor, Mathf.Sqrt(core));
                float highlight = Mathf.Clamp01(1f - Mathf.Abs(offset + 0.35f) * 5f) * (halfWidth > 1.5f ? 0.6f : 0f);
                color = Color32.Lerp(color, highlightColor, highlight);
                Plot(patch, x, y, coverage, color);
            }
        }
    }

    /// <summary>Writes a pixel (row 0 = top of the patch), keeping whichever layer is more opaque.</summary>
    private static void Plot(Patch patch, int x, int y, float coverage, Color32 color)
    {
        int index = (patch.Height - 1 - y) * patch.Width + x;
        byte alpha = (byte)Mathf.RoundToInt(coverage * 255f);
        if (alpha <= patch.Pixels[index].a)
            return;

        color.a = alpha;
        patch.Pixels[index] = color;
    }

    // ──────────────────────────────────────────────────────────────────────────

    private void ClearPatches()
    {
        foreach (Patch patch in _patches)
        {
            if (patch.Root != null)
                DestroyObject(patch.Root);
            DestroyObject(patch.Material);
            DestroyObject(patch.Texture);
        }

        _patches.Clear();
        _fadeOutStartTime = -1f;
    }

    private static void DestroyObject(Object obj)
    {
        if (obj == null)
            return;

        if (Application.isPlaying)
            Destroy(obj);
        else
            DestroyImmediate(obj);
    }

    private static float Lerp(System.Random rng, float min, float max) => Mathf.Lerp(min, max, (float)rng.NextDouble());

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.8f, 0.05f, 0.05f, 0.9f);
        if (dripSpots != null && dripSpots.Length > 0)
        {
            foreach (Transform spot in dripSpots)
            {
                if (spot == null) continue;
                Gizmos.matrix = Matrix4x4.TRS(spot.position, spot.rotation, Vector3.one);
                float w = patchWidthRange.y;
                float l = patchLengthRange.y;
                Gizmos.DrawWireCube(new Vector3(0f, -l * 0.5f, 0f), new Vector3(w, l, projectionDepth));
                Gizmos.DrawLine(Vector3.zero, Vector3.forward * 0.25f);
            }
            Gizmos.matrix = Matrix4x4.identity;
            return;
        }

        Transform center = boothCenter != null ? boothCenter : transform;
        Gizmos.DrawWireSphere(center.position + Vector3.up * discoveryHeight, discoveryRadius);
    }
}
