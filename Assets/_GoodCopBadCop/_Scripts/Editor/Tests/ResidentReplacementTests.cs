using NUnit.Framework;
using UnityEngine;

namespace GoodCopBadCop.Tests
{
    public class ResidentReplacementTests
    {
        [Test]
        public void Replacement_GrowsInfectionAndRespondsToQuarantine()
        {
            var owner = new GameObject("Overnight test");
            var data = ScriptableObject.CreateInstance<SuspectData>();
            var set = ScriptableObject.CreateInstance<SuspectSet>();
            var random = Random.state;
            try
            {
                var run = owner.AddComponent<SuspectRunRecords>();
                data.dailyInfectionProgression = new Vector2Int(12, 12);
                data.startingInfectionScore = 25;
                set.suspects = new System.Collections.Generic.List<SuspectData> { data };
                run.allSuspects = set;
                run.ReloadFromSave();
                var r = run.GetRecord(data);
                r.RecordDeath(3);
                run.AdvanceOvernight(3, 4, 1);
                Assert.IsTrue(r.isReplacement);
                Assert.AreEqual(0, r.infectionScore);
                run.AdvanceOvernight(4, 5, 1);
                Assert.AreEqual(12, r.infectionScore);
                r.RecordQuarantine(5, false);
                run.AdvanceOvernight(5, 6, 1);
                Assert.AreEqual(0, r.infectionScore);
                Assert.IsTrue(r.isReplacement && r.IsOnQuarantineCooldown(6));
                run.AdvanceOvernight(6, 7, 1);
                Assert.AreEqual(12, r.infectionScore);
                Assert.IsFalse(r.IsOnQuarantineCooldown(7));
            }
            finally
            {
                Random.state = random;
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(set);
            }
        }

        [Test]
        public void LegacyReplacement_ReturnsAliveWithoutOldMutation()
        {
            var r = new SuspectRecord(null);
            r.Restore(new SuspectSaveEntry
            {
                IsKilled = true, IsReplacement = true, InfectionScore = 100,
                IsLegacyMutant = true, HasPlayedFullMutantEncounter = true
            });
            Assert.IsTrue(r.isReplacement);
            Assert.IsFalse(r.isKilled || r.HasCompletedFullMutantEncounter);
            Assert.AreEqual(1, r.replacementGeneration);
            Assert.AreEqual(0, r.infectionScore);
        }

        [Test]
        public void SavedReplacement_RetainsMutationAndQuarantine()
        {
            var saved = new SuspectSaveEntry
            {
                IsReplacement = true, ReplacementGeneration = 2,
                QuarantinedOnDay = 6, InfectionScore = 48
            };
            var r = new SuspectRecord(null);
            r.Restore(JsonUtility.FromJson<SuspectSaveEntry>(JsonUtility.ToJson(saved)));
            Assert.IsTrue(r.IsOnQuarantineCooldown(7));
            Assert.AreEqual(48, r.infectionScore);
            Assert.AreEqual(2, r.replacementGeneration);
        }

        [Test]
        public void Death_ReturnsCleanNextMorningAndRetainsHistory()
        {
            var r = new SuspectRecord(null)
            {
                infectionScore = 100, daysShown = 3, populationDeathRecorded = true,
                hasPlayedFullMutantEncounter = true, isLegacyMutant = true
            };
            r.RecordQuarantine(2, true);
            r.RecordDeath(3);
            Assert.IsFalse(r.TryReplace(3, 1));
            Assert.IsTrue(r.TryReplace(4, 1));
            Assert.IsFalse(r.isKilled || r.isLegacyMutant || r.HasCompletedFullMutantEncounter);
            Assert.IsFalse(r.IsOnQuarantineCooldown(4) || r.pendingVaccineReset);
            Assert.IsTrue(r.isReplacement && r.populationDeathRecorded && r.RemembersBrokenBribe);
            Assert.AreEqual(3, r.daysShown);
            Assert.AreEqual(0, r.infectionScore);
            r.infectionScore = 100;
            Assert.IsFalse(r.TryReplace(5, 1));
            Assert.IsTrue(r.IsFullyMutated);
            r.RecordDeath(5);
            Assert.IsFalse(r.isReplacement);
            Assert.IsFalse(r.TryReplace(6, 2));
            Assert.IsTrue(r.TryReplace(7, 2));
            Assert.AreEqual(2, r.replacementGeneration);
            Assert.AreEqual(0, r.infectionScore);
        }
    }
}
