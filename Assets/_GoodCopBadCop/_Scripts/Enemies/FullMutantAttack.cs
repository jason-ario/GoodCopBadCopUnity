using UnityEngine;

namespace GoodCopBadCop.Enemies
{
    public enum FullMutantStyle
    {
        Standard = 0,
        Crush = 1,
        Embrace = 2,
        Deal = 3,
        Prediction = 4,
        Barrier = 5,
        Advance = 6,
        Ram = 7,
        HeadSweep = 8,
        AxeChop = 9,
        Backhand = 10,
        ShoulderCheck = 11,
        Ambush = 12,
        Headbutt = 13,
        DirectLunge = 14,
        WhipSpin = 15,
        HugSlap = 16
    }

    // Times are relative to the start of the 30 fps attack clips, not the chase loop.
    public readonly struct FullMutantAttack
    {
        public readonly bool Delayed;
        public bool Predicts => Style == FullMutantStyle.Prediction;
        public bool Deals => Style == FullMutantStyle.Deal;
        public readonly FullMutantStyle Style;
        public bool Enabled => Style != FullMutantStyle.Standard;
        public bool Rushes => Style == FullMutantStyle.Embrace;
        public const float DrawDuration = 31f / 30f;
        public bool Chops => Style == FullMutantStyle.AxeChop;
        public bool Passes => Style == FullMutantStyle.Backhand;
        public bool ChecksShoulder => Style == FullMutantStyle.ShoulderCheck;
        public bool Ambushes => Style == FullMutantStyle.Ambush;
        public bool Headbutts => Style == FullMutantStyle.Headbutt;
        public bool Lunges => Style == FullMutantStyle.DirectLunge;
        public bool Spins => Style == FullMutantStyle.WhipSpin;
        public bool Slaps => Style == FullMutantStyle.HugSlap;
        public bool Sweeps => Slaps || Spins || Chops || Arcs || Passes || ChecksShoulder || Ambushes || Headbutts || Lunges;
        public bool Arcs => Style == FullMutantStyle.HeadSweep;
        public bool Rams => Style == FullMutantStyle.Ram;
        public float RamEnd => 36f / 30f;
        public bool Advances => Style == FullMutantStyle.Advance;
        public bool Blocks => Style == FullMutantStyle.Barrier;
        public float LateralCenter => Blocks ? -0.85f : 0f;
        public float Duration { get; }
        public float Range { get; }
        public float LockTime { get; }
        public float ContactTime { get; }
        public float HalfWidth { get; }
        public float Reach { get; }

        public FullMutantAttack(FullMutantStyle style, bool delayed = false)
        {
            Style = style;
            Delayed = style == FullMutantStyle.Deal && delayed;
            // Lock, contact and recovery end in frames, then trigger range and hit dimensions in metres.
            (int aim, int hit, int end, float range, float width, float reach) = style switch
            {
                FullMutantStyle.HugSlap => (18, 29, 68, 2.1f, 0.24f, 0f),
                FullMutantStyle.WhipSpin => (12, 25, 72, 2.4f, 0.42f, 0f),
                FullMutantStyle.DirectLunge => (2, 8, 48, 3.65f, 0.24f, 0f),
                FullMutantStyle.Headbutt => (6, 11, 48, 2.6f, 0.34f, 0f),
                FullMutantStyle.Ambush => (20, 33, 88, 2.85f, 0.24f, 0f),
                FullMutantStyle.ShoulderCheck => (10, 18, 58, 2.1f, 0.38f, 0f),
                FullMutantStyle.Backhand => (6, 19, 54, 2.5f, 0.32f, 0f),
                FullMutantStyle.AxeChop => (13, 18, 57, 2.75f, 0.20f, 0f),
                FullMutantStyle.HeadSweep => (10, 18, 54, 1.75f, 0.21f, 0f),
                FullMutantStyle.Ram => (8, 12, 74, 6f, 0.65f, 1.65f),
                FullMutantStyle.Embrace => (15, 34, 60, 3.8f, 0.55f, 1.4f),
                FullMutantStyle.Deal when delayed => (18, 27, 51, 1.8f, 0.55f, 1.95f),
                FullMutantStyle.Deal => (9, 18, 42, 1.8f, 0.55f, 1.95f),
                FullMutantStyle.Prediction => (5, 12, 36, 2.9f, 0.42f, 2.7f),
                FullMutantStyle.Barrier => (16, 23, 48, 1.85f, 0.95f, 1.55f),
                FullMutantStyle.Advance => (2, 23, 48, 3.5f, 0.62f, 2.2f),
                _ => (3, 30, 60, 1.8f, 1.15f, 1.95f)
            };
            LockTime = aim / 30f;
            ContactTime = hit / 30f;
            Duration = end / 30f;
            Range = range;
            HalfWidth = width;
            Reach = reach;
        }

        public static FullMutantAttack ChooseBarrier(Vector3 offset, Vector3 facing, bool allowAdvance)
        {
            Vector3 flat = Vector3.ProjectOnPlane(offset, Vector3.up);
            bool headOn = Vector3.Dot(flat.normalized, facing) >= 0.85f;
            return new FullMutantAttack(allowAdvance && headOn && flat.magnitude > 1.85f
                ? FullMutantStyle.Advance : FullMutantStyle.Barrier);
        }

        public Vector3 PredictPosition(Vector3 position, Vector3 velocity, float elapsed)
        {
            velocity.y = 0f;
            if (!Predicts || velocity.sqrMagnitude > 100f) return position;
            float remaining = Mathf.Max(0f, ContactTime - elapsed);
            return position + Vector3.ClampMagnitude(velocity * remaining, 1.6f);
        }

        // Centre of Nini's skinned mouth (Cube.004) in animator space, sampled every
        // two frames from Nini Head Sweep. The server need not evaluate a visible rig.
        private static readonly Vector3[] MouthPath =
        {
            new Vector3(-.376f, .523f, .159f), new Vector3(-.347f, .469f, .256f),
            new Vector3(-.218f, .428f, .359f), new Vector3(-.024f, .428f, .399f),
            new Vector3(.161f, .450f, .337f), new Vector3(.291f, .471f, .230f),
            new Vector3(.356f, .475f, .172f), new Vector3(.376f, .472f, .160f)
        };

        // Cutting edge in mutant Animator space, frames 18–22 of Temur Chop.
        private static readonly Vector3[] BladePath =
        {
            new(-0.2761f, 1.2241f, 1.0231f), new(-0.2432f, 0.8376f, 1.1058f),
            new(-0.1716f, 0.5760f, 1.0774f), new(-0.1109f, 0.4309f, 1.0215f),
            new(-0.0875f, 0.3852f, 0.9934f)
        };

        // Murat's right middle knuckle, only as the fist passes his right shoulder.
        private static readonly Vector3[] KnucklePath =
        {
            new(3.9336f, 9.5807f, 1.2437f), new(3.9935f, 9.0894f, -2.1569f),
            new(3.5794f, 8.8052f, -3.0743f)
        };

        // Diko's leading shoulder in animator space. The stumble after frame 22 is safe.
        private static readonly Vector3[] ShoulderPath =
        {
            new(-0.2640f, 4.3983f, 1.5932f), new(-0.2937f, 4.3559f, 1.8504f),
            new(-0.3116f, 4.3190f, 1.9666f), new(-0.3007f, 4.2673f, 2.0230f),
            new(-0.2846f, 4.1909f, 2.1035f)
        };

        // Ivan's right middle fingertip, frames 33–38. The wave and return are harmless.
        private static readonly Vector3[] SlashPath =
        {
            new(0.9560f, 1.5242f, 0.6572f), new(0.6562f, 1.3622f, 1.1160f),
            new(0.1859f, 1.2207f, 1.3795f), new(-0.2441f, 1.1283f, 1.3695f),
            new(-0.4973f, 1.1162f, 1.2288f), new(-0.5716f, 1.1388f, 1.1514f)
        };

        // Noe's head in Animator space during the snap, frames 11–14 only.
        private static readonly Vector3[] HeadbuttPath =
        {
            new(0.3055f, 8.3486f, 2.5780f), new(0.3427f, 7.7407f, 3.8560f),
            new(0.3508f, 7.4243f, 4.2280f), new(0.3658f, 7.5622f, 4.0323f)
        };

        // Tina's right hand reaches full extension on frame 10. Retraction is safe.
        private static readonly Vector3[] LungePath =
        {
            new(0.1914f, 1.1672f, 1.6411f), new(0.0134f, 1.2028f, 1.7182f),
            new(-0.0599f, 1.2144f, 1.7382f), new(-0.0599f, 1.2144f, 1.7382f),
            new(-0.0599f, 1.2144f, 1.7382f)
        };

        // Sandro's right wrist in rig space. Full extension crosses forward on frame 28.
        private static readonly Vector3[] WhipPath =
        {
            new(3.2318f, 3.6938f, 0.8417f), new(3.0653f, 4.1138f, 2.6235f),
            new(1.7649f, 4.4094f, 4.3179f), new(0.1241f, 4.5075f, 4.9958f),
            new(-1.4281f, 4.4514f, 4.9218f), new(-2.8296f, 4.4207f, 4.3316f),
            new(-3.9507f, 4.3981f, 3.2936f), new(-4.6708f, 4.3807f, 1.8694f),
            new(-4.8299f, 4.3702f, 0.1603f), new(-4.2729f, 4.3667f, -1.5778f),
            new(-3.0359f, 4.3704f, -2.9569f), new(-1.3684f, 4.3836f, -3.6981f),
            new(0.3741f, 4.4087f, -3.7148f), new(1.9532f, 4.4482f, -3.0704f),
            new(3.1212f, 4.4706f, -1.8763f), new(3.6640f, 4.4536f, -0.4905f)
        };

        // Mzia's right palm at the base of the middle finger. The hug and windup are safe.
        private static readonly Vector3[] SlapPath =
        {
            new(1.7132f, 2.0897f, 1.5270f), new(1.1693f, 2.0372f, 2.1093f),
            new(0.4986f, 1.9911f, 2.4593f), new(-0.2322f, 1.9268f, 2.4020f),
            new(-0.9174f, 1.7917f, 2.0524f)
        };

        private Vector3[] SweepPath => Style switch
        {
            FullMutantStyle.HugSlap => SlapPath,
            FullMutantStyle.WhipSpin => WhipPath,
            FullMutantStyle.DirectLunge => LungePath,
            FullMutantStyle.Headbutt => HeadbuttPath,
            FullMutantStyle.Ambush => SlashPath,
            FullMutantStyle.ShoulderCheck => ShoulderPath,
            FullMutantStyle.Backhand => KnucklePath,
            FullMutantStyle.AxeChop => BladePath,
            _ => MouthPath
        };
        private float SampleRate => Arcs ? 15f : 30f;
        public float SweepEnd => ContactTime + (SweepPath.Length - 1) / SampleRate;

        public Vector3 SweepPosition(float elapsed)
        {
            var path = SweepPath;
            float sample = Mathf.Clamp((elapsed - ContactTime) * SampleRate, 0f, path.Length - 1);
            int index = Mathf.Min(Mathf.FloorToInt(sample), path.Length - 2);
            return Vector3.Lerp(path[index], path[index + 1], sample - index);
        }

        public Vector3 ArcStep(Vector3 toTarget)
        {
            Vector3 flat = Vector3.ProjectOnPlane(toTarget, Vector3.up);
            float distance = flat.magnitude;
            if (!Arcs || distance <= Range + 0.65f) return flat;
            float width = Mathf.Lerp(0.35f, 1.35f, Mathf.InverseLerp(9f, 3f, distance));
            Vector3 forward = flat.normalized;
            return forward * 2f - Vector3.Cross(Vector3.up, forward) * width;
        }

        public Vector3 ShuffleStep(Vector3 toTarget, bool left)
        {
            Vector3 flat = Vector3.ProjectOnPlane(toTarget, Vector3.up);
            if ((!Deals && !Blocks && !Advances) || flat.magnitude <= Range + 0.6f) return flat;
            Vector3 forward = flat.normalized;
            return forward * 1.8f + Vector3.Cross(Vector3.up, forward) * (left ? -0.65f : 0.65f);
        }

        // Leave the target on the right, level with the returning fist.
        private const float PassOffset = 0.86f;
        public Vector3 PassHeading(Vector3 offset)
        {
            float angle = Mathf.Asin(PassOffset / Mathf.Max(PassOffset, offset.magnitude));
            return Quaternion.AngleAxis(-angle * Mathf.Rad2Deg, Vector3.up) * offset;
        }

        public float RushDistance(float targetDistance)
        {
            if (Passes)
            {
                float along = Mathf.Sqrt(Mathf.Max(0f, targetDistance * targetDistance - PassOffset * PassOffset));
                return Mathf.Min(along + 0.48f, Range + 0.48f);
            }
            if (Lunges) return Mathf.Clamp(targetDistance - 2.4f, 0f, 1.25f);
            if (Headbutts) return Mathf.Clamp(targetDistance - 1.2f, 0f, 1.4f);
            if (Ambushes) return Mathf.Clamp(targetDistance - 1.7f, 0f, 1.15f);
            if (ChecksShoulder) return Mathf.Clamp(targetDistance - 0.9f, 0f, 1.2f);
            if (Chops) return Mathf.Clamp(targetDistance - 2.2f, 0f, 0.55f);
            if (Rams) return 5.6f;
            if (Advances) return Mathf.Clamp(targetDistance - 1.45f, 0f, 1.55f);
            if (Predicts) return Mathf.Clamp(targetDistance - 1.6f, 0f, 0.65f);
            // Leave space for the arms. At point blank the embrace happens in place.
            return Rushes ? Mathf.Clamp(targetDistance - 0.9f, 0f, 2.9f) : 0f;
        }

        public float TravelFraction(float elapsed)
        {
            if (Ambushes) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(27f / 30f, ContactTime, elapsed));
            if (ChecksShoulder) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(13f / 30f, ContactTime, elapsed));
            if (Passes) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LockTime, 18f / 30f, elapsed));
            if (Chops || Headbutts || Lunges) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LockTime, ContactTime, elapsed));
            if (Rams) return Mathf.InverseLerp(ContactTime, RamEnd, elapsed);
            if (Advances)
            {
                // Two planted steps. The second foot and the palm arrive together.
                float frame = elapsed * 30f;
                return 0.37f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2, 12, frame))
                     + 0.63f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12, 23, frame));
            }
            if (!Rushes && !Predicts) return 0f;
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp((Predicts ? 8f : 21f) / 30f, ContactTime, elapsed));
        }

        public bool Contains(Vector3 offset, Vector3 forward, float step = 0f)
        {
            if (Sweeps) return false; // Only the animated path has contact.
            float depth = Vector3.Dot(offset, forward);
            float lateral = Vector3.Dot(offset, Vector3.Cross(Vector3.up, forward));
            return depth >= 0f && depth <= Reach + (Rams ? step : 0f) && Mathf.Abs(lateral - LateralCenter) <= HalfWidth;
        }
    }
}
