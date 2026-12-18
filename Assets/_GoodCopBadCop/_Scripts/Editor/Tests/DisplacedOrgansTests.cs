using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class DisplacedOrgansTests
{
    private const string Root = "Assets/_GoodCopBadCop/";

    [Test]
    public void EveryLayoutChangesOnlyOrgansAndResetsOnTheSameRig()
    {
        var anatomy = AssetDatabase.LoadAssetAtPath<XRayAnatomy>(Root + "_Data/XRay Anatomy.asset");
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "_Prefabs/Characters/NPCs/Suspect_Chichiko.prefab");
        var resident = Object.Instantiate(prefab);
        try
        {
            var suspect = resident.GetComponentInChildren<SuspectCharacter>();
            var anomaly = resident.GetComponentInChildren<DisplacedOrgansAnomaly>();
            var bones = new List<XRayCamera.Target>();
            var organs = new List<XRayCamera.Target>();
            Matrix4x4[] Scan()
            {
                bones.Clear();
                organs.Clear();
                anatomy.Collect(suspect, bones, organs);
                return organs.Select(o => o.Joint.localToWorldMatrix * o.Local).ToArray();
            }

            var normal = Scan();
            Assert.That(normal, Is.Not.Empty);
            var skeleton = bones.ToArray();
            var layouts = new List<Matrix4x4[]> { normal };
            for (int seed = 1; seed <= (int)DisplacedOrgansAnomaly.Layout.Sunken; seed++)
            {
                anomaly.ActivateWithSeed(seed);
                var result = Scan();
                CollectionAssert.AreEqual(skeleton, bones);
                Assert.AreEqual(normal.Length, result.Length);
                if (seed == (int)DisplacedOrgansAnomaly.Layout.Sunken)
                {
                    var moved = organs.Where((_, i) => !normal[i].Equals(result[i]));
                    CollectionAssert.AreEqual(new[] { "r_lung" }, moved.Select(o => o.Mesh.name));
                }
                Assert.IsFalse(layouts.Any(previous => previous.SequenceEqual(result)), $"Duplicate layout {seed}");
                layouts.Add(result);
                anomaly.DeactivateAnomaly();
                CollectionAssert.AreEqual(normal, Scan());
                anomaly.ActivateWithSeed(seed);
                CollectionAssert.AreEqual(result, Scan());
                anomaly.InitializeDisabled();
                CollectionAssert.AreEqual(normal, Scan());
            }
        }
        finally
        {
            Object.DestroyImmediate(resident);
        }
    }

    [Test]
    public void DaySixChecklistAndGuidebookUseTheRegisteredAnomaly()
    {
        const string type = nameof(DisplacedOrgansAnomaly);
        var progression = AssetDatabase.LoadAssetAtPath<AnomalyUnlockProgressionSO>(Root + "_Data/AnomalyUnlockProgression.asset");
        var category = progression.AllCategories.Single(c => c.AnomalyTypeNames.Contains(type));
        Assert.AreEqual(6, category.UnlockDay);
        Assert.AreEqual("Internal", category.CategoryName);
        var book = AssetDatabase.LoadAssetAtPath<GuidebookDatabase>(Root + "_Data/GuidebookDatabase.asset");
        var first = book.Entries.First(e => GuidebookDatabase.GetCategory(e) == AnomalyCategory.Internal);
        Assert.AreEqual(type, first.AnomalyTypeName);
        Assert.IsNotNull(first.Illustration);
        Assert.IsNotNull(book.InternalReference.Image);
        Assert.AreNotEqual(book.InternalReference.Image, first.Illustration);
    }
}
