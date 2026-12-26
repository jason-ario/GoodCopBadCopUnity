using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Duty = GuardPurchasePoint.Duty;
using Gear = GuardPurchasePoint.Gear;

public class GuardDutyTests
{
    [TestCase(Gear.None, Duty.Security, true)]
    [TestCase(Gear.Rifle | Gear.Armor, Duty.Trash, false)]
    [TestCase(Gear.Rifle | Gear.Armor, Duty.Graffiti, false)]
    [TestCase(Gear.TrashTraining, Duty.Trash, true)]
    [TestCase(Gear.TrashTraining, Duty.Graffiti, false)]
    [TestCase(Gear.GraffitiTraining, Duty.Trash, false)]
    [TestCase(Gear.GraffitiTraining, Duty.Graffiti, true)]
    [TestCase(Gear.TrashTraining | Gear.GraffitiTraining, Duty.Security, true)]
    [TestCase(Gear.GraffitiTraining | Gear.TrashTraining, Duty.Fence, false)]
    [TestCase(Gear.FenceTraining, Duty.Fence, true)]
    [TestCase(Gear.FenceTraining, Duty.Graffiti, false)]
    [TestCase((Gear)255, (Duty)255, false)]
    public void OnlyTrainedDutiesAreFree(Gear gear, Duty duty, bool expected)
    {
        Assert.AreEqual(expected, GuardPurchasePoint.IsTrained(gear, duty));
    }

    [Test]
    public void LegacySaveKeepsGearAndDefaultsToSecurity()
    {
        var saved = JsonUtility.FromJson<GuardPurchasePointSaveEntry>("{\"Equipment\":3}");
        Assert.AreEqual(Gear.Armor | Gear.Rifle, (Gear)saved.Equipment);
        Assert.AreEqual(Duty.Security, (Duty)saved.Assignment);
    }

    [Test]
    public void GuardSavePreservesTrainingUpgradesAndCurrentAssignment()
    {
        var saved = new GuardPurchasePointSaveEntry
        {
            Equipment = (int)(Gear.TrashTraining | Gear.GraffitiTraining | Gear.FenceTraining | Gear.Rifle),
            Assignment = (int)Duty.Fence
        };
        var restored = JsonUtility.FromJson<GuardPurchasePointSaveEntry>(JsonUtility.ToJson(saved));
        Assert.AreEqual(saved.Equipment, restored.Equipment);
        Assert.AreEqual(saved.Assignment, restored.Assignment);
    }

    [Test]
    public void GuardPostChargesForEachCleanupDutyOnly()
    {
        var post = AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/_GoodCopBadCop/_Prefabs/Guards/Guard Purchase Point.prefab").GetComponent<GuardPurchasePoint>();
        Assert.Zero(post.TrainingPrice(Duty.Security));
        Assert.Positive(post.TrainingPrice(Duty.Trash));
        Assert.Positive(post.TrainingPrice(Duty.Fence));
        Assert.Positive(post.TrainingPrice(Duty.Graffiti));
        Assert.Zero(post.TrainingPrice((Duty)255));
    }
}
