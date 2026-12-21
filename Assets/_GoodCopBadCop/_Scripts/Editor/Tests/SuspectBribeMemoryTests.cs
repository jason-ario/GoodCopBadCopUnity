using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace GoodCopBadCop.Editor.Tests
{
    public sealed class SuspectBribeMemoryTests
    {
        [Test]
        public void NewProfile_BribesAreOptIn()
        {
            var profile = ScriptableObject.CreateInstance<SuspectData>();
            try { Assert.IsFalse(profile.CanOfferBribe); }
            finally { Object.DestroyImmediate(profile); }
        }

        [TestCase("Ksenia", false)]
        [TestCase("Luka", false)]
        [TestCase("Mariam", false)]
        [TestCase("Gvantsa", false)]
        [TestCase("Tina", true)]
        public void BoothProfile_HasExpectedBribeEligibility(string name, bool enabled)
        {
            var data = AssetDatabase.LoadAssetAtPath<SuspectData>(
                $"Assets/_GoodCopBadCop/_Data/Suspects/Suspect Datas/{name}.asset");
            Assert.IsNotNull(data);
            Assert.AreEqual(enabled, data.CanOfferBribe);
        }

        [Test]
        public void UncollectedOffer_DoesNotCreateMemory()
        {
            var record = new SuspectRecord(null);
            record.RecordQuarantine(3, false);
            Assert.IsFalse(record.RemembersBrokenBribe);
            Assert.IsFalse(record.TryRecallBrokenBribe());
            Assert.IsTrue(record.IsOnQuarantineCooldown(4));
        }

        [Test]
        public void CollectedBribe_RemainsPersonalAfterCooldownAndOnlyReplacesOneGreeting()
        {
            var record = new SuspectRecord(null);
            var other = new SuspectRecord(null);
            record.RecordQuarantine(3, true);
            Assert.IsFalse(record.IsOnQuarantineCooldown(5));
            Assert.IsTrue(record.RemembersBrokenBribe);
            Assert.IsFalse(other.RemembersBrokenBribe);
            Assert.IsFalse(other.TryRecallBrokenBribe());
            Assert.IsTrue(record.TryRecallBrokenBribe());
            record.RecordQuarantine(5, false);
            Assert.IsFalse(record.TryRecallBrokenBribe());
            Assert.IsFalse(record.IsOnQuarantineCooldown(7));
            Assert.IsTrue(record.RemembersBrokenBribe);
        }

        [Test]
        public void SaveEntry_PreservesPendingAndRecalledStatesAndDefaultsOldSavesToNone()
        {
            var entry = JsonUtility.FromJson<SuspectSaveEntry>("{}");
            Assert.AreEqual(SuspectRecord.BribeMemory.None, entry.QuarantinedAfterBribe);
            foreach (var state in new[] { SuspectRecord.BribeMemory.PendingGreeting, SuspectRecord.BribeMemory.Recalled })
            {
                entry.QuarantinedAfterBribe = state;
                var restored = JsonUtility.FromJson<SuspectSaveEntry>(JsonUtility.ToJson(entry));
                Assert.AreEqual(state, restored.QuarantinedAfterBribe);
            }
        }
    }
}
