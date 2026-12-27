using NUnit.Framework;

namespace GoodCopBadCop.Tests.Editor
{
    public class PlayerFallTests
    {
        [TestCase(2f, 0)]
        [TestCase(4f, 0)]
        [TestCase(6f, 12)]
        [TestCase(12f, 48)]
        [TestCase(21f, 102)]
        public void DamageOnlyOnFirstContact(float height, int damage)
        {
            var fall = new PlayerFall();
            Assert.AreEqual(0, fall.RecordMove(height, 1, false));
            Assert.AreEqual(damage, fall.RecordMove(1, 0, true));
            Assert.AreEqual(0, fall.RecordMove(0, 0, true));
        }

        [Test]
        public void FallPoseStartsBeforeTheDamageThresholdAndEndsAtContact()
        {
            var fall = new PlayerFall();
            fall.RecordMove(10, 9, false);
            Assert.IsFalse(fall.LongFall);
            fall.RecordMove(9, 8, false);
            Assert.IsTrue(fall.LongFall);
            Assert.AreEqual(0, fall.RecordMove(8, 7, true));
            Assert.IsFalse(fall.LongFall);
        }

        [Test]
        public void StairDropsStaySeparateAndLandingDistanceSurvivesContact()
        {
            var fall = new PlayerFall();
            for (int step = 0; step < 8; step++)
            {
                float start = -step * 0.25f;
                fall.RecordMove(start, start - 0.125f, false);
                fall.RecordMove(start - 0.125f, start - 0.25f, true);
                Assert.AreEqual(0.25f, fall.DropDistance);
            }

            fall.RecordMove(-2, -3, false);
            Assert.AreEqual(1f, fall.DropDistance);
            fall.RecordMove(-3, -3.5f, true);
            Assert.AreEqual(1.5f, fall.DropDistance);
            fall.RecordMove(-3.5f, -3.5f, true);
            Assert.AreEqual(0f, fall.DropDistance);
        }

        [Test]
        public void MissedProbesOnStairAscentKeepWalkingUntilARealDrop()
        {
            var fall = new PlayerFall();
            fall.RecordMove(0, 0, true);
            fall.UpdateAnimationGrounding(false, true, -0.03f, 0.3f);
            for (int step = 0; step < 12; step++)
            {
                float start = step * 0.2f;
                fall.RecordMove(start, start + 0.25f, false);
                fall.UpdateAnimationGrounding(false, false, -0.03f, 0.3f);
                Assert.IsTrue(fall.GroundedForAnimation);
                fall.RecordMove(start + 0.25f, start + 0.2f, false);
                fall.UpdateAnimationGrounding(false, false, -0.03f, 0.3f);
                Assert.IsTrue(fall.GroundedForAnimation);
            }

            fall.RecordMove(2.4f, 2f, false);
            fall.UpdateAnimationGrounding(false, false, -0.4f, 0.3f);
            Assert.IsFalse(fall.GroundedForAnimation);
        }

        [Test]
        public void JumpLosesSupportImmediatelyAndStaysAirborneAtApex()
        {
            var fall = new PlayerFall();
            fall.UpdateAnimationGrounding(true, true, -0.03f, 0.3f);
            fall.RecordMove(0, 0.1f, false);
            fall.UpdateAnimationGrounding(true, false, 0.1f, 0.3f);
            Assert.IsFalse(fall.GroundedForAnimation);
            fall.RecordMove(0.1f, 0.08f, false);
            fall.UpdateAnimationGrounding(false, false, -0.02f, 0.3f);
            Assert.IsFalse(fall.GroundedForAnimation);
        }

        [Test]
        public void RisingStartsAnotherArc()
        {
            var fall = new PlayerFall();
            fall.RecordMove(10, 2, false);
            fall.RecordMove(2, 4, false);
            Assert.AreEqual(0, fall.RecordMove(4, 0, true));
        }

        [Test]
        public void TeleportDiscardsPreviousDrop()
        {
            var fall = new PlayerFall();
            fall.RecordMove(30, 10, false);
            Assert.AreEqual(0, fall.RecordMove(1, 0, true));
        }
    }
}
