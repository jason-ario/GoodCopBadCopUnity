using System;
using System.Collections.Generic;
using GoodCopBadCop.EditorTools;
using NUnit.Framework;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEngine;

public class SuspectSetupTests
{
    [TestCase("Tengiz Kakulia")]
    [TestCase("Female Cultist")]
    [TestCase("Male Cultist")]
    [TestCase("Shorena Variant")]
    public void DayFiveCharacterUsesMatchingCivilianAndMutantAnimators(string variant)
    {
        var root = AssetDatabase.LoadAssetAtPath<GameObject>(
            $"Assets/_GoodCopBadCop/_Prefabs/Characters/NPCs/Suspect_{variant}.prefab");
        var civilian = root.transform.Find("Base Version").GetComponentInChildren<Animator>(true);
        var mutant = root.transform.Find("Mutated Version").GetComponentInChildren<Animator>(true);
        Assert.IsTrue(civilian.isHuman && mutant.isHuman);
        Assert.AreEqual(civilian, root.GetComponent<SuspectCharacter>().animator);
        Assert.AreEqual(civilian, root.GetComponent<NetworkAnimator>().Animator);
        Assert.AreEqual(mutant, mutant.GetComponent<NetworkAnimator>().Animator);
    }

    [Test]
    public void CreateAndRepairRoundTripInIsolatedRoster()
    {
        const string normal = "Assets/_GoodCopBadCop/_Models/the miner/miner base.fbx";
        const string mutant = "Assets/_GoodCopBadCop/_Models/Diko the Miner Mutated form/MinerDikoMutatedBase.fbx";
        var guid = AssetDatabase.CreateFolder("Assets", "SuspectSetupTest_" + Guid.NewGuid().ToString("N"));
        Assert.That(guid, Is.Not.Empty);
        var folder = AssetDatabase.GUIDToAssetPath(guid);
        Assert.That(folder, Does.StartWith("Assets/SuspectSetupTest_"));
        try
        {
            var roster = ScriptableObject.CreateInstance<SuspectSet>();
            roster.suspects = new List<SuspectData>();
            AssetDatabase.CreateAsset(roster, folder + "/Roster.asset");
            void Run(string mode) => SuspectSetup.Execute(folder + "/", folder + "/", roster,
                "Fixture", normal, mutant, mode: mode);
            Run("preview");
            Assert.That(roster.suspects, Is.Empty);
            Run("create");
            Assert.Throws<InvalidOperationException>(() => Run("create"));
            Run("repair");
            Assert.That(roster.suspects.Count, Is.EqualTo(1));
            var data = roster.suspects[0];
            Assert.That(data.questionResponses.Length, Is.EqualTo(2));
            var root = data.CharacterPrefab;
            Assert.AreEqual(data, root.Data);
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(root.gameObject));
            Assert.IsTrue(root.transform.Find("Base Version/Creature2") == null);
            var model = root.transform.Find("Base Version/Fixture");
            var other = root.transform.Find("Mutated Version/Fixture Mutant");
            Assert.IsFalse(other.parent.gameObject.activeSelf);
            Assert.AreEqual(model.GetComponent<Animator>(), root.GetComponent<NetworkAnimator>().Animator);
            Assert.AreEqual(other.GetComponent<Animator>(), other.GetComponent<NetworkAnimator>().Animator);
            foreach (var rig in new[] { model, other })
            {
                Assert.IsFalse(rig.GetComponent<Animator>().applyRootMotion);
                var legs = new SerializedObject(rig.parent.GetComponent("LegsAnimator"));
                var it = legs.GetIterator();
                int mapped = 0;
                while (it.Next(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference ||
                        !(it.objectReferenceValue is Transform bone)) continue;
                    if (bone.IsChildOf(rig)) mapped++;
                    Assert.IsFalse(bone.IsChildOf(rig == model ? other : model), it.propertyPath);
                }
                Assert.Greater(mapped, 0);
            }
        }
        finally
        {
            if (AssetDatabase.AssetPathToGUID(folder) == guid) AssetDatabase.DeleteAsset(folder);
        }
    }
}
