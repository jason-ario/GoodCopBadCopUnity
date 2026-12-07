using System;
using System.Collections.Generic;
using UnityEngine;

namespace GoodCopBadCop.AnimGen
{
    /// <summary>
    /// Compact, LLM-authored animation plan. Key poses per control + timing/easing;
    /// the solver turns it into dense Humanoid muscle curves.
    /// View space: meters/degrees, origin at the eye (head bone + camera offset), +X right, +Y up, +Z forward.
    /// </summary>
    [Serializable]
    public class AnimPlan
    {
        public string name;
        public float duration = 1f;
        public int fps = 30;
        public bool loop;
        /// <summary>
        /// "smooth" (default): keys are passed through on a velocity-continuous spline (no stop at every key);
        /// the first/last key and keys eased "in"/"out"/"hold" come to rest. "segment": legacy per-segment easing
        /// (every key is a full stop, which reads as pose-to-pose and jerky).
        /// </summary>
        public string interpolation = "smooth";
        /// <summary>"offset" (default): hand/elbow values are deltas from the base pose. "view": absolute view-space values.</summary>
        public string space = "offset";
        public BasePose basePose;
        public CameraSettings camera;
        public PlanTracks tracks = new PlanTracks();
        public NoiseSettings noise;
        /// <summary>Full body: feet without a foot track stay locked where the base pose put them (IK) while hips/spine move.</summary>
        public bool plantFeet = true;
        /// <summary>Full body: "chest" (default) = hand targets ride with the chest (bend forward carries the hands); "character" = hands fixed in character space.</summary>
        /// <summary>
        /// "chestView": with space "view", hand pos/rot/hint are absolute character-space values for the first frame and then
        /// ride the chest's motion from there (e.g. a carried load bobbing with a walk cycle without inheriting the arm swing).
        /// </summary>
        public string handSpace = "chest";

        /// <summary>
        /// Hand <c>rot</c> keys in offset space: "character" (default) = delta applied to the base pose's hand orientation
        /// (the hand keeps that orientation however the forearm moves); "forearm" = delta applied on top of a hand that
        /// follows the forearm (wrist relaxed as in the base pose), so <c>rot</c> reads as a wrist bend. Hands without
        /// rot keys always follow the forearm.
        /// </summary>
        public string handRotSpace = "character";

        /// <summary>Max wrist bend (degrees) away from the base pose's relaxed wrist, relative to the forearm. 0 disables.</summary>
        public float wristLimit = 80f;

        public bool HandRotFollowsForearm => string.Equals(handRotSpace, "forearm", StringComparison.OrdinalIgnoreCase);

        /// <summary>Generic bakes only: free tracks on any bone or bone chain (tentacles, jaw, extra bones, squash/stretch).</summary>
        public List<BoneTrack> bones;
        /// <summary>Generic bakes only: blendshape weight tracks (keys use <see cref="PlanKey.value"/>, 0-100).</summary>
        public List<BlendShapeTrack> blendShapes;

        public bool HandsFollowChest => !string.Equals(handSpace, "character", StringComparison.OrdinalIgnoreCase);

        public bool HandsChestView => string.Equals(handSpace, "chestView", StringComparison.OrdinalIgnoreCase);

        public bool IsOffsetSpace => !string.Equals(space, "view", StringComparison.OrdinalIgnoreCase);
    }

    [Serializable]
    public class BasePose
    {
        public string clip;
        public float time;
        /// <summary>If true, the base clip plays along with the plan (layered on top) instead of being frozen at <see cref="time"/>.</summary>
        public bool follow;
    }

    [Serializable]
    public class CameraSettings
    {
        public float[] offset;
        public float fov = 60f;
    }

    [Serializable]
    public class NoiseSettings
    {
        public float position;
        public float rotation;
        public float frequency = 1.5f;
        public int seed = 1;
    }

    [Serializable]
    public class PlanTracks
    {
        // Shared (POV arms + full body)
        public List<PlanKey> rightHand, leftHand, rightElbow, leftElbow, rightFingers, leftFingers, spine, head;
        /// <summary>Humanoid bakes: wrist muscle offsets per side (keys use <see cref="PlanKey.wrist"/>), applied after the arm IK.</summary>
        public List<PlanKey> rightWrist, leftWrist;
        // Full body only
        public List<PlanKey> hips, chest, neck, rightShoulder, leftShoulder, rightFoot, leftFoot, rightKnee, leftKnee, root;

