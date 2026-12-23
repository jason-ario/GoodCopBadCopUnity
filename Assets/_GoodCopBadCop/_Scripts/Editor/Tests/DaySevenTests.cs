using NUnit.Framework;
using System.Linq;
using GoodCopBadCop.Booth;

public class DaySevenTests
{
    [Test]
    public void TheftGesturesDependOnBothTheResidentAndTheItem()
    {
        var library = UnityEditor.AssetDatabase.LoadAssetAtPath<SuspectReactionLibrary>(
            "Assets/_GoodCopBadCop/_Data/Reactions/SuspectReactionLibrary.asset");
        foreach (EBoothTemperament mood in System.Enum.GetValues(typeof(EBoothTemperament)))
        {
            var gestures = new System.Collections.Generic.HashSet<string>();
            foreach (PersonalEffect item in System.Enum.GetValues(typeof(PersonalEffect)))
            {
                var preset = library.TheftGesture(item, mood);
                Assert.IsNotNull(preset, $"{mood} / {item}");
                Assert.IsNotEmpty(preset.Clips);
                foreach (var clip in preset.Clips) Assert.IsTrue(clip && clip.length > 0f, preset.name);
                gestures.Add(preset.name);
            }
            Assert.Greater(gestures.Count, 1, mood.ToString());
        }
        Assert.AreNotSame(library.TheftGesture(PersonalEffect.Wallet, EBoothTemperament.Defiant),
            library.TheftGesture(PersonalEffect.Wallet, EBoothTemperament.Nervous));
    }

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
    public void OnlyReturnedSlotsStayOnTrayAfterResolution()
    {
        var tray = new Belongings { Sequence = 4, AtWindow = true };
        Assert.IsTrue(tray.Decide(4, 0, false, false));
        Assert.IsTrue(tray.TrySteal(4, 1));
        Assert.IsTrue(tray.Decide(4, 2, true, true));
        Assert.IsFalse(tray.Pending);
        var restored = UnityEngine.JsonUtility.FromJson<Belongings>(UnityEngine.JsonUtility.ToJson(tray));
        Assert.IsTrue(restored.IsReturned(0));
        Assert.IsFalse(restored.Available(0));
        Assert.IsFalse(restored.IsReturned(1));
        Assert.IsFalse(restored.IsReturned(2));
    }

