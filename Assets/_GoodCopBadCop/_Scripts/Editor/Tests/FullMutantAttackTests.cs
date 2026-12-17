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
        public void UnconfiguredSuspect_UsesExistingAttack()
        {
            Assert.IsFalse(default(FullMutantAttack).Enabled);
        }

        [Test]
        public void Crush_StaysPlantedAndAllowsRetreat()
        {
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
        public void Backhand_ServerPathMatchesMutantKnuckles()
        {
            var attack = new FullMutantAttack(FullMutantStyle.Backhand);
            const string dir = "Assets/_GoodCopBadCop/_Models/Murat Mutated/";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(dir + "Murat Backhand.anim");
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                var root = (GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(dir + "Untitled.fbx"), scene);
                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                root.transform.localScale = Vector3.one;
                var animator = root.GetComponent<Animator>();
                animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(
                    "Assets/_GoodCopBadCop/_Animators/Mutant Versions/Murat Mutant.overrideController");
                animator.applyRootMotion = false;
                animator.Rebind();
                var hand = animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
                for (int f = 19; f <= 21; f++)
                {
                    float t = f / 30f;
                    clip.SampleAnimation(root, t);
                    Assert.Less(Vector3.Distance(hand.position, attack.SweepPosition(t)), 0.01f);
                }
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }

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
            // Temur keeps the two-handed grip in both walk and run slots.
            var run = controller.animationClips.Distinct().Single(clip => clip.name == chase);
            var strike = controller.animationClips.Single(clip => clip.name == attack);
            Assert.IsTrue(run.humanMotion && run.isLooping);
            Assert.IsTrue(strike.humanMotion && !strike.isLooping);
            Assert.AreEqual(new FullMutantAttack(style).Duration, strike.length, 0.001f);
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