        public IEnumerable<List<PlanKey>> All()
        {
            yield return rightHand; yield return leftHand; yield return rightElbow; yield return leftElbow;
            yield return rightFingers; yield return leftFingers; yield return spine; yield return head;
            yield return rightWrist; yield return leftWrist;
            yield return hips; yield return chest; yield return neck; yield return rightShoulder; yield return leftShoulder;
            yield return rightFoot; yield return leftFoot; yield return rightKnee; yield return leftKnee; yield return root;
        }
    }

    [Serializable]
    public class PlanKey
    {
        public float t;
        public float[] pos;
        public float[] rot;
        public float[] hint;
        /// <summary>Per finger [thumb, index, middle, ring, little]: 0 open, 0.5 relaxed, 1 fist.</summary>
        public float[] curl;
        /// <summary>Optional per finger curl of the two outer joints (same scale as <see cref="curl"/>); when set, curl drives only the knuckle joint (claws, hooks, pointing).</summary>
        public float[] curlTips;
        /// <summary>Wrist muscle offsets [Hand Down-Up, Hand In-Out, Forearm Twist In-Out] in avatar muscle units (-1..1, same sign as Unity's Muscles &amp; Settings sliders), added to the IK result and clamped to -1..1. Rotating the wrist never moves the hand's position, so it can't fight the IK.</summary>
        public float[] wrist;
        public float? spread;
        /// <summary>Generic bone tracks: local scale multiplier, [x,y,z] or [uniform].</summary>
        public float[] scale;
        /// <summary>Scalar channel: blendshape weight (0-100) or bone-track wave gain (0..1+).</summary>
        public float? value;
        /// <summary>
        /// Easing of the segment arriving at this key. Smooth mode: omitted/"inOut"/"smooth" flow through the key;
        /// "in" starts the segment from rest, "out" settles into this key, "hold" does both; "linear", "snap",
        /// "back", "anticipate", "step" are explicit accents evaluated per segment. Segment mode: classic easings.
        /// </summary>
        public string ease;
    }

    /// <summary>
    /// Generic-only track on a named bone (or every skinned bone under it when <see cref="chain"/> is true).
    /// <c>bone</c>: HumanBodyBones name ("Head", "RightHand"), exact transform name, a path relative to the Animator,
    /// or a '*' glob ("Tentacle*"). rot/pos are deltas; scale multiplies the bind scale.
    /// </summary>
    [Serializable]
    public class BoneTrack
    {
        public string bone;
        /// <summary>Apply rot/wave to every skinned bone under the match (accumulates into a curl).</summary>
        public bool chain;
        /// <summary>"character" (default): rot/pos axes are character axes. "local": the bone's own axes.</summary>
        public string space = "character";
        public WaveSettings wave;
        public List<PlanKey> keys;

