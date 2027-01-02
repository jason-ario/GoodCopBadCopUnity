using GoodCopBadCop.Enemies;
using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // The station uses the attendant's existing controller and retargeted humanoid strikes.
    public sealed class OperatorKit : ScriptableObject
    {
        public AnimatorOverrideController Shoulder, Sweep, Grab;
        public GameObject Growth, Viscera;
        public AudioClip Snap, Feedback, Creak;
        public Material Cable, Tissue;

        internal static Vector3 Contact(Transform actor, FullMutantAttack strike, float age)
        {
            float u = Mathf.InverseLerp(strike.ContactTime, strike.SweepEnd, age);
            if (!strike.Spins)
                return actor.position + actor.forward * (1.1f + .86f * u) + Vector3.up * 1.62f - actor.right * .19f;
            float angle = Mathf.Lerp(84, -224, u) * Mathf.Deg2Rad;
            float radius = 2.18f - .38f * Mathf.Cos(2 * Mathf.PI * u);
            return actor.position + (actor.right * Mathf.Sin(angle) + actor.forward * Mathf.Cos(angle)) * radius
                + Vector3.up * (1.44f + .21f * Mathf.Sin(angle));
        }

        public static float Health(int team) => 420 + 175 * (Mathf.Clamp(team, 1, 4) - 1);
        public static FullMutantStyle Move(int index) => (index % 3) switch
        {
            0 => FullMutantStyle.ShoulderCheck,
            1 => FullMutantStyle.WhipSpin,
            _ => FullMutantStyle.ClingBite
        };

        internal static void BindAttack(Animator rig, FullMutantStyle move)
        {
            var kit = Resources.Load<OperatorKit>("OperatorKit");
            if (!kit) return;
            var controller = move == FullMutantStyle.ShoulderCheck ? kit.Shoulder :
                move == FullMutantStyle.WhipSpin ? kit.Sweep : kit.Grab;
            if (controller && rig.runtimeAnimatorController != controller)
                rig.runtimeAnimatorController = controller;
        }
    }
}
