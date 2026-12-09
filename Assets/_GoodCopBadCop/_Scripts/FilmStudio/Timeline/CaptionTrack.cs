using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace GoodCopBadCop.FilmStudio
{
    [Serializable]
    public class CaptionWord
    {
        public string text = "";
        /// <summary>Film time the word is spoken.</summary>
        public float t;
        public bool emphasis;
    }

    [Serializable]
    public class CaptionChunk
    {
        public float start, end;
        public List<CaptionWord> words = new();
    }

    /// <summary>Word-by-word captions (short-form style): one line of a few words, the spoken word highlighted.</summary>
    [Serializable]
    public class CaptionClip : PlayableAsset, ITimelineClipAsset
    {
        public List<CaptionChunk> chunks = new();
        public Color baseColor = Color.white;
        public Color activeColor = new(1f, 0.9f, 0.1f);
        public Color emphasisColor = new(0.92f, 0.1f, 0.16f);
        [Tooltip("Extra scale when a new line appears (pop-in).")]
        public float pop = 0.12f;

        public ClipCaps clipCaps => ClipCaps.None;

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) =>
            ScriptPlayable<StudioEmptyBehaviour>.Create(graph);
    }

    [TrackColor(1f, 0.85f, 0.1f)]
    [TrackClipType(typeof(CaptionClip))]
    [TrackBindingType(typeof(TMP_Text))]
    public class CaptionTrack : TrackAsset
    {
        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
        {
            ScriptPlayable<CaptionMixer> mixer = ScriptPlayable<CaptionMixer>.Create(graph, inputCount);
            mixer.GetBehaviour().clips = StudioClipSpan.FromTrack(this);
            return mixer;
        }
    }

    public class CaptionMixer : PlayableBehaviour
    {
        private const float PopTime = 0.09f;
        public List<StudioClipSpan> clips = new();
        private TMP_Text _text;
        private readonly StringBuilder _sb = new();

        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            _text = playerData as TMP_Text;
            if (_text == null) return;
            double time = playable.GetTime();

            CaptionClip clip = null;
            foreach (StudioClipSpan span in clips)
                if (span.asset is CaptionClip c && time >= span.start && time < span.end) { clip = c; break; }

            CaptionChunk chunk = null;
            if (clip != null)
                foreach (CaptionChunk ch in clip.chunks)
                    if (time >= ch.start && time < ch.end) { chunk = ch; break; }

            if (chunk == null)
            {
                if (_text.text.Length > 0) _text.text = "";
                return;
            }

            _sb.Clear();
            for (int i = 0; i < chunk.words.Count; i++)
            {
                CaptionWord w = chunk.words[i];
                bool active = time >= w.t && (i + 1 >= chunk.words.Count || time < chunk.words[i + 1].t);
                Color col = w.emphasis ? clip.emphasisColor : active ? clip.activeColor : clip.baseColor;
                if (i > 0) _sb.Append(' ');
                _sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(col)).Append('>').Append(w.text).Append("</color>");
            }
            string s = _sb.ToString();
            if (_text.text != s) _text.text = s;

            float k = 1f + clip.pop * (1f - Mathf.Clamp01((float)(time - chunk.start) / PopTime));
            _text.rectTransform.localScale = new Vector3(k, k, 1f);
        }

        public override void OnPlayableDestroy(Playable playable)
        {
            if (_text != null && !Application.isPlaying) _text.text = "";
        }
    }
}