        public bool IsLocal => string.Equals(space, "local", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Procedural sine rotation along a chain: link i gets amplitude*falloff^i*sin(2π·frequency·t + phase − i·phaseStep).</summary>
    [Serializable]
    public class WaveSettings
    {
        public float[] axis;
        public float amplitude = 15f;
        public float frequency = 1f;
        public float phase;
        public float phaseStep = 0.6f;
        public float falloff = 1f;
    }

    [Serializable]
    public class BlendShapeTrack
    {
        /// <summary>Optional SkinnedMeshRenderer name filter (empty = every renderer that has the shape).</summary>
        public string renderer;
        public string shape;
        public List<PlanKey> keys;
    }

    public static class PlanEval
    {
        /// <summary>Interpolation mode of the plan currently being baked (set by <see cref="Normalize"/>; bakes are sequential on the main thread).</summary>
        public static bool Smooth = true;

        public static void Normalize(AnimPlan plan)
        {
            if (plan.tracks == null) plan.tracks = new PlanTracks();
            Smooth = !string.Equals(plan.interpolation, "segment", StringComparison.OrdinalIgnoreCase);
            plan.duration = Mathf.Clamp(plan.duration, 0.05f, 30f);
            plan.fps = Mathf.Clamp(plan.fps <= 0 ? 30 : plan.fps, 12, 120);
            foreach (var track in plan.tracks.All())
                track?.Sort((a, b) => a.t.CompareTo(b.t));
            if (plan.bones != null)
                foreach (var b in plan.bones) b?.keys?.Sort((a, c) => a.t.CompareTo(c.t));
            if (plan.blendShapes != null)
                foreach (var b in plan.blendShapes) b?.keys?.Sort((a, c) => a.t.CompareTo(c.t));
        }

        public static bool TryScalar(List<PlanKey> keys, float t, out float v)
        {
            v = 0f;
            if (!TryVec(keys, k => k.value.HasValue ? new[] { k.value.Value } : null, 1, t, out var r)) return false;
            v = r[0];
            return true;
        }

        public static bool TryScale(List<PlanKey> keys, float t, out Vector3 s)
        {
            s = Vector3.one;
            if (!TryVec(keys, k => k.scale == null ? null : k.scale.Length >= 3 ? k.scale : k.scale.Length == 1 ? new[] { k.scale[0], k.scale[0], k.scale[0] } : null, 3, t, out var r)) return false;
            s = new Vector3(r[0], r[1], r[2]);
            return true;
        }

        public static float Ease(string ease, float u)
        {
            const float c1 = 1.70158f, c3 = c1 + 1f;
            switch ((ease ?? "inOut").ToLowerInvariant())
            {
                case "linear": return u;
                case "in": return u * u * u;
                case "out": return 1f - Mathf.Pow(1f - u, 3f);
                case "snap": return u >= 1f ? 1f : 1f - Mathf.Pow(2f, -10f * u);
                case "back": { float x = u - 1f; return 1f + c3 * x * x * x + c1 * x * x; }
                case "anticipate": return c3 * u * u * u - c1 * u * u;
                case "step": return u < 1f ? 0f : 1f;
                default: return u < 0.5f ? 4f * u * u * u : 1f - Mathf.Pow(-2f * u + 2f, 3f) / 2f;
            }
        }

        static bool Segment(List<PlanKey> keys, Func<PlanKey, float[]> sel, int dim, float t,
            out float[] a, out float[] b, out float u)
        {
            a = b = null; u = 0f;
            if (keys == null) return false;
            PlanKey prev = null, next = null;
            foreach (var k in keys)
            {
                var v = sel(k);
                if (v == null || v.Length < dim) continue;
                if (k.t <= t) prev = k;
                else { next = k; break; }
            }
            if (prev == null && next == null) return false;
            if (prev == null) { a = b = sel(next); return true; }
            if (next == null) { a = b = sel(prev); return true; }
            a = sel(prev); b = sel(next);
            float span = next.t - prev.t;
            u = Ease(next.ease, span <= 1e-5f ? 1f : Mathf.Clamp01((t - prev.t) / span));
            return true;
        }

        public static bool TryVec(List<PlanKey> keys, Func<PlanKey, float[]> sel, int dim, float t, out float[] result)
        {
            result = null;
            if (Smooth)
            {
                if (!Collect(keys, sel, dim, out var ks, out var vals)) return false;
                result = new float[dim];
                EvalSmooth(ks, vals, dim, t, result);
                return true;
            }
            if (!Segment(keys, sel, dim, t, out var a, out var b, out var u)) return false;
            result = new float[dim];
            for (int i = 0; i < dim; i++) result[i] = Mathf.LerpUnclamped(a[i], b[i], u);
            return true;
        }

        public static bool TryVec3(List<PlanKey> keys, Func<PlanKey, float[]> sel, float t, out Vector3 v)
        {
            v = Vector3.zero;
            if (!TryVec(keys, sel, 3, t, out var r)) return false;
            v = new Vector3(r[0], r[1], r[2]);
            return true;
        }

        public static bool TryRot(List<PlanKey> keys, float t, out Quaternion q)
        {
            q = Quaternion.identity;
            if (Smooth)
            {
                if (!Collect(keys, k => k.rot, 3, out var ks, out var eul)) return false;
                // Quaternion keys on one hemisphere, then the same spline on the 4 components (normalized).
                var vals = new List<float[]>(ks.Count);
                Quaternion prev = Quaternion.identity;
                for (int i = 0; i < ks.Count; i++)
                {
                    var e = eul[i];
                    var k = Quaternion.Euler(e[0], e[1], e[2]);
                    if (i > 0 && Quaternion.Dot(prev, k) < 0f) k = new Quaternion(-k.x, -k.y, -k.z, -k.w);
                    vals.Add(new[] { k.x, k.y, k.z, k.w });
                    prev = k;
                }
                var r = new float[4];
                EvalSmooth(ks, vals, 4, t, r);
                q = new Quaternion(r[0], r[1], r[2], r[3]);
                float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                q = m > 1e-6f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : Quaternion.identity;
                return true;
            }
            if (!Segment(keys, k => k.rot, 3, t, out var a, out var b, out var u)) return false;
            q = Quaternion.SlerpUnclamped(Quaternion.Euler(a[0], a[1], a[2]), Quaternion.Euler(b[0], b[1], b[2]), u);
            return true;
        }

        // ---------------------------------------------------------------- smooth (spline) evaluation

        static string E(PlanKey k) => (k?.ease ?? "").ToLowerInvariant();

        /// <summary>Explicit accent eases keep per-segment easing even in smooth mode.</summary>
        static bool IsAccent(string e) => e == "linear" || e == "snap" || e == "back" || e == "anticipate" || e == "step";

        static bool Collect(List<PlanKey> keys, Func<PlanKey, float[]> sel, int dim, out List<PlanKey> ks, out List<float[]> vals)
        {
            ks = null; vals = null;
            if (keys == null) return false;
            foreach (var k in keys)
            {
                var v = sel(k);
                if (v == null || v.Length < dim) continue;
                (ks ??= new List<PlanKey>()).Add(k);
                (vals ??= new List<float[]>()).Add(v);
            }
            return ks != null;
        }

        /// <summary>A key the motion comes to rest at (zero velocity): track ends, "out"/"hold" arrivals, "in"/"hold" departures, accent neighbours.</summary>
        static bool IsRest(List<PlanKey> ks, int i)
        {
            if (i <= 0 || i >= ks.Count - 1) return true;
            string arrive = E(ks[i]), leave = E(ks[i + 1]);
            return arrive == "out" || arrive == "hold" || leave == "in" || leave == "hold" || IsAccent(arrive) || IsAccent(leave);
        }

        /// <summary>Catmull-Rom tangent (units per second) with monotone clamping so the curve never overshoots a key.</summary>
        static float Tangent(List<PlanKey> ks, List<float[]> v, int i, int d)
        {
            if (IsRest(ks, i)) return 0f;
            float dl = v[i][d] - v[i - 1][d], dr = v[i + 1][d] - v[i][d];
            float tl = Mathf.Max(1e-4f, ks[i].t - ks[i - 1].t), tr = Mathf.Max(1e-4f, ks[i + 1].t - ks[i].t);
            float sl = dl / tl, sr = dr / tr;
            if (sl * sr <= 0f) return 0f; // local extremum: hold it exactly
            float m = (v[i + 1][d] - v[i - 1][d]) / (tl + tr);
            float lim = 3f * Mathf.Min(Mathf.Abs(sl), Mathf.Abs(sr)); // Fritsch-Carlson bound
            return Mathf.Clamp(m, -lim, lim);
        }

        static void EvalSmooth(List<PlanKey> ks, List<float[]> v, int dim, float t, float[] res)
        {
            int n = ks.Count;
            if (n == 1 || t <= ks[0].t) { Array.Copy(v[0], res, dim); return; }
            if (t >= ks[n - 1].t) { Array.Copy(v[n - 1], res, dim); return; }
            int i = 0;
            while (i < n - 2 && ks[i + 1].t <= t) i++;
            var next = ks[i + 1];
            float span = next.t - ks[i].t;
            if (span <= 1e-5f) { Array.Copy(v[i + 1], res, dim); return; }
            float s = Mathf.Clamp01((t - ks[i].t) / span);
            string ease = E(next);
            if (IsAccent(ease))
            {
                float u = Ease(ease, s);
                for (int d = 0; d < dim; d++) res[d] = Mathf.LerpUnclamped(v[i][d], v[i + 1][d], u);
                return;
            }
            float s2 = s * s, s3 = s2 * s;
            float h00 = 2f * s3 - 3f * s2 + 1f, h10 = s3 - 2f * s2 + s, h01 = -2f * s3 + 3f * s2, h11 = s3 - s2;
            for (int d = 0; d < dim; d++)
            {
                float m0 = Tangent(ks, v, i, d), m1 = Tangent(ks, v, i + 1, d);
                res[d] = h00 * v[i][d] + h10 * span * m0 + h01 * v[i + 1][d] + h11 * span * m1;
            }
        }

        public static bool TrySpread(List<PlanKey> keys, float t, out float s)
        {
            s = 0f;
            if (!TryVec(keys, k => k.spread.HasValue ? new[] { k.spread.Value } : null, 1, t, out var r)) return false;
            s = r[0];
            return true;
        }

        public static bool Has(List<PlanKey> keys) => keys != null && keys.Count > 0;

        public static Vector3 Noise3(NoiseSettings n, float t, float amp, int channel)
        {
            if (n == null || amp <= 0f) return Vector3.zero;
            float x = n.seed * 13.37f + t * n.frequency;
            return new Vector3(
                Mathf.PerlinNoise(x, channel * 7.1f) * 2f - 1f,
                Mathf.PerlinNoise(x, channel * 7.1f + 3.3f) * 2f - 1f,
                Mathf.PerlinNoise(x, channel * 7.1f + 5.7f) * 2f - 1f) * amp;
        }
    }
}
