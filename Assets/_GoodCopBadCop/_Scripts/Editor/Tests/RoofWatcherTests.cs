using GoodCopBadCop.Enemies;
using NUnit.Framework;

namespace GoodCopBadCop.Editor.Tests
{
    public sealed class RoofWatcherTests
    {
        [TestCase(.149f, true)]
        [TestCase(.15f, false)]
        [TestCase(.99f, false)]
        public void DailyChance_BothOutcomesConsumeTheDay(float sample, bool expected)
        {
            var day = new WorkdaySaveState();
            Assert.AreEqual(expected, RoofVisit.RollForDay(ref day.RoofWatcherRolled, .15f, sample));
            Assert.IsFalse(RoofVisit.RollForDay(ref day.RoofWatcherRolled, .15f, 0f));
            var restored = UnityEngine.JsonUtility.FromJson<WorkdaySaveState>(UnityEngine.JsonUtility.ToJson(day));
            Assert.IsFalse(RoofVisit.RollForDay(ref restored.RoofWatcherRolled, .15f, 0f));
            var tomorrow = new WorkdaySaveState();
            Assert.IsTrue(RoofVisit.RollForDay(ref tomorrow.RoofWatcherRolled, .15f, 0f));
        }

        [Test]
        public void Unnoticed_WaitsIndefinitely()
        {
            var visit = new RoofVisit { Stage = RoofStage.Crawl };
            Assert.AreEqual(RoofStage.Watch, visit.Next(RoofVisit.DropTime, 3, true, true));
            visit = visit.Enter(RoofStage.Watch, 12);
            Assert.AreEqual(RoofStage.Watch, visit.Next(600, 3, true, true));
        }

        [Test]
        public void Noticed_AllowsFullReactionThenOneLeap()
        {
            var visit = new RoofVisit { Stage = RoofStage.Locked };
            Assert.AreEqual(RoofStage.Locked, visit.Next(2.99f, 3, true, true));
            Assert.AreEqual(RoofStage.Leap, visit.Next(3, 3, true, true));
            visit = visit.Enter(RoofStage.Leap, 3);
            Assert.AreEqual(RoofStage.Leap, visit.Next(.1f, 3, true, true));
            Assert.AreEqual(RoofStage.Flee, visit.Next(RoofVisit.FlightTime, 3, true, true));
            visit = visit.Enter(RoofStage.Flee, 3.24);
            Assert.AreEqual(RoofStage.None, visit.Next(RoofVisit.EscapeTime, 3, true, true));
        }

        [Test]
        public void LostTarget_EscapesWithoutLeap()
        {
            var visit = new RoofVisit { Stage = RoofStage.Locked };
            Assert.AreEqual(RoofStage.Repelled, visit.Next(3, 3, false, true));
            visit = visit.Enter(RoofStage.Leap, 3);
            Assert.AreEqual(RoofStage.Repelled, visit.Next(RoofVisit.FlightTime, 3, false, true));
        }

        [TestCase(RoofStage.Crawl)]
        [TestCase(RoofStage.Watch)]
        [TestCase(RoofStage.Locked)]
        public void LeverClosed_RepelsEvenOnDeadline(RoofStage stage)
        {
            var visit = new RoofVisit { Stage = stage };
            var next = visit.Next(3, 3, true, false);
            Assert.AreEqual(RoofStage.Repelled, next);
            visit = visit.Enter(next, 3);
            Assert.AreEqual(RoofStage.Repelled, visit.Next(.1f, 3, true, true));
            Assert.AreEqual(RoofStage.None, visit.Next(RoofVisit.EscapeTime, 3, true, false));
        }

        [Test]
        public void ClosedAfterLaunch_TooLateToPreventImpact()
        {
            var visit = new RoofVisit { Stage = RoofStage.Leap };
            Assert.AreEqual(RoofStage.Flee, visit.Next(RoofVisit.FlightTime, 3, true, false));
        }
    }
}
