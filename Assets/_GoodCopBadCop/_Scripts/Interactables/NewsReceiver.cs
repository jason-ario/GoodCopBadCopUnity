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

        internal const double BeatSeconds = 2.65;

        internal static int Beat(RadioState state, double time) =>
            (int)(time / BeatSeconds % (state.Repeating ? Bulletin.Length : 19));

        internal static bool Speaking(RadioState state, int beat) =>
            state.Audible && beat < (state.Repeating ? Bulletin.Length - 1 : 10);

        private AudioSource _voice, _noise;
        private AudioClip _hiss;
        private readonly float[] _speechWindow = new float[1024];

        // Follow the playing voice, including pitch changes, pauses and interruptions.
        // Sampling the source clip keeps the FM hiss and listener volume out of the jaw.
        internal float VoiceLevel()
        {
            if (!_voice || !_voice.isPlaying) return 0;
            return SpeechLevel(_voice.clip, _voice.timeSamples, _speechWindow);
        }

        internal static float SpeechLevel(AudioClip clip, int sample, float[] window)
        {
            if (!clip || clip.loadState != AudioDataLoadState.Loaded ||
                !clip.GetData(window, Mathf.Clamp(sample, 0, Mathf.Max(0, clip.samples - window.Length))))
                return 0;

            float energy = 0;
            foreach (float value in window) energy += value * value;
            return Mathf.InverseLerp(.006f, .099f, Mathf.Sqrt(energy / window.Length));
        }

        private GameObject _caption;
        private int _captionBeat = -1;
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
            int beat = Beat(state, time);
            bool speech = news && !tuning && Speaking(state, beat);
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
            Caption(speech && state.Repeating && close && state.Phase != RadioPhase.Briefing ? beat : -1);
        }

        private void Caption(int beat)
        {
            if (beat == _captionBeat) return;
            if (beat < 0)
            {
                if (_caption) Destroy(_caption);
                _captionBeat = -1;
                return;
            }

            // Never evict an ongoing conversation. Consecutive bulletin beats can
            // replace our own subtitle, even when two beats repeat the same line.
            var dialogue = DialogueManager.Instance;
            if (!dialogue || (dialogue.HasActiveSubtitles && !_caption)) return;
            _captionBeat = beat;
            _caption = dialogue.SpawnSubtitles(Bulletin[beat], "93,7 МГц", Color.white);
        }

        private void Silence()
        {
            if (_noise != null && _noise.isPlaying) _noise.Stop();
            if (_voice != null && _voice.isPlaying) _voice.Stop();
            _lastBeat = -1;
            Caption(-1);
        }

        private void OnDisable() => Silence();

        private void OnDestroy()
        {
            if (_hiss != null) Destroy(_hiss);
        }
    }
}