    [Test]
    public void TutorialRejectsMistakesAndRequiresAllItems()
    {
        var tray = new Belongings { Sequence = 1, Guided = true };
        Assert.IsFalse(tray.Decide(1, 0, false, true));
        Assert.IsFalse(tray.Decide(1, 1, true, false));
        Assert.Zero(tray.Returned);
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

    [Test]
    public void InspectionBoardMatchesEnforcementAndRotatesWithoutMail()
    {
        Assert.IsFalse(InspectionOrder.Prohibited(6, (int)PersonalEffect.PistolAmmo));
        Assert.IsTrue(InspectionOrder.Prohibited(7, (int)PersonalEffect.Camera));
        Assert.IsTrue(InspectionOrder.Prohibited(7, (int)PersonalEffect.Vodka));
        Assert.IsFalse(InspectionOrder.Prohibited(8, (int)PersonalEffect.Camera));
        Assert.IsTrue(InspectionOrder.Prohibited(7, (int)PersonalEffect.Battery));
        Assert.IsTrue(InspectionOrder.Prohibited(7, (int)PersonalEffect.Flashlight));
        Assert.IsTrue(InspectionOrder.Prohibited(7, (int)PersonalEffect.Cigarettes));
        Assert.IsFalse(InspectionOrder.Prohibited(7, (int)PersonalEffect.Wallet));
        for (int day = 7; day <= 20; day++)
        {
            var listed = new System.Collections.Generic.HashSet<InspectionCategory>();
            for (int row = 0; row < 4; row++)
                Assert.IsTrue(listed.Add(InspectionOrder.ListedCategory(day, row)));
            Assert.IsTrue(listed.Contains(InspectionCategory.Ammunition));
            Assert.IsTrue(listed.Contains(InspectionCategory.Blades));
            for (int i = 0; i < System.Enum.GetValues(typeof(PersonalEffect)).Length; ++i)
                Assert.AreEqual(listed.Contains(InspectionOrder.Category((PersonalEffect)i)), InspectionOrder.Prohibited(day, i));
        }
    }

    [Test]
    public void TheftRequiresLiveUnguidedHandoverAndResolvesOnlyOnce()
    {
        var tray = new Belongings { Sequence = 2, First = 7, Second = 3, Third = 1 };
        Assert.IsFalse(tray.TrySteal(2, 0));
        tray.AtWindow = true;
        tray.Guided = true;
        Assert.IsFalse(tray.TrySteal(2, 0));
        tray.Guided = false;
        Assert.IsFalse(tray.TrySteal(1, 0));
        Assert.IsFalse(tray.TrySteal(2, -1));
        Assert.IsTrue(tray.TrySteal(2, 0));
        Assert.IsFalse(tray.TrySteal(2, 0));
        Assert.IsFalse(tray.Decide(2, 0, true, true));
        Assert.IsTrue(tray.Decide(2, 2, true, true));
        Assert.IsFalse(tray.TrySteal(2, 2));
        Assert.IsTrue(tray.Pending);
        Assert.IsTrue(tray.TrySteal(2, 1));
        Assert.IsFalse(tray.Pending);
        Assert.Zero(tray.Errors);
    }

    [Test]
    public void InspectionPickupsHaveIconsAndFirstAndThirdPersonHandSlots()
    {
        const string root = "Assets/_GoodCopBadCop/";
        var player = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>(
            root + "_Prefabs/Game Systems/Player.prefab");
        var containers = player.GetComponentsInChildren<ObjectContainer>(true);
        var prefabs = UnityEditor.AssetDatabase.LoadAssetAtPath<Unity.Netcode.NetworkPrefabsList>(
            "Assets/DefaultNetworkPrefabs.asset").PrefabList.Select(entry => entry.Prefab).ToArray();
        foreach (string name in new[] { "Battery", "Camera", "Cigarette Pack", "Khinkali",
                     "Flashlight", "RedPencil", "PillBottle", "Pistol Ammo", "Vodka Bottle",
                     "Wallet", "Wristwatch", "Family Photograph", "House Keys", "Pocket Knife" })
        {
            var data = UnityEditor.AssetDatabase.LoadAssetAtPath<PickableItemData>(
                root + "_Data/Pickups/" + name + ".asset");
            Assert.IsNotNull(data, name);
            Assert.AreSame(data, data.PickUpPrefab.GetComponent<PickableObject>().ItemData, name);
            CollectionAssert.Contains(prefabs, data.PickUpPrefab.gameObject, name);
            Assert.IsNotNull(data.Icon, name);
            Assert.IsNotEmpty(data.pickupAnimBool, name);
            foreach (var view in new[] { ObjectContainer.ParentContainerType.ARMS, ObjectContainer.ParentContainerType.BODY })
            {
                Assert.IsTrue(System.Array.Exists(containers, c => c.parentContainerType == view &&
                    System.Array.Exists(c.ItemsHeld, item => item && item.ItemData == data.Grip)), $"{name} ({view})");
            }
        }
    }

    [Test]
    public void EvidenceLidClearsTheMouthAndSettlesOnTheRim()
    {
        Assert.AreEqual(0f, MailSortBin.LidAngle(0f, 0f));
        float last = 0f;
        for (int i = 1; i <= 20; i++)
        {
            float angle = MailSortBin.LidAngle(i / 20f, 0f);
            Assert.Less(angle, last);
            last = angle;
        }
        Assert.That(last, Is.InRange(-110f, -90f));
        Assert.AreEqual(0f, MailSortBin.LidAngle(0f, 1f), .001f);
        Assert.That(MailSortBin.LidAngle(0f, .5f), Is.InRange(-5f, -1f));
    }
}
