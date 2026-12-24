using System.Linq;
using GoodCopBadCop.Enemies;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace GoodCopBadCop.Editor.Tests
{
    public sealed class FullMutantAttackTests
    {
        private static readonly FullMutantAttack Crush = new FullMutantAttack(FullMutantStyle.Crush);
        private static readonly FullMutantAttack Embrace = new FullMutantAttack(FullMutantStyle.Embrace);

        [Test]
        public void LiftSlash_CanBeDodgedAndHoldsThroughStrike()
        {
            var move = new FullMutantAttack(FullMutantStyle.LiftSlash);
            Assert.True(move.BrakesForStrike);
            Assert.False(move.CanLift(Vector3.forward * move.Range, Vector3.forward));
            Assert.Zero(move.RushDistance(.9f));
            Assert.AreEqual(6.4f, move.RushDistance(8f), .001f);
            Assert.AreEqual(.26f, FullMutantAttack.LiftRunTime(0));
            Assert.AreEqual(move.ContactTime - move.LockTime, FullMutantAttack.LiftRunTime(6.4f), .001f);
            Assert.True(move.CanLift(Vector3.forward * (move.Range - move.RushDistance(move.Range)), Vector3.forward));
            Assert.False(move.CanLift(Vector3.back, Vector3.forward));
            Assert.False(move.CanLift(new Vector3(1,0,1), Vector3.forward));
            Assert.False(move.CanLift(new Vector3(0,1,1), Vector3.forward));
            Assert.False(move.CanLift(Vector3.forward * 2.5f, Vector3.forward));
            Assert.AreEqual(move.ContactTime, FullMutantAttack.LiftCatch);
            Assert.False(FullMutantAttack.LiftActive(move.LockTime));
            Assert.Zero(FullMutantAttack.LiftHeight(move.ContactTime));
            Assert.True(FullMutantAttack.LiftActive(FullMutantAttack.LiftStrike));
            Assert.Greater(FullMutantAttack.LiftHeight(FullMutantAttack.LiftStrike), 1f);
            Assert.False(FullMutantAttack.LiftActive(FullMutantAttack.LiftRelease));
            Assert.Greater(move.Duration, FullMutantAttack.LiftRelease);
        }

        [Test]
        public void UnconfiguredSuspect_UsesExistingAttack()
        {
            Assert.IsFalse(default(FullMutantAttack).Enabled);
        }

        [Test]
        public void Crush_StaysPlantedAndAllowsRetreat()
        {
            Assert.IsTrue(Crush.BrakesForStrike);
            Assert.Zero(Crush.RushDistance(1.7f));
            Assert.AreEqual(1f, Crush.ContactTime);
            Assert.IsTrue(Crush.Contains(new Vector3(0.9f, 0, 1.3f), Vector3.forward));
            Assert.IsFalse(Crush.Contains(Vector3.forward * 2.2f, Vector3.forward));
            Assert.IsFalse(Crush.Contains(Vector3.back, Vector3.forward));
        }

        [Test]
        public void Embrace_TelegraphsBeforeTravelAndStopsAtContact()
        {
            Assert.AreEqual(0.5f, Embrace.LockTime);
            Assert.Zero(Embrace.TravelFraction(Embrace.LockTime));
            Assert.Zero(Embrace.TravelFraction(0.7f));
            Assert.That(Embrace.TravelFraction(0.9f), Is.InRange(0.1f, 0.9f));
            Assert.AreEqual(1f, Embrace.TravelFraction(34f / 30f));
            Assert.AreEqual(1f, Embrace.TravelFraction(Embrace.Duration));
        }

        [TestCase(0.4f)]
        [TestCase(1.8f)]
        [TestCase(3.8f)]
        public void Embrace_HitsOriginalLaneButMissesSidestep(float distance)
        {
            Vector3 offset = Vector3.right * (distance - Embrace.RushDistance(distance));
            Assert.IsTrue(Embrace.Contains(offset, Vector3.right));
            Assert.IsFalse(Embrace.Contains(offset + Vector3.forward * 0.8f, Vector3.right));
        }

        [TestCase(false, 9, 18, 42)]
        [TestCase(true, 18, 27, 51)]
        public void Deal_PalmLocksNineFramesBeforeContact(bool delayed, int aim, int hit, int duration)
        {
            var deal = new FullMutantAttack(FullMutantStyle.Deal, delayed);
            Assert.AreEqual(aim / 30f, deal.LockTime, 0.001f);
            Assert.AreEqual(hit / 30f, deal.ContactTime, 0.001f);
            Assert.AreEqual(duration / 30f, deal.Duration, 0.001f);
            Assert.IsTrue(deal.BrakesForStrike);
            Assert.Zero(deal.RushDistance(1.5f));
            Assert.IsTrue(deal.Contains(Vector3.forward, Vector3.forward));
            Assert.IsFalse(deal.Contains(Vector3.forward + Vector3.left, Vector3.forward));
        }

        [Test]
        public void Deal_ShufflesOnApproachAndClosesDirectlyAtShortRange()
        {
            var deal = new FullMutantAttack(FullMutantStyle.Deal);
            Vector3 target = Vector3.forward * 5f;
            Vector3 left = deal.ShuffleStep(target, true);
            Vector3 right = deal.ShuffleStep(target, false);
            Assert.Less(left.x, 0f);
            Assert.Greater(right.x, 0f);
            Assert.Greater(left.z, 0f);
            Assert.AreEqual(left.z, right.z);
            Assert.AreEqual(Vector3.forward, deal.ShuffleStep(Vector3.forward, true));
            Assert.AreEqual(target, Crush.ShuffleStep(target, false));
        }

        [Test]
        public void Prediction_LocksOnPointAndMissesReversal()
        {
            var attack = new FullMutantAttack(FullMutantStyle.Prediction);
            Assert.AreEqual(5f / 30f, attack.LockTime);
            Assert.AreEqual(0.4f, attack.ContactTime);
            Assert.Zero(attack.TravelFraction(8f / 30f));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            var target = Vector3.forward * 2.6f;
            var velocity = Vector3.right * 3f;
            var aim = attack.PredictPosition(target, velocity, attack.LockTime);
            var forward = aim.normalized;
            var origin = forward * attack.RushDistance(aim.magnitude);
            Assert.IsTrue(attack.Contains(target + Vector3.right * 0.7f - origin, forward));
            Assert.IsFalse(attack.Contains(target - Vector3.right * 0.7f - origin, forward));
        }

        [Test]
        public void Prediction_IgnoresTeleportsAndVerticalMotion()
        {
            var attack = new FullMutantAttack(FullMutantStyle.Prediction);
            var target = Vector3.forward;
            Assert.AreEqual(target, attack.PredictPosition(target, Vector3.right * 25f, 0f));
            Assert.AreEqual(target, attack.PredictPosition(target, Vector3.up * 4f, 0f));
            Assert.AreEqual(target, Crush.PredictPosition(target, Vector3.right, 0f));
        }

        [Test]
        public void Barrier_UsesLeftArmAtCloseRangeAndLeavesOppositeSideOpen()
        {
            var block = FullMutantAttack.ChooseBarrier(Vector3.forward, Vector3.forward, true);
            Assert.IsTrue(block.Blocks);
            Assert.Zero(block.RushDistance(1.5f));
            Assert.IsTrue(block.Contains(new Vector3(-1.3f, 0, 1.3f), Vector3.forward));
            Assert.IsFalse(block.Contains(new Vector3(0.5f, 0, 1f), Vector3.forward));
            Assert.IsTrue(FullMutantAttack.ChooseBarrier(Vector3.left * 3f, Vector3.forward, true).Blocks);
            Assert.IsTrue(FullMutantAttack.ChooseBarrier(Vector3.forward * 3f, Vector3.forward, false).Blocks);
        }

        [Test]
        public void Advance_SecondStepLandsAtImpactAndAllowsSidestep()
        {
            var attack = FullMutantAttack.ChooseBarrier(Vector3.forward * 3.5f, Vector3.forward, true);
            Assert.IsTrue(attack.Advances);
            Assert.AreEqual(23f / 30f, attack.ContactTime);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.AreEqual(0.37f, attack.TravelFraction(12f / 30f), 0.001f);
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime), 0.001f);
            var target = Vector3.forward * (attack.Range - attack.RushDistance(attack.Range));
            Assert.IsTrue(attack.Contains(target, Vector3.forward));
            Assert.IsFalse(attack.Contains(target + Vector3.left, Vector3.forward));
        }

        [Test]
        public void AirborneLunge_DropsBeforeContactAndCoastsAfterIt()
        {
            var attack = new FullMutantAttack(FullMutantStyle.AirborneLunge);
            Assert.IsTrue(attack.Charges);
            Assert.Less(attack.LockTime, attack.ChargeStart);
            Assert.Zero(attack.TravelFraction(attack.ChargeStart));
            Assert.Greater(attack.TravelFraction(attack.ContactTime), 0f);
            Assert.Less(attack.TravelFraction(attack.ChargeContactEnd), 1f);
            Assert.AreEqual(1f, attack.TravelFraction(attack.Duration));
            Assert.IsTrue(attack.Contains(Vector3.forward * 1.8f, Vector3.forward, 0.6f));
            Assert.IsFalse(attack.Contains(new Vector3(0.9f, 0f, 1f), Vector3.forward));
        }

        [Test]
        public void Pounce_CommitsBeforeTakeoffAndOnlyStrikesAtLanding()
        {
            var attack = new FullMutantAttack(FullMutantStyle.Pounce);
            Assert.IsTrue(attack.Pounces);
            Assert.IsFalse(attack.Charges);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.Zero(attack.TravelFraction(17f / 30f));
            Assert.AreEqual(0.5f, attack.TravelFraction(27f / 30f), 0.001f);
            Assert.AreEqual(1f, attack.TravelFraction(37f / 30f));
            Assert.AreEqual(38f / 30f, attack.ContactTime);
            Assert.AreEqual(4.1f, attack.RushDistance(attack.Range), 0.001f);
            Assert.Zero(attack.RushDistance(0.8f));
            Assert.Zero(attack.PounceSlide(attack.ContactTime));
            Assert.AreEqual(0.58f, attack.PounceSlide(attack.Duration));
            Assert.IsTrue(attack.Contains(Vector3.forward * 1.25f, Vector3.forward));
            Assert.IsFalse(attack.Contains(new Vector3(1f, 0f, 1.25f), Vector3.forward));
            Assert.IsFalse(attack.Contains(Vector3.forward * 1.8f, Vector3.forward));
        }

        [Test]
        public void StraightDive_LocksBeforeLaunchAndBrakesWithoutExtendingTheHit()
        {
            var dive = new FullMutantAttack(FullMutantStyle.StraightDive);
            Assert.IsTrue(dive.Charges);
            Assert.IsFalse(dive.Rams);
            Assert.AreEqual(10f / 30f, dive.LockTime);
            Assert.AreEqual(16f / 30f, dive.ContactTime);
            Assert.AreEqual(5f, dive.RushDistance(2f));
            Assert.AreEqual(5f, dive.RushDistance(dive.Range));
            Assert.Zero(dive.TravelFraction(dive.ContactTime));
            Assert.AreEqual(2.5f / 19.5f, dive.TravelFraction(21f / 30f), 0.001f);
            float active = dive.TravelFraction(dive.ChargeContactEnd) * 5f;
            Assert.AreEqual(3.974f, active, 0.001f);
            Assert.AreEqual(1f, dive.TravelFraction(42f / 30f), 0.001f);
            Assert.AreEqual(1f, dive.TravelFraction(dive.Duration));
            Vector3 target = Vector3.forward * dive.Range;
            Assert.IsTrue(dive.Contains(target, Vector3.forward, active));
            Assert.IsFalse(dive.Contains(target + Vector3.right, Vector3.forward, active));
            Assert.IsFalse(dive.Contains(Vector3.forward * 6f, Vector3.forward, active));
        }

        [Test]
        public void Ram_LocksBeforeMovingAndSweepsEvenOnLongFrames()
        {
            var ram = new FullMutantAttack(FullMutantStyle.Ram);
            Assert.Less(ram.LockTime, ram.ContactTime);
            Assert.Zero(ram.TravelFraction(ram.ContactTime));
            Assert.AreEqual(0.5f, ram.TravelFraction(0.8f), 0.001f);
            Assert.AreEqual(1f, ram.TravelFraction(ram.RamEnd));
            Assert.AreEqual(1f, ram.TravelFraction(ram.Duration));
            Assert.GreaterOrEqual(ram.RushDistance(ram.Range) + ram.Reach, ram.Range);
            Vector3 crossing = Vector3.forward * (ram.Reach + 0.7f);
            Assert.IsFalse(ram.Contains(crossing, Vector3.forward));
            Assert.IsTrue(ram.Contains(crossing, Vector3.forward, 1f));
            Assert.IsFalse(ram.Contains(crossing + Vector3.right, Vector3.forward, 1f));
            Assert.IsFalse(ram.Contains(Vector3.back, Vector3.forward, 1f));
            Assert.IsFalse(Crush.Contains(crossing, Vector3.forward, 1f));
        }

        [Test]
        public void HeadSweep_WidensThenClosesAndLeavesInsideOpen()
        {
            var attack = new FullMutantAttack(FullMutantStyle.HeadSweep);
            Assert.Less(attack.LockTime, attack.ContactTime);
            Assert.Less(attack.SweepEnd, attack.Duration);
            Assert.Less(attack.ArcStep(Vector3.forward * 3f).x, attack.ArcStep(Vector3.forward * 9f).x);
            Assert.AreEqual(Vector3.forward, attack.ArcStep(Vector3.forward));
            Assert.IsFalse(attack.Contains(Vector3.forward, Vector3.forward));
            Assert.Less(attack.SweepPosition(attack.ContactTime).x, 0f);
            Assert.Greater(attack.SweepPosition(attack.SweepEnd).x, 0f);
            for (int f = 18; f <= 32; f++)
            {
                var mouth = Vector3.ProjectOnPlane(attack.SweepPosition(f / 30f), Vector3.up);
                Assert.Greater(mouth.magnitude * 3.0153f - attack.HalfWidth, 0.8f);
            }
        }

        [Test]
        public void HeadSweep_ServerPathMatchesAnimatedMouth()
        {
            var attack = new FullMutantAttack(FullMutantStyle.HeadSweep);
            const string dir = "Assets/_GoodCopBadCop/_Models/Nini Mutated version/";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(dir + "Nini Head Sweep.anim");
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var mesh = new Mesh();
            try
            {
                var root = (GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(dir + "Untitled.fbx"), scene);
                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                root.transform.localScale = Vector3.one;
                var animator = root.GetComponent<Animator>();
                animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(
                    "Assets/_GoodCopBadCop/_Animators/Mutant Versions/Nini Mutant.overrideController");
                animator.applyRootMotion = false;
                animator.Rebind();
                var mouth = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.name == "Cube.004");
                for (int f = 18; f <= 32; f++)
                {
                    float t = f / 30f;
                    clip.SampleAnimation(root, t);
                    mouth.BakeMesh(mesh);
                    var actual = mouth.transform.TransformPoint(mesh.bounds.center);
                    Assert.Less(Vector3.Distance(actual, attack.SweepPosition(t)), 0.02f, $"Frame {f}");
                }
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void AxeChop_ServerPathMatchesDescendingBlade()
        {
            var attack = new FullMutantAttack(FullMutantStyle.AxeChop);
            Assert.Less(attack.LockTime, attack.ContactTime);
            Assert.Less(attack.SweepEnd, attack.Duration);
            Assert.IsFalse(attack.Contains(Vector3.forward, Vector3.forward));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                "Assets/_GoodCopBadCop/_Models/mutated temur/Temur Chop.anim");
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                var root = new GameObject("Rig", typeof(Animator));
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                var axe = new GameObject("Wood Axe").transform;
                axe.SetParent(root.transform, false);
                float height = float.PositiveInfinity;
                for (int f = 18; f <= 22; f++)
                {
                    float t = f / 30f;
                    clip.SampleAnimation(root, t);
                    var edge = axe.TransformPoint(new Vector3(0f, 0.449f, 0.173f));
                    Assert.Less(Vector3.Distance(edge, attack.SweepPosition(t)), 0.01f, $"Frame {f}");
                    Assert.Less(edge.y, height);
                    height = edge.y;
                }
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [TestCase(1.4f)]
        [TestCase(2.5f)]
        public void Backhand_PassesOnLeftAndHitsBehind(float distance)
        {
            var attack = new FullMutantAttack(FullMutantStyle.Backhand);
            var target = Vector3.forward * distance;
            var facing = Quaternion.LookRotation(attack.PassHeading(target));
            var end = facing * Vector3.forward * attack.RushDistance(distance);
            Assert.Less(end.x, 0f);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            Assert.IsFalse(attack.Contains(target, Vector3.forward));
            var knuckles = attack.SweepPosition(20f / 30f) * 0.2213f;
            Assert.Less(knuckles.z, 0f);
            var hit = end + facing * Vector3.ProjectOnPlane(knuckles, Vector3.up);
            Assert.Less(Vector3.Distance(hit, target), attack.HalfWidth);
            Assert.Greater(Vector3.Distance(hit, target + Vector3.forward), attack.HalfWidth + 0.4f);
        }

        [Test]
        public void ShoulderCheck_CommitsBeforeTravelAndLeavesRecoverySafe()
        {
            var attack = new FullMutantAttack(FullMutantStyle.ShoulderCheck);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.Zero(attack.TravelFraction(13f / 30f));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            Assert.IsTrue(attack.BrakesForStrike);
            Assert.Zero(attack.RushDistance(1.4f));
            Assert.AreEqual(1.2f, attack.RushDistance(attack.Range), 0.001f);
            Assert.IsFalse(attack.Contains(Vector3.forward, Vector3.forward));
            Assert.AreEqual(22f / 30f, attack.SweepEnd, 0.001f);
            Assert.Greater(attack.Duration - attack.SweepEnd, 1f);
            var target = Vector3.forward * attack.Range;
            var shoulder = Vector3.forward * attack.RushDistance(attack.Range)
                + Vector3.ProjectOnPlane(attack.SweepPosition(20f / 30f), Vector3.up) * 0.4268f;
            // The shoulder meets the near side of the player capsule.
            Assert.Less(Vector3.Distance(shoulder, target), attack.HalfWidth + 0.4f);
            Assert.Greater(Vector3.Distance(shoulder, target + Vector3.left), attack.HalfWidth + 0.4f);
        }

        [Test]
        public void Ambush_LocksAtEndOfWaveAndOnlyHitsOnSlash()
        {
            var attack = new FullMutantAttack(FullMutantStyle.Ambush);
            Assert.AreEqual(20f / 30f, attack.LockTime);
            Assert.Zero(attack.TravelFraction(27f / 30f));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            Assert.AreEqual(38f / 30f, attack.SweepEnd, 0.001f);
            Assert.Greater(attack.Duration - attack.SweepEnd, 1.5f);
            Assert.IsFalse(attack.Contains(Vector3.forward, Vector3.forward));
            Assert.Zero(attack.RushDistance(1f));
            var target = Vector3.forward * attack.Range;
            var origin = Vector3.forward * attack.RushDistance(attack.Range);
            var middle = (attack.SweepPosition(35f / 30f) + attack.SweepPosition(36f / 30f)) * 0.5f;
            var impact = origin + Vector3.ProjectOnPlane(middle, Vector3.up) * 1.2723f;
            Assert.Less(Vector3.Distance(impact, target), attack.HalfWidth);
            Assert.Greater(attack.SweepPosition(attack.ContactTime).x, 0);
            Assert.Less(attack.SweepPosition(attack.SweepEnd).x, 0);
        }

        [TestCase(1.2f)]
        [TestCase(2.6f)]
        public void Headbutt_ReachesStandingTargetButMissesSidestep(float distance)
        {
            var attack = new FullMutantAttack(FullMutantStyle.Headbutt);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            Assert.AreEqual(14f / 30f, attack.SweepEnd, 0.001f);
            Assert.IsFalse(attack.Contains(Vector3.forward, Vector3.forward));
            var origin = Vector3.forward * attack.RushDistance(distance);
            // Standing player capsule, measured from the top sphere centre.
            var target = new Vector3(0f, 1.735f, distance + 0.02f);
            float radius = 0.58f + attack.HalfWidth;
            var impact = origin + attack.SweepPosition(13f / 30f) * 0.2898f;
            Assert.Less(Vector3.Distance(impact, target), radius);
            for (int f = 11; f <= 14; f++)
            {
                var head = origin + attack.SweepPosition(f / 30f) * 0.2898f;
                Assert.Greater(Vector3.Distance(head, target + Vector3.right), radius);
            }
        }

        [TestCase(2.25f)]
        [TestCase(3.65f)]
        public void DirectLunge_CommitsImmediatelyAndLeavesSidestepOpen(float distance)
        {
            var attack = new FullMutantAttack(FullMutantStyle.DirectLunge);
            Assert.AreEqual(2f / 30f, attack.LockTime);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            Assert.AreEqual(12f / 30f, attack.SweepEnd, 0.001f);
            Assert.IsFalse(attack.Contains(Vector3.forward, Vector3.forward));
            var target = Vector3.forward * distance;
            var origin = Vector3.forward * attack.RushDistance(distance) + Vector3.right * 0.06f;
            for (int f = 8; f <= 12; f++)
            {
                var hand = origin + Vector3.ProjectOnPlane(attack.SweepPosition(f / 30f), Vector3.up) * 1.3781f;
                Assert.Less(Vector3.Distance(hand, target), 0.58f + attack.HalfWidth);
                Assert.Greater(Vector3.Distance(hand, target + Vector3.right * 1.2f), 0.58f + attack.HalfWidth);
            }
        }

        [Test]
        public void WhipSpin_StaysPlantedAndSweepsPastTheFrontBeforeRecovery()
        {
            var attack = new FullMutantAttack(FullMutantStyle.WhipSpin);
            Assert.IsTrue(attack.Sweeps);
            Assert.AreEqual(0f, attack.RushDistance(attack.Range));
            Assert.Less(attack.LockTime, attack.ContactTime);
            var strike = attack.SweepPosition(28f / 30f);
            Assert.Less(Mathf.Abs(strike.x), 0.2f);
            Assert.Greater(strike.z, 4.8f);
            Assert.Less(attack.SweepPosition(37f / 30f).z, -3f);
            Assert.AreEqual(40f / 30f, attack.SweepEnd, 0.001f);
            Assert.Greater(attack.Duration - attack.SweepEnd, 1f);
        }

        [Test]
        public void HugSlap_OnlyTheOpenPalmCrossingCanHit()
        {
            var attack = new FullMutantAttack(FullMutantStyle.HugSlap);
            Assert.IsTrue(attack.Sweeps);
            Assert.AreEqual(0f, attack.RushDistance(attack.Range));
            Assert.AreEqual(18f / 30f, attack.LockTime);
            Assert.AreEqual(29f / 30f, attack.ContactTime);
            Assert.AreEqual(33f / 30f, attack.SweepEnd, 0.001f);
            Assert.Greater(attack.Duration - attack.SweepEnd, 1f);
            Assert.Greater(attack.SweepPosition(attack.ContactTime).x, 0f);
            Assert.Less(attack.SweepPosition(attack.SweepEnd).x, 0f);
        }

        [Test]
        public void FaceGrab_CommitsBeforeSteppingAndReleasesAfterTheCatch()
        {
            var attack = new FullMutantAttack(FullMutantStyle.FaceGrab);
            Assert.IsTrue(attack.Sweeps);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.Zero(attack.RushDistance(1f));
            Assert.AreEqual(0.6f, attack.RushDistance(attack.Range), 0.001f);
            Assert.AreEqual(1f, attack.TravelFraction(13f / 30f));
            Assert.AreEqual(16f / 30f, attack.SweepEnd, 0.001f);
            Assert.Greater(attack.Duration - attack.SweepEnd, 1f);
        }

        [Test]
        public void PulseJab_StepsOutAndStrikesAcrossTheTarget()
        {
            var attack = new FullMutantAttack(FullMutantStyle.PulseJab);
            Assert.IsTrue(attack.Sweeps);
            Assert.AreEqual(1.8f, attack.RushDistance(attack.Range), 0.001f);
            Assert.Zero(attack.RushDistance(1f));
            Assert.AreEqual(0.85f, attack.JabSideStep(14f / 30f), 0.001f);
            Assert.AreEqual(1f, attack.TravelFraction(attack.SweepEnd), 0.001f);
            Assert.AreEqual(0f, attack.JabSideStep(attack.Duration), 0.001f);
            Assert.AreEqual(attack.JabSideStep(1f), attack.JabSideStep(FullMutantAttack.JabReset, true), 0.001f);
            Assert.AreEqual(0f, attack.JabSideStep(attack.Duration, true), 0.001f);
            float x = 3.7414f * attack.SweepPosition(attack.SweepEnd).x + attack.JabSideStep(attack.SweepEnd);
            Assert.Less(x, 0f);
        }

        [Test]
        public void ScalpelSlash_FollowsBladeAndContinuesPastContact()
        {
            var attack = new FullMutantAttack(FullMutantStyle.ScalpelSlash);
            float distance = attack.RushDistance(attack.Range);
            Assert.Zero(attack.SlashTravel(attack.LockTime, distance));
            Assert.AreEqual(1.77f, attack.SlashTravel(15f / 30f, distance), 0.001f);
            Assert.Less(attack.SlashTravel(attack.SweepEnd, distance), distance);
            Assert.AreEqual(distance, attack.SlashTravel(attack.Duration, distance), 0.001f);
            var data = AssetDatabase.LoadAssetAtPath<SuspectData>(
                "Assets/_GoodCopBadCop/_Data/Suspects/Suspect Datas/Mariam.asset");
            var mutant = (GameObject)new SerializedObject(data.CharacterPrefab)
                .FindProperty("_mutatedVersion").objectReferenceValue;
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                var rig = mutant.GetComponentInChildren<Animator>(true);
                var root = (GameObject)Object.Instantiate(rig.gameObject, scene);
                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                root.transform.localScale = Vector3.one;
                root.SetActive(true);
                var animator = root.GetComponent<Animator>();
                animator.Rebind();
                var edge = animator.GetBoneTransform(HumanBodyBones.RightHand).Find("Scalpel/Cutting Edge");
                Assert.IsNotNull(edge);
                Assert.IsNotNull(edge.parent.GetComponent<MeshFilter>().sharedMesh);
                var clip = ((AnimatorOverrideController)animator.runtimeAnimatorController)["Attack"];
                for (int f = 12; f <= 17; f++)
                {
                    float t = f / 30f;
                    clip.SampleAnimation(root, t);
                    Assert.Less(Vector3.Distance(edge.position, attack.SweepPosition(t)), 0.01f);
                }
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void DemoRoom_RegistersAllSuspectsAndBothPlayerViews()
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenPreviewScene(
                "Assets/_GoodCopBadCop/_Scenes/MutantDemoRoom.unity");
            try
            {
                var roots = scene.GetRootGameObjects();
                var room = roots.SelectMany(x => x.GetComponents<GoodCopBadCop.Debugging.MutantDemoRoom>()).Single();
                var settings = new SerializedObject(room);
                var network = (Unity.Netcode.NetworkManager)settings.FindProperty("managerPrefab").objectReferenceValue;
                var registered = network.NetworkConfig.Prefabs.NetworkPrefabsLists
                    .SelectMany(list => list.PrefabList).Select(entry => entry.Prefab).ToArray();
                var player = (Unity.Netcode.NetworkObject)settings.FindProperty("playerPrefab").objectReferenceValue;
                CollectionAssert.Contains(registered, player.gameObject);
                Assert.IsNotNull(player.GetComponent<PlayerHealth>());
                Assert.IsNotNull(player.GetComponentInChildren<Camera>(true));
                Assert.Greater(settings.FindProperty("observerMarks").arraySize, 0);
                var roster = settings.FindProperty("roster");
                var styles = new System.Collections.Generic.HashSet<FullMutantStyle>();
                for (int i = 0; i < roster.arraySize; i++)
                {
                    var suspect = (SuspectData)roster.GetArrayElementAtIndex(i).objectReferenceValue;
                    Assert.IsTrue(styles.Add(suspect.fullMutantStyle), suspect.name);
                    Assert.IsTrue(suspect.CharacterPrefab.HasFullMutantForm, suspect.name);
                    CollectionAssert.Contains(registered, suspect.CharacterPrefab.gameObject);
                }
                Assert.AreEqual(29, styles.Count);
                Assert.AreEqual(2, roots.SelectMany(x => x.GetComponents<Unity.AI.Navigation.NavMeshSurface>())
                    .Where(x => x.navMeshData != null).Select(x => x.agentTypeID).Distinct().Count());
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void TripleSwipe_AdvancesThroughThreeDistinctWindows()
        {
            var attack = new FullMutantAttack(FullMutantStyle.TripleSwipe);
            Assert.AreEqual(3, attack.SwipeCount);
            Assert.AreEqual(0f, attack.RushDistance(.5f));
            Assert.AreEqual(3.27f, attack.RushDistance(20f), .001f);
            Assert.AreEqual(0.88f, attack.Range - attack.RushDistance(attack.Range), .001f);
            float previous = attack.LockTime;
            for (int i = 0; i < 3; i++)
            {
                Assert.Greater(attack.ContactTime, previous);
                Assert.AreEqual((20f + i * 9f) / 30f, attack.ContactTime, .001f);
                Assert.Greater(attack.TravelFraction(attack.ContactTime), attack.TravelFraction(previous));
                previous = attack.SweepEnd;
                if (i != 2) attack = attack.ReturnSwipe;
            }
            Assert.AreEqual(1f, attack.TravelFraction(previous), .001f);
            Assert.Less(previous, attack.Duration);
        }

        [Test]
        public void RunningHook_PlantsAndCrossesCentreOnce()
        {
            var hook = new FullMutantAttack(FullMutantStyle.RunningHook);
            Assert.IsTrue(hook.Sweeps);
            // Standing controller top measured in the room, relative to the NavMesh floor.
            var head = new Vector3(0f, 2.11f, 1.22f);
            var crossing = Vector3.Lerp(hook.SweepPosition(16f / 30f), hook.SweepPosition(17f / 30f), .3f);
            Assert.Less(Vector3.Distance(crossing * 1.45f, head), hook.HalfWidth);
            Assert.Zero(hook.RushDistance(1f));
            Assert.AreEqual(1.48f, hook.RushDistance(hook.Range), 0.001f);
            Assert.Zero(hook.TravelFraction(hook.LockTime));
            Assert.AreEqual(0.435f, hook.TravelFraction(6f / 30f), 0.001f);
            Assert.AreEqual(1f, hook.TravelFraction(hook.SweepEnd));
            Assert.Greater(hook.SweepPosition(16f / 30f).x, 0f);
            Assert.Less(hook.SweepPosition(17f / 30f).x, 0f);
            Assert.AreEqual(19f / 30f, hook.SweepEnd, 0.001f);
        }

        [Test]
        public void LongArmSwipe_PlantsBeforeTwoSeparateSwings()
        {
            var attack = new FullMutantAttack(FullMutantStyle.LongArmSwipe);
            Assert.IsTrue(attack.DoubleSwipe);
            Assert.AreEqual(0.4f, attack.RushDistance(attack.Range), 0.001f);
            Assert.Zero(attack.RushDistance(1.65f));
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.AreEqual(1f, attack.TravelFraction(attack.ContactTime));
            Assert.Less(attack.SweepEnd, attack.ReturnSwipe.ContactTime);
            Assert.AreEqual(0.3f, attack.ReturnSwipe.ContactTime - attack.ContactTime, 0.001f);
        }

        [Test]
        public void DoubleSwipe_HasTwoSeparateArcsAndTwoSteps()
        {
            var right = new FullMutantAttack(FullMutantStyle.DoubleSwipe);
            var left = right.ReturnSwipe;
            Assert.Less(right.SweepEnd, left.ContactTime);
            Assert.AreEqual(28f / 30f, right.SweepEnd, 0.001f);
            Assert.AreEqual(39f / 30f, left.SweepEnd, 0.001f);
            Assert.Zero(right.TravelFraction(right.LockTime));
            Assert.AreEqual(0.65f, right.TravelFraction(right.SweepEnd), 0.001f);
            Assert.AreEqual(1f, right.TravelFraction(40f / 30f), 0.001f);
            Assert.Zero(right.RushDistance(1f));
        }

        [Test]
        public void OverheadSwing_CommitsBeforeTheStepAndHitsOnTheWayDown()
        {
            var attack = new FullMutantAttack(FullMutantStyle.OverheadSwing);
            Assert.IsTrue(attack.Sweeps);
            Assert.Zero(attack.TravelFraction(attack.LockTime));
            Assert.Zero(attack.RushDistance(1.9f));
            Assert.AreEqual(1.45f, attack.RushDistance(attack.Range), 0.001f);
            Assert.AreEqual(1f, attack.TravelFraction(attack.SweepEnd), 0.001f);
            Assert.AreEqual(18f / 30f, attack.SweepEnd, 0.001f);
            Assert.Greater(attack.SweepPosition(attack.ContactTime).y, attack.SweepPosition(attack.SweepEnd).y);
        }

        [TestCase(FullMutantStyle.TripleSwipe, "Rumpelt", "uncanny rumpeltstilskin", "mutated version",
            "Rumpelt Triple Swipe", HumanBodyBones.RightMiddleDistal, 20, 24)]
        [TestCase(FullMutantStyle.TripleSwipe, "Rumpelt", "uncanny rumpeltstilskin", "mutated version",
            "Rumpelt Triple Swipe", HumanBodyBones.LeftMiddleDistal, 29, 33)]
        [TestCase(FullMutantStyle.TripleSwipe, "Rumpelt", "uncanny rumpeltstilskin", "mutated version",
            "Rumpelt Triple Swipe", HumanBodyBones.RightMiddleDistal, 38, 42)]
        [TestCase(FullMutantStyle.RunningHook, "Elizabeth", "elizabeth holmes", "Elizabeth holms mutant",
            "Elizabeth Hook", HumanBodyBones.RightMiddleDistal, 13, 19)]
        [TestCase(FullMutantStyle.OverheadSwing, "Nona", "nona mutated", "Untitled (1)",
            "Nona Overhead", HumanBodyBones.RightMiddleDistal, 13, 18)]
        [TestCase(FullMutantStyle.LongArmSwipe, "Luka", "choldboy/luca mutated", "Luca",
            "Luka Double Swipe", HumanBodyBones.RightMiddleDistal, 11, 16)]
        [TestCase(FullMutantStyle.LongArmSwipe, "Luka", "choldboy/luca mutated", "Luca",
            "Luka Double Swipe", HumanBodyBones.LeftMiddleDistal, 20, 25)]
        [TestCase(FullMutantStyle.DoubleSwipe, "Shorena", "Shorena mutated", "Shorena",
            "Shorena Double Swipe", HumanBodyBones.RightMiddleDistal, 23, 28)]
        [TestCase(FullMutantStyle.DoubleSwipe, "Shorena", "Shorena mutated", "Shorena",
            "Shorena Double Swipe", HumanBodyBones.LeftMiddleDistal, 34, 39)]
        [TestCase(FullMutantStyle.PulseJab, "Irina", "irina", "baseformutated versionfbx",
            "Irina Jab", HumanBodyBones.RightMiddleDistal, 18, 23)]
        [TestCase(FullMutantStyle.FaceGrab, "Ia", "nanny/ia mutated", "Untitled",
            "Ia Grab", HumanBodyBones.RightMiddleProximal, 11, 16)]
        [TestCase(FullMutantStyle.HugSlap, "Mzia", "Mzia Mutated", "Untitled (1)",
            "Mzia Slap", HumanBodyBones.RightMiddleProximal, 29, 33)]
        [TestCase(FullMutantStyle.WhipSpin, "Sandro", "Sandro Mutated", "Untitled (1)",
            "Sandro Whip", HumanBodyBones.RightHand, 25, 40)]
        [TestCase(FullMutantStyle.DirectLunge, "Tina", "masked lady Mutates", "Mutant Masked Lady",
            "Tina Lunge", HumanBodyBones.RightHand, 8, 12)]
        [TestCase(FullMutantStyle.Headbutt, "Noe", "Noe Mutated", "T-Pose (3)",
            "Noe Headbutt", HumanBodyBones.Head, 11, 14)]
        [TestCase(FullMutantStyle.Ambush, "Ivan", "Finished Ivan/mutated Ivan", "ivan mutated base",
            "Ivan Ambush", HumanBodyBones.RightMiddleDistal, 33, 38)]
        [TestCase(FullMutantStyle.Backhand, "Murat", "Murat Mutated", "Untitled", "Murat Backhand",
            HumanBodyBones.RightMiddleProximal, 19, 21)]
        [TestCase(FullMutantStyle.ShoulderCheck, "Diko", "Diko the Miner Mutated form", "MinerDikoMutatedBase",
            "Diko Shoulder Check", HumanBodyBones.LeftUpperArm, 18, 22)]
        public void Sweep_ServerPathMatchesMutantBone(FullMutantStyle style, string name, string folder,
            string model, string motion, HumanBodyBones bone, int first, int last)
        {
            var attack = new FullMutantAttack(style);
            for (int i = 1; i < attack.SwipeCount && first > Mathf.RoundToInt(attack.ContactTime * 30f); i++)
                attack = attack.ReturnSwipe;
            string dir = $"Assets/_GoodCopBadCop/_Models/{folder}/";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(dir + motion + ".anim");
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                var root = (GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(dir + model + ".fbx"), scene);
                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                root.transform.localScale = Vector3.one;
                var animator = root.GetComponent<Animator>();
                if (attack.Overhead) animator.avatar = AssetDatabase.LoadAssetAtPath<Avatar>(dir + "Nona Mutant.asset");
                animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(
                    $"Assets/_GoodCopBadCop/_Animators/Mutant Versions/{name} Mutant.overrideController");
                animator.applyRootMotion = false;
                animator.Rebind();
                var contact = animator.GetBoneTransform(bone);
                var otherHand = attack.Grabs ? animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal) : null;
                for (int f = first; f <= last; f++)
                {
                    float t = f / 30f;
                    clip.SampleAnimation(root, t);
                    Vector3 point = attack.Grabs ? (contact.position + otherHand.position) * 0.5f : contact.position;
                    Assert.Less(Vector3.Distance(point, attack.SweepPosition(t)), 0.01f);
                }
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void ClingBite_OnlyHoldsFromCatchThroughPushOff()
        {
            var bite = new FullMutantAttack(FullMutantStyle.ClingBite);
            Assert.Zero(bite.TravelFraction(bite.LockTime));
            Assert.AreEqual(1f, bite.TravelFraction(bite.ContactTime));
            Assert.AreEqual(1.97f, bite.RushDistance(5f), 0.001f);
            Assert.Zero(bite.RushDistance(0.4f));
            Assert.IsTrue(bite.Contains(Vector3.forward * 0.53f, Vector3.forward));
            Assert.IsFalse(bite.Contains(new Vector3(0.75f, 0f, 0.53f), Vector3.forward));
            Assert.IsFalse(bite.Holding(23f / 30f));
            Assert.IsTrue(bite.Holding(24f / 30f));
            Assert.IsTrue(bite.Holding(FullMutantAttack.BiteTime));
            Assert.IsFalse(bite.Holding(FullMutantAttack.PushOff));
            Assert.Zero(bite.JumpBack(FullMutantAttack.PushOff));
            Assert.AreEqual(1.8f, bite.JumpBack(FullMutantAttack.Landing), 0.001f);
        }

        [Test]
        public void BeePursuit_ReleasesAfterPointAndTracksWithoutOvershoot()
        {
            var attack = new FullMutantAttack(FullMutantStyle.BeePursuit);
            Assert.IsFalse(attack.Contains(Vector3.zero, Vector3.forward));
            Assert.AreEqual(19f / 30f, attack.ContactTime);
            Assert.Less(attack.ContactTime + FullMutantAttack.PursuitDuration + FullMutantAttack.StingDuration, attack.Duration);
            var p = FullMutantAttack.AdvanceSwarm(Vector3.zero, Vector3.forward * attack.Range, 0.5f);
            Assert.AreEqual(2.3f, p.z, 0.001f);
            var moved = p + Vector3.left;
            Assert.AreEqual(moved, FullMutantAttack.AdvanceSwarm(p, moved, 0.5f));
        }

        [Test]
        public void SalonSnip_OnlyHitsDuringClosureAndReturnsToCentre()
        {
            var attack = new FullMutantAttack(FullMutantStyle.SalonSnip);
            Assert.AreEqual(23f / 30f, attack.ContactTime);
            Assert.AreEqual(25f / 30f, attack.SweepEnd);
            Assert.AreEqual(0.48f, attack.SnipSideStep(14f / 30f), 0.001f);
            Assert.AreEqual(0f, attack.SnipSideStep(attack.Duration), 0.001f);
            Assert.AreEqual(1f, attack.TravelFraction(attack.SweepEnd), 0.001f);
            Assert.AreEqual(1.98f, attack.RushDistance(attack.Range), 0.001f);
            Assert.Zero(attack.RushDistance(1f));
        }

        [TestCase("Emzar", FullMutantStyle.BeePursuit, "Emzar Patter", "Emzar Dispatch")]
        [TestCase("Chichiko", FullMutantStyle.SalonSnip, "Chichiko Prance", "Chichiko Snip")]
        [TestCase("Nona", FullMutantStyle.OverheadSwing, "Nona March", "Nona Overhead")]
        [TestCase("Rumpelt", FullMutantStyle.TripleSwipe, "Rumpelt Tiptoe", "Rumpelt Triple Swipe")]
        [TestCase("Elizabeth Holmes", FullMutantStyle.RunningHook, "Elizabeth Lean", "Elizabeth Hook")]
        [TestCase("Shota Eradze", FullMutantStyle.AirborneLunge, "Shota Hover", "Shota Lunge")]
        [TestCase("Petre", FullMutantStyle.Pounce, "Petre Bound", "Petre Pounce")]
        [TestCase("Mariam", FullMutantStyle.ScalpelSlash, "Mariam Chase", "Mariam Slash")]
        [TestCase("Luka", FullMutantStyle.LongArmSwipe, "Luka Fast Walk", "Luka Double Swipe")]
        [TestCase("Shorena", FullMutantStyle.DoubleSwipe, "Shorena Flail", "Shorena Double Swipe")]
        [TestCase("Irina", FullMutantStyle.PulseJab, "Irina Chase", "Irina Jab")]
        [TestCase("Ksenia", FullMutantStyle.ClingBite, "Ksenia Skip", "Ksenia Bite")]
        [TestCase("Ia", FullMutantStyle.FaceGrab, "Ia Pursuit", "Ia Grab")]
        [TestCase("Gvantsa", FullMutantStyle.StraightDive, "Gvantsa Sprint", "Gvantsa Dive")]
        [TestCase("Mzia", FullMutantStyle.HugSlap, "Mzia Shuffle", "Mzia Slap")]
        [TestCase("Sandro", FullMutantStyle.WhipSpin, "Sandro Chase", "Sandro Whip")]
        [TestCase("Tina", FullMutantStyle.DirectLunge, "Tina Glide", "Tina Lunge")]
        [TestCase("Noe", FullMutantStyle.Headbutt, "Noe Sprint", "Noe Headbutt")]
        [TestCase("Ivan", FullMutantStyle.Ambush, "Ivan Greeting", "Ivan Ambush")]
        [TestCase("Diko", FullMutantStyle.ShoulderCheck, "Diko Limp", "Diko Shoulder Check")]
        [TestCase("Murat", FullMutantStyle.Backhand, "Murat Chase", "Murat Backhand")]
        [TestCase("Temuri", FullMutantStyle.AxeChop, "Temur Chase", "Temur Chop")]
        [TestCase("Nini", FullMutantStyle.HeadSweep, "Nini Arc", "Nini Head Sweep")]
        [TestCase("Lasha", FullMutantStyle.Ram, "Lasha Corner", "Lasha Ram")]
        [TestCase("Guram", FullMutantStyle.Barrier, "Guram Shuffle", "Guram Barrier")]
        [TestCase("Dionise", FullMutantStyle.Prediction, "Dionise Trace", "Dionise Thrust")]
        [TestCase("Bidzina Chkonia", FullMutantStyle.Deal, "Bidzina Shuffle", "Bidzina Quick Deal")]
        [TestCase("Butcher", FullMutantStyle.Crush, "Pavle Wild Run", "Pavle Crush")]
        [TestCase("Jana", FullMutantStyle.Embrace, "Jana Aisle", "Jana Embrace")]
        public void Suspect_UsesExpectedMutantRigAndClips(string name, FullMutantStyle style,
            string chase, string attack)
        {
            var data = AssetDatabase.LoadAssetAtPath<SuspectData>(
                $"Assets/_GoodCopBadCop/_Data/Suspects/Suspect Datas/{name}.asset");
            Assert.AreEqual(style, data.fullMutantStyle);
            var suspect = data.CharacterPrefab;
            Assert.AreEqual(data, suspect.Data);
            var mutant = (GameObject)new SerializedObject(suspect)
                .FindProperty("_mutatedVersion").objectReferenceValue;
            var animator = mutant.GetComponentInChildren<Animator>(true);
            var controller = (AnimatorOverrideController)animator.runtimeAnimatorController;
            Assert.IsTrue(animator.avatar.isHuman);
            // Some suspects use the same chase clip in both locomotion slots.
            var run = controller.animationClips.Distinct().Single(clip => clip.name == chase);
            var strike = controller.animationClips.Single(clip => clip.name == attack);
            Assert.IsTrue(run.humanMotion && run.isLooping);
            Assert.IsTrue(strike.humanMotion && !strike.isLooping);
            Assert.AreEqual(new FullMutantAttack(style).Duration, strike.length, 0.001f);
            if (style == FullMutantStyle.HugSlap || style == FullMutantStyle.FaceGrab ||
                style == FullMutantStyle.ClingBite || style == FullMutantStyle.PulseJab ||
                style == FullMutantStyle.DoubleSwipe || style == FullMutantStyle.LongArmSwipe ||
                style == FullMutantStyle.OverheadSwing || style == FullMutantStyle.ScalpelSlash ||
                style == FullMutantStyle.SalonSnip || style == FullMutantStyle.BeePursuit ||
                style == FullMutantStyle.Pounce || style == FullMutantStyle.AirborneLunge ||
                style == FullMutantStyle.RunningHook)
            {
                Assert.AreSame(run, controller["Walking"]);
                Assert.AreSame(run, controller["Zombie run"]);
                Assert.AreSame(strike, controller["Attack"]);
            }
            if (style == FullMutantStyle.AirborneLunge)
            {
                var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
                try
                {
                    var root = (GameObject)Object.Instantiate(animator.gameObject, scene);
                    root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    root.transform.localScale = animator.transform.lossyScale;
                    root.SetActive(true);
                    var rig = root.GetComponent<Animator>();
                    rig.Rebind();
                    var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    var face = skins.Single(r => r.name == "Cube.001");
                    var mouth = skins.Single(r => r.name == "Maw");
                    var wing = root.GetComponentsInChildren<Transform>(true).Single(t => t.name == "Bone.R");
                    run.SampleAnimation(root, 0f);
                    var rest = wing.localRotation;
                    Assert.Zero(mouth.GetBlendShapeWeight(0));
                    Assert.Greater(rig.GetBoneTransform(HumanBodyBones.LeftFoot).position.y, 0.3f);
                    strike.SampleAnimation(root, 22f / 30f);
                    Assert.Greater(Quaternion.Angle(rest, wing.localRotation), 5f);
                    Assert.AreEqual(100f, face.GetBlendShapeWeight(0), 0.1f);
                    Assert.AreEqual(100f, mouth.GetBlendShapeWeight(0), 0.1f);
                    Assert.Less(rig.GetBoneTransform(HumanBodyBones.RightHand).position.y, 2.4f);
                    strike.SampleAnimation(root, 55f / 30f);
                    Assert.Zero(face.GetBlendShapeWeight(0));
                    Assert.Zero(mouth.GetBlendShapeWeight(0));
                }
                finally
                {
                    UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                }
            }
            if (style == FullMutantStyle.Pounce)
            {
                var bones = animator.GetComponentsInChildren<Transform>(true)
                    .Where(t => t.name == "Bone" || t.name == "Bone.001" || t.name == "Bone.002").ToArray();
                Assert.AreEqual(3, bones.Length);
                foreach (var bone in bones)
                {
                    string path = AnimationUtility.CalculateTransformPath(bone, animator.transform);
                    foreach (var clip in new[] { run, strike })
                        Assert.AreEqual(4, AnimationUtility.GetCurveBindings(clip).Count(binding =>
                            binding.path == path && binding.propertyName.StartsWith("m_LocalRotation.")));
                }
            }
            if (style == FullMutantStyle.BeePursuit)
            {
                var swarm = animator.GetComponent<EmzarSwarm>();
                Assert.IsNotNull(swarm);
                Assert.IsNotNull(swarm.buzz);
                Assert.AreEqual(3, swarm.bee.subMeshCount);
                Assert.AreEqual(3, swarm.materials.Length);
                Assert.IsTrue(swarm.materials.All(m => m != null && m.enableInstancing));
            }
            if (style == FullMutantStyle.SalonSnip)
            {
                var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
                try
                {
                    var rig = (GameObject)Object.Instantiate(animator.gameObject, scene);
                    rig.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    rig.transform.localScale = Vector3.one;
                    rig.SetActive(true);
                    rig.GetComponent<Animator>().Rebind();
                    foreach (string side in new[] { "Left", "Right" })
                    {
                        var tool = rig.GetComponentsInChildren<Transform>(true).Single(t => t.name == side + " Shears");
                        Assert.AreEqual("mixamorig:" + side + "ForeArm", tool.parent.name);
                        Assert.AreEqual(2, tool.childCount);
                        FullMutantAttack.ShearSegment(side == "Left", out var hinge, out var tip);
                        for (int frame = 23; frame <= 25; frame++)
                        {
                            strike.SampleAnimation(rig, frame / 30f);
                            var blade = tool.GetChild(0);
                            Assert.Less(Vector3.Distance(hinge, (blade.position + tool.GetChild(1).position) / 2f), 0.00002f);
                            Assert.Less(Vector3.Distance(tip, hinge + tool.forward * 0.005342f), 0.00002f);
                            Assert.AreEqual(frame == 23 ? 26f : frame == 24 ? 11f : 3f,
                                Quaternion.Angle(Quaternion.identity, blade.localRotation), 0.2f);
                        }
                    }
                }
                finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene); }
            }
            if (style == FullMutantStyle.OverheadSwing)
            {
                // The stock humanoid rest pose pulls her trailing arm into her dress.
                Assert.AreSame(AssetDatabase.LoadAssetAtPath<Avatar>(
                    "Assets/_GoodCopBadCop/_Models/nona mutated/Nona Mutant.asset"), animator.avatar);
                var shoulder = animator.avatar.humanDescription.skeleton.Single(b => b.name == "mixamorig:LeftShoulder");
                Assert.AreEqual(-0.0791f, shoulder.position.x, 0.001f);
            }
            if (style == FullMutantStyle.DoubleSwipe)
            {
                var arms = animator.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.name == "Body.001");
                Assert.AreEqual(6, arms.bones.Length);
                foreach (Transform bone in arms.bones)
                {
                    string path = AnimationUtility.CalculateTransformPath(bone, animator.transform);
                    foreach (var clip in new[] { run, strike })
                        Assert.IsTrue(AnimationUtility.GetCurveBindings(clip).Any(binding => binding.path == path));
                }
            }
            if (style == FullMutantStyle.AxeChop)
            {
                var draw = data.drawAttackController;
                Assert.AreSame(controller.runtimeAnimatorController, draw.runtimeAnimatorController);
                var clip = draw.animationClips.Single(c => c.name == "Temur Draw");
                Assert.GreaterOrEqual(clip.length, FullMutantAttack.DrawDuration);
                Assert.IsTrue(clip.humanMotion && !clip.isLooping);
                Assert.IsNotNull(animator.transform.Find("Wood Axe").GetComponent<MeshFilter>().sharedMesh);
                Assert.IsTrue(controller.animationClips.Any(c => c.name == "Temur Ready"));
            }
            if (style == FullMutantStyle.Barrier)
            {
                var advance = data.forwardAttackController;
                Assert.AreSame(controller.runtimeAnimatorController, advance.runtimeAnimatorController);
                Assert.AreSame(run, advance["Zombie run"]);
                Assert.AreEqual("Guram Advance", advance["Attack"].name);
                Assert.AreEqual(new FullMutantAttack(FullMutantStyle.Advance).Duration, advance["Attack"].length, 0.001f);
            }
            if (style == FullMutantStyle.Deal)
            {
                var delayed = data.delayedAttackController;
                Assert.AreSame(controller.runtimeAnimatorController, delayed.runtimeAnimatorController);
                Assert.AreSame(run, delayed["Zombie run"]);
                Assert.AreEqual("Bidzina Late Deal", delayed["Attack"].name);
                Assert.AreEqual(new FullMutantAttack(style, true).Duration, delayed["Attack"].length, 0.001f);
            }
            Assert.IsNotNull(new SerializedObject(suspect.GetComponent<MutantEnemy>())
                .FindProperty("attackHitbox").objectReferenceValue);
        }
    }
}
