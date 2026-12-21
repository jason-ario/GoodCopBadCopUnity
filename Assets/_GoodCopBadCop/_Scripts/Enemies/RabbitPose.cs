using UnityEngine;
using FIMSpace.FProceduralAnimation;
using RabbitMove = GoodCopBadCop.Enemies.RabbitMonster.Move;

namespace GoodCopBadCop.Enemies
{
    // Generic FBX rig. Animate in character space so the two asymmetric arms
    // can follow the same claw path despite their different lengths and rolls.
    public sealed class RabbitPose : MonoBehaviour
    {
        private Transform[] bones = new Transform[44];
        private Quaternion[] rest = new Quaternion[44];
        private Quaternion[] bind = new Quaternion[44];
        private Vector3[] anchors = new Vector3[44];
        private float idleWeight;
        private Transform pelvis;
        private LegsAnimator legs;
        private Vector3 pelvisRest;

        private void Awake() => BindSkeleton();

        public void BindSkeleton()
        {
            foreach (var bone in GetComponentsInChildren<Transform>())
            {
                int i = 0;
                if (bone.name != "Bone" && (!bone.name.StartsWith("Bone.") ||
                    !int.TryParse(bone.name.Substring(5), out i) || i < 0 || i >= bones.Length)) continue;
                bones[i] = bone;
                rest[i] = bone.localRotation;
                bind[i] = Quaternion.Inverse(transform.rotation) * bone.rotation;
                anchors[i] = transform.InverseTransformPoint(bone.position);
            }
            // Spine and both hip sockets are siblings in this FBX.
            legs = GetComponent<LegsAnimator>();
            pelvis = bones[0].parent;
            pelvisRest = transform.InverseTransformPoint(pelvis.position);
        }

        private void Bend(int index, float x, float y = 0, float z = 0)
        {
            Transform bone = bones[index];
            Quaternion frame = Quaternion.Inverse(bone.parent.rotation) * transform.rotation;
            bone.localRotation = frame * Quaternion.Euler(x, y, z) * Quaternion.Inverse(frame) * rest[index];
        }

        private static float Ease(float from, float to, float time) =>
            Mathf.SmoothStep(0, 1, Mathf.InverseLerp(from, to, time));

        private static float Pulse(float time, float start, float peak, float release, float end) =>
            Ease(start, peak, time) - Ease(release, end, time);

        // Solve the elbow or hock in the pole plane, after posing the thigh.
        private void Reach(int root, int hinge, int tip, Vector3 goal, Vector3 pole)
        {
            Transform a = bones[root], b = bones[hinge], c = bones[tip];
            a.localRotation = rest[root];
            b.localRotation = rest[hinge];
            Vector3 delta = transform.TransformPoint(goal) - a.position;
            float upper = (b.position - a.position).magnitude;
            float lower = (c.position - b.position).magnitude;
            float d = Mathf.Clamp(delta.magnitude, Mathf.Abs(upper - lower) + .01f, upper + lower - .012f);
            Vector3 axis = delta.normalized;
            Vector3 side = Vector3.ProjectOnPlane(transform.TransformDirection(pole), axis).normalized;
            float along = (upper * upper - lower * lower + d * d) / (2 * d);
            float across = Mathf.Sqrt(Mathf.Max(0, upper * upper - along * along));
            a.rotation = Quaternion.FromToRotation(b.position - a.position, axis * along + side * across) * a.rotation;
            b.rotation = Quaternion.FromToRotation(c.position - b.position, delta - (b.position - a.position)) * b.rotation;
        }

        internal static float HeelPivot(float age) => Pulse(age, .21f, .425f, .52f, .97f);

        private void Leg(int thigh, float side, float flex, float air, float trailing, float pivot, float fall)
        {
            int foot = thigh + 3;
            // The hip sockets do not inherit the spine roll. Release both IK
            // targets and roll the whole chain with the torso on death.
            Bend(thigh - 1, 0, 0, 87 * fall);
            if (fall > 0)
            {
                Bend(thigh, -flex - 18 * fall, side * 12 * fall);
                for (int i = thigh + 1; i <= foot; ++i) bones[i].localRotation = rest[i];
                return;
            }
            // The knee travels forward and out while the hock folds backwards.
            // Give the two feet slightly different timing when tucked in flight.
            Bend(thigh, -flex - air * (27 + side * 6) + 16 * trailing, 0, side * flex * .22f);
            Vector3 goal = anchors[foot] + new Vector3(side * .11f * air,
                air * (.48f + side * .08f), -trailing * .59f + air * .28f);

            // Pivot the trailing heel around the ball of the foot on a rake.
            Quaternion roll = Quaternion.Euler(39 * trailing + 17 * pivot,
                side * (7 * air - 14 * pivot), 0);
            Vector3 toe = new Vector3(0, -anchors[foot].y, .38f);
            if (pivot > 0)
            {
                // Use the terrain solution from the last grounded frame when
                // transferring control of this foot from the plugin to the pose.
                if (legs && legs.LegsInitialized)
                {
                    var leg = legs.Legs[side < 0 ? 0 : 1];
                    if (leg.RaycastHitted)
                    {
                        goal.y = transform.InverseTransformPoint(leg.ankleAlignedOnGroundHitWorldPos).y;
                        Vector3 normal = transform.InverseTransformDirection(leg.LastGroundHit.normal);
                        roll = Quaternion.FromToRotation(Vector3.up, normal) * roll;
                    }
                }
                goal += toe - roll * toe;
            }
            Vector3 toFoot = goal - transform.InverseTransformPoint(bones[thigh + 1].position);
            Vector3 pole = Vector3.Cross(Vector3.right, toFoot);
            Reach(thigh + 1, thigh + 2, foot, goal, pole);
            bones[foot].rotation = transform.rotation * roll * bind[foot];
        }

