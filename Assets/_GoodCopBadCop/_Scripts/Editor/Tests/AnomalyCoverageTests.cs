using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class AnomalyCoverageTests
{
    private const string Data = "Assets/_GoodCopBadCop/_Data/";

    [Test]
    public void CampaignRosterCanDisplayEveryApplicableUnlock()
    {
        var set = AssetDatabase.LoadAssetAtPath<SuspectSet>(Data + "Suspects/Suspect Database/All Suspects.asset");
        var progression = AssetDatabase.LoadAssetAtPath<AnomalyUnlockProgressionSO>(Data + "AnomalyUnlockProgression.asset");
        var types = progression.AllCategories.SelectMany(c => c.AnomalyTypeNames).Distinct().ToArray();
        Assert.IsNotEmpty(types);
        Assert.IsNotEmpty(set.suspects);
        foreach (var data in set.suspects)
        {
            var npc = data.CharacterPrefab;
            Assert.IsNotNull(npc, data.name);
            var pool = npc.AnomalyController.GetAllAnomaliesDebug().Select(a => a.GetType().Name).ToArray();
            CollectionAssert.AllItemsAreUnique(pool, data.name);
            foreach (string type in types)
            {
                // Pavle has no eyes. Tina wears a fixed mask. A jaw requires a custom mesh.
                bool possible = type switch
                {
                    nameof(BlackEyesAnomaly) => data.name != "Butcher" && data.name != "Tina",
                    nameof(SplitJawAnomaly) => npc.GetComponentInChildren<SplitJawAnomaly>(true) != null,
                    _ => true
                };
                Assert.AreEqual(possible, pool.Contains(type), $"{data.name} / {type}");
            }
        }
    }

    [TestCase("_EyeMaskMap")]
    [TestCase("_VeinMap")]
    [TestCase("_LesionMaskMap")]
    public void KseniasFaceReceivesSkinEffectsInTheSecondMaterialSlot(string property)
    {
        var data = AssetDatabase.LoadAssetAtPath<SuspectData>(Data + "Suspects/Suspect Datas/Ksenia.asset");
        var eyes = data.CharacterPrefab.GetComponentInChildren<BlackEyesAnomaly>(true);
        var skin = (Renderer)new SerializedObject(eyes).FindProperty("headRenderer").objectReferenceValue;
        var slots = skin.sharedMaterials;
        CollectionAssert.Contains(PhysicalAnomaly.MaskedSlots(slots, property), slots[1]);
    }

    [Test]
    public void HumanoidVariantsHaveBoundGrowthsAndTwitchTargets()
    {
        const string folder = "Assets/_GoodCopBadCop/_Prefabs/Characters/NPCs";
        foreach (string id in AssetDatabase.FindAssets("t:Prefab", new[] { folder }))
        {
            var path = AssetDatabase.GUIDToAssetPath(id);
            if (path.Contains("/Root Prefab/")) continue;
            var npc = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<SuspectCharacter>();
            if (!npc || !npc.animator || !npc.animator.isHuman || !npc.AnomalyController) continue;
            var pool = npc.AnomalyController.GetAllAnomaliesDebug();
            Assert.IsTrue(pool.OfType<RandomTentacleAnomaly>().Any(), path);
            Assert.IsTrue(pool.OfType<RandomTumorAnomaly>().Any(), path);
            var twitch = new SerializedObject(pool.OfType<TwitchingAnomaly>().Single());
            Assert.AreEqual(npc, twitch.FindProperty("suspectCharacter").objectReferenceValue, path);
        }
    }
}
