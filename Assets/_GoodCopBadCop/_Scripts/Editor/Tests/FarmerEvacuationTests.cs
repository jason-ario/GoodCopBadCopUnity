using GoodCopBadCop.CockroachSwarm;
using GoodCopBadCop.Ambient;
using NUnit.Framework;
using UnityEngine;

public class FarmerEvacuationTests
{
    [Test]
    public void ArrestRemainsPendingUntilAdmissionAndProtectsFarmerAfterRelease()
    {
        var state = new FarmSurvey();
        Assert.AreEqual(FarmStatus.AwaitingOrder, state.PendingOrder);
        state.ArrestOrdered = true;
        Assert.AreEqual(FarmStatus.AwaitingCuffs, state.PendingOrder);
        state.Cuffed = true;
        Assert.AreEqual(FarmStatus.Escorting, JsonUtility.FromJson<FarmSurvey>(JsonUtility.ToJson(state)).PendingOrder);
        for (int day = 8; day <= 15; day++)
            Assert.AreEqual(day < 10 ? FarmStatus.Quarantined : FarmStatus.Vacant,
                FarmerEvacuation.StatusFor(day, FarmerDecision.Quarantined, false));
    }

    [Test]
    public void RabbitWaitsForChoresAndSurvivesReload()
    {
        var state = new FarmSurvey { Interviewed = true };
        state.Record(FarmSite.Trough);
        Assert.False(state.StartAmbush());
        for (int i = 0; i < FarmSurvey.NestCount; i++)
        {
            Assert.True(state.Dig(i));
            Assert.False(state.StartAmbush());
            if (i < FarmSurvey.NestCount - 1) state.Roaches = 0;
        }
        Assert.False(state.StartAmbush());
        state.Roaches = 0;
        Assert.True(state.StartAmbush());
        state = JsonUtility.FromJson<FarmSurvey>(JsonUtility.ToJson(state));
        Assert.AreEqual(FarmRabbit.Attacking, state.Rabbit);
        Assert.False(state.StartAmbush());
        state.Rabbit = FarmRabbit.Defeated;
        state = JsonUtility.FromJson<FarmSurvey>(JsonUtility.ToJson(state));
        Assert.False(state.StartAmbush());
    }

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
    public void RequiresInterviewAndFiveDistinctNestsWithoutScans()
    {
        var survey = new FarmSurvey();
        Assert.False(survey.Dig(0));
        Assert.False(survey.Turn(FarmTap.Tank));
        survey.Interviewed = true;
        Assert.False(survey.Dig(-1));
        Assert.False(survey.Dig(5));
        foreach (int index in new[] {4, 2, 0, 3, 1})
        {
            Assert.True(survey.Dig(index));
            Assert.AreEqual(FarmSurvey.RoachCount, survey.BugsLeft);
            Assert.False(survey.Dig((index + 1) % 5));
            Assert.False(survey.Complete);
            survey.Roaches = 0;
            Assert.False(survey.Dig(index));
        }
        Assert.True(survey.Complete);
        Assert.Zero(survey.Samples);
        Assert.True(survey.StartAmbush());
        Assert.False(survey.StartAmbush());
        survey.Rabbit = FarmRabbit.Defeated;
    }

    [Test]
    public void RoachProgressSurvivesReloadAndCountsOnlyDistinctKills()
    {
        var survey = new FarmSurvey { Interviewed = true };
        Assert.Zero(survey.RoachesKilled);
        Assert.True(survey.Dig(1));
        Assert.Zero(survey.RoachesKilled);
        survey.Roaches &= ~(1u << 5);
        Assert.AreEqual(1, survey.RoachesKilled);
        survey = JsonUtility.FromJson<FarmSurvey>(JsonUtility.ToJson(survey));
        survey.Roaches &= ~(1u << 5);
        Assert.AreEqual(1, survey.RoachesKilled);
        survey.Roaches = 0;
        Assert.AreEqual(FarmSurvey.RoachCount, survey.RoachesKilled);
        Assert.False(survey.Complete);
    }

    [Test]
    public void ScannerCannotReleaseRoachesOrReplaceDigging()
    {
        var state = new FarmSurvey { Interviewed = true };
        Assert.True(state.Record(FarmSite.Garden));
        Assert.True(state.Record(FarmSite.House));
        Assert.True(state.Record(FarmSite.Trough));
        Assert.Zero(state.BugsLeft);
        Assert.False(state.Complete);
        Assert.False(state.StartAmbush());
    }

