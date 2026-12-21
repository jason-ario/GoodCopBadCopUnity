using NUnit.Framework;

public class DaySevenTests
{
    [TestCase(6, false, false)]
    [TestCase(7, true, true)]
    [TestCase(8, true, false)]
    [TestCase(14, true, false)]
    public void GovernmentOrderRemainsInForce(int day, bool inspect, bool lesson)
    {
        Assert.AreEqual(inspect, InspectionBench.InForce(day));
        Assert.AreEqual(lesson, InspectionBench.NeedsLesson(day, false));
        Assert.IsFalse(InspectionBench.NeedsLesson(day, true));
    }

    [Test]
    public void OneBannedItemForEveryDailyList()
    {
        for (int a = 0; a < 9; a++)
        for (int b = a + 1; b < 9; b++)
        for (int c = b + 1; c < 9; c++)
        {
            bool Banned(int i) => i == a || i == b || i == c;
            var tray = Belongings.Draw(1, true, 9, Banned);
            Assert.AreNotEqual(tray.First, tray.Second);
            Assert.AreNotEqual(tray.Second, tray.Third);
            Assert.AreNotEqual(tray.First, tray.Third);
            int total = 0;
            for (int i = 0; i < 3; ++i) if (Banned(tray.Item(i))) total++;
            Assert.AreEqual(1, total);
        }
    }

    [Test]
    public void TutorialRejectsMistakesAndRequiresAllItems()
    {
        var tray = new Belongings { Sequence = 1, Guided = true };
        Assert.IsFalse(tray.Decide(1, 0, false, true));
        Assert.IsFalse(tray.Decide(1, 1, true, false));
        Assert.IsTrue(tray.Decide(1, 1, false, false));
        Assert.IsTrue(tray.Decide(1, 0, true, true));
        Assert.IsTrue(tray.Pending);
        Assert.IsTrue(tray.Decide(1, 2, false, false));
        Assert.IsFalse(tray.Pending);
        Assert.Zero(tray.Errors);
    }

    [Test]
    public void LaterMistakesCountOnceAndStaleDecisionsAreIgnored()
    {
        var tray = new Belongings { Sequence = 2 };
        Assert.IsFalse(tray.Decide(1, 0, true, false));
        Assert.IsFalse(tray.Decide(2, 3, true, false));
        Assert.IsTrue(tray.Decide(2, 0, true, false));
        Assert.IsFalse(tray.Decide(2, 0, true, false));
        Assert.IsTrue(tray.Decide(2, 2, false, true));
        Assert.AreEqual(2, tray.Errors);
    }
}
