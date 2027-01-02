using GoodCopBadCop.Enemies;
using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // The station uses the attendant's existing controller and retargeted humanoid strikes.
    public sealed class OperatorKit : ScriptableObject
    {
        public AnimatorOverrideController Shoulder, Sweep, Grab;
        public GameObject Growth, Viscera;
        public AudioClip Snap, Feedback, Creak, Lash, Smash, Glass;
        public Material Cable, Tissue;

        internal static Vector3 Contact(Transform actor, FullMutantAttack strike, float age)
        {
            if (strike.Lashes) return actor.position + actor.rotation * strike.SweepPosition(age);
            float u = Mathf.InverseLerp(strike.ContactTime, strike.SweepEnd, age);
            return actor.position + actor.forward * (1.1f + .86f * u) + Vector3.up * 1.62f - actor.right * .19f;
        }

        public static float Health(int team) => 420 + 175 * (Mathf.Clamp(team, 1, 4) - 1);
        public const float WalkSpeed = 1.5f;
        public static FullMutantStyle Move(int index, bool ruptured = false) =>
            ruptured ? FullMutantStyle.OperatorLash : (index & 1) == 0
                ? FullMutantStyle.ShoulderCheck : FullMutantStyle.ClingBite;

        internal static void BindAttack(Animator rig, FullMutantStyle move)
        {
            var kit = Resources.Load<OperatorKit>("OperatorKit");
            if (!kit) return;
            var controller = move == FullMutantStyle.ShoulderCheck ? kit.Shoulder :
                move == FullMutantStyle.OperatorLash ? kit.Sweep : kit.Grab;
            if (controller && rig.runtimeAnimatorController != controller)
                rig.runtimeAnimatorController = controller;
        }
    }
}
