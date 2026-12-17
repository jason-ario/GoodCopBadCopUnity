using System;
using System.Collections.Generic;

namespace GoodCopBadCop.Booth
{
    public enum EBoothMood { Comfortable, Uneasy, Distressed, Overwhelmed }

    // One server-side visit. All times are scaled seconds, supplied by the controller.
    public sealed class BoothPressure
    {
        public bool Ksenia { get; }
        public bool Fearful { get; }
        public float Pressure { get; private set; }
        public EBoothMood Mood { get; private set; }
        public int Clues { get; private set; }
        public bool PartnerRepeat { get; private set; }
        public bool Repeat { get; private set; }
        public bool Inspected { get; private set; }
        public float QuietSince { get; private set; }
        private float lastTick, lastClue;
        private float lastBeam = float.NegativeInfinity;
        private float beamStart;
        private readonly Dictionary<SuspectStimulus, (float time, ulong officer, int count)> readings = new();
        private readonly HashSet<string> spoken = new();

        public BoothPressure(bool ksenia, bool fearful)
        {
            Ksenia = ksenia;
            Fearful = fearful;
        }

        public void Advance(float now)
        {
            float elapsed = now - Math.Max(lastTick, QuietSince + 4);
            lastTick = now;
            if (elapsed > 0) Change(-3 * elapsed);
        }

        public void Interrupt(float now)
        {
            Advance(now);
            QuietSince = now;
        }

        public void Record(SuspectStimulus action, float now, ulong officer = 0)
        {
            Interrupt(now);
            PartnerRepeat = Repeat = false;
            switch (action)
            {
                case SuspectStimulus.TemperatureTaken:
                case SuspectStimulus.RadiationScanned:
                case SuspectStimulus.HeartRateScanned:
                    Inspected = true;
                    Repeat = readings.TryGetValue(action, out var previous) && now - previous.time <= 20;
                    if (Repeat)
                    {
                        PartnerRepeat = previous.officer != officer;
                        Change((previous.count == 1 ? 12 : 18) * (Ksenia ? 1.5f : 1));
                    }
                    readings[action] = (now, officer, Repeat ? previous.count + 1 : 1);
                    break;
                case SuspectStimulus.FlashlightInFace:
                case SuspectStimulus.UVLightInFace:
                    Beam(now);
                    break;
                case SuspectStimulus.WindowHit:
                    Change(15);
                    break;
                case SuspectStimulus.TakingTooLong:
                case SuspectStimulus.TakingWayTooLong:
                    Change(Ksenia ? 10 : 15);
                    break;
            }
        }

        // Merge overlapping beams. A missed sample is tolerated, and duplicates add nothing.
        public void Beam(float now)
        {
            Interrupt(now);
            Inspected = true;
            if (now - lastBeam > 1.25f) beamStart = now;
            else Change(Exposure(now) - Exposure(lastBeam));
            lastBeam = now;
        }

        private float Exposure(float time) => Math.Clamp((time - beamStart - 3) * 4, 0, 20);

        public bool ClueDue(float now) => Fearful && Inspected && Clues < 2 &&
            now - QuietSince >= 5 && (Clues == 0 || now - lastClue >= 14);

        public void MarkClue(float now)
        {
            Clues++;
            lastClue = now;
        }

        private void Change(float amount)
        {
            Pressure = Math.Clamp(Pressure + amount, 0, 100);
            int previous = (int)Mood;
            Mood = Pressure >= (previous >= 3 ? 65 : 70) ? EBoothMood.Overwhelmed :
                   Pressure >= (previous >= 2 ? 35 : 40) ? EBoothMood.Distressed :
                   Pressure >= (previous >= 1 ? 10 : 15) ? EBoothMood.Uneasy : EBoothMood.Comfortable;
        }

        public bool HasSaid(string line) => spoken.Contains(line);
        public void MarkSaid(string line) => spoken.Add(line);

        public string ClueLine() => Ksenia
            ? (Clues == 0 ? "Why did it stop right above us?" : "It's back. Don't look up.")
            : (Clues == 0 ? "Something just went over my head." : "There it goes again. Same spot.");

        public string Line(SuspectStimulus action)
        {
            if (action == SuspectStimulus.WindowHit)
                return Ksenia ? "I didn't touch anything!" : "Easy. That's glass.";
            if (action == SuspectStimulus.TakingTooLong || action == SuspectStimulus.TakingWayTooLong)
                return action == SuspectStimulus.TakingTooLong
                    ? (Ksenia ? "Did I forget something?" : "I've cleared a whole lot in less time.")
                    : (Ksenia ? "Can I go find Mama now?" : "You charging me by the hour?");
            if (action == SuspectStimulus.FlashlightInFace || action == SuspectStimulus.UVLightInFace)
                return Mood == EBoothMood.Comfortable
                    ? (Ksenia ? "I can see little stars." : "Headlights off, please.")
                    : (Ksenia ? "Can I close my eyes now?" : "Get that light out of my eyes.");
            if (Mood == EBoothMood.Overwhelmed)
                return Ksenia ? "Please. I want Mama." : "That's enough. Get your supervisor.";
            if (Repeat && PartnerRepeat)
                return Ksenia ? "Did the other one do it wrong?" : "Ask your partner. You've got the number.";
            if (Mood == EBoothMood.Distressed)
                return Ksenia ? "I can stand really still. Look." : "How many readings do you need?";
            if (Repeat)
                return Ksenia ? "Was I supposed to hold my breath?" :
                    action == SuspectStimulus.TemperatureTaken ? "Same forehead as a minute ago." : "Still the same, eh?";
            return Ksenia ? "Can it tell if I'm cold, too?" : "Do I get a receipt?";
        }
    }
}
