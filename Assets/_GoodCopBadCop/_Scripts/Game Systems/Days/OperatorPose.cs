using UnityEngine;
using static UnityEngine.HumanBodyBones;

namespace GoodCopBadCop.Broadcast
{
    // Temporary humanoid pose, layered after locomotion until the restraints snap.
    public sealed class OperatorPose : MonoBehaviour
    {
        private Animator _rig;
        private Vector3 _hips;
        private AnimatorCullingMode _original;
        private Transform _harness;
        private Vector3 _strapPosition;
        private Quaternion _strapRotation;
        private float _alert;
        private SkinnedMeshRenderer _skin;
        private Mesh _restMesh, _speechMesh;
        private int _jaw;
        private float _opening;

        private void OnEnable()
        {
            _rig = GetComponentInChildren<Animator>();
            if (_rig == null || !_rig.isHuman) { enabled = false; return; }
            _original = _rig.cullingMode;
            _rig.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            _hips = Bone(Hips).localPosition;
            BindGrin();
            _harness = transform.Find("Chair restraints");
            if (_harness)
            {
                _strapPosition = _harness.localPosition;
                _strapRotation = _harness.localRotation;
                _harness.gameObject.SetActive(true);
            }
        }

        private Transform Bone(HumanBodyBones id) => _rig.GetBoneTransform(id);

        private void LateUpdate()
        {
            var shift = ShiftManager.Instance;
            if (!shift || !shift.IsSpawned) return;
            Perform(shift.Broadcast, shift.NetworkManager.ServerTime.Time, Time.deltaTime);
            Speak(shift.StudioVoiceLevel, Time.deltaTime);
        }

