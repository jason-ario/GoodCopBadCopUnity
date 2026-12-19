using GoodCopBadCop.Audio;
using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // The relay is shared. Each officer on the platform gets their own chance to notice it.
    public sealed class TreelineWatcher : MonoBehaviour
    {
        public Transform Face, Deck;
        public MeshFilter Neck;
        public AudioSource Rustle;
        private Mesh _skin;
        private Vector3[] _rest, _pose;
        private Vector3 _perch;
        private float _age, _gaze, _noticed, _retreat;
        private bool _started;

        public void Arm()
        {
            var player = PlayerInstance.Instance;
            if (!player || !OnDeck(player.transform.position)) return;
            if (!_skin)
            {
                _perch = Face.localPosition;
                _skin = Neck.mesh;
                _skin.MarkDynamic();
                _rest = _skin.vertices;
                _pose = new Vector3[_rest.Length];
                GameAudioMixer.Route(Rustle);
            }
            _age = _gaze = _noticed = _retreat = 0;
            _started = false;
            gameObject.SetActive(true);
            Face.gameObject.SetActive(false);
            Neck.gameObject.SetActive(false);
        }

        private bool OnDeck(Vector3 point) => (Deck.position - point).sqrMagnitude < 25;

        public void ResetEncounter() => gameObject.SetActive(false);

        private void LateUpdate()
        {
            var player = PlayerInstance.Instance;
            if (!player || !OnDeck(player.transform.position)) { ResetEncounter(); return; }
            if (DiegeticViewController.Current is RadioTuner || Time.deltaTime <= 0) return;
            var camera = player.PlayerInteractionController.cam;
            if (!camera) return;
            if (!_started)
            {
                _started = true;
                Face.gameObject.SetActive(true);
                Neck.gameObject.SetActive(true);
                Rustle.Play();
            }

            float dt = Time.deltaTime;
            _age += dt;
            var eye = camera.transform.position;
            if (_noticed == 0 && _age > 1.2f)
            {
                var delta = Face.position - eye;
                bool seen = Vector3.Dot(camera.transform.forward, delta.normalized) > .942f &&
                    !Physics.Linecast(eye, Face.position, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                _gaze = Mathf.MoveTowards(_gaze, seen ? 1 : 0, dt);
                if (_gaze >= .34f) _noticed = _age;
            }
            if (_noticed > 0 && _age - _noticed > 2.3f) _retreat += dt;
            if (_retreat >= 3.7f) { ResetEncounter(); return; }
            Pose(eye);
        }

        private void Pose(Vector3 eye)
        {
            float drop = Mathf.SmoothStep(0, 1, _retreat / 3.7f);
            float rise = Mathf.SmoothStep(0, 1, _age / 2.3f);
            float height = Mathf.Lerp(-7, _perch.y, rise * (1 - drop));
            float phase = _age * .84f + drop * 4;
            Vector3 Center(float t)
            {
                float curve = t * 11 + phase - 3;
                return new Vector3(_perch.x + t * (Mathf.Sin(curve) * 2.5f + 6 * drop),
                    Mathf.Lerp(-9, height, t),
                    _perch.z + t * (Mathf.Cos(curve * .68f) * 1.4f + 3 * drop));
            }

            Face.localPosition = Center(1);
            float tilt = Mathf.SmoothStep(0, 1, (_age - _noticed) * 1.4f);
            Face.rotation = Quaternion.LookRotation(eye - Face.position) *
                Quaternion.Euler(4 + drop * 30, drop * 42, -11 + (_noticed > 0 ? 29 * tilt : 4 * Mathf.Sin(phase)));
            for (int i = 0; i < _pose.Length; i++)
            {
                var v = _rest[i];
                _pose[i] = Center(v.y) + new Vector3(v.x, 0, v.z);
            }
            _skin.vertices = _pose;
            _skin.RecalculateNormals();
            _skin.RecalculateBounds();
        }

        private void OnDestroy()
        {
            if (_skin) Destroy(_skin);
        }
    }
}
