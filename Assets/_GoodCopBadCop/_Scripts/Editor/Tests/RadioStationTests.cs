using GoodCopBadCop.Broadcast;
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
            Assert.IsFalse(studio.InsideBooth(studio.transform.TransformPoint(0, 0, 1.5f)));
            Assert.IsFalse(studio.InsideBooth(studio.transform.TransformPoint(0, 3.6f, -2)));
        }
    }
}
