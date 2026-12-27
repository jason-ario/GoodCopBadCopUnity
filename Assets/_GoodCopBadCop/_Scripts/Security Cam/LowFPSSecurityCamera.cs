using System.Collections;
using UnityEngine;

[RequireComponent(typeof(Camera))]
public class LowFPSSecurityCamera : MonoBehaviour
{
    [Header("Timing")]
    [Min(0.1f)] public float updatesPerSecond = 5f;
    [Tooltip("Adds a small startup offset so multiple cameras don't all render on the same frame.")]
    public float startOffsetSeconds = 0f;

    [Header("Optimization")]
    public bool onlyRenderWhenVisible = true;
    public Renderer monitorRenderer;
    public bool skipRenderIfFrameIsHeavy = false;
    [Tooltip("If enabled, skip CCTV render when the current frame already exceeded this unscaled delta time.")]
    public float heavyFrameThresholdMs = 20f;

    [Min(0f)] public float maxViewingDistance = 8f;

    private readonly Plane[] _viewPlanes = new Plane[6];
    private Camera _cam;
    private Coroutine _routine;

    private void Awake()
    {
        _cam = GetComponent<Camera>();

        // Prevent automatic every-frame rendering.
        _cam.enabled = false;
    }

    private void OnEnable()
    {
        _routine = StartCoroutine(RenderRoutine());
    }

    private void OnDisable()
    {
        if (_routine != null)
        {
            StopCoroutine(_routine);
            _routine = null;
        }
    }

    private bool CanSeeMonitor()
    {
        if (!onlyRenderWhenVisible || !monitorRenderer) return true;
        if (!monitorRenderer.isVisible || monitorRenderer.forceRenderingOff) return false;

        // Scene view, shadow passes and other feeds can also mark the screen visible.
        var viewer = Camera.main;
        if (!viewer) return false;
        var bounds = monitorRenderer.bounds;
        if (maxViewingDistance > 0f &&
            bounds.SqrDistance(viewer.transform.position) > maxViewingDistance * maxViewingDistance)
            return false;

        GeometryUtility.CalculateFrustumPlanes(viewer, _viewPlanes);
        return GeometryUtility.TestPlanesAABB(_viewPlanes, bounds);
    }

    private IEnumerator RenderRoutine()
    {
        if (startOffsetSeconds > 0f)
            yield return new WaitForSecondsRealtime(startOffsetSeconds);

        var interval = new WaitForSecondsRealtime(1f / Mathf.Max(0.1f, updatesPerSecond));
        var endOfFrame = new WaitForEndOfFrame();
        while (true)
        {
            yield return endOfFrame;
            if (CanSeeMonitor() && (!skipRenderIfFrameIsHeavy ||
                Time.unscaledDeltaTime * 1000f <= heavyFrameThresholdMs))
                _cam.Render();

            yield return interval;
        }
    }

    public void ForceRenderNow()
    {
        if (_cam == null)
            _cam = GetComponent<Camera>();

        _cam.Render();
    }

    public void SetFPS(float fps)
    {
        updatesPerSecond = Mathf.Max(0.1f, fps);

        if (isActiveAndEnabled)
        {
            if (_routine != null)
                StopCoroutine(_routine);

            _routine = StartCoroutine(RenderRoutine());
        }
    }
}