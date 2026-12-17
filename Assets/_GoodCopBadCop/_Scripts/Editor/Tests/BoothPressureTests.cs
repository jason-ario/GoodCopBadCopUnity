using GoodCopBadCop.Booth;
using NUnit.Framework;

namespace GoodCopBadCop.Tests.Editor
{
    public class BoothPressureTests
    {
        private const SuspectStimulus Scan = SuspectStimulus.TemperatureTaken;

        [Test]
        public void Ksenia_RepeatsThenRecovers()
        {
            var visit = new BoothPressure(true, false);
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
            var visit = new BoothPressure(false, false);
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
            var visit = new BoothPressure(true, false);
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

        [TestCase(true)]
        [TestCase(false)]
        public void Fearful_RequiresInspectionAndQuiet(bool ksenia)
        {
            var visit = new BoothPressure(ksenia, true);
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
            var visit = new BoothPressure(false, false);
            visit.Record(SuspectStimulus.TakingTooLong, 75);
            Assert.AreEqual(15, visit.Pressure);
            for (int i = 0; i < 10; i++) visit.Record(Scan, 76 + i);
            Assert.AreEqual(100, visit.Pressure);
            string line = visit.Line(Scan);
            visit.MarkSaid(line);
            Assert.IsTrue(visit.HasSaid(line));
            var next = new BoothPressure(false, false);
            Assert.IsFalse(next.HasSaid(line));
            Assert.AreEqual(0, next.Pressure);
        }
    }
}
