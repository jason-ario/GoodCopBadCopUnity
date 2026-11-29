using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Runs a small top-down GPU simulation of how interactors disturb the ground fog.
/// The map follows the camera (or a custom target) and stores, per texel:
///   RG = horizontal push velocity (m/s, world XZ)
///   B  = cleared amount (0 = full fog, 1 = carved out)
/// Each frame the field is advected along its own velocity (swirl), decays and
/// slowly refills, then every <see cref="GroundFogInteractor"/> is stamped in.
/// Result is exposed globally to <c>GoodCopBadCop/GroundFog</c> via
/// <c>_GroundFogInteractionTex</c> and <c>_GroundFogInteractionParams</c>.
/// One per scene, client-side visual only.
/// </summary>
public class GroundFogInteractionMap : MonoBehaviour
{
    private const int MaxInteractors = 16;

    private static readonly int InteractionTexId = Shader.PropertyToID("_GroundFogInteractionTex");
    private static readonly int InteractionParamsId = Shader.PropertyToID("_GroundFogInteractionParams");
    private static readonly int PrevTexId = Shader.PropertyToID("_PrevTex");
    private static readonly int CenterId = Shader.PropertyToID("_MapCenter");
    private static readonly int SimParamsId = Shader.PropertyToID("_SimParams");
    private static readonly int SimParams2Id = Shader.PropertyToID("_SimParams2");
    private static readonly int InteractorCountId = Shader.PropertyToID("_InteractorCount");
    private static readonly int InteractorsId = Shader.PropertyToID("_Interactors");
    private static readonly int InteractorVelId = Shader.PropertyToID("_InteractorVel");

    [Header("Map")]
    [Tooltip("Simulation shader (GoodCopBadCop/Hidden/GroundFogInteraction).")]
    [SerializeField] private Shader simulationShader;

    [Tooltip("Follow target. Falls back to Camera.main when empty.")]
    [SerializeField] private Transform followTarget;

    [Tooltip("World size (m) of the square area simulated around the target.")]
    [SerializeField] private float worldSize = 40f;

    [SerializeField] private int resolution = 256;

    [Header("Simulation")]
    [Tooltip("How quickly push velocity dies out (per second).")]
    [SerializeField] private float velocityDecay = 1.6f;

    [Tooltip("How quickly carved fog fills back in (per second).")]
    [SerializeField] private float refillRate = 0.35f;

    [Tooltip("How strongly the field swirls along its own velocity.")]
    [SerializeField] private float advection = 1f;

    [Tooltip("How strongly fog is shoved outward from the interactor (vs along its motion).")]
    [SerializeField] private float outwardPush = 0.7f;

    [Tooltip("Max stored velocity magnitude (m/s).")]
    [SerializeField] private float maxVelocity = 8f;

    [Header("Debug")]
    [Tooltip("Draws the interaction map (red/green = push, blue = carved) and interactor count in the top-left corner.")]
    [SerializeField] private bool showDebug = false;

    private CommandBuffer _cmd;
    private int _debugInteractorCount;

    private Material _simMaterial;
    private RenderTexture _rtA;
    private RenderTexture _rtB;
    private Vector3 _prevCenter;
    private bool _hasPrev;
    private readonly Vector4[] _interactors = new Vector4[MaxInteractors];
    private readonly Vector4[] _interactorVel = new Vector4[MaxInteractors];

    private void OnEnable()
    {
        if (simulationShader == null) simulationShader = Shader.Find("GoodCopBadCop/Hidden/GroundFogInteraction");
        if (simulationShader == null)
        {
            Debug.LogError("[GroundFogInteractionMap] Simulation shader missing.", this);
            enabled = false;
            return;
        }

        _simMaterial = new Material(simulationShader) { hideFlags = HideFlags.HideAndDontSave };
        _cmd = new CommandBuffer { name = "GroundFogInteraction" };
        _rtA = CreateRT();
        _rtB = CreateRT();
        _hasPrev = false;
        Shader.SetGlobalTexture(InteractionTexId, _rtA);
    }

