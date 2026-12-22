using NUnit.Framework;

public class MineLiftTests
{
    [Test]
    public void ParkedLiftOnlyAcceptsOppositeLandingAndCab()
    {
        foreach (double departure in new[] { 0d, 10d, -21d })
        {
            var trip = new MineLift.Journey(departure, 100);
            Assert.AreEqual(departure > 0 ? 1 : 0, trip.Height);
            Assert.AreEqual(departure > 0, trip.Accepts(MineLiftButton.Control.Mine));
            Assert.AreEqual(departure <= 0, trip.Accepts(MineLiftButton.Control.Surface));
            Assert.IsTrue(trip.Accepts(MineLiftButton.Control.Cage));
            Assert.AreEqual(1, trip.LowerOpen + trip.UpperOpen);
        }
    }

    [TestCase(1)]
    [TestCase(-1)]
    public void GatesStayShutDuringTravelAndCallsAreLocked(int direction)
    {
        for (int i = 0; i < MineLift.Duration * 100; i++)
        {
            var trip = new MineLift.Journey(direction * 11, 10 + i * .01);
            Assert.IsTrue(trip.Busy);
            Assert.IsFalse(trip.Accepts(MineLiftButton.Control.Cage));
            if (trip.Height > 0) Assert.AreEqual(0, trip.LowerOpen);
            if (trip.Height < 1) Assert.AreEqual(0, trip.UpperOpen);
        }
        Assert.AreEqual(.5f, new MineLift.Journey(direction * 11, 15.5).Height);
    }
}