        public void Sample(RabbitMove move, float age, bool tracking, float clock)
        {
            bool leap = move == RabbitMove.Leap;
            bool jumping = leap || move == RabbitMove.Bound;
            bool slashing = move == RabbitMove.Slash || move == RabbitMove.Backhand;
            float lead = move == RabbitMove.Slash ? 1 : move == RabbitMove.Backhand ? -1 : 0;
            float launch = leap ? .48f : .1f;
            float end = leap ? 1.04f : .46f;
            float flight = RabbitMonster.Flight(age, leap);
            float air = jumping ? Mathf.Sin(flight * Mathf.PI) : 0;
            float trail = jumping ? Pulse(flight, 0, .23f, .36f, .92f) : 0;
            float load = jumping ? Pulse(age, 0, launch * .68f, launch * .8f, launch + .055f) : 0;
            float land = jumping ? Pulse(age, end - .045f, end + .055f, end + .065f, leap ? 1.49f : .6f) : 0;
            float squat = load * (leap ? 1 : .39f) + land * (leap ? .76f : .34f);
            float wind = slashing ? Ease(0, .285f, age) : 0;
            float cut = Ease(.285f, .52f, age);
            float recover = Ease(.59f, 1.13f, age);
            float twist = lead * (51 * wind - 113 * Ease(.23f, .47f, age) + 62 * Ease(.53f, 1.02f, age));
            float drive = slashing ? HeelPivot(age) : 0;
            float tense = slashing ? Pulse(age, 0, .22f, .25f, .4f) : 0;
            float strike = leap ? Pulse(age, .61f, .91f, 1.14f, 1.6f) : 0;
            float rake = Ease(.9f, 1.17f, age);
            float hurt = move == RabbitMove.Hurt ? Pulse(age, 0, .075f, .095f, .48f) : 0;
            float recoil = move == RabbitMove.Hurt ? Pulse(age, .13f, .4f, .44f, .68f) : 0;
            float fall = move == RabbitMove.Dead ? Ease(0, .65f, age) : 0;
            float still = 1 - fall;

            idleWeight = Mathf.MoveTowards(idleWeight, move == RabbitMove.Idle && !tracking ? 1 : 0,
                7 * Time.deltaTime);
            float beat = Mathf.Repeat(clock, 7.63f);
            float Jerk(float start) => idleWeight * Pulse(beat, start, start + .054f, start + .1f, start + .25f);
            float spasm = Jerk(.41f) + .88f * Jerk(.68f) + Jerk(5.82f) + .63f * Jerk(6.21f);
            float cant = idleWeight * (Pulse(beat, .69f, .76f, 2, 2.5f) - .86f * Pulse(beat, 4, 4.08f, 4.69f, 4.88f));
            float twitch = Jerk(.28f) + Jerk(3.94f) + Jerk(6.06f);
            float breath = (Mathf.Sin(clock * 4.6f) + .25f * Mathf.Sin(clock * 9.2f)) * (1 - Mathf.Abs(cant)) * still;
            float shiver = Mathf.Sin(clock * 39) * (.44f + spasm + .85f * tense) * still;

            float sway = still * Mathf.Sin(clock * 2.35f) * (1 - Mathf.Max(air, squat)) * (1 - drive);
            float sink = still * (.11f - .044f * breath + .03f * spasm);
            float shift = lead * (.14f * tense - .16f * drive);
            float coil = .73f * squat + .29f * drive + .21f * tense + .12f * recoil;
            pelvis.position = transform.TransformPoint(pelvisRest + new Vector3(
                shift + .05f * sway, -sink - coil - 1.54f * fall,
                .14f * drive - .19f * squat - .12f * hurt));
            // Hips initiate the reversal before the chest and arm finish the cut.
            float hipTurn = lead * (12 * tense - 15 * drive);
            Bend(0, -9 * hurt, hipTurn, 87 * fall);
            Bend(1, 6 + 25 * squat + 13 * air + 17 * drive - 24 * hurt + 12 * recoil + 2 * breath,
                twist * .64f, -14 * hurt + 8 * spasm - 9 * lead * drive);
            Bend(2, 7 * squat + 7 * strike - 8 * hurt - 9 * tense, twist * .36f, 4 * cant);

            float flex = 86 * sink + 49 * squat + 13 * tense + 14 * drive + 10 * recoil;
            float bias = 2.8f * sway + lead * (9 * tense - 11 * drive);
            Leg(5, -1, flex - bias, air, trail, lead < 0 ? drive : 0, fall);
            Leg(10, 1, flex + bias, air, trail, lead > 0 ? drive : 0, fall);
            Arm(15, -1);
            Arm(26, 1);

            // Look Animator layers the actual player gaze over this idle scan.
            float yaw = idleWeight * 15 * Mathf.Sin(clock * 1.2f);
            Bend(3, -15 * spasm - 25 * squat - 17 * air - 21 * hurt + shiver,
                yaw + 28 * cant - .74f * twist - hipTurn, 18 * hurt - 27 * cant + shiver - 7 * drive * lead);
            float whip = -31 * trail - 16 * load + 26 * land + 19 * hurt - 13 * tense + 17 * drive;
            Bend(37, whip + 22 * twitch, 0, 7 * breath);
            Bend(41, whip - 5 * breath, 0, -19 * spasm);
            Bend(38, -whip * .39f + 11 * spasm, -twist * .36f, 8 * twitch);
            Bend(42, -whip * .48f - 9 * twitch, -twist * .43f, -9 * spasm);
            Bend(39, 7 * breath - 14 * land, twist * .22f);
            Bend(43, -6 * breath - 11 * land, twist * .3f);

            void Arm(int shoulder, float side)
            {
                bool attacking = side == lead;
                Vector3 wrist = new Vector3(side * (.62f + .055f * breath), 1.35f + .13f * side + .18f * spasm,
                    .47f + .09f * breath);
                Vector3 claw = new Vector3(-side * .18f, -1, .28f + spasm * .68f);
                float spread = 0;
                if (attacking)
                {
                    // Bring the elbow behind the ribs, whip the open hand across
                    // the eye line and let the wrist trail the shoulder on recoil.
                    Vector3 high = new Vector3(1.34f * side, 3.22f, .29f);
                    Vector3 across = new Vector3(-.94f * side, 1.03f, 1.02f);
                    Vector3 arc = Vector3.Lerp(high, across, cut);
                    arc.z += 1.48f * 4 * cut * (1 - cut);
                    arc.y -= .35f * Mathf.Sin(cut * Mathf.PI);
                    wrist = Vector3.Lerp(wrist, arc, wind * (1 - recover));
                    float flick = Ease(.29f, .47f, age);
                    claw = Vector3.Lerp(claw, new Vector3(side * (.53f - 1.48f * flick),
                        .48f - 1.34f * flick, 1.32f - .84f * flick), wind * (1 - recover));
                    spread = wind * (1 - recover);
                }
                else
                {
                    wrist += new Vector3(side * .54f, .47f, -.17f) * wind * (1 - recover);
                }

                wrist = Vector3.Lerp(wrist, new Vector3(side * .9f, .68f, -.19f), load);
                wrist = Vector3.Lerp(wrist, new Vector3(side * 1.21f, 2.24f, .74f), air);
                wrist = Vector3.Lerp(wrist, new Vector3(side * (.61f - .36f * rake),
                    2.94f - 2.13f * rake, 1.38f + .82f * Mathf.Sin(Mathf.PI * rake)), strike);
                claw = Vector3.Lerp(claw, new Vector3(-side * .23f, .32f - 1.23f * rake, 1), strike);
                wrist = Vector3.Lerp(wrist, new Vector3(side * 1.4f, 1.91f + side * .37f, -.27f), hurt);
                wrist = Vector3.Lerp(wrist, new Vector3(-1 + side * .35f, .21f, side * .83f), fall);
                Reach(shoulder, shoulder + 1, shoulder + 2, wrist, new Vector3(side, -.48f, -.85f));

                int finger = side < 0 ? 20 : 31;
                Transform hand = bones[shoulder + 2];
                hand.localRotation = rest[shoulder + 2];
                hand.rotation = Quaternion.FromToRotation(bones[finger + 2].position - hand.position,
                    transform.TransformDirection(claw)) * hand.rotation;
                float open = Mathf.Max(strike, spread);
                for (int j = 0; j < 3; j++)
                {
                    float curl = 12 + 9 * spasm + 5 * breath + 3 * j - 18 * open;
                    Bend(finger + 2 * j, -curl, 0, side * (j - 1) * (6 + 14 * open));
                    Bend(finger + 2 * j + 1, -curl * .78f);
                }
            }
        }
    }
}