    [Test]
    public void CleanWaterMustDisplaceDirtyWaterAndReachTheGarden()
    {
        var s = new FarmSurvey { Interviewed = true, DugNests = 31 };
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
        s.Rabbit = FarmRabbit.Defeated;
        s.Turn(FarmTap.Well);
        Assert.False(s.Restored);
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
    public void FarmUsesAnimatedNetworkMutantWithMeleeContact()
    {
        var farm = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/_GoodCopBadCop/_Prefabs/Environment/Farm irrigation.prefab").GetComponent<FarmIrrigation>();
        var bug = farm.roach;
        Assert.AreEqual("Mutant_Roach Variant", bug.name);
        Assert.IsNotNull(bug.GetComponent<Unity.Netcode.NetworkObject>());
        Assert.IsNotNull(bug.GetComponent<GoodCopBadCop.Enemies.MutantRoachPose>());
        var skin = bug.GetComponentInChildren<SkinnedMeshRenderer>();
        Assert.AreEqual(19, skin.bones.Length);
        var pose = bug.GetComponent<GoodCopBadCop.Enemies.MutantRoachPose>();
        Assert.False(pose.splatter.transform.IsChildOf(pose.shell));
        Assert.False(pose.splatter.activeSelf);
        var weights = skin.sharedMesh.boneWeights;
        foreach (var leg in pose.legs)
        {
            var knee = leg.GetChild(0);
            int index = System.Array.IndexOf(skin.bones, knee);
            Assert.GreaterOrEqual(index, 0);
            Assert.Greater(knee.GetChild(0).localPosition.magnitude, .05f);
            Assert.True(System.Array.Exists(weights, w => w.boneIndex0 == index && w.weight0 > .95f));
        }
        Assert.AreEqual(skin.bones.Length, skin.sharedMesh.bindposes.Length);
        var data = (MutantEnemyData)new UnityEditor.SerializedObject(bug).FindProperty("data").objectReferenceValue;
        Assert.AreEqual(1, data.maxHealth);
        Assert.Greater(data.damagePerHit, 0);
        var bite = bug.GetComponentInChildren<MutantAttackHitbox>();
        float radius = new UnityEditor.SerializedObject(bite).FindProperty("sphereRadius").floatValue;
        Assert.GreaterOrEqual(bite.transform.localPosition.z + radius, data.attackRange);
    }

    [Test]
    public void DistantRoachesShareThreeInstancedPoses()
    {
        var pose = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/_GoodCopBadCop/_Prefabs/Characters/Mutants/Mutant_Roach Variant.prefab")
            .GetComponent<GoodCopBadCop.Enemies.MutantRoachPose>();
        Assert.True(pose.distanceMaterial.enableInstancing);
        Assert.AreEqual(3, pose.distancePoses.Length);
        foreach (var mesh in pose.distancePoses)
        {
            Assert.Greater(mesh.vertexCount, 0);
            Assert.Zero(mesh.bindposes.Length);
        }
    }

    [Test]
    public void NestWaveSettlesOnFloorBelowRoof()
    {
        var config = ScriptableObject.CreateInstance<CockroachSwarmConfig>();
        var floor = new GameObject("Nest floor");
        var roof = new GameObject("Nest roof");
        try
        {
            floor.layer = roof.layer = 2;
            floor.transform.position = new Vector3(1000, 100, 1000);
            roof.transform.position = floor.transform.position + Vector3.up * 5;
            floor.AddComponent<BoxCollider>().size = roof.AddComponent<BoxCollider>().size = new Vector3(6, .2f, 6);
            Physics.SyncTransforms();
            using var sim = new CockroachSwarmSimulation(config, 1 << 2);
            sim.SetObjectiveSwarm(floor.transform.position + Vector3.up * .2f, 1u << 20);
            sim.Schedule(.05f, .05f);
            sim.Complete();
            Assert.AreEqual(1, sim.Roaches[0].Settled);
            Assert.AreEqual(100.1f, sim.Roaches[0].Position.y, .01f);
        }
        finally
        {
            Object.DestroyImmediate(roof);
            Object.DestroyImmediate(floor);
            Object.DestroyImmediate(config);
        }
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
