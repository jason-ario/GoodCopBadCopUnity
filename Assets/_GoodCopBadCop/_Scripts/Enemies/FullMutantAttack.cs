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
        HugSlap = 16,
        StraightDive = 17,
        FaceGrab = 18,
        ClingBite = 19,
        PulseJab = 20,
        DoubleSwipe = 21,
        OverheadSwing = 22,
        SalonSnip = 23,
        BeePursuit = 24,
        LongArmSwipe = 25,
        ScalpelSlash = 26,
        Pounce = 27,
        AirborneLunge = 28,
        RunningHook = 29,
        TripleSwipe = 30,
        LiftSlash = 31,
        OperatorLash = 32
    }

    // Times are relative to the start of the 30 fps attack clips, not the chase loop.
    public readonly struct FullMutantAttack
    {
        public readonly bool Delayed;
        public bool Predicts => Style == FullMutantStyle.Prediction;
        public bool Deals => Style == FullMutantStyle.Deal;
        public readonly FullMutantStyle Style;
        public bool Enabled => Style != FullMutantStyle.Standard;
        public bool Lifts => Style == FullMutantStyle.LiftSlash;
        public const float LiftCatch = 28f / 30f, LiftStrike = 51f / 30f, LiftRelease = 57f / 30f;
        public static bool LiftActive(float age) => age >= LiftCatch && age < LiftRelease;
        public static float LiftHeight(float age) => 1.15f * Mathf.SmoothStep(0,1,Mathf.InverseLerp(LiftCatch,LiftCatch + .34f,age));
        // Reserve the last quarter second for the two-hand plant at any distance.
        public static float LiftRunTime(float metres) => Mathf.Clamp(metres / 8f, .26f, .8f);
        public bool CanLift(Vector3 delta, Vector3 forward)
        {
            float depth = Vector3.Dot(delta, forward);
            return Lifts && Mathf.Abs(delta.y) < .85f && depth > 0 && depth <= Reach &&
                   Mathf.Abs(Vector3.Dot(delta,Vector3.Cross(Vector3.up,forward))) <= HalfWidth;
        }
        public bool Rushes => Style == FullMutantStyle.Embrace;
        public const float DrawDuration = 31f / 30f;
        public bool Chops => Style == FullMutantStyle.AxeChop;
        public bool Passes => Style == FullMutantStyle.Backhand;
        public bool ChecksShoulder => Style == FullMutantStyle.ShoulderCheck;
        public bool Ambushes => Style == FullMutantStyle.Ambush;
        public bool Headbutts => Style == FullMutantStyle.Headbutt;
        public bool Lunges => Style == FullMutantStyle.DirectLunge;
        public bool Spins => Style == FullMutantStyle.WhipSpin;
        public bool Lashes => Style == FullMutantStyle.OperatorLash;
        public bool Slaps => Style == FullMutantStyle.HugSlap;
        public bool Bites => Style == FullMutantStyle.ClingBite;
        public const float BiteTime = 37f / 30f;
        public const float PushOff = 52f / 30f;
        public const float Landing = 70f / 30f;
        public bool Holding(float elapsed) => Bites && elapsed >= ContactTime && elapsed < PushOff;
        public float JumpBack(float elapsed) => Mathf.SmoothStep(0f, 1.8f, Mathf.InverseLerp(PushOff, Landing, elapsed));
        public bool Grabs => Style == FullMutantStyle.FaceGrab;
        public bool Jabs => Style == FullMutantStyle.PulseJab;
        public const float TripleSwipeStandOff = 0.88f;
        public bool TripleSwipe => Style == FullMutantStyle.TripleSwipe;
        public bool Hooks => Style == FullMutantStyle.RunningHook;
        public bool Pounces => Style == FullMutantStyle.Pounce;
        public bool Slashes => Style == FullMutantStyle.ScalpelSlash;
        public bool LongArmSwipe => Style == FullMutantStyle.LongArmSwipe;
        public bool DoubleSwipe => Style == FullMutantStyle.DoubleSwipe || LongArmSwipe;
        public bool Overhead => Style == FullMutantStyle.OverheadSwing;
        public bool CommandsBees => Style == FullMutantStyle.BeePursuit;
        public const float PursuitDuration = 2.1f;
        public const float StingDuration = 0.85f;
        public static Vector3 AdvanceSwarm(Vector3 from, Vector3 target, float seconds) =>
            Vector3.MoveTowards(from, target, 4.6f * Mathf.Max(0f, seconds));

        public bool Snips => Style == FullMutantStyle.SalonSnip;
        public bool BrakesForStrike => Lifts || Hooks || Style == FullMutantStyle.DoubleSwipe || Jabs || Grabs ||
                                        Lashes || Spins || Chops || Arcs || Headbutts || Deals || ChecksShoulder ||
                                        Style == FullMutantStyle.Crush;
        public bool Sweeps => Lashes || TripleSwipe || Hooks || Slashes || Snips || Overhead || DoubleSwipe ||
                              Jabs || Grabs || Slaps || Spins || Chops || Arcs || Passes || ChecksShoulder ||
                              Ambushes || Headbutts || Lunges;
        public bool Arcs => Style == FullMutantStyle.HeadSweep;
        public bool Rams => Style == FullMutantStyle.Ram;
        public bool Dives => Style == FullMutantStyle.StraightDive;
        public bool Flies => Style == FullMutantStyle.AirborneLunge;
        public bool Charges => Rams || Dives || Flies;
        public float ChargeStart => Flies ? 14f / 30f : ContactTime;
        public float RamEnd => 36f / 30f;
        public float ChargeContactEnd => Flies ? 25f / 30f : Dives ? 34f / 30f : RamEnd;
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
            _swipeIndex = 0;
            Delayed = style == FullMutantStyle.Deal && delayed;
            // Lock, contact and recovery end in frames, then trigger range and hit dimensions in metres.
            (int aim, int hit, int end, float range, float width, float reach) = style switch
            {
                FullMutantStyle.LiftSlash => (4, 28, 70, 7.7f, .8f, 1.92f),
                FullMutantStyle.BeePursuit => (8, 19, 108, 5.4f, 0.45f, 0f),
                FullMutantStyle.SalonSnip => (10, 23, 64, 3.3f, 0.16f, 0f),
                FullMutantStyle.OverheadSwing => (5, 13, 48, 3.45f, 0.26f, 0f),
                FullMutantStyle.TripleSwipe => (3, 20, 72, 4.15f, 0.235f, 0f),
                // The standing controller query ends below the visible head at the top of the hook.
                FullMutantStyle.RunningHook => (1, 13, 42, 2.7f, 0.35f, 0f),
                FullMutantStyle.AirborneLunge => (12, 18, 60, 6.75f, 0.76f, 1.36f),
                FullMutantStyle.Pounce => (10, 38, 76, 5.35f, 0.91f, 1.58f),
                FullMutantStyle.ScalpelSlash => (1, 12, 36, 3.1f, 0.19f, 0f),
                FullMutantStyle.LongArmSwipe => (4, 11, 44, 2.15f, 0.23f, 0f),
                FullMutantStyle.DoubleSwipe => (12, 23, 64, 2.7f, 0.24f, 0f),
                FullMutantStyle.PulseJab => (1, 18, 64, 3.3f, 0.24f, 0f),
                FullMutantStyle.ClingBite => (9, 24, 96, 2.5f, 0.55f, 0.9f),
                FullMutantStyle.FaceGrab => (4, 11, 54, 2.3f, 0.26f, 0f),
                FullMutantStyle.StraightDive => (10, 16, 84, 5.5f, 0.72f, 1.55f),
                FullMutantStyle.HugSlap => (18, 29, 68, 2.1f, 0.24f, 0f),
                FullMutantStyle.OperatorLash => (13, 25, 60, 5.6f, .39f, 0f),
                FullMutantStyle.WhipSpin => (12, 25, 72, 2.4f, 0.42f, 0f),
                FullMutantStyle.DirectLunge => (2, 8, 48, 3.65f, 0.24f, 0f),
                FullMutantStyle.Headbutt => (6, 11, 48, 2.6f, 0.34f, 0f),
                FullMutantStyle.Ambush => (20, 33, 88, 2.85f, 0.24f, 0f),
                FullMutantStyle.ShoulderCheck => (10, 18, 58, 2.6f, 0.38f, 0f),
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

        // Ia catches the space between the bases of her middle fingers. The pull is harmless.
        private static readonly Vector3[] GrabPath =
        {
            new(-0.0152f, 1.8301f, 1.2452f), new(-0.0187f, 1.7065f, 1.4288f),
            new(-0.0211f, 1.6806f, 1.5205f), new(-0.0225f, 1.6775f, 1.5281f),
            new(-0.0225f, 1.6771f, 1.5286f), new(-0.0223f, 1.6788f, 1.5292f)
        };

        // Irina Jab, right middle fingertip in rig space, frames 18–23.
        private static readonly Vector3[] JabPath =
        {
            new Vector3(-0.0373f, 0.5914f, 0.2909f),
            new Vector3(-0.1000f, 0.5859f, 0.3577f),
            new Vector3(-0.1528f, 0.5762f, 0.3948f),
            new Vector3(-0.1677f, 0.5762f, 0.3934f),
            new Vector3(-0.1677f, 0.5762f, 0.3934f),
            new Vector3(-0.1677f, 0.5762f, 0.3934f)
        };

        // Shorena Double Swipe, right and left middle fingertips in rig space.
        // Keep the arcs separate so switching hands cannot sweep through the gap.
        private static readonly Vector3[] RightSwipePath =
        {
            new Vector3(0.7325f, 1.7245f, 0.2705f),
            new Vector3(0.5648f, 1.5858f, 0.6102f),
            new Vector3(0.2308f, 1.4214f, 0.8435f),
            new Vector3(-0.1515f, 1.2542f, 0.8845f),
            new Vector3(-0.4444f, 1.1098f, 0.7735f),
            new Vector3(-0.5937f, 1.0049f, 0.6243f)
        };
        private static readonly Vector3[] LeftSwipePath =
        {
            new Vector3(-0.8233f, 1.6161f, 0.3090f),
            new Vector3(-0.6460f, 1.4925f, 0.6312f),
            new Vector3(-0.3071f, 1.3448f, 0.8559f),
            new Vector3(0.0844f, 1.1934f, 0.8970f),
            new Vector3(0.3971f, 1.0623f, 0.7871f),
            new Vector3(0.5778f, 0.9655f, 0.6329f)
        };

        // Cutting Edge on Mariam's right-hand scalpel, frames 12–17 in Animator space.
        private static readonly Vector3[] ScalpelPath =
        {
            new Vector3(1.0089f, 2.3532f, 0.6404f),
            new Vector3(0.7957f, 2.1673f, 1.0713f),
            new Vector3(0.3104f, 1.9769f, 1.3491f),
            new Vector3(-0.1962f, 1.8077f, 1.3608f),
            new Vector3(-0.5338f, 1.6543f, 1.1701f),
            new Vector3(-0.6537f, 1.5562f, 0.9072f)
        };

        // Luka's middle fingertips in unscaled mutant rig space, frames 11–16 and 20–25.
        private static readonly Vector3[] LukaRightPath =
        {
            new Vector3(1.8736f, 3.0584f, 1.2367f),
            new Vector3(1.1995f, 2.8924f, 2.0001f),
            new Vector3(0.2390f, 2.8104f, 2.4072f),
            new Vector3(-0.7234f, 2.6598f, 2.3738f),
            new Vector3(-1.4074f, 2.3196f, 2.0314f),
            new Vector3(-1.7009f, 1.9403f, 1.6432f)
        };
        private static readonly Vector3[] LukaLeftPath =
        {
            new Vector3(-2.0135f, 3.0037f, 1.1124f),
            new Vector3(-1.3069f, 2.8944f, 1.9282f),
            new Vector3(-0.2926f, 2.8360f, 2.3698f),
            new Vector3(0.7207f, 2.6352f, 2.3429f),
            new Vector3(1.4212f, 2.1993f, 1.9590f),
            new Vector3(1.6681f, 1.7261f, 1.5047f)
        };

        private readonly int _swipeIndex;
        private FullMutantAttack(FullMutantAttack first)
        {
            this = first;
            _swipeIndex = first._swipeIndex + 1;
            ContactTime = (first.TripleSwipe ? 20f + 9f * _swipeIndex : first.LongArmSwipe ? 20f : 34f) / 30f;
        }
        public int SwipeCount => TripleSwipe ? 3 : DoubleSwipe ? 2 : 1;
        public FullMutantAttack ReturnSwipe => new FullMutantAttack(this);

        // Right middle fingertip on Nona's mutant avatar, frames 13–18.
        private static readonly Vector3[] OverheadPath =
        {
            new Vector3(0.1118f, 0.8291f, 0.4568f),
            new Vector3(0.0751f, 0.6502f, 0.5677f),
            new Vector3(0.0465f, 0.4477f, 0.6135f),
            new Vector3(0.0341f, 0.2649f, 0.5957f),
            new Vector3(0.0320f, 0.1351f, 0.5453f),
            new Vector3(0.0124f, 0.0648f, 0.5014f)
        };

        // Elizabeth's right middle fingertip, frames 13–19 in unscaled mutant rig space.
        private static readonly Vector3[] HookPath =
        {
            new Vector3(0.6485f, 1.7643f, 0.3485f),
            new Vector3(0.5383f, 1.7430f, 0.5883f),
            new Vector3(0.3264f, 1.7129f, 0.7611f),
            new Vector3(0.0686f, 1.6700f, 0.8202f),
            new Vector3(-0.1556f, 1.6199f, 0.7844f),
            new Vector3(-0.2969f, 1.5766f, 0.7199f),
            new Vector3(-0.3466f, 1.5418f, 0.6924f)
        };

        // Rumpelt's animated middle fingertips, sampled every frame in mutant rig space.
        private static readonly Vector3[][] TriplePaths =
        {
            new[] { new Vector3(.3275f,1.5475f,.6606f), new Vector3(.1467f,1.3574f,.7308f),
                new Vector3(.0118f,1.2105f,.6687f), new Vector3(-.0802f,1.1401f,.5486f), new Vector3(.0096f,.9819f,.6328f) },
            new[] { new Vector3(-.2974f,1.5603f,.6190f), new Vector3(-.1226f,1.4537f,.6663f),
                new Vector3(.0215f,1.3425f,.6382f), new Vector3(.1276f,1.2768f,.5249f), new Vector3(.0656f,1.1271f,.5874f) },
            new[] { new Vector3(.045f,1.6398f,.6839f), new Vector3(-.0256f,1.432f,.7544f),
                new Vector3(-.1057f,1.1879f,.746f), new Vector3(-.1453f,1.0496f,.6152f), new Vector3(-.062f,.8145f,.6078f) }
        };

        // Blade centre in metres from the attendant's feet. The head unwinds to
        // his right, then the tip accelerates down the locked line of attack.
        private static readonly Vector3[] OperatorPath =
        {
            new(.42f, 1.81f, .81f), new(.38f, 1.74f, .96f), new(.31f, 1.66f, 1.21f),
            new(.22f, 1.59f, 1.58f), new(.14f, 1.53f, 2.08f), new(.07f, 1.46f, 2.71f),
            new(.01f, 1.39f, 3.45f), new(-.05f, 1.31f, 4.24f), new(-.09f, 1.22f, 4.94f),
            new(-.14f, 1.12f, 5.46f), new(-.19f, 1.03f, 5.78f), new(-.25f, .92f, 5.9f)
        };

        private Vector3[] SweepPath => Style switch
        {
            FullMutantStyle.OperatorLash => OperatorPath,
            FullMutantStyle.TripleSwipe => TriplePaths[_swipeIndex],
            FullMutantStyle.RunningHook => HookPath,
            FullMutantStyle.OverheadSwing => OverheadPath,
            FullMutantStyle.ScalpelSlash => ScalpelPath,
            FullMutantStyle.LongArmSwipe => _swipeIndex == 1 ? LukaLeftPath : LukaRightPath,
            FullMutantStyle.DoubleSwipe => _swipeIndex == 1 ? LeftSwipePath : RightSwipePath,
            FullMutantStyle.PulseJab => JabPath,
            FullMutantStyle.FaceGrab => GrabPath,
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
        // Hinge to closed tip in Chichiko's rig space. The pose is held during closure.
        public static void ShearSegment(bool left, out Vector3 hinge, out Vector3 tip)
        {
            hinge = left ? new Vector3(-0.003108f, 0.017764f, 0.006519f)
                         : new Vector3(0.002378f, 0.019434f, 0.009084f);
            tip = left ? new Vector3(-0.002413f, 0.019024f, 0.011663f)
                       : new Vector3(0.002663f, 0.020703f, 0.014265f);
        }

        public float SweepEnd => Snips ? 25f / 30f : ContactTime + (SweepPath.Length - 1) / SampleRate;

        // Share the last damaging sample with the visual hook and the furniture sweep.
        public float ExtensionEnd(float hit) => Lashes && hit >= ContactTime ? Mathf.Min(hit, SweepEnd) : SweepEnd;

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
            if (Lifts) return Mathf.Clamp(targetDistance - 1.3f, 0f, Range - 1.3f);
            if (Snips) return Mathf.Clamp(targetDistance - 1.32f, 0f, 1.98f);
            if (Overhead) return Mathf.Clamp(targetDistance - 2f, 0f, 1.45f);
            if (Slashes) return Mathf.Clamp(targetDistance - 1.33f, 0f, 1.77f) + 1.9f;
            if (TripleSwipe) return Mathf.Clamp(targetDistance - TripleSwipeStandOff, 0f, Range - TripleSwipeStandOff);
            if (Hooks) return Mathf.Clamp(targetDistance - 1.22f, 0f, 1.48f);
            if (LongArmSwipe) return Mathf.Clamp(targetDistance - 1.65f, 0f, 0.4f);
            if (DoubleSwipe) return Mathf.Clamp(targetDistance - 1.05f, 0f, 1.65f);
            if (Jabs) return Mathf.Clamp(targetDistance - 1.5f, 0f, 1.8f);
            if (Bites) return Mathf.Clamp(targetDistance - 0.53f, 0f, 1.97f);
            if (Lunges) return Mathf.Clamp(targetDistance - 2.4f, 0f, 1.25f);
            if (Headbutts) return Mathf.Clamp(targetDistance - 1.2f, 0f, 1.4f);
            if (Ambushes) return Mathf.Clamp(targetDistance - 1.7f, 0f, 1.15f);
            if (ChecksShoulder) return Mathf.Clamp(targetDistance - 1.4f, 0f, Range - 1.4f);
            if (Chops) return Mathf.Clamp(targetDistance - 2.2f, 0f, 0.55f);
            if (Grabs) return Mathf.Clamp(targetDistance - 1.7f, 0f, 0.6f);
            if (Pounces) return Mathf.Clamp(targetDistance - 1.25f, 0f, 4.1f);
            if (Flies) return 6.48f;
            if (Dives) return 5f;
            if (Rams) return 5.6f;
            if (Advances) return Mathf.Clamp(targetDistance - 1.45f, 0f, 1.55f);
            if (Predicts) return Mathf.Clamp(targetDistance - 1.6f, 0f, 0.65f);
            // Leave space for the arms. At point blank the embrace happens in place.
            return Rushes ? Mathf.Clamp(targetDistance - 0.9f, 0f, 2.9f) : 0f;
        }

        private static float Ramp(float frame, float start, float end) =>
            Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, end, frame));

        public const float JabReset = 51f / 30f;
        public float JabSideStep(float elapsed, bool hit = false)
        {
            float frame = elapsed * 30f;
            // The hit branch skips the wrist check. Ease back from the same offset
            // over the remaining reset frames so the shortened clip never snaps sideways.
            float recovery = hit ? Ramp(frame, 51f, 62f) : Ramp(frame, 35f, 53f);
            return 0.85f * Ramp(frame, 1f, 14f) - 0.5f * Ramp(frame, 14f, 24f)
                - 0.35f * recovery;
        }

        public float SnipSideStep(float elapsed)
        {
            float frame = elapsed * 30f;
            return 0.48f * Ramp(frame, 0f, 14f) - 0.285f * Ramp(frame, 15f, 24f)
                - 0.195f * Ramp(frame, 34f, 47f);
        }

        // Reach the target with the blade on frame 15. Keep running along the
        // committed heading on a miss, even after the damage window has closed.
        public float SlashTravel(float elapsed, float distance)
        {
            float frame = elapsed * 30f;
            float approach = Mathf.Max(0f, distance - 1.9f);
            return approach * Mathf.InverseLerp(1f, 15f, frame) + Mathf.Min(distance, 1.9f) *
                Mathf.InverseLerp(15f, 36f, frame);
        }

        // Petre reaches the landing point before the hands come down. The slide
        // belongs to recovery and cannot extend the damage volume.
        public float PounceSlide(float elapsed) => 0.58f * Ramp(elapsed * 30f, 38f, 48f);

        public float TravelFraction(float elapsed)
        {
            // Shota dives over ten frames and drifts forward as his jaw closes.
            if (Flies) return (10f * Ramp(elapsed * 30f, 14f, 24f) + Ramp(elapsed * 30f, 24f, 38f)) / 11f;
            if (Pounces) return Ramp(elapsed * 30f, 17f, 37f);
            if (Snips) return 0.2f * Ramp(elapsed * 30f, 2f, 11f) + 0.8f * Ramp(elapsed * 30f, 15f, 25f);
            if (Overhead) return Ramp(elapsed * 30f, 8f, 18f);
            if (TripleSwipe)
            {
                float frame = elapsed * 30f;
                return .94f * Ramp(frame, 3f, 21f) + .03f * Ramp(frame, 23f, 31f) + .03f * Ramp(frame, 32f, 40f);
            }
            if (Hooks) return 0.435f * Mathf.InverseLerp(LockTime, 6f / 30f, elapsed)
                + 0.565f * Ramp(elapsed * 30f, 6f, 17f);
            if (LongArmSwipe) return Ramp(elapsed * 30f, 4f, 11f);
            if (DoubleSwipe) return 0.65f * Ramp(elapsed * 30f, 15f, 27f) + 0.35f * Ramp(elapsed * 30f, 28f, 40f);
            if (Jabs) return 0.375f * Ramp(elapsed * 30f, 0f, 11f) + 0.625f * Ramp(elapsed * 30f, 13f, 23f);
            if (Bites) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12f / 30f, ContactTime, elapsed));
            if (Ambushes) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(27f / 30f, ContactTime, elapsed));
            if (ChecksShoulder) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(13f / 30f, ContactTime, elapsed));
            if (Passes) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LockTime, 18f / 30f, elapsed));
            if (Chops || Headbutts || Lunges) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LockTime, ContactTime, elapsed));
            if (Grabs) return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(7f / 30f, 13f / 30f, elapsed));
            if (Dives)
            {
                // Same velocity curve as the preview. Five frames of push-off, thirteen
                // at full speed, then eight braking on her palms (19.5 full-speed frames).
                float frame = Mathf.Clamp((elapsed - ContactTime) * 30f, 0f, 26f);
                if (frame < 5f) return frame * frame / 195f;
                if (frame < 18f) return (frame - 2.5f) / 19.5f;
                float remaining = 26f - frame;
                return 1f - remaining * remaining / 312f;
            }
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
            if (Sweeps || CommandsBees) return false; // Only the animated path has contact.
            float depth = Vector3.Dot(offset, forward);
            float lateral = Vector3.Dot(offset, Vector3.Cross(Vector3.up, forward));
            return depth >= 0f && depth <= Reach + (Charges ? step : 0f) && Mathf.Abs(lateral - LateralCenter) <= HalfWidth;
        }
    }
}
