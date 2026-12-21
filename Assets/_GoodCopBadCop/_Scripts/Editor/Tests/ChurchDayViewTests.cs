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
