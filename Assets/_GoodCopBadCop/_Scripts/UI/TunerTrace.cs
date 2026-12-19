using UnityEngine;
using UnityEngine.UI;

namespace GoodCopBadCop.Broadcast
{
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class TunerTrace : MaskableGraphic
    {
        private RadioTuning _dial;
        private RadioState _state;
        private float _time;

        public void Refresh(RadioTuning dial, RadioState state, float time)
        {
            _dial = dial;
            _state = state;
            _time = time;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var rect = rectTransform.rect;
            const int samples = 268;
            float carrier = _dial.Carrier;
            bool correct = _dial.Aligned(_state);
            float offset = correct ? 0 : (_dial.Trim - _state.TargetTrim) * .034f;
            float gain = correct ? _state.TargetGain : _dial.Gain;
            float drift = (_dial.Frequency - RadioTuning.Channel) * .75f;
            float amplitude = rect.height * .00395f;
            Vector2 previous = default, guide = default;
            for (int i = 0; i <= samples; i++)
            {
                float u = i / (float)samples;
                float x = rect.xMin + u * rect.width;
                float angle = u * 6 * Mathf.PI;
                var reference = new Vector2(x, amplitude * _state.TargetGain * Mathf.Sin(angle));
                float interference = Mathf.Sin(i * 47.14f + _time * 31) * Mathf.Cos(i * 1.28f - _time * 13);
                float y = gain * Mathf.Sin(angle + offset + _time * drift);
                var point = new Vector2(x, amplitude * (y + 24 * (1 - carrier) * interference));
                if (i > 0)
                {
                    if (i % 6 < 3) Line(mesh, guide, reference, 2.3f, new Color32(255, 208, 125, 235));
                    Line(mesh, previous, point, 9, new Color32(60, 255, 165, 32));
                    Line(mesh, previous, point, 3, new Color32(118, 255, 184, 255));
                }
                guide = reference;
                previous = point;
            }
        }

        private static void Line(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color32 tint)
        {
            var v = Vector2.Perpendicular(b - a).normalized * (.5f * width);
            int i = mesh.currentVertCount;
            mesh.AddVert(a - v, tint, Vector2.zero);
            mesh.AddVert(a + v, tint, Vector2.zero);
            mesh.AddVert(b + v, tint, Vector2.zero);
            mesh.AddVert(b - v, tint, Vector2.zero);
            mesh.AddTriangle(i, i + 1, i + 2);
            mesh.AddTriangle(i, i + 2, i + 3);
        }
    }
}
