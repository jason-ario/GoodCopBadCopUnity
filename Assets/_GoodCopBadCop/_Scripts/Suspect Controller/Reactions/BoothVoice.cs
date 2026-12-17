using System;

namespace GoodCopBadCop.Booth
{
    // Serialized on SuspectData. Keep these values stable.
    public enum EBoothTemperament
    {
        Steady = 0, Nervous = 1, Impatient = 2, Reserved = 3, Playful = 4, Defiant = 5
    }

    [Serializable]
    public sealed class BoothVoice
    {
        public EBoothTemperament temperament;
        public string temperature;
        public string repeat;
        public string distress;
        public string recovery;

        public float RepeatMultiplier => temperament switch
        {
            EBoothTemperament.Nervous => 1.5f,
            EBoothTemperament.Defiant => 1.35f,
            EBoothTemperament.Steady => 0.75f,
            EBoothTemperament.Reserved => 0.85f,
            _ => 1f
        };

        public float WaitPressure => temperament switch
        {
            EBoothTemperament.Impatient => 15,
            EBoothTemperament.Defiant => 12,
            EBoothTemperament.Nervous => 10,
            _ => 6
        };

        public float CommentChance => temperament switch
        {
            EBoothTemperament.Reserved => 0.15f,
            EBoothTemperament.Playful => 0.55f,
            _ => 0.35f
        };

        public SuspectStimulus Gesture => temperament switch
        {
            EBoothTemperament.Nervous => SuspectStimulus.WindowHit,
            EBoothTemperament.Reserved => SuspectStimulus.Idle,
            EBoothTemperament.Steady => SuspectStimulus.Idle,
            _ => SuspectStimulus.TakingTooLong
        };

        public string Clue(bool second) => temperament switch
        {
            EBoothTemperament.Nervous => second ? "It's back. Don't look up." : "Why did it stop right above us?",
            EBoothTemperament.Impatient => second ? "There it goes again. Same spot." : "Something just went over my head.",
            EBoothTemperament.Reserved => second ? "Above us. Again." : "Look up there.",
            EBoothTemperament.Playful => second ? "Okay, I really don't like that." : "Low ceiling you've got here.",
            EBoothTemperament.Defiant => second ? "I saw it again. You must have seen it." : "Who's up there?",
            _ => second ? "It just crossed back over us." : "Did something move up there?"
        };

        public string Wait(bool prolonged) => temperament switch
        {
            EBoothTemperament.Nervous => prolonged ? "Please tell me what's wrong." : "Did I forget something?",
            EBoothTemperament.Impatient => prolonged ? "You charging me by the hour?" : "How long is this going to take?",
            EBoothTemperament.Reserved => prolonged ? "Still waiting." : null,
            EBoothTemperament.Playful => prolonged ? "Should I come back tomorrow?" : "Time for a cup of tea?",
            EBoothTemperament.Defiant => prolonged ? "Let's move it." : "What's the hold-up?",
            _ => prolonged ? "Is there a problem with my papers?" : "Do you need anything else?"
        };

        public string Light(bool strained) => temperament switch
        {
            EBoothTemperament.Nervous => strained ? "Can I close my eyes now?" : "I can see little stars.",
            EBoothTemperament.Impatient => strained ? "Get that light out of my eyes." : "That's bright.",
            EBoothTemperament.Reserved => strained ? "Lower it." : null,
            EBoothTemperament.Playful => strained ? "Now I really can't see." : "Ready for my close-up.",
            EBoothTemperament.Defiant => strained ? "Turn it off. Now." : "Watch the eyes.",
            _ => strained ? "Could you point that away, please?" : "Do I look straight ahead?"
        };

        public string Limit => temperament switch
        {
            EBoothTemperament.Nervous => "Please. I need a minute.",
            EBoothTemperament.Impatient => "That's enough. Get your supervisor.",
            EBoothTemperament.Reserved => null,
            EBoothTemperament.Playful => "I'm serious. Please stop.",
            EBoothTemperament.Defiant => "Step back. We're done.",
            _ => "I can't keep doing this."
        };
    }
}
