using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // A single detent is 0.1 MHz on the main dial. Gain and trim are instrument divisions.
    public struct RadioTuning
    {
        public const int Channel = 937;
        public const float LockTime = 1.25f;
        public int Frequency, Gain, Trim;
        public static RadioTuning Initial => new() { Frequency = 906, Gain = 28, Trim = 0 };

        public static RadioTuning RelayInitial => new() { Frequency = 952, Gain = 80, Trim = 0 };

        public int Read(int dial) => dial == 0 ? Frequency : dial == 1 ? Gain : Trim;

        public void Turn(int dial, int amount)
        {
            switch (dial)
            {
                case 0: Frequency = Mathf.Clamp(Frequency + amount, 880, 1080); break;
                case 1: Gain = Mathf.Clamp(Gain + amount, 0, 100); break;
                case 2: Trim = Mathf.Clamp(Trim + amount, -50, 50); break;
            }
        }

        public float Fraction(int dial) => dial == 0 ? (Frequency - 880) / 200f :
            dial == 1 ? Gain / 100f : (Trim + 50) / 100f;

        public float Carrier => 1f / (1f + Mathf.Pow((Frequency - Channel) / 6f, 2));
        public bool LevelMatched(RadioState state) => Gain >= state.TargetGain - 3 && Gain <= state.TargetGain + 3;
        public bool Aligned(RadioState state) => Frequency == Channel && LevelMatched(state)
            && Trim >= state.TargetTrim - 2 && Trim <= state.TargetTrim + 2;

        public float Clarity(RadioState state)
        {
            float level = Mathf.Clamp01(1 - Mathf.Abs(Gain - state.TargetGain) / 52f);
            float phase = Mathf.Clamp01(1 - Mathf.Abs(Trim - state.TargetTrim) / 48f);
            return Aligned(state) ? 1 : Carrier * (.22f + .38f * level + .32f * phase);
        }
    }
}
