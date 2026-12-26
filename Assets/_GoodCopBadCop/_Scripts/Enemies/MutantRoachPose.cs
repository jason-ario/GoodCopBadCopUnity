using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoodCopBadCop.Enemies
{
    // The original cockbase mesh has four pairs of legs and two feelers.
    // Each upper leg has a weighted knee and a foot marker at the tip.
    [RequireComponent(typeof(MutantEnemy))]
    public sealed class MutantRoachPose : MonoBehaviour
    {
        public Transform shell;
        public Transform[] legs;
        public Transform[] feelers;
        public GameObject splatter;

        // All roaches share the same three baked meshes (rest, left step, right step).
        public Mesh[] distancePoses;
        public Material distanceMaterial;
        static readonly List<MutantRoachPose> Active = new();
        static readonly List<Matrix4x4>[] Batches = { new(16), new(16), new(16) };
        SkinnedMeshRenderer _skin;
        bool _distant;
        internal bool IsNestPest { get; set; }
        MutantEnemy _enemy;
        Vector3 _last;
        Transform[] _knees;
        Vector3[] _shins;
        float _phase, _stride, _impact = -10f, _delay, _deadTime, _seed;

        void Awake()
        {
            _enemy = GetComponent<MutantEnemy>();
            _skin = shell.GetComponent<SkinnedMeshRenderer>();
            _knees = new Transform[legs.Length];
            _shins = new Vector3[legs.Length];
            for (int i = 0; i < legs.Length; i++)
            {
                _knees[i] = legs[i].GetChild(0);
                _shins[i] = _knees[i].GetChild(0).localPosition;
            }
            _last = transform.position;
            _phase = _seed = Mathf.Repeat(_last.x * 17 + _last.z * 31, 6.28f);
        }

        internal void Bite(float delay)
        {
            _delay = delay;
            _impact = Time.time + delay;
        }

        void OnEnable() => Active.Add(this);
        void OnDisable() => Active.Remove(this);

        // One submission per shared pose across the whole group, like EmzarSwarm.
        // Combat and corpse lifetime still run on the server without a camera.
        void LateUpdate()
        {
            if (Active.Count == 0 || Active[0] != this) return;
            var camera = Camera.main;
            Vector3 eye = camera ? camera.transform.position : default;
            bool instance = camera && SystemInfo.supportsInstancing && distanceMaterial &&
                distanceMaterial.enableInstancing && distancePoses?.Length == Batches.Length;
            foreach (var batch in Batches) batch.Clear();
            for (int i = Active.Count - 1; i >= 0; --i)
            {
                var bug = Active[i];
                if (!bug._enemy.IsSpawned || !bug._enemy.IsClient || bug._enemy.IsPermanentCorpse) continue;
                bug.Tick(eye, instance && bug.distanceMaterial == distanceMaterial);
            }
            if (!instance) return;
            var render = new RenderParams(distanceMaterial)
            {
                shadowCastingMode = ShadowCastingMode.Off,
                layer = shell.gameObject.layer
            };
            for (int i = 0; i < Batches.Length; ++i)
                if (Batches[i].Count > 0)
                    Graphics.RenderMeshInstanced(render, distancePoses[i], 0, Batches[i]);
        }

        void Update()
        {
            if (!_enemy.IsSpawned || !_enemy.IsPermanentCorpse) return;
            if (shell.gameObject.activeSelf)
            {
                shell.gameObject.SetActive(false);
                splatter.SetActive(true);
            }
            _deadTime += Time.deltaTime;
            if (_enemy.IsServer && _deadTime > 8 && !_enemy.NetworkManager.ShutdownInProgress)
                _enemy.NetworkObject.Despawn();
        }

        void Tick(Vector3 eye, bool instance)
        {
            float dt = Time.deltaTime;
            Vector3 position = transform.position;
            float travel = Vector3.Distance(_last, position);
            _last = position;
            // Leave a metre of hysteresis so the renderer doesn't flap at the boundary.
            bool distant = instance && (eye - position).sqrMagnitude > (_distant ? 36f : 49f);
            if (_distant != distant)
            {
                _distant = distant;
                _skin.enabled = !distant;
            }
            else if (!distant && !_skin.isVisible) return;
            _stride = Mathf.MoveTowards(_stride, Mathf.Clamp01(travel / Mathf.Max(dt, .001f)), dt * 9);
            _phase += Mathf.Min(travel * 14f, dt * 36f);
            float t = Time.time - _impact;
            float coil = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-_delay, -.12f, t));
            float snap = Mathf.SmoothStep(0, 1, (t + .12f) / .12f);
            float recover = Mathf.SmoothStep(0, 1, (t - .045f) / .28f);
            float bite = snap - recover;
            float brace = coil - snap;
            float clock = Time.time + _seed;
            float lift = Mathf.Sin(Mathf.PI * Mathf.Clamp01((t + .12f) / .31f));
            float size = shell.localScale.x;
            float height = .084f + .004f * Mathf.Sin(clock * 4) + .007f * _stride * Mathf.Sin(_phase * 2);
            // Keep the mandibles at the existing attack point on the contact frame.
            shell.localPosition = new Vector3(0, size * (height + .115f * lift - .018f * brace),
                (.52f - .226f * size) * bite - .055f * brace);
            shell.localRotation = Quaternion.Euler(6 * brace - 22 * lift + 9 * bite, 0, 3 * _stride * Mathf.Sin(_phase));
            if (_distant)
            {
                int pose = _stride < .25f ? 0 : Mathf.Sin(_phase) > 0 ? 1 : 2;
                Batches[pose].Add(shell.localToWorldMatrix);
                return;
            }
            for (int i = 0; i < legs.Length; i++)
                Step(i, lift, bite, brace);
            for (int i = 0; i < feelers.Length; i++)
                feelers[i].localRotation = Quaternion.Euler(8 * Mathf.Sin(clock * 6 + i) + 18 * bite,
                    (i == 0 ? 1 : -1) * (10 * Mathf.Sin(clock * 9 + i) - 16 * brace), 0);
        }

        void Step(int i, float lift, float bite, float brace)
        {
            Transform hip = legs[i], knee = _knees[i];
            Vector3 thigh = knee.localPosition, shin = _shins[i];
            float side = Mathf.Sign(hip.localPosition.x);
            float upper = thigh.magnitude, lower = shin.magnitude;
            float reach = upper + lower;

            // Opposite legs trade support. Sweep the foot backwards on the ground
            // and curl the knee on the forward half of the stride.
            float cycle = _phase + (i / 2) * 2.7f + (side < 0 ? Mathf.PI : 0);
            float walk = _stride * (1 - lift);
            float fan = (1.5f - i / 2) * .18f;
            float forward = fan + .32f * walk * Mathf.Sin(cycle) + (i < 4 ? .29f : -.22f) * bite;
            Vector3 goal = hip.localPosition + reach * new Vector3(side * (.69f + .08f * brace), 0, forward);
            float swing = .055f * walk * Mathf.Max(0, Mathf.Cos(cycle));
            goal.y = .003f + swing - shell.localPosition.y / shell.localScale.y + .138f * lift;
            goal.z += .055f * brace / shell.localScale.x;
            Vector3 delta = Quaternion.Inverse(shell.localRotation) * goal - hip.localPosition;

            // Solve both links in shell space, bending toward the top of the shell.
            float distance = Mathf.Clamp(delta.magnitude, Mathf.Abs(upper - lower) + .001f, reach - .001f);
            Vector3 axis = delta.normalized;
            Vector3 pole = Vector3.ProjectOnPlane(Vector3.up, axis).normalized;
            float along = (upper * upper - lower * lower + distance * distance) / (2 * distance);
            Vector3 bend = axis * along + pole * Mathf.Sqrt(Mathf.Max(0, upper * upper - along * along));
            hip.localRotation = Quaternion.FromToRotation(thigh, bend);
            Vector3 toFoot = Quaternion.Inverse(hip.localRotation) * (axis * distance - bend);
            knee.localRotation = Quaternion.FromToRotation(shin, toFoot);
        }
    }
}
