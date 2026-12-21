using GoodCopBadCop.EnvironmentSystem;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace GoodCopBadCop.Tests.Editor
{
    public class ChurchDayViewTests
    {
        [Test]
        public void OnlyExplicitCampaignDaysHaveServices()
        {
            var root = new GameObject("Church");
            root.SetActive(false);
            try
            {
                var view = root.AddComponent<ChurchDayView>();
                Assert.IsFalse(view.HasService(3));
                var data = new SerializedObject(view);
                var days = data.FindProperty("ceremonyDays");
                days.arraySize = 2;
                days.GetArrayElementAtIndex(0).intValue = 3;
                days.GetArrayElementAtIndex(1).intValue = 6;
                data.ApplyModifiedPropertiesWithoutUndo();
                Assert.IsTrue(view.HasService(3));
                Assert.IsTrue(view.HasService(6));
                Assert.IsFalse(view.HasService(4));
                Assert.IsFalse(view.HasService(0));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void CeremonyGarmentsCoverTheCivilianRosterWithoutChangingEverydayPrefabs()
        {
            var wardrobe = Resources.Load<CeremonyWardrobe>("CeremonyWardrobe");
            Assert.IsNotNull(wardrobe);
            Assert.IsNotNull(wardrobe.kerchief);
            var fitted = new System.Collections.Generic.HashSet<SuspectData>();
            foreach (var fit in wardrobe.fittings)
            {
                Assert.IsNotNull(fit.character);
                Assert.IsTrue(fitted.Add(fit.character), fit.character.name);
                Assert.AreEqual("Female", fit.character.Sex);
                Assert.IsNotNull(fit.scarf);
                var prefab = fit.character.CharacterPrefab;
                Assert.AreEqual(fit.character, prefab.Data);
                Assert.IsTrue(prefab.animator.isHuman);
                Assert.IsNull(prefab.GetComponentInChildren<CeremonySkirt>(true));
                Assert.IsNull(prefab.animator.GetBoneTransform(HumanBodyBones.Head).Find("Ceremony kerchief"));
                if (fit.skirt)
                    Assert.Greater(fit.skirtWidths.z, fit.skirtWidths.x);
            }

            var folders = new[] { "Assets/_GoodCopBadCop/_Data/Suspects/Suspect Datas" };
            foreach (var guid in AssetDatabase.FindAssets("t:SuspectData", folders))
            {
                var person = AssetDatabase.LoadAssetAtPath<SuspectData>(AssetDatabase.GUIDToAssetPath(guid));
                // Jana already wears a veil and gown. The cultist wears a hooded robe.
                if (person.Sex == "Female" && person.name != "Jana" && person.name != "Female Cultist")
                    Assert.IsTrue(fitted.Contains(person), person.name);
            }
        }

        [Test]
        public void EveryServicePlaceHasANetworkSuspectAndAnimation()
        {
            var service = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_GoodCopBadCop/_Prefabs/Environment/Churchyard/Service/Parish service.prefab");
            Assert.IsFalse(service.activeSelf);
            var places = service.GetComponentsInChildren<ChurchServicePlace>(true);
            Assert.IsNotEmpty(places);
            foreach (var place in places)
            {
                Assert.IsNotNull(place.Prefab.GetComponent<Unity.Netcode.NetworkObject>(), place.name);
                Assert.IsNotNull(place.Behaviour.SelectBaseClip(), place.name);
                Assert.IsNull(place.GetComponentInChildren<Animator>(true), place.name);
            }
        }
    }
}
