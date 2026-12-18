using UnityEngine;
using UnityEngine.Rendering;
using BeePhase = MutantEnemy.BeePhase;

namespace GoodCopBadCop.Enemies
{
    // Only the centre travels over the network. Each peer animates the same flock locally.
    [RequireComponent(typeof(Animator))]
    public sealed class EmzarSwarm : MonoBehaviour
    {
        public Mesh bee;
        public Material[] materials;
        public AudioClip buzz;

        private readonly Matrix4x4[] _poses = new Matrix4x4[39];
        private MutantEnemy _enemy;
        private Transform _hand;
        private AudioSource _sound;
        private Vector3 _center;
        private float _size;
        private BeePhase _last;

        private void Awake()
        {
            _enemy = GetComponentInParent<MutantEnemy>();
            _hand = GetComponent<Animator>().GetBoneTransform(HumanBodyBones.RightHand);
            _sound = new GameObject("Swarm buzz").AddComponent<AudioSource>();
            _sound.transform.SetParent(transform, false);
            _sound.clip = buzz;
            _sound.loop = true;
            _sound.playOnAwake = false;
            _sound.spatialBlend = 1f;
            _sound.dopplerLevel = 0f;
            _sound.maxDistance = 16f;
        }

        private void OnDisable()
        {
            if (_sound != null) _sound.Stop();
            _last = BeePhase.Off;
            _size = 0f;
        }

        private void LateUpdate()
        {
            if (_enemy == null) _enemy = GetComponentInParent<MutantEnemy>();
            if (_enemy == null || !_enemy.IsSpawned || _enemy.Swarm.Phase == BeePhase.Off)
            {
                if (_last != BeePhase.Off) OnDisable();
                return;
            }

            var state = _enemy.Swarm;
            float dt = Time.deltaTime;
            float time = (float)_enemy.NetworkManager.ServerTime.Time;
            float age = _enemy.DispatchAge;
            bool orbit = state.Phase == BeePhase.Orbit;
            bool spent = state.Phase == BeePhase.Spent;
            bool sting = state.Phase == BeePhase.Stinging;
            Vector3 home = _enemy.transform.position + Vector3.up * 1.7f;
            Vector3 hand = _hand != null ? _hand.position : home;
            float gather = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.04f, 19f / 30f, age));
            if (orbit) _center = Vector3.Lerp(home, hand, gather);
            else if (!spent) _center = _last == BeePhase.Off ? state.Center :
                Vector3.Lerp(_center, state.Center, 1f - Mathf.Exp(-28f * dt));

            _last = state.Phase;
            _size = Mathf.MoveTowards(_size, spent ? 0f : 1f, dt * 5f);
            if (_size <= 0f)
            {
                if (_sound.isPlaying) _sound.Stop();
                return;
            }
            _sound.transform.position = _center;
            _sound.volume = _size * (sting ? 0.52f : 0.26f);
            _sound.pitch = orbit ? 0.93f + gather * 0.2f : sting ? 1.3f : 1.18f;
            if (!_sound.isPlaying) _sound.Play();

            for (int i = 0; i < _poses.Length; ++i)
            {
                float angle = i * 2.4f + time * ((sting ? 10f : 3.5f) + i % 7 * 0.44f);
                float wave = Mathf.Sin(i * 7f + time * (5f + i % 5));
                float x = Mathf.Cos(angle), z = Mathf.Sin(angle);
                float radius = (orbit ? Mathf.Lerp(0.94f, 0.22f, gather) : sting ? 0.39f : 0.29f)
                    * (0.84f + 0.25f * wave);
                float height = orbit ? Mathf.Lerp(0.6f, 0.2f, gather) : 0.28f;
                var offset = new Vector3(radius * x, height * Mathf.Sin(i + time * 4f), radius * z);
                // Stagger departures from the pointing hand for the first ten frames.
                float launch = Mathf.InverseLerp(19f, 21f + i % 9, age * 30f);
                Vector3 center = state.Phase == BeePhase.Flying ? Vector3.Lerp(hand, _center, launch) : _center;
                var facing = Quaternion.LookRotation(new Vector3(-z, wave * 0.45f, x));
                _poses[i] = Matrix4x4.TRS(center + offset, facing, Vector3.one * (_size * (1f + 0.08f * wave)));
            }
            for (int i = 0; i < materials.Length; i++)
            {
                var render = new RenderParams(materials[i]) { shadowCastingMode = ShadowCastingMode.Off };
                Graphics.RenderMeshInstanced(render, bee, i, _poses);
            }
        }
    }
}
