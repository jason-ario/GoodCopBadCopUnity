using TMPro;
using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // One timeline for the studio monitor and the booth receiver, including late listeners.
    public sealed class NewsReceiver : MonoBehaviour
    {
        private static readonly string[] Bulletin =
        {
            Loc.N("Good evening, citizens."),
            Loc.N("There is no cause for alarm."),
            Loc.N("Please remain inside your homes."),
            Loc.N("Do not open your doors."),
            Loc.N("Do not open your doors."),
            Loc.N("Do not op– open your doors."),
            ""
        };

        private AudioSource _voice, _noise;
        private AudioClip _hiss;
        private TextMeshProUGUI _caption;
        private string _line;
        private int _lastBeat = -1;
        private float _tuningUntil;
        private float _range;

        public static NewsReceiver Create(Transform parent, float range)
        {
            var speaker = new GameObject("93.7 FM");
            speaker.transform.SetParent(parent, false);
            var receiver = speaker.AddComponent<NewsReceiver>();
            receiver._range = range;
            return receiver;
        }

        public void Tune() => _tuningUntil = Time.unscaledTime + .45f;

        private void Prepare()
        {
            _noise = gameObject.AddComponent<AudioSource>();
            _voice = gameObject.AddComponent<AudioSource>();
            foreach (var source in new[] { _noise, _voice })
            {
                SpatialAudioUtility.ConfigureShortRange3D(source, 2, _range);
                GoodCopBadCop.Audio.GameAudioMixer.Route(source);
            }
            gameObject.AddComponent<AudioLowPassFilter>().cutoffFrequency = 1350;
            gameObject.AddComponent<AudioHighPassFilter>().cutoffFrequency = 340;
            var samples = new float[22050];
            var random = new System.Random(937);
            for (int i = 0; i < samples.Length; i++) samples[i] = (float)random.NextDouble() * 2 - 1;
            _hiss = AudioClip.Create("FM static", samples.Length, 1, 22050, false);
            _hiss.SetData(samples, 0);
            _noise.clip = _hiss;
            _noise.loop = true;
        }

        public void Listen(bool news, bool music, RadioState state, double time)
        {
            bool tuning = Time.unscaledTime < _tuningUntil;
            bool bleed = music && state.Repeating && time % 5 < 1.25;
            if (!news && !bleed && !tuning)
            {
                Silence();
                return;
            }
            if (_voice == null) Prepare();
            _noise.volume = tuning ? .25f : bleed ? .14f : state.Audible ? .025f : .09f;
            if (!_noise.isPlaying) _noise.Play();
            int beat = (int)(time / 2.65 % (state.Repeating ? Bulletin.Length : 19));
            bool speech = news && !tuning && state.Audible && (state.Repeating ? beat < 6 : beat < 10);
            if (!speech)
            {
                if (_voice.isPlaying) _voice.Stop();
                _lastBeat = -1;
            }
            else if (_lastBeat != beat)
            {
                _lastBeat = beat;
                var clips = Telephone.Instance?.ScriptedCallVoiceClips;
                if (clips != null && clips.Length > 0)
                {
                    _voice.clip = clips[(state.Repeating && beat >= 3 ? 0 : beat) % clips.Length];
                    _voice.pitch = state.Repeating ? .8f - .035f * beat : 1f;
                    _voice.volume = .8f;
                    _voice.Play();
                }
            }

            bool close = PlayerInstance.Instance != null &&
                (PlayerInstance.Instance.transform.position - transform.position).sqrMagnitude < _range * _range * .6f;
            Caption(speech && state.Repeating && close && state.Phase != RadioPhase.Briefing &&
                (DialogueManager.Instance == null || !DialogueManager.Instance.HasActiveSubtitles)
                ? Bulletin[beat] : null);
        }

        private void Caption(string line)
        {
            if (line == null)
            {
                if (_caption != null && _caption.enabled) _caption.enabled = false;
                return;
            }
            if (_caption == null)
            {
                var canvas = new GameObject("Broadcast captions", typeof(Canvas)).GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 2;
                _caption = new GameObject("FM", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
                _caption.transform.SetParent(canvas.transform, false);
                _caption.raycastTarget = false;
                _caption.alignment = TextAlignmentOptions.Center;
                _caption.rectTransform.anchorMin = new Vector2(.1f, .16f);
                _caption.rectTransform.anchorMax = new Vector2(.9f, .31f);
                _caption.rectTransform.sizeDelta = Vector2.zero;
                _caption.rectTransform.anchoredPosition = Vector2.zero;
                _caption.outlineWidth = .25f;
            }
            if (!_caption.enabled || _line != line)
            {
                _line = line;
                _caption.fontSize = Mathf.Clamp(Screen.height * .028f, 18, 56);
                _caption.text = "<size=65%><color=#FFAE71>93.7  /  FM</color></size>\n" + Loc.T(line);
                _caption.enabled = true;
            }
        }

        private void Silence()
        {
            if (_noise != null && _noise.isPlaying) _noise.Stop();
            if (_voice != null && _voice.isPlaying) _voice.Stop();
            _lastBeat = -1;
            Caption(null);
        }

        private void OnDisable() => Silence();

        private void OnDestroy()
        {
            if (_caption != null) Destroy(_caption.transform.parent.gameObject);
            if (_hiss != null) Destroy(_hiss);
        }
    }
}
