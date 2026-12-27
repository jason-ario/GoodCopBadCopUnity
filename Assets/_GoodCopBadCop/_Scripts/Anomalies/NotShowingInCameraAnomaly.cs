using GoodCopBadCop.CameraSystem;
using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;

/// <summary>
/// Supernatural anomaly where the suspect does not appear on camera feeds.
/// </summary>
public class NotShowingInCameraAnomaly : SupernaturalAnomaly
{
    [VContainer.Inject] private ICameraService cameraService;

    private SuspectCharacter suspect;
    private readonly List<Renderer> renderers = new();
    private readonly List<Renderer> suppressed = new();
    private Camera capturing;
    private bool registered;

    public override void ActivateAnomaly()
    {
        base.ActivateAnomaly();

        if (registered || !TryResolveDependencies())
        {
            return;
        }

        cameraService.HideFromCapture(this, suspect);
        registered = true;
        RenderPipelineManager.beginCameraRendering += BeginCapture;
        RenderPipelineManager.endCameraRendering += EndCapture;
    }

    public override void DeactivateAnomaly()
    {
        base.DeactivateAnomaly();
        InitializeDisabled();
    }

    public override void InitializeDisabled()
    {
        if (!registered) return;
        registered = false;
        RenderPipelineManager.beginCameraRendering -= BeginCapture;
        RenderPipelineManager.endCameraRendering -= EndCapture;
        Restore();
        cameraService.ShowInCapture(this, suspect);
    }

    private void OnDisable() => InitializeDisabled();

    // Scope the effect to this local render pass. Keep physics, animation and other players' views intact.
    private void BeginCapture(ScriptableRenderContext context, Camera camera)
    {
        if (!suspect || capturing || cameraService.IsVisibleInCapture(suspect)) return;
        if (!camera.TryGetComponent<LowFPSSecurityCamera>(out _))
        {
            var pickup = camera.GetComponentInParent<CameraPickup>();
            if (!pickup || !pickup.IsCaptureCamera(camera)) return;
        }

        capturing = camera;
        suspect.GetComponentsInChildren(false, renderers);
        foreach (var item in renderers)
        {
            if (!item || item.forceRenderingOff) continue;
            suppressed.Add(item);
            item.forceRenderingOff = true;
        }
    }

    private void EndCapture(ScriptableRenderContext context, Camera camera)
    {
        if (camera == capturing) Restore();
    }

    private void Restore()
    {
        foreach (var item in suppressed)
            if (item) item.forceRenderingOff = false;
        suppressed.Clear();
        capturing = null;
    }

    private bool TryResolveDependencies()
    {
        if (cameraService == null)
        {
            Debug.LogWarning($"[NotShowingInCameraAnomaly] {nameof(ICameraService)} was not injected on '{gameObject.name}'.", this);
            return false;
        }

        suspect = suspect != null ? suspect : GetComponentInParent<SuspectCharacter>(true);
        if (suspect == null)
        {
            Debug.LogWarning($"[NotShowingInCameraAnomaly] No {nameof(SuspectCharacter)} found in parents of '{gameObject.name}'.", this);
            return false;
        }

        return true;
    }
}
