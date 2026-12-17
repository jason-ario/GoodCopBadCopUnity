using GoodCopBadCop.Booth;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace GoodCopBadCop.Tests.Editor
{
    public class BoothPressureTests
    {
        private const SuspectStimulus Scan = SuspectStimulus.TemperatureTaken;

        private static BoothPressure Visit(EBoothTemperament temperament, bool fearful = false)
        {
            return new BoothPressure(new BoothVoice { temperament = temperament }, fearful);
        }

        [Test]
        public void Roster_HasAuthoredVoicesAndStartsCalm()
        {
            var ids = AssetDatabase.FindAssets("t:SuspectData", new[] { "Assets/_GoodCopBadCop/_Data/Suspects" });
            Assert.IsNotEmpty(ids);
            foreach (string id in ids)
            {
                var data = AssetDatabase.LoadAssetAtPath<SuspectData>(AssetDatabase.GUIDToAssetPath(id));
                var visit = new BoothPressure(data.boothVoice, false);
                Assert.AreEqual(EBoothMood.Comfortable, visit.Mood, data.name);
                Assert.IsFalse(visit.ClueDue(60), data.name);
                Assert.IsNotEmpty(visit.Voice.temperature, data.name);
                Assert.IsNotEmpty(visit.Voice.repeat, data.name);
                Assert.IsNotEmpty(visit.Voice.distress, data.name);
                Assert.IsNotEmpty(visit.Voice.recovery, data.name);
                var prefab = data.CharacterPrefab;
                if (data.name == "Suspect_Ocho_BoothEncounter")
                    prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_GoodCopBadCop/_Prefabs/Characters/NPCs/Suspect_Ocho.prefab")
                        .GetComponent<SuspectCharacter>();
                Assert.IsNotNull(prefab, data.name);
                Assert.AreEqual(data, prefab.Data, data.name);
                Assert.IsNotNull(prefab.GetComponent<SuspectReactionController>(), data.name);
            }
        }

        [Test]
        public void SameScans_DifferentPressureAndLines([Values] EBoothTemperament temperament)
        {
            var voice = new BoothVoice { temperament = temperament, temperature = "First", repeat = "Again", distress = "Stop" };
            var visit = new BoothPressure(voice, false);
            visit.Record(Scan, 0);
            Assert.AreEqual("First", visit.Line(Scan));
            visit.Record(Scan, 2);
            Assert.AreEqual("Again", visit.Line(Scan));
            Assert.AreNotEqual("Again", visit.Line(SuspectStimulus.RadiationScanned));
            visit.Record(Scan, 4);
            bool distressed = temperament == EBoothTemperament.Nervous || temperament == EBoothTemperament.Defiant;
            Assert.AreEqual(distressed ? "Stop" : "Again", visit.Line(Scan));
            visit.Advance(60);
            Assert.AreEqual(EBoothMood.Comfortable, visit.Mood);
            Assert.IsFalse(visit.ClueDue(60));
        }

        [Test]
        public void Ksenia_RepeatsThenRecovers()
        {
            var visit = Visit(EBoothTemperament.Nervous);
            visit.Record(Scan, 1);
            Assert.AreEqual(0, visit.Pressure);
            visit.Record(Scan, 2);
            Assert.AreEqual(18, visit.Pressure);
            visit.Record(Scan, 3);
            Assert.AreEqual(45, visit.Pressure);
            Assert.AreEqual(EBoothMood.Distressed, visit.Mood);
            visit.Advance(9);
            Assert.AreEqual(EBoothMood.Distressed, visit.Mood);
            visit.Advance(11);
            Assert.AreEqual(33, visit.Pressure);
            Assert.AreEqual(EBoothMood.Uneasy, visit.Mood);
            visit.Advance(30);
            Assert.AreEqual(EBoothMood.Comfortable, visit.Mood);
            Assert.IsFalse(visit.ClueDue(30));
        }

        [Test]
        public void Guram_SharesRepeatHistoryAcrossOfficers()
        {
            var visit = Visit(EBoothTemperament.Impatient);
            visit.Record(Scan, 1, 3);
            visit.Record(SuspectStimulus.HeartRateScanned, 2, 4);
            Assert.AreEqual(0, visit.Pressure);
            visit.Record(Scan, 3, 4);
            Assert.IsTrue(visit.PartnerRepeat);
            StringAssert.Contains("partner", visit.Line(Scan));
            Assert.AreEqual(12, visit.Pressure);
            visit.Record(Scan, 24, 4);
            Assert.IsFalse(visit.Repeat);
            Assert.AreEqual(0, visit.Pressure);
        }

        [Test]
        public void Beam_GraceCapAndBreakAreShared()
        {
            var visit = Visit(EBoothTemperament.Nervous);
            for (int i = 0; i <= 3; i++) visit.Beam(i);
            Assert.AreEqual(0, visit.Pressure);
            visit.Beam(4);
            visit.Beam(4);
            Assert.AreEqual(4, visit.Pressure);
            for (int i = 5; i <= 10; i++) visit.Beam(i);
            Assert.AreEqual(20, visit.Pressure);
            visit.Beam(12);
            Assert.AreEqual(20, visit.Pressure);
        }

        [Test]
        public void Fearful_RequiresInspectionAndQuiet([Values] EBoothTemperament temperament)
        {
            var visit = Visit(temperament, true);
            Assert.IsFalse(visit.ClueDue(10));
            visit.Record(Scan, 11);
            visit.Interrupt(15);
            Assert.IsFalse(visit.ClueDue(16));
            Assert.IsTrue(visit.ClueDue(20));
            var first = visit.ClueLine();
            visit.MarkClue(20);
            Assert.AreNotEqual(first, visit.ClueLine());
            Assert.IsFalse(visit.ClueDue(33));
            Assert.IsTrue(visit.ClueDue(34));
            visit.MarkClue(34);
            Assert.IsFalse(visit.ClueDue(70));
            Assert.AreEqual(0, visit.Pressure);
        }

        [Test]
        public void PressureAndSpeechStayWithinVisit()
        {
            var visit = Visit(EBoothTemperament.Impatient);
            visit.Record(SuspectStimulus.TakingTooLong, 75);
            Assert.AreEqual(15, visit.Pressure);
            for (int i = 0; i < 10; i++) visit.Record(Scan, 76 + i);
            Assert.AreEqual(100, visit.Pressure);
            string line = visit.Line(Scan);
            visit.MarkSaid(line);
            Assert.IsTrue(visit.HasSaid(line));
            var next = Visit(EBoothTemperament.Impatient);
            Assert.IsFalse(next.HasSaid(line));
            Assert.AreEqual(0, next.Pressure);
        }
    }
}
