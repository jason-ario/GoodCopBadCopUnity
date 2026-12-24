using Unity.Netcode;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace GoodCopBadCop.Ambient
{
    /// <summary>
    /// Ambient farmer feeding run: limps to the hay stack, hugs a bale off the top, carries it through the fence gap to the
    /// manger in the pasture, sets it in, snaps the twine and fluffs the hay, wipes his brow and limps back for the next one.
    ///
    /// The schedule is a pure <see cref="FarmerChoresTimeline"/> evaluated from a shared clock (Netcode server time while
    /// online, level time offline), so every peer computes the same farmer pose, bale and manger hay locally with no RPCs,
    /// NetworkTransform or ownership, and late joiners land mid-chore in the right place.
    ///
    /// Chores drive the pose through a local playable. The NPC controller stays assigned because
    /// NetworkAnimator caches its parameters in Awake, including on late-joining peers.
    /// </summary>
    [DisallowMultipleComponent]
    public class FarmerHayChoresView : MonoBehaviour
    {
        const string StateIdle = "Idle";
        const string StateWalk = "Walk_Limp";
        const string StateCarry = "Walk_Carry";
        const string StatePickUp = "PickUp";
        const string StatePutDown = "PutDown";
        const string StateBreak = "BreakBale";
        const string StateWipeBrow = "WipeBrow";

        [Header("Farmer")]
        [Tooltip("Root that is moved and turned (e.g. /Suspect_Farmer).")]
        [SerializeField] Transform farmerRoot;
        [Tooltip("Humanoid Animator of the farmer model (e.g. Base Version/Farmer).")]
        [SerializeField] Animator farmerAnimator;
        [Tooltip("Controller with states Idle, Walk_Limp, Walk_Carry, PickUp, PutDown, BreakBale, WipeBrow.")]
        [SerializeField] RuntimeAnimatorController choresController;
        [SerializeField] AnimationClip pickUpClip;
        [SerializeField] AnimationClip putDownClip;
        [SerializeField] AnimationClip breakBaleClip;
        [SerializeField] AnimationClip wipeBrowClip;

        [Header("Layout")]
        [Tooltip("Top of the hay stack: bale bottom-centre. Forward = the way the farmer faces when lifting.")]
        [SerializeField] Transform pickSlot;
        [Tooltip("Inside the manger: bale bottom-centre on the manger floor. Forward = the way the farmer faces when feeding.")]
        [SerializeField] Transform dropSlot;
        [Tooltip("Waypoints walked from the stack to the manger (reversed on the way back), e.g. both sides of the fence gap.")]
        [SerializeField] Transform[] route = new Transform[0];
        [Tooltip("The carried bale. Its scale is the bale size.")]
        [SerializeField] Transform bale;
        [Tooltip("Loose hay box in the manger; its Y scale is the full pile height and it sits on the drop slot's floor.")]
        [SerializeField] Transform looseHay;

        [Header("Locomotion (model units are scaled by the farmer's size)")]
        [Tooltip("Foot travel speed of Walking.anim at speed 1, in model units per second (0.84 stride x 2 steps / 1.033 s).")]
        [SerializeField] float walkCycleSpeed = 1.62f;
        [SerializeField, Range(0.3f, 1.5f)] float limpAnimSpeed = 0.7f;
        [SerializeField, Range(0.3f, 1.5f)] float carryAnimSpeed = 0.6f;
        [SerializeField, Range(0.3f, 1f)] float turnAnimFactor = 0.75f;
        [SerializeField] float turnSpeed = 140f;
        [Tooltip("Horizontal distance from the farmer's feet to the bale centre when lifting/feeding, in model units (matches the AnimGen plans).")]
        [SerializeField] float standDistance = 0.333f;

        [Header("Timing")]
        [Tooltip("Seconds into the pick-up clip where the hands close on the bale.")]
        [SerializeField] float pickUpGrabTime = 1.05f;
        [Tooltip("Seconds into the put-down clip where the bale is let go into the manger.")]
        [SerializeField] float putDownReleaseTime = 1.0f;
        [Tooltip("Seconds into the break clip where the twine snaps and the bale starts falling apart.")]
        [SerializeField] float breakShrinkStart = 0.95f;
        [Tooltip("Seconds into the break clip where the bale is fully spread into the manger.")]
        [SerializeField] float breakShrinkEnd = 2.35f;
        [SerializeField] float restAfterTrip = 0.8f;
        [SerializeField] float crossFade = 0.25f;
        [Tooltip("Shifts the loop phase (seconds).")]
        [SerializeField] float phaseOffset = 0f;

        [Header("Bale and hay")]
        [Tooltip("Bale centre relative to the midpoint of both wrists, in the farmer's yaw frame and model units.")]
        [SerializeField] Vector3 carryOffset = new Vector3(0f, 0f, 0.027f);
        [SerializeField] float attachBlend = 0.18f;
        [Tooltip("Loose hay left in the manger right before the next delivery (0..1 of the full pile).")]
        [SerializeField, Range(0f, 1f)] float hayMinFill = 0.15f;

        FarmerChoresTimeline _timeline;
        PlayableGraph _graph;
        AnimatorControllerPlayable _chores;
        bool _originalRootMotion;
        Transform _leftHand, _rightHand;
        Collider _baleCollider;
        Renderer _baleRenderer;
        Vector3 _baleScale = Vector3.one, _hayScale = Vector3.one;
        int _lastSegment = -1;
        string _currentState;
        float _lastCycleTime = -1f;
        float _modelScale = 1f;
        float _cycleTime;

        public bool IsRunning => isActiveAndEnabled && _timeline != null;

        public void StopChores()
        {
            if (_timeline != null)
            {
                // Put the carried bale back on its stack before releasing the hands.
                _cycleTime = 0f;
                UpdateBale();
            }
            enabled = false;
        }
        public void StartChores() => enabled = true;

        void Awake()
        {
            if (bale != null)
            {
                _baleScale = bale.localScale;
                _baleCollider = bale.GetComponent<Collider>();
                _baleRenderer = bale.GetComponent<Renderer>();
            }
            if (looseHay != null) _hayScale = looseHay.localScale;
        }

        void OnEnable()
        {
            if (farmerRoot == null || farmerAnimator == null || choresController == null || pickSlot == null || dropSlot == null)
            {
                Debug.LogWarning($"[FarmerHayChoresView] '{name}' is missing farmer root, animator, chores controller or slots; chores disabled.", this);
                enabled = false;
                return;
            }

            _originalRootMotion = farmerAnimator.applyRootMotion;
            farmerAnimator.applyRootMotion = false;
            _graph = PlayableGraph.Create("Farmer chores");
            _chores = AnimatorControllerPlayable.Create(_graph, choresController);
            var output = AnimationPlayableOutput.Create(_graph, "Farmer", farmerAnimator);
            output.SetSourcePlayable(_chores);
            _graph.Play();
            _leftHand = farmerAnimator.GetBoneTransform(HumanBodyBones.LeftHand);
            _rightHand = farmerAnimator.GetBoneTransform(HumanBodyBones.RightHand);
            _modelScale = Mathf.Max(0.01f, farmerAnimator.transform.lossyScale.y);

            BuildTimeline();
            _lastSegment = -1;
            _currentState = null;
            _lastCycleTime = -1f;
        }

        void OnDisable()
        {
            if (!_graph.IsValid()) return;
            _graph.Destroy();
            if (farmerAnimator != null) farmerAnimator.applyRootMotion = _originalRootMotion;
            _timeline = null;
        }

        void BuildTimeline()
        {
            var settings = new FarmerChoresSettings
            {
                LimpSpeed = walkCycleSpeed * limpAnimSpeed * _modelScale,
                CarrySpeed = walkCycleSpeed * carryAnimSpeed * _modelScale,
                TurnSpeed = turnSpeed,
                StandDistance = standDistance * _modelScale,
                PickUpLength = pickUpClip != null ? pickUpClip.length : 2.8f,
                PickUpGrabTime = pickUpGrabTime,
                PutDownLength = putDownClip != null ? putDownClip.length : 2.6f,
                PutDownReleaseTime = putDownReleaseTime,
                BreakLength = breakBaleClip != null ? breakBaleClip.length : 3.4f,
                BreakShrinkStart = breakShrinkStart,
                BreakShrinkEnd = breakShrinkEnd,
                WipeBrowLength = wipeBrowClip != null ? wipeBrowClip.length : 2.8f,
                RestAfterTrip = restAfterTrip,
                AttachBlend = attachBlend,
                WalkLookAhead = 0.5f * _modelScale,
                HayMinFill = hayMinFill,
            };

            float ground = transform.position.y;
            var points = new Vector3[route != null ? route.Length : 0];
            for (int i = 0; i < points.Length; i++) points[i] = route[i] != null ? route[i].position : farmerRoot.position;
            _timeline = new FarmerChoresTimeline(ToSlot(pickSlot, ground), ToSlot(dropSlot, ground), points, settings);
        }

        static FarmerBaleSlot ToSlot(Transform t, float ground) =>
            new FarmerBaleSlot { Position = t.position, Yaw = t.eulerAngles.y, GroundY = ground };

        static double Clock()
        {
            var nm = NetworkManager.Singleton;
            if (nm != null && nm.IsListening) return nm.ServerTime.Time;
            return Time.timeSinceLevelLoad;
        }

        void Update()
        {
            if (_timeline == null) return;

            _cycleTime = _timeline.Wrap(Clock() + phaseOffset);
            var pose = _timeline.Evaluate(_cycleTime);

            farmerRoot.SetPositionAndRotation(pose.Position, Quaternion.Euler(0f, pose.Yaw, 0f));

            // A big clock jump (network start, late join, pause) snaps the animation instead of blending.
            bool snap = true;
            if (_lastCycleTime >= 0f)
            {
                float c = _timeline.CycleLength;
                float drift = Mathf.Repeat(_cycleTime - (_lastCycleTime + Time.deltaTime) + c * 0.5f, c) - c * 0.5f;
                snap = Mathf.Abs(drift) > 0.5f;
            }
            _lastCycleTime = _cycleTime;

            ApplyAnimation(pose, snap);
        }

        void ApplyAnimation(in FarmerChoresPose pose, bool snap)
        {
            float speed;
            string state;
            switch (pose.Action)
            {
                case FarmerChoreAction.Walk: state = StateWalk; speed = limpAnimSpeed; break;
                case FarmerChoreAction.Turn: state = StateWalk; speed = limpAnimSpeed * turnAnimFactor; break;
                case FarmerChoreAction.CarryWalk: state = StateCarry; speed = carryAnimSpeed; break;
                case FarmerChoreAction.TurnCarry: state = StateCarry; speed = carryAnimSpeed * turnAnimFactor; break;
                case FarmerChoreAction.PickUp: state = StatePickUp; speed = 1f; break;
                case FarmerChoreAction.PutDown: state = StatePutDown; speed = 1f; break;
                case FarmerChoreAction.BreakBale: state = StateBreak; speed = 1f; break;
                case FarmerChoreAction.WipeBrow: state = StateWipeBrow; speed = 1f; break;
                default: state = StateIdle; speed = 1f; break;
            }

            _chores.SetSpeed(speed);
            if (pose.SegmentIndex == _lastSegment && !snap) return;
            _lastSegment = pose.SegmentIndex;

            if (state == _currentState && !snap) return; // Turn -> Walk keeps the same looping cycle
            _currentState = state;
            bool oneShot = state == StatePickUp || state == StatePutDown || state == StateBreak || state == StateWipeBrow;
            float offset = oneShot ? pose.LocalTime : 0f;
            _chores.CrossFadeInFixedTime(state, snap ? 0f : crossFade, 0, offset);
        }

        void LateUpdate()
        {
            if (_timeline == null) return;
            UpdateBale();
            UpdateHay();
        }

        void UpdateBale()
        {
            if (bale == null) return;
            var st = _timeline.EvaluateBale(_cycleTime);
            float f = Mathf.Clamp01(st.Fill);

            // Breaking up: the bale slumps and spreads as it is pulled apart into the manger.
            bale.localScale = new Vector3(_baleScale.x * (1f + 0.15f * (1f - f)), _baleScale.y * Mathf.Max(0.02f, f), _baleScale.z * (1f + 0.1f * (1f - f)));
            if (_baleRenderer != null) _baleRenderer.enabled = f > 0.03f;

            float half = bale.lossyScale.y * 0.5f;
            Vector3 restPos = st.RestPosition + Vector3.up * half;
            Quaternion restRot = Quaternion.Euler(0f, st.RestYaw, 0f);

            if (st.Attach > 0f && _leftHand != null && _rightHand != null)
            {
                Quaternion farmerYaw = Quaternion.Euler(0f, farmerRoot.eulerAngles.y, 0f);
                Vector3 handPoint = (_leftHand.position + _rightHand.position) * 0.5f + farmerYaw * (carryOffset * _modelScale);
                bale.SetPositionAndRotation(Vector3.Lerp(restPos, handPoint, st.Attach), Quaternion.Slerp(restRot, farmerYaw, st.Attach));
            }
            else bale.SetPositionAndRotation(restPos, restRot);

            if (_baleCollider != null) _baleCollider.enabled = st.Attach <= 0.01f && f > 0.5f;
        }

        void UpdateHay()
        {
            if (looseHay == null) return;
            float fill = Mathf.Clamp01(_timeline.EvaluateHay(_cycleTime));
            looseHay.localScale = new Vector3(_hayScale.x, _hayScale.y * Mathf.Max(0.02f, fill), _hayScale.z);
            Vector3 p = looseHay.position;
            p.y = dropSlot.position.y + looseHay.lossyScale.y * 0.5f;
            looseHay.position = p;
        }

        void OnDrawGizmosSelected()
        {
            float scale = farmerAnimator != null ? farmerAnimator.transform.lossyScale.y : 1f;
            Gizmos.color = new Color(1f, 0.85f, 0.3f, 0.8f);
            DrawSlot(pickSlot, scale);
            Gizmos.color = new Color(0.4f, 1f, 0.4f, 0.8f);
            DrawSlot(dropSlot, scale);
            if (route == null) return;
            Gizmos.color = Color.cyan;
            Transform prev = pickSlot;
            foreach (var r in route)
            {
                if (r == null) continue;
                Gizmos.DrawWireSphere(r.position, 0.25f);
                if (prev != null) Gizmos.DrawLine(prev.position, r.position);
                prev = r;
            }
            if (prev != null && dropSlot != null) Gizmos.DrawLine(prev.position, dropSlot.position);
        }

        void DrawSlot(Transform s, float scale)
        {
            if (s == null) return;
            Gizmos.DrawWireSphere(s.position, 0.2f);
            Vector3 stand = s.position - s.forward * standDistance * scale;
            stand.y = transform.position.y;
            Gizmos.DrawLine(stand, s.position);
            Gizmos.DrawWireCube(stand + Vector3.up * 0.05f, new Vector3(0.3f, 0.1f, 0.3f));
        }
    }
}
