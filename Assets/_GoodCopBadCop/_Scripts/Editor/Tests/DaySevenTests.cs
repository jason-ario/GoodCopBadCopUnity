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
    public void VladReturnsWithHisOwnBelongingsAndOnlyTheKnifeIsBanned()
    {
        var vlad = UnityEditor.AssetDatabase.LoadAssetAtPath<SuspectData>(
            "Assets/_GoodCopBadCop/_Data/Suspects/Suspect Datas/Vlad.asset");
        Assert.IsTrue(vlad.GivesPaperwork && vlad.replacementIntroDialogue.isForced);
        var state = UnityEngine.Random.state;
        try
        {
            var tray = Belongings.VladLesson(1);
            Assert.IsTrue(tray.Guided);
            var items = Enumerable.Range(0, tray.Count).Select(i => (PersonalEffect)tray.Item(i)).ToArray();
            CollectionAssert.AreEquivalent(
                new[] { PersonalEffect.HouseKeys, PersonalEffect.FamilyPhoto, PersonalEffect.PocketKnife }, items);
            CollectionAssert.AreEqual(new[] { PersonalEffect.PocketKnife },
                items.Where(item => InspectionOrder.Prohibited(7, (int)item)).ToArray());
        }
        finally { UnityEngine.Random.state = state; }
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
    public void InspectionDrawsUniqueItemsAndReservesFingerForAdvancedInfection()
    {
        var state = UnityEngine.Random.state;
        try
        {
            UnityEngine.Random.InitState(685);
            int finger = (int)PersonalEffect.HumanFinger;
            int count = System.Enum.GetValues(typeof(PersonalEffect)).Length;
            Assert.IsFalse(Belongings.DropsFinger(59, 0f));
            Assert.IsTrue(Belongings.DropsFinger(60, .19f));
            Assert.IsFalse(Belongings.DropsFinger(79, .2f));
            Assert.IsFalse(Belongings.DropsFinger(80, 0f));
            foreach (int score in new[] { 0, 59, 60, 79, 80 })
            {
                var sizes = new System.Collections.Generic.HashSet<int>();
                int fingers = 0;
                for (int n = 1; n <= 200; n++)
                {
                    var tray = Belongings.Draw(n, false, count, x => InspectionOrder.Prohibited(7, x), score);
                    var items = Enumerable.Range(0, tray.Count).Select(tray.Item).ToArray();
                    Assert.IsTrue(items.All(x => x >= 0 && x < count));
                    CollectionAssert.AllItemsAreUnique(items);
                    sizes.Add(tray.Count);
                    if (items.Contains(finger)) fingers++;
                }
                CollectionAssert.AreEquivalent(new[] { 1, 2, 3, 4, 5 }, sizes);
                if (score is 60 or 79) Assert.That(fingers, Is.InRange(1, 199));
                else Assert.Zero(fingers);
            }
            var lesson = Belongings.Draw(1, true, count, x => InspectionOrder.Prohibited(7, x), 75);
            Assert.AreEqual(3, lesson.Count);
            CollectionAssert.DoesNotContain(new[] { lesson.First, lesson.Second, lesson.Third }, finger);
        }
        finally { UnityEngine.Random.state = state; }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void EveryTraySizeSurvivesSaveAndResolvesOnlyPresentSlots(int size)
    {
        var tray = new Belongings { Sequence = 5, ItemCount = size, Fourth = 12, Fifth = 14, AtWindow = true };
        Assert.IsFalse(tray.TrySteal(5, size));
        for (int i = 0; i < size - 1; i++) Assert.IsTrue(tray.Decide(5, i, false, false));
        Assert.IsTrue(tray.Pending);
        var saved = UnityEngine.JsonUtility.FromJson<Belongings>(UnityEngine.JsonUtility.ToJson(tray));
        Assert.AreEqual(size, saved.Count);
        Assert.AreEqual(tray.Item(size - 1), saved.Item(size - 1));
        Assert.IsTrue(saved.TrySteal(5, size - 1));
        Assert.IsFalse(saved.Pending);
        Assert.IsFalse(saved.Decide(5, size - 1, true, true));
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
        Assert.IsTrue(InspectionOrder.Prohibited(7, (int)PersonalEffect.HumanFinger));
        Assert.IsTrue(InspectionOrder.Prohibited(8, (int)PersonalEffect.HumanFinger));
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
                     "Wallet", "Wristwatch", "Family Photograph", "House Keys", "Pocket Knife", "Human Finger" })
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
    public void InspectingSmallEffectsDoesNotUseOrStealThem()
    {
        foreach (string name in new[] { "Battery", "Camera", "Cigarette Pack", "Khinkali",
                     "RedPencil", "PillBottle", "Pistol Ammo", "Wallet", "Wristwatch",
                     "Family Photograph", "House Keys", "Pocket Knife", "Human Finger" })
        {
            var data = UnityEditor.AssetDatabase.LoadAssetAtPath<PickableItemData>(
                "Assets/_GoodCopBadCop/_Data/Pickups/" + name + ".asset");
            Assert.IsTrue(data.inspectInHand, name);
            var instance = UnityEngine.Object.Instantiate(data.PickUpPrefab);
            try
            {
                data.ConfigurePickup(instance);
                Assert.AreEqual(data.PickUpPrefab.transform.localScale * data.pickupScale, instance.transform.localScale);
                var view = instance.GetComponent<HeldItemZoomable>();
                Assert.IsNotNull(view, name);
                Assert.IsFalse(view.InspectWhileZoomed, name);
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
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
