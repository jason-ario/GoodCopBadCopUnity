using GoodCopBadCop.Broadcast;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace GoodCopBadCop.Tests.Editor
{
    public class RadioStationTests
    {
        [Test]
        public void ExistingSlotsReceiveNormalNews()
        {
            var state = RadioState.Load(JsonUtility.FromJson<SaveSlot>("{}"));
            Assert.IsTrue(state.Audible);
            Assert.IsFalse(state.Repeating);
        }

        [Test]
        public void StationRequiresItsOwnKeyAndRemembersTheUnlock()
        {
            var slot = new SaveSlot { UnlockedLockIds = new[] { "OtherGate" } };
            Assert.IsFalse(RadioState.Load(slot).GateUnlocked);
            slot.UnlockedLockIds = new[] { RadioStudio.GateLockId };
            Assert.IsTrue(RadioState.Load(JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(slot))).GateUnlocked);
            Assert.IsTrue(RadioState.Load(new SaveSlot { RadioStationInvestigated = true }).GateUnlocked);
        }

        [Test]
        public void StationGateHasMatchingPickupAndPhysicalBarrier()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            Assert.IsNotNull(studio.GateKey.PickUpPrefab.GetComponent<KeyController>());
            var gate = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_GoodCopBadCop/_Prefabs/Environment/Decor/Gate.prefab").GetComponent<GateController>();
            Assert.AreSame(gate, studio.GatePrefab);
            Assert.AreSame(UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_GoodCopBadCop/_Prefabs/Lock.prefab").GetComponent<LockController>(), studio.PadlockPrefab);
            Assert.IsNotNull(studio.GateMount);
            Assert.IsNotNull(studio.PadlockMount);
            Assert.IsNull(studio.GetComponentInChildren<GateController>(true));
            Assert.IsTrue(gate.GetComponentsInChildren<Collider>().Any(c => c.enabled && !c.isTrigger));
            Assert.AreEqual(studio.YardOriginals.Length, studio.YardSketch.Length);
        }

        [Test]
        public void StationEntranceLeavesRoomBeyondTheGate()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var entrance = studio.transform.Find("Entry beam");
            Assert.Greater(studio.transform.InverseTransformPoint(studio.GateMount.position).z -
                entrance.localPosition.z, 7f);
        }

        [Test]
        public void StationSurfacesUseSketchAndPointFiltering()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            var surfaces = studio.GetComponentsInChildren<MeshRenderer>(true)
                .SelectMany(renderer => renderer.sharedMaterials).Concat(studio.YardSketch).Distinct();
            foreach (var material in surfaces)
            {
                Assert.IsNotNull(material);
                if (material.shader.name.Contains("TextMeshPro")) continue;
                // Glass and self-lit bulbs use dedicated transparent and emissive shaders.
                if (material.name != "Glass 1" && material.name != "Filament" && material.name != "Signal")
                    Assert.AreEqual("Toony Colors Pro 2/User/Sketch Shader", material.shader.name, material.name);
                foreach (string property in material.GetTexturePropertyNames())
                {
                    var texture = material.GetTexture(property);
                    if (texture != null)
                        Assert.AreEqual(FilterMode.Point, texture.filterMode, material.name + " " + property);
                }
            }
        }

        [TestCase(RadioPhase.CollectKey)]
        [TestCase(RadioPhase.UnlockGate)]
        [TestCase(RadioPhase.Signal)]
        [TestCase(RadioPhase.Search)]
        [TestCase(RadioPhase.Visited)]
        public void SparedBroadcasterRepeatsUntilTransmitterIsCut(RadioPhase phase)
        {
            var state = new RadioState { Phase = phase };
            Assert.IsTrue(state.Repeating);
            state.Disabled = true;
            Assert.IsFalse(state.Repeating);
            state.Disabled = false;
            Assert.IsTrue(state.Repeating);
            state.Attacked = true;
            Assert.IsFalse(state.Repeating);
        }

        [TestCase(false, false, false)]
        [TestCase(false, false, true)]
        [TestCase(true, false, false)]
        [TestCase(true, true, false)]
        public void DayAfterKeepsIndependentChoices(bool hit, bool dead, bool disabled)
        {
            var slot = new SaveSlot();
            var state = new RadioState
            {
                Phase = RadioPhase.Visited, Attacked = hit, Dead = dead, Disabled = disabled
            };
            state.Save(slot);
            var restored = RadioState.Load(JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(slot)));
            Assert.IsTrue(restored.Investigated);
            Assert.AreEqual(hit, restored.Attacked);
            Assert.AreEqual(dead, restored.Dead);
            Assert.AreEqual(disabled, restored.Disabled);
            Assert.IsFalse(restored.Repeating);
            Assert.AreEqual(!dead && !disabled, restored.Audible);
        }

        [Test]
        public void AttackAloneCannotCompleteVisit()
        {
            var slot = new SaveSlot();
            new RadioState { Phase = RadioPhase.Search, Attacked = true, Dead = true }.Save(slot);
            Assert.IsFalse(slot.RadioStationInvestigated);
        }

        [Test]
        public void StudioRequiresEnteringRecordingRoom()
        {
            var studio = Resources.Load<RadioStudio>("DistrictRadio");
            Assert.IsNotNull(studio);
            Assert.IsNotNull(studio.OperatorPrefab.GetComponent<Unity.Netcode.NetworkObject>());
            Assert.IsNotNull(studio.Switch.GetComponent<RadioTransmitter>());
            Assert.IsNotNull(studio.LiveSign);
            Assert.IsTrue(studio.InsideBooth(studio.Seat.position));
            Assert.IsTrue(studio.InsideBooth(studio.Switch.position));
            var lintel = studio.transform.Cast<Transform>().Single(t => t.name == "Lintel" && t.localPosition.x > 3f && t.localPosition.z < 2f);
            var doorway = lintel.localPosition;
            doorway.y = 0;
            Assert.IsTrue(studio.InsideBooth(studio.transform.TransformPoint(doorway - Vector3.forward * .2f)));
            Assert.IsFalse(studio.InsideBooth(studio.transform.TransformPoint(doorway + Vector3.forward * .2f)));
            Assert.IsFalse(studio.InsideBooth(studio.transform.TransformPoint(0, 0, 1.5f)));
            Assert.IsFalse(studio.InsideBooth(studio.transform.TransformPoint(0, 3.6f, -2)));
        }
    }
}