    private void OnDisable()
    {
        ReleaseRT(ref _rtA);
        ReleaseRT(ref _rtB);
        if (_simMaterial != null) Destroy(_simMaterial);
        _cmd?.Release();
        _cmd = null;
        Shader.SetGlobalTexture(InteractionTexId, Texture2D.blackTexture);
        Shader.SetGlobalVector(InteractionParamsId, Vector4.zero);
    }

    private RenderTexture CreateRT()
    {
        var rt = new RenderTexture(resolution, resolution, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
        {
            name = "GroundFogInteraction",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            useMipMap = false
        };
        rt.Create();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        GL.Clear(false, true, Color.clear);
        RenderTexture.active = prev;
        return rt;
    }

    private static void ReleaseRT(ref RenderTexture rt)
    {
        if (rt == null) return;
        rt.Release();
        Destroy(rt);
        rt = null;
    }

    private void Update()
    {
        Transform target = ResolveFollowTarget();
        if (target == null) return;

        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        if (dt <= 0f) return;

        // Snap center to texel grid to avoid shimmering as the map scrolls.
        float texel = worldSize / resolution;
        Vector3 tp = target.position;
        Vector3 center = new Vector3(Mathf.Round(tp.x / texel) * texel, tp.y, Mathf.Round(tp.z / texel) * texel);
        if (!_hasPrev) { _prevCenter = center; _hasPrev = true; }

        int count = 0;
        var list = GroundFogInteractor.Active;
        for (int i = 0; i < list.Count && count < MaxInteractors; i++)
        {
            GroundFogInteractor it = list[i];
            if (it == null) continue;
            Vector3 p = it.transform.position;
            if (it.MaxHeightAboveGround > 0f && p.y - tp.y > it.MaxHeightAboveGround) continue;
            float half = worldSize * 0.5f + it.Radius;
            if (Mathf.Abs(p.x - center.x) > half || Mathf.Abs(p.z - center.z) > half) continue;
            Vector3 v = it.Velocity;
            _interactors[count] = new Vector4(p.x, p.z, it.Radius, it.Strength);
            _interactorVel[count] = new Vector4(v.x, v.z, 0f, 0f);
            count++;
        }

        _simMaterial.SetTexture(PrevTexId, _rtA);
        _simMaterial.SetVector(CenterId, new Vector4(center.x, center.z, _prevCenter.x, _prevCenter.z));
        _simMaterial.SetVector(SimParamsId, new Vector4(worldSize, dt, velocityDecay, refillRate));
        _simMaterial.SetVector(SimParams2Id, new Vector4(advection, outwardPush, maxVelocity, 1f / resolution));
        _simMaterial.SetInt(InteractorCountId, count);
        _simMaterial.SetVectorArray(InteractorsId, _interactors);
        _simMaterial.SetVectorArray(InteractorVelId, _interactorVel);

        // Fullscreen procedural triangle; avoids Graphics.Blit's reliance on legacy camera matrices under URP.
        _cmd.Clear();
        _cmd.SetRenderTarget(_rtB);
        _cmd.DrawProcedural(Matrix4x4.identity, _simMaterial, 0, MeshTopology.Triangles, 3);
        Graphics.ExecuteCommandBuffer(_cmd);

        (_rtA, _rtB) = (_rtB, _rtA);
        _prevCenter = center;
        _debugInteractorCount = count;

        Shader.SetGlobalTexture(InteractionTexId, _rtA);
        Shader.SetGlobalVector(InteractionParamsId, new Vector4(center.x, center.z, worldSize, 1f));
    }

    private Transform ResolveFollowTarget()
    {
        if (followTarget != null) return followTarget;
        Camera cam = Camera.main;
        if (cam != null) return cam.transform;
        // No MainCamera-tagged camera: fall back to the first active interactor (usually the local player).
        var list = GroundFogInteractor.Active;
        for (int i = 0; i < list.Count; i++)
            if (list[i] != null) return list[i].transform;
        return null;
    }

    private void OnGUI()
    {
        if (!showDebug || _rtA == null) return;
        GUI.DrawTexture(new Rect(10, 10, 192, 192), _rtA, ScaleMode.StretchToFill, false);
        GUI.Label(new Rect(10, 205, 400, 22), $"Ground fog interactors: {_debugInteractorCount} / registered {GroundFogInteractor.Active.Count}");
    }
}
