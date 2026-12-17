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
        Backhand = 10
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
        public bool Sweeps => Chops || Arcs || Passes;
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

        private Vector3[] SweepPath => Passes ? KnucklePath : Chops ? BladePath : MouthPath;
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
            if (Chops) return Mathf.Clamp(targetDistance - 2.2f, 0f, 0.55f);
            if (Rams) return 5.6f;
            if (Advances) return Mathf.Clamp(targetDistance - 1.45f, 0f, 1.55f);
            if (Predicts) return Mathf.Clamp(targetDistance - 1.6f, 0f, 0.65f);
            // Leave space for the arms. At point blank the embrace happens in place.
            return Rushes ? Mathf.Clamp(targetDistance - 0.9f, 0f, 2.9f) : 0f;
        }

        public float TravelFraction(float elapsed)
        {
            if (Passes) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LockTime, 18f / 30f, elapsed));
            if (Chops) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LockTime, ContactTime, elapsed));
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
