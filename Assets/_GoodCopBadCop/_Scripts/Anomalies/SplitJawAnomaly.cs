using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The authored variant uses the original skeleton, UVs and face material. Its second
/// submesh shares the cut edges and skin weights with the face. No per-frame mesh edits.
/// </summary>
[DisallowMultipleComponent]
public sealed class SplitJawAnomaly : PhysicalAnomaly, ISeededAnomaly
{
    [SerializeField] private SkinnedMeshRenderer _face;
    [SerializeField] private Mesh _intact;
    [SerializeField] private Mesh _split;
    [SerializeField] private Material _tissue;

    private readonly List<Material> _materials = new(2);
    private Coroutine _routine;
    private bool _applied;
    private Bounds _previousBounds;

    public override bool IsConfigured => _face && _intact && _split && _tissue &&
        (_face.sharedMesh == _intact || _face.sharedMesh == _split) &&
        _split.blendShapeCount >= 2 && _split.subMeshCount == 2;

    public override void ActivateAnomaly() => ActivateWithSeed(PickSeed());
    public int PickSeed() => Random.Range(1, int.MaxValue);

    public void ActivateWithSeed(int seed)
    {
        InitializeDisabled();
        if (!_face || !_split || !_tissue || !_intact || _face.sharedMesh != _intact ||
            _split.blendShapeCount < 2 || _split.subMeshCount != 2)
        {
            Debug.LogWarning("Split Jaw needs a matching authored head and mouth material.", this);
            return;
        }

        _previousBounds = _face.localBounds;
        _face.GetSharedMaterials(_materials);
        _materials.Add(_tissue);
        _face.sharedMesh = _split;
        _face.SetSharedMaterials(_materials);
        var bounds = _previousBounds;
        // Make room for the dropped chin on top of the original animation bounds.
        bounds.Expand(_split.bounds.size.magnitude * 0.46f);
        _face.localBounds = bounds;
        _applied = true;
        float phase = (seed & 65535) * (4.8f / 65536f);
        Pose(phase);
        if (isActiveAndEnabled)
            _routine = AnomalyRoutines.Start(this, Breathe(phase));
    }

    private IEnumerator Breathe(float phase)
    {
        float elapsed = 0f;
        while (_applied && _face && _face.sharedMesh == _split)
        {
            var network = Application.isPlaying ? NetworkManager.Singleton : null;
            // A late joiner should see the same bite as the host. The lab owns its own clock.
            float clock = network && network.IsListening
                ? (float)(network.ServerTime.Time % 240.0)
                : elapsed;
            Pose(clock + phase);
            yield return null;
            elapsed += AnomalyRoutines.DeltaTime;
        }
    }

    private static float Ease(float start, float end, float time) =>
        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, end, time));

    private void Pose(float clock)
    {
        // Clench, recoil, open fast, catch once on the way down and breathe through the split.
        float t = Mathf.Repeat(clock, 4.8f);
        float wide = Ease(.32f, .68f, t) * (1f - Ease(1.64f, 2.74f, t));
        float catchBreath = Ease(2.48f, 2.72f, t) * (1f - Ease(2.74f, 3.3f, t));
        float clench = Ease(0f, .26f, t) * (1f - Ease(.26f, .58f, t));
        float rest = .48f + .07f * Mathf.Sin(t * (Mathf.PI * 2f / 4.8f));
        float gape = Mathf.Lerp(rest, .95f, wide) - .34f * clench + .23f * catchBreath;
        float strain = Mathf.Sin(t * (Mathf.PI * 8f / 4.8f)) * gape;
        _face.SetBlendShapeWeight(0, 100f * gape);
        _face.SetBlendShapeWeight(1, 100f * strain);
    }

    public override void DeactivateAnomaly() => InitializeDisabled();

    public override void InitializeDisabled()
    {
        if (_routine != null)
        {
            AnomalyRoutines.Stop(this, _routine);
            _routine = null;
        }
        if (!_applied) return;
        _applied = false;
        if (!_face) return;

        // Black eyes and replacements can change the face material while the jaw is active.
        // Remove only the slot we own, preserving the current face and property blocks.
        _face.GetSharedMaterials(_materials);
        if (_materials.Count > 1 && (_face.sharedMesh == _split || _materials[^1] == _tissue))
        {
            _materials.RemoveAt(_materials.Count - 1);
            _face.SetSharedMaterials(_materials);
        }
        if (_face.sharedMesh == _split)
        {
            _face.sharedMesh = _intact;
            _face.localBounds = _previousBounds;
        }
        _materials.Clear();
    }

    private void OnDisable() => InitializeDisabled();
}
