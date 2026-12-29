using GoodCopBadCop.Bakery;
using GoodCopBadCop.EnvironmentSystem;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class BakeryInvestigationTests
{
    [Test]
    public void OnlyOriginalFamilyMembersServeAfterDeathsAndReplacements()
    {
        var mzia = new SuspectRecord(null);
        var tengiz = new SuspectRecord(null);
        Assert.AreEqual(BakeryKeeper.Mzia, BakeryCase.Keeper(mzia, tengiz));
        mzia.RecordDeath(5);
        Assert.AreEqual(BakeryKeeper.Tengiz, BakeryCase.Keeper(mzia, tengiz));
        mzia.TryReplace(6, 1);
        Assert.AreEqual(BakeryKeeper.Tengiz, BakeryCase.Keeper(mzia, tengiz));
        tengiz.RecordDeath(7);
        Assert.AreEqual(BakeryKeeper.None, BakeryCase.Keeper(mzia, tengiz));
        tengiz.TryReplace(8, 1);
        Assert.AreEqual(BakeryKeeper.None, BakeryCase.Keeper(mzia, tengiz));
    }

    [Test]
    public void OldSlotOnlySellsBread()
    {
        var state = JsonUtility.FromJson<SaveSlot>("{}").Bakery;
        Assert.False(state.MarketOpen);
        Assert.False(state.Closed);
        Assert.False(state.Inspect(BakeryEvidence.Weapons));
        Assert.False(state.Resolve(0));
    }

    [TestCase(0, 1, 0)]
    [TestCase(1, 2, 1)]
    [TestCase(2, 0, 0)]
    [TestCase(0, 2, 1)]
    public void DuskSearchAndOutcomeSurviveReload(int first, int second, int vote)
    {
        BakeryCase Reload(BakeryCase state) =>
            JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(new SaveSlot { Bakery = state })).Bakery;

        var state = new BakeryCase { Stage = BakeryStage.Interview };
        Assert.False(state.Inspect((BakeryEvidence)first));
        Assert.True(state.Question());
        Assert.False(state.Inspect((BakeryEvidence)255));
        Assert.True(state.Inspect((BakeryEvidence)first));
        state = Reload(state);
        Assert.False(state.Inspect((BakeryEvidence)first));
        Assert.False(state.Question());
        Assert.True(state.Inspect((BakeryEvidence)second));
        Assert.False(state.Resolve(vote));
        Assert.True(state.Question());
        Assert.False(state.Resolve(-1));
        Assert.False(state.Resolve(2));
        Assert.True(state.Resolve(vote));
        Assert.AreEqual(vote == 1, state.MarketOpen);
        state = Reload(state);
        Assert.False(state.Resolve(1 - vote));
        Assert.False(state.Question());
        Assert.AreEqual(vote == 0, state.Closed);
        Assert.AreEqual(vote == 1, state.MarketOpen);
    }

    [Test]
    public void IrradiatedWaterRespectsDryMinePassages()
    {
        var root = new GameObject("Test water");
        try
        {
            var volume = root.AddComponent<WaterVolume>();
            var water = new GameObject("Water");
            water.transform.SetParent(root.transform, false);
            water.transform.localScale = Vector3.one * 20;
            water.AddComponent<WaterVolumeBox>();
            var tunnel = new GameObject("Dry tunnel");
            tunnel.transform.SetParent(root.transform, false);
            tunnel.transform.localScale = new Vector3(2, 4, 15);
            var dry = new SerializedObject(tunnel.AddComponent<WaterVolumeBox>());
            dry.FindProperty("mode").enumValueIndex = (int)WaterVolumeBox.BoxMode.Void;
            dry.ApplyModifiedPropertiesWithoutUndo();

            root.AddComponent<BoxCollider>().enabled = false;
            var zone = root.AddComponent<RadiationHotspot>();
            var setup = new SerializedObject(zone);
            setup.FindProperty("shape").objectReferenceValue = volume;
            setup.ApplyModifiedPropertiesWithoutUndo();
            Assert.False(zone.Contains(new Vector3(0, 0, 6)));
            Assert.True(zone.Contains(new Vector3(3, 0, 6)));
            Assert.False(zone.Contains(new Vector3(3, 12, 6)));
        }
        finally { Object.DestroyImmediate(root); }
    }

    [Test]
    public void OnlyPositionsInsideTheRotatedHotspotAreExposed()
    {
        var go = new GameObject("Test hotspot");
        try
        {
            go.transform.SetPositionAndRotation(new Vector3(15, 8, 19), Quaternion.Euler(0, 45, 0));
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(2, 3, 8);
            var zone = go.AddComponent<RadiationHotspot>();
            Physics.SyncTransforms();
            Assert.True(zone.Contains(go.transform.TransformPoint(Vector3.forward * 3)));
            Assert.False(zone.Contains(go.transform.TransformPoint(Vector3.right * 2)));
            Assert.False(zone.Contains(go.transform.TransformPoint(Vector3.up * 2)));
            box.enabled = false;
            Assert.False(zone.Contains(go.transform.position));
        }
        finally { Object.DestroyImmediate(go); }
    }
}
