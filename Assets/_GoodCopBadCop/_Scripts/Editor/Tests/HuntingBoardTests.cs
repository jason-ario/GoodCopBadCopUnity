using System.Linq;
using GoodCopBadCop.Hunting;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class HuntingBoardTests
{
    private static HuntingBoard Board => AssetDatabase.LoadAssetAtPath<GameObject>(
        "Assets/_GoodCopBadCop/_Prefabs/Game Systems/Hunting Board.prefab").GetComponent<HuntingBoard>();

    [Test]
    public void DayEight_HasTwoIndependentHuntsAndNoEarlierPostings()
    {
        var orders = Board.postings;
        Assert.AreEqual(orders.Length, orders.Select(o => o.Id).Distinct().Count());
        Assert.IsFalse(orders.Any(o => o.PostedBy(7)));
        var first = orders.Where(o => o.PostedBy(8)).ToArray();
        Assert.AreEqual(2, first.Length);
        Assert.AreEqual(3, first.Single(o => o.Target == Quarry.MutantRabbit).Goal);
        Assert.AreEqual(2, first.Single(o => o.Target == Quarry.SeaMonster).Goal);
        Assert.IsTrue(orders.All(o => o.PostedBy(o.Day) && o.Reward > 0));
    }

    [Test]
    public void Notices_UseGeorgianAndSupportAllClaimStates()
    {
        var labels = Board.GetComponentsInChildren<TMPro.TextMeshPro>(true);
        Assert.IsTrue(labels.Any(t => t.text == "სანადირო დავალებები"));
        foreach (var label in labels)
        {
            Assert.AreEqual("GoodCopBadCop/TMP 3D Lit", label.fontSharedMaterial.shader.name);
            Assert.IsTrue(label.font.HasCharacters(label.text + "მიიღე ჯილდო გადახდილია"));
            Assert.IsFalse(label.text.Any(c => c >= 'А' && c <= 'я'));
        }
    }

    [Test]
    public void Kills_OnlyMatchingTargetAndOnlyOnePayment()
    {
        foreach (var order in Board.postings)
        {
            var hunt = new HuntProgress { Id = order.Id };
            Assert.IsFalse(hunt.RecordKill(order, order.Target == Quarry.MutantRabbit
                ? Quarry.SeaMonster : Quarry.MutantRabbit));
            for (int i = 0; i < order.Goal; ++i)
            {
                Assert.Zero(hunt.Claim(order));
                Assert.IsTrue(hunt.RecordKill(order, order.Target));
            }
            Assert.IsTrue(hunt.Ready(order));
            Assert.IsFalse(hunt.RecordKill(order, order.Target));
            Assert.AreEqual(order.Reward, hunt.Claim(order));
            Assert.Zero(hunt.Claim(order));
        }
    }

    [Test]
    public void LaterPostings_AccumulateWithoutResettingPreviousHunts()
    {
        var orders = Board.postings;
        var first = HuntProgress.ForDay(8, orders, null).ToArray();
        first[0].Kills = 1;
        first[1].Kills = orders[1].Goal;
        var later = new HuntOrder { Id = 99, Day = 11, Target = Quarry.SeaMonster, Goal = 1, Reward = 10 };
        var schedule = orders.Take(2).Reverse().Concat(new[] { later, later }).ToArray();
        var next = HuntProgress.ForDay(11, schedule, first).ToArray();
        Assert.AreEqual(3, next.Length);
        Assert.AreEqual(1, next.Single(h => h.Id == first[0].Id).Kills);
        Assert.IsTrue(next.Single(h => h.Id == first[1].Id).Ready(orders[1]));
        Assert.Zero(next.Single(h => h.Id == 99).Kills);
        Assert.AreEqual(orders[1].Reward, first[1].Claim(orders[1]));
        Assert.IsTrue(HuntProgress.ForDay(12, schedule, first).Single(h => h.Id == first[1].Id).Paid);
    }

    [Test]
    public void Checkpoint_PreservesUnclaimedAndPaidHuntsById()
    {
        var orders = Board.postings;
        var state = new WorkdaySaveState
        {
            Hunts = new[]
            {
                new HuntProgress { Id = orders[0].Id, Kills = orders[0].Goal },
                new HuntProgress { Id = orders[1].Id, Kills = orders[1].Goal, Paid = true }
            }
        };
        var restored = JsonUtility.FromJson<WorkdaySaveState>(JsonUtility.ToJson(state));
        Assert.Zero(restored.Hunts[0].Claim(orders[1]));
        Assert.Zero(restored.Hunts[1].Claim(orders[1]));
        Assert.AreEqual(orders[0].Reward, restored.Hunts[0].Claim(orders[0]));
    }
}