        private void BindGrin()
        {
            _skin = _rig.GetComponentInChildren<SkinnedMeshRenderer>();
            _restMesh = _skin.sharedMesh;
            var head = Bone(Head);
            int index = System.Array.IndexOf(_skin.bones, head);
            if (index < 0 || !_restMesh.isReadable) return;

            // The imported grin is already open. Rotate the lower teeth and chin
            // toward the upper row around a hinge behind the cheek. Pin both corners.
            var toHead = Matrix4x4.Scale(head.lossyScale) * _restMesh.bindposes[index];
            var toMesh = toHead.inverse;
            var hinge = new Vector3(0, .093f, .036f);
            var close = Quaternion.Euler(-16, 0, 0);
            var offsets = _restMesh.vertices;
            for (int i = 0; i < offsets.Length; i++)
            {
                var p = toHead.MultiplyPoint3x4(offsets[i]);
                float x = Mathf.Abs(p.x);
                float seam = .046f + .54f * x;
                float jaw = Mathf.SmoothStep(1, 0, Mathf.InverseLerp(seam, seam + .034f, p.y));
                jaw *= Mathf.SmoothStep(1, 0, Mathf.InverseLerp(.045f, .14f, x));
                jaw *= Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.087f, .17f, p.z));
                jaw *= Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-.09f, -.025f, p.y));
                var lever = p - hinge;
                offsets[i] = toMesh.MultiplyVector(close * lever - lever) * jaw;
            }
            _speechMesh = Instantiate(_restMesh);
            _jaw = _speechMesh.blendShapeCount;
            _speechMesh.AddBlendShapeFrame("Clenched grin", 100, offsets, null, null);
            _skin.sharedMesh = _speechMesh;
        }

        private void Speak(float level, float delta)
        {
            if (!_speechMesh) return;
            float speed = level > _opening ? 24 : 13;
            _opening = Mathf.Lerp(_opening, level, 1 - Mathf.Exp(-speed * delta));
            _skin.SetBlendShapeWeight(_jaw, 100 * (1 - _opening));
        }

        private static float Pulse(float time, float start, float peak, float end) =>
            Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, peak, time)) *
            Mathf.SmoothStep(1, 0, Mathf.InverseLerp(peak, end, time));

        private void Perform(RadioState state, double time, float delta)
        {
            int beat = NewsReceiver.Beat(state, time);
            float t = (float)(time % NewsReceiver.BeatSeconds);
            bool speaking = NewsReceiver.Speaking(state, beat);
            _alert = Mathf.MoveTowards(_alert, speaking ? 1 : 0, delta * (speaking ? 5 : 1.6f));
            float focus = Mathf.SmoothStep(0, 1, _alert);
            float breath = Mathf.Sin((float)time * 2.7f);
            float strain = state.Repeating && beat >= 3 ? (beat - 2) / 3f : .12f;
            float brace = Pulse(t, .18f, .47f, .62f);
            float pull = Pulse(t, .46f, .61f, 1.46f);
            // Catch twice on "op– open", then let the weight fall back into the belts.
            if (state.Repeating && beat == 5)
                pull = Pulse(t, .46f, .56f, .81f) + Pulse(t, .77f, .87f, 1.65f);
            float effort = focus * strain * (pull - .38f * brace);
            int connections = (state.Correct(0) ? 1 : 0) + (state.Correct(1) ? 1 : 0) + (state.Correct(2) ? 1 : 0);
            if (connections > 0)
            {
                float tension = connections / 3f;
                effort += tension * (.3f + .9f * Mathf.Pow(Mathf.Max(0, Mathf.Sin((float)time * 5)), 4));
            }
            float heave = 0f;
            if (state.Fighting)
            {
                float release = (float)(time - state.BreakAt);
                // Wrists stay on the rails. Load one shoulder against the belt,
                // catch a breath, then lean over the knees to break free.
                heave = .58f * Pulse(release, -2.86f, -2.17f, -1.77f)
                      + .37f * Pulse(release, -1.57f, -1.33f, -1f)
                      + Pulse(release, -.89f, -.13f, .42f);
                effort = 1.55f * heave;
                breath = 0;
            }
            float shake = effort * Mathf.Sin((float)time * 35f) * (state.Fighting ? .32f : 1f);
            // The backrest holds the spine and neck upright even between lines.
            // The broadcast rhythm reads through the shoulders and restrained hands.
            float accent = focus * (Pulse(t, .06f, .22f, .52f) + .6f * Pulse(t, 1.1f, 1.28f, 1.65f));
            Bone(Hips).position = transform.position + transform.up * 1.07f - transform.forward * .055f;
            SetFacing(Hips, 0, 0, 0);
            SetFacing(Spine, -5, 0, 0);
            SetFacing(Chest, -5 + .45f * breath + 5 * heave, -4 * heave, 0);
            SetFacing(UpperChest, -5 + .55f * breath + effort + 7 * heave, -6 * heave, .7f * effort);
            SetFacing(Neck, 8 * heave, -6, 0);
            SetFacing(Head, -3 + 1.7f * accent - 2 * effort + 14 * heave, -10 - 4 * focus + shake, .5f * shake);

            // Keep both soles planted as the shoulders fight the upper belt.
            Aim(LeftUpperLeg, LeftLowerLeg, new Vector3(-.08f, -.12f, 1));
            Aim(RightUpperLeg, RightLowerLeg, new Vector3(.11f, -.12f, 1));
            Aim(LeftLowerLeg, LeftFoot, Vector3.down);
            Aim(RightLowerLeg, RightFoot, Vector3.down);
            Aim(LeftFoot, LeftToes, new Vector3(-.1f, -.42f, 1));
            Aim(RightFoot, RightToes, new Vector3(.18f, -.42f, 1));
            PinArm(true, effort + .25f * accent, shake);
            PinArm(false, .8f * effort + .2f * accent, -shake);

            float rock = state.Rock(time);
            var tilt = Quaternion.AngleAxis(rock, transform.forward);
            var lift = Vector3.up * (.36f * Mathf.Abs(Mathf.Sin(rock * Mathf.Deg2Rad)));
            var hips = Bone(Hips);
            hips.position = transform.position + tilt * (hips.position - transform.position) + lift;
            hips.rotation = tilt * hips.rotation;
            Bone(Head).rotation = Quaternion.AngleAxis(-.35f * state.Rock(time + .11), transform.forward) * Bone(Head).rotation;
            if (_harness)
            {
                _harness.position = transform.position + tilt * transform.TransformVector(_strapPosition) + lift;
                _harness.rotation = tilt * transform.rotation * _strapRotation;
            }
        }

        private void PinArm(bool left, float tension, float shake)
        {
            float side = left ? -1 : 1;
            var upper = Bone(left ? LeftUpperArm : RightUpperArm);
            var elbow = Bone(left ? LeftLowerArm : RightLowerArm);
            var wrist = Bone(left ? LeftHand : RightHand);
            Aim(left ? LeftShoulder : RightShoulder, left ? LeftUpperArm : RightUpperArm,
                new Vector3(side, -.15f + .12f * tension, 0));

            // Two-bone reach with the elbow pointing down and slightly out.
            var target = transform.position + transform.rotation * new Vector3(side * RailX, 1.405f, .30f);
            var reach = target - upper.position;
            float arm = (elbow.position - upper.position).sqrMagnitude;
            float forearm = (wrist.position - elbow.position).sqrMagnitude;
            float along = (arm - forearm + reach.sqrMagnitude) / (2 * reach.magnitude);
            var pole = Vector3.ProjectOnPlane(transform.rotation * new Vector3(side * .27f, -1, -1), reach).normalized;
            var bend = reach.normalized * along + pole * Mathf.Sqrt(Mathf.Max(0, arm - along * along));
            upper.rotation = Quaternion.FromToRotation(elbow.position - upper.position, bend) * upper.rotation;
            elbow.rotation = Quaternion.FromToRotation(wrist.position - elbow.position, target - elbow.position) * elbow.rotation;

            // Use the knuckles to turn both palms down despite mirrored bone axes.
            var middle = Bone(left ? LeftMiddleProximal : RightMiddleProximal);
            var index = Bone(left ? LeftIndexProximal : RightIndexProximal);
            var pinky = Bone(left ? LeftLittleProximal : RightLittleProximal);
            var fingers = middle.position - wrist.position;
            var palm = Quaternion.LookRotation(fingers, Vector3.Cross(fingers, (pinky.position - index.position) * side));
            var grip = transform.rotation * Quaternion.Euler(-15 - 6 * tension + 2 * shake, -side * 4, 0);
            wrist.rotation = grip * Quaternion.Inverse(palm) * wrist.rotation;
        }

        private void SetFacing(HumanBodyBones id, float pitch, float yaw, float roll)
        {
            Bone(id).rotation = transform.rotation * Quaternion.Euler(pitch, yaw, roll);
        }

        private void Aim(HumanBodyBones from, HumanBodyBones to, Vector3 direction)
        {
            var bone = Bone(from);
            bone.rotation = Quaternion.FromToRotation(Bone(to).position - bone.position,
                transform.TransformDirection(direction)) * bone.rotation;
        }

        private const float RailX = .41f;

        private void OnDisable()
        {
            if (_speechMesh)
            {
                if (_skin && _skin.sharedMesh == _speechMesh) _skin.sharedMesh = _restMesh;
                Destroy(_speechMesh);
            }
            if (_harness) _harness.gameObject.SetActive(false);
            if (_rig == null || !_rig.isHuman) return;
            Bone(Hips).localPosition = _hips;
            _rig.cullingMode = _original;
        }
    }
}
