using GoodCopBadCop.CockroachSwarm;
using GoodCopBadCop.Ambient;
using NUnit.Framework;
using UnityEngine;

public class FarmerEvacuationTests
{
    [Test]
    public void OlderSavesOfferOrderOnlyAtDusk()
    {
        var choice = JsonUtility.FromJson<SaveSlot>("{}").FarmerDecision;
        Assert.AreEqual(FarmStatus.Chores, FarmerEvacuation.StatusFor(7, choice, true));
        Assert.AreEqual(FarmStatus.Chores, FarmerEvacuation.StatusFor(8, choice, false));
        Assert.AreEqual(FarmStatus.AwaitingOrder, FarmerEvacuation.StatusFor(8, choice, true));
    }

    [TestCase(FarmerDecision.Evacuate, FarmStatus.WaitingForTruck, FarmStatus.Vacant, FarmStatus.Vacant)]
    [TestCase(FarmerDecision.Stay, FarmStatus.Staying, FarmStatus.Chores, FarmStatus.Mutated)]
    public void DecisionSurvivesReload(FarmerDecision choice, FarmStatus dusk, FarmStatus next, FarmStatus later)
    {
        var slot = new SaveSlot { FarmerDecision = choice };
        var loaded = JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(slot)).FarmerDecision;
        Assert.AreEqual(dusk, FarmerEvacuation.StatusFor(8, loaded, true));
        Assert.AreEqual(next, FarmerEvacuation.StatusFor(9, loaded, false));
        Assert.AreEqual(next, FarmerEvacuation.StatusFor(12, loaded, true));
        Assert.AreEqual(later, FarmerEvacuation.StatusFor(13, loaded, false));
        Assert.AreEqual(later, FarmerEvacuation.StatusFor(14, loaded, true));
    }

    [Test]
    public void RequiresInterviewAndThreeDistinctReadings()
    {
        var survey = new FarmSurvey();
        Assert.False(survey.Record(FarmSite.House));
        Assert.False(survey.Turn(FarmTap.Tank));
        survey.Interviewed = true;
        Assert.False(survey.Record(FarmSite.Well));
        Assert.True(survey.Record(FarmSite.Garden));
        Assert.False(survey.Record(FarmSite.Garden));
        Assert.True(survey.Record(FarmSite.Trough));
        Assert.AreEqual(FarmerDecision.Undecided, survey.Decide(1));
        Assert.True(survey.Record(FarmSite.House));
        Assert.AreEqual(12, survey.BugsLeft);
        Assert.AreEqual(FarmerDecision.Undecided, survey.Decide(0));
        survey.Roaches = 0;
        Assert.AreEqual(FarmerDecision.Stay, survey.Decide(1));
    }

    [Test]
    public void CleanWaterMustDisplaceDirtyWaterAndReachTheGarden()
    {
        var s = new FarmSurvey { Interviewed = true, Samples = 7 };
        Assert.Less(s.Reading(FarmSite.House), 60);
        Assert.That(s.Reading(FarmSite.Trough), Is.InRange(60f, 99f));
        Assert.Greater(s.Reading(FarmSite.Garden), 100);
        s.Turn(FarmTap.Tank);
        s.Turn(FarmTap.Drain);
        s.Turn(FarmTap.Drain);
        s.Turn(FarmTap.Well);
        Assert.False(s.Restored);
        s.Turn(FarmTap.Drain);
        Assert.False(s.Restored);
        s = JsonUtility.FromJson<SaveSlot>(JsonUtility.ToJson(new SaveSlot { FarmSurvey = s })).FarmSurvey;
        s.Turn(FarmTap.Drain);
        Assert.True(s.Restored);
        Assert.Less(s.Reading(FarmSite.Garden), 60);
        Assert.AreEqual(FarmerDecision.Evacuate, s.Decide(0));
        Assert.AreEqual(FarmerDecision.Saved, s.Decide(1));
        Assert.AreEqual(FarmStatus.Harvest, FarmerEvacuation.StatusFor(13, s.Decide(1), false));
        s.Turn(FarmTap.Well);
        Assert.False(s.Restored);
        Assert.AreEqual(FarmerDecision.Stay, s.Decide(1));
    }

    [Test]
    public void RepairShiftsTheSameNightlyExposureRolls()
    {
        var state = new FarmSurvey { ExposureSeed = 123 };
        var restored = JsonUtility.FromJson<FarmSurvey>(JsonUtility.ToJson(state));
        var range = new Vector2Int(8,18);
        int prior = 0;
        for (int day = 9; day <= 12; day++)
        {
            int score = state.InfectionOn(day, FarmerDecision.Stay, 0, range);
            Assert.That(score - prior, Is.InRange(8,18));
            Assert.AreEqual(score, restored.InfectionOn(day, FarmerDecision.Stay, 0, range));
            Assert.AreEqual(score, restored.InfectionOn(day + 2, FarmerDecision.Saved, 0, range));
            Assert.Zero(state.InfectionOn(day, FarmerDecision.Evacuate, 0, range));
            prior = score;
        }
        Assert.AreEqual(AnomalyController.FULLY_MUTATED_THRESHOLD, state.InfectionOn(13, FarmerDecision.Stay, 0, range));
    }

    [Test]
    public void RepairDelaysSymptomsAndAllowsOneLastHarvest()
    {
        var survey = new FarmSurvey { ExposureSeed = 51 };
        var range = new Vector2Int(8, 18);
        var route = FarmerDecision.Saved;
        Assert.Zero(survey.InfectionOn(10, route, 0, range));
        Assert.Greater(survey.InfectionOn(11, route, 0, range), 0);
        Assert.AreEqual(FarmStatus.Harvest, FarmerEvacuation.StatusFor(13, route, true));
        Assert.AreEqual(FarmStatus.Chores, FarmerEvacuation.StatusFor(14, route, false));
        Assert.Less(survey.InfectionOn(14, route, 0, range), AnomalyController.FULLY_MUTATED_THRESHOLD);
        Assert.AreEqual(AnomalyController.FULLY_MUTATED_THRESHOLD, survey.InfectionOn(15, route, 0, range));
        Assert.AreEqual(FarmStatus.Mutated, FarmerEvacuation.StatusFor(15, route, false));
        Assert.AreEqual(FarmStatus.Vacant, FarmerEvacuation.StatusFor(15, FarmerDecision.Evacuate, true));
    }

    [Test]
    public void CropSwarmOnlyClearsWhenKilled()
    {
        var config = ScriptableObject.CreateInstance<CockroachSwarmConfig>();
        try
        {
            using var sim = new CockroachSwarmSimulation(config, 0);
            sim.Spawn(Vector3.zero, 5, 1, 1);
            sim.SetObjectiveSwarm(Vector3.zero, 7);
            Assert.AreEqual(8, sim.Count);
            for (int i = 0; i < 140; i++)
            {
                sim.Schedule(.1f, .1f*i);
                sim.Complete(out _);
            }
            Assert.AreEqual(7u, sim.Survivors);
            var roaches = sim.Roaches;
            for (int i = 0; i < roaches.Length; i++)
            {
                var r = roaches[i];
                if (r.ObjectiveBit == 0) continue;
                r.Position = default;
                r.Settled = 1;
                roaches[i] = r;
            }
            void Hit(RoachKillKind kind, int expected, float x = 0)
            {
                Vector3 offset = Vector3.right * x;
                sim.QueueKill(new RoachKillShape(offset + Vector3.up, offset + Vector3.down, .8f, kind));
                Assert.AreEqual(expected, sim.Complete(out _));
            }
            Hit(RoachKillKind.Stride, 0);
            Hit(RoachKillKind.Impact, 0);
            Hit(RoachKillKind.Stomp, 0, .65f);
            sim.RemoteClient = true;
            Hit(RoachKillKind.Bullet, 0);
            sim.RemoteClient = false;
            Hit(RoachKillKind.Bullet, 1);
            Hit(RoachKillKind.Impact, 0);
            Hit(RoachKillKind.Melee, 1);
            Hit(RoachKillKind.Stomp, 1);
            Hit(RoachKillKind.Stomp, 0);
            Assert.AreEqual(0u, sim.Survivors);
            sim.Schedule(.1f, 15);
            sim.Complete(out _);
            int flattened = 0;
            for (int i = 0; i < sim.Count; i++)
            {
                if (sim.Roaches[i].ObjectiveBit == 0) continue;
                Assert.False(sim.Roaches[i].IsAlive);
                Assert.AreEqual(1f, sim.Instances[i].UpDeath.w);
                Assert.Greater(sim.Instances[i].UpDeath.y, 0);
                flattened++;
            }
            Assert.AreEqual(3, flattened);
            for (int i = 0; i < 65; i++)
            {
                sim.Schedule(.1f, 15 + .1f * i);
                sim.Complete(out _);
            }
            Assert.AreEqual(5, sim.Count);
        }
        finally { Object.DestroyImmediate(config); }
    }
}
