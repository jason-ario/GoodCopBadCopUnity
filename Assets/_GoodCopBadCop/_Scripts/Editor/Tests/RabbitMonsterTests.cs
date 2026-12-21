using GoodCopBadCop.Enemies;
using NUnit.Framework;
using FIMSpace.FProceduralAnimation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GoodCopBadCop.Editor.Tests
{
    public sealed class RabbitMonsterTests
    {
        [Test]
        public void LeapLocksBeforeLaunchAndLandsAtImpact()
        {
            Assert.Zero(RabbitMonster.Flight(.48f, true));
            Assert.AreEqual(.5f, RabbitMonster.Flight(.76f, true), .001f);
            Assert.AreEqual(1, RabbitMonster.Flight(1.04f, true), .001f);
            Assert.AreEqual(1, RabbitMonster.Flight(2, true));
        }

        [Test]
        public void CrouchLowersHipSocketsWhileAnklesStayPlanted()
        {
            const string path = "Assets/_GoodCopBadCop/_Prefabs/Monsters/Rabbit Monster.prefab";
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path), scene);
                var legs = root.GetComponent<LegsAnimator>();
                Assert.IsTrue(legs.IsSetupValid());
                Assert.AreEqual(2, legs.Legs.Count);
                var pose = root.GetComponent<RabbitPose>();
                pose.BindSkeleton();
                pose.Sample(RabbitMonster.Move.Idle, 1, false, 1);
                var left = legs.Legs[0];
                var right = legs.Legs[1];
                Vector3 footL = left.BoneEnd.position, footR = right.BoneEnd.position;
                Vector3 hip = left.BoneStart.parent.position;
                Vector3 knee = left.BoneStart.position;
                pose.Sample(RabbitMonster.Move.Leap, .36f, false, 1);
                Assert.Less(left.BoneStart.parent.position.y, hip.y - .6f);
                Assert.Greater(Vector3.Dot(left.BoneStart.position - knee, root.transform.forward), .15f);
                Assert.Less(Vector3.Distance(footL, left.BoneEnd.position), .015f);
                Assert.Less(Vector3.Distance(footR, right.BoneEnd.position), .015f);
                pose.Sample(RabbitMonster.Move.Slash, .425f, false, 1);
                Assert.Less(Vector3.Distance(footL, left.BoneEnd.position), .015f);
                Assert.Greater(right.BoneEnd.position.y, footR.y + .06f);
                pose.Sample(RabbitMonster.Move.Backhand, .425f, false, 1);
                Assert.Less(Vector3.Distance(footR, right.BoneEnd.position), .015f);
                Assert.Greater(left.BoneEnd.position.y, footL.y + .06f);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [Test]
        public void LookAnimatorUsesTheHeadAndNeckAfterTheBasePose()
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_GoodCopBadCop/_Prefabs/Monsters/Rabbit Monster.prefab");
            var look = root.GetComponent<FIMSpace.FLook.FLookAnimator>();
            Assert.AreEqual(root.transform, look.BaseTransform);
            Assert.AreEqual("Bone.003", look.LeadBone.name);
            Assert.AreEqual(look.LeadBone.parent, look.LookBones[1].Transform);
            Assert.IsNull(look.ObjectToFollow);
            Assert.Zero(look.LookAnimatorAmount);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LockedStrikeCanBeDodged(bool leap)
        {
            bool Hits(Vector3 point) => RabbitMonster.InReach(point, Vector3.forward, leap);
            Assert.IsTrue(Hits(Vector3.forward * 1.5f));
            Assert.IsFalse(Hits(Vector3.back));
            Assert.IsFalse(Hits(Vector3.right));
            Assert.IsFalse(Hits(Vector3.forward * 2.75f));
            Assert.IsFalse(Hits(Vector3.forward + Vector3.up * 2));
        }
    }
}
