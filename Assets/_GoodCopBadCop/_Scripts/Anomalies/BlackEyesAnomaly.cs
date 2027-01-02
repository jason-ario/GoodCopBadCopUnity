using System.Collections;
using UnityEngine;

/// <summary>
/// Gradually fades the character's eyes to pure black using the Character shader's
/// TCP2_BLACK_EYES keyword and _BlackEyesStrength property. The keyword is toggled on
/// a per-instance material so other characters sharing the same asset are unaffected.
/// A MaterialPropertyBlock handles the animated float to avoid redundant material duplication.
/// </summary>
public class BlackEyesAnomaly : PhysicalAnomaly
{
    private const string BlackEyesKeyword = "TCP2_BLACK_EYES";
    private static readonly int BlackEyesStrengthId = Shader.PropertyToID("_BlackEyesStrength");
    private static readonly int UseBlackEyesId = Shader.PropertyToID("_UseBlackEyes");

    [SerializeField] private Renderer headRenderer;
    [SerializeField] private float fadeDuration = 2.5f;

    private Material[] _materialInstances;
    private MaterialPropertyBlock _propertyBlock;
    private Coroutine _activeCoroutine;

    public override bool IsConfigured => HasMask(headRenderer, "_EyeMaskMap");

    private void Awake()
    {
        if (!IsConfigured) return;

        _materialInstances = MaskedInstances("_EyeMaskMap", headRenderer);
        _propertyBlock = new MaterialPropertyBlock();
        headRenderer.GetPropertyBlock(_propertyBlock);
    }

    /// <summary>
    /// Immediately sets the black eyes strength to 0 and disables the keyword without any fade.
    /// Call this on anomalies that were not selected to ensure the shader is in a clean state.
    /// </summary>
    public override void InitializeDisabled()
    {
        if (headRenderer == null) return;

        ApplyStrength(0f);

        SetEyesEnabled(false);
    }

    private void SetEyesEnabled(bool enabled)
    {
        if (_materialInstances == null) return;
        foreach (var material in _materialInstances)
        {
            material.SetFloat(UseBlackEyesId, enabled ? 1f : 0f);
            if (enabled) material.EnableKeyword(BlackEyesKeyword);
            else material.DisableKeyword(BlackEyesKeyword);
        }
    }

    /// <summary>Enables the black eyes keyword and fades strength from 0 to 1.</summary>
    public override void ActivateAnomaly()
    {
        base.ActivateAnomaly();

        if (headRenderer == null) return;

        SetEyesEnabled(true);

        StartFade(0f, 1f);
    }

    /// <summary>Fades strength back to 0 and disables the black eyes keyword.</summary>
    public override void DeactivateAnomaly()
    {
        base.DeactivateAnomaly();

        if (headRenderer == null) return;

        StartFade(1f, 0f, () => SetEyesEnabled(false));
    }

    private void StartFade(float from, float to, System.Action onComplete = null)
    {
        if (_activeCoroutine != null)
            AnomalyRoutines.Stop(this, _activeCoroutine);

        _activeCoroutine = AnomalyRoutines.Start(this, AnimateStrength(from, to, onComplete));
    }

    private IEnumerator AnimateStrength(float from, float to, System.Action onComplete)
    {
        float elapsed = 0f;

        while (elapsed < fadeDuration)
        {
            elapsed += AnomalyRoutines.DeltaTime;
            float t = Mathf.Clamp01(elapsed / fadeDuration);
            float strength = Mathf.SmoothStep(from, to, t);

            ApplyStrength(strength);

            yield return null;
        }

        // Ensure we land exactly on the target value
        ApplyStrength(to);
        _activeCoroutine = null;

        onComplete?.Invoke();
    }

    /// <summary>
    /// Writes _BlackEyesStrength via read-modify-write so values owned by other anomalies on the
    /// same head renderer (lesion strength, blue veins light data) are preserved.
    /// </summary>
    private void ApplyStrength(float strength)
    {
        _propertyBlock ??= new MaterialPropertyBlock();
        headRenderer.GetPropertyBlock(_propertyBlock);
        _propertyBlock.SetFloat(BlackEyesStrengthId, strength);
        headRenderer.SetPropertyBlock(_propertyBlock);
    }
}
