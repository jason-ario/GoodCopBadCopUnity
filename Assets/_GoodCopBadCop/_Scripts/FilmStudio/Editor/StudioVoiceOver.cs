using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace GoodCopBadCop.FilmStudio
{
    /// <summary>
    /// Voice-over support: adds the VO audio track and word-by-word captions to a built film, transcribes a clip into
    /// word timings (faster-whisper via Python) and snaps shot cuts to the spoken words.
    /// </summary>
    public static class StudioVoiceOver
    {
        public const float MinShot = 0.4f;

        // ── Timeline ──────────────────────────────────────────────────────────────

        public static AudioClip LoadClip(VoiceOver vo) =>
            vo == null || string.IsNullOrEmpty(vo.clipPath) ? null : AssetDatabase.LoadAssetAtPath<AudioClip>(vo.clipPath);

        /// <summary>Game SFX gain while a voice-over is present.</summary>
        public static float SfxGain(Screenplay s) => LoadClip(s?.voiceOver) != null ? Mathf.Clamp01(s.voiceOver.sfxVolume) : 1f;

        public static void AddToTimeline(Screenplay s, FilmInstance film)
        {
            VoiceOver vo = s.voiceOver;
            AudioClip clip = LoadClip(vo);
            if (vo != null && clip == null && !string.IsNullOrEmpty(vo.clipPath))
                film.warnings.Add($"Voice-over clip '{vo.clipPath}' not found.");
            if (clip != null)
            {
                var go = new GameObject("VoiceOver");
                go.transform.SetParent(film.root.transform, false);
                var source = go.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0f;
                var track = film.timeline.CreateTrack<AudioTrack>(null, "Voice-over");
                TimelineClip tc = track.CreateClip(clip);
                tc.start = Mathf.Max(0f, vo.offset);
                tc.displayName = clip.name;
                FilmBuilder.SetAudioVolume((AudioPlayableAsset)tc.asset, vo.volume);
                film.director.SetGenericBinding(track, source);
            }

            // Hook headline: big words from frame 1 (most Shorts are watched muted).
            if (!string.IsNullOrWhiteSpace(s.hookText))
            {
                float end = Mathf.Clamp(s.hookTextDuration <= 0f ? 2.6f : s.hookTextDuration, 0.8f, Mathf.Max(0.8f, s.durationSec));
                var chunk = new CaptionChunk { start = 0f, end = end };
                foreach (string w in s.hookText.Trim().ToUpperInvariant().Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries))
                    chunk.words.Add(new CaptionWord { text = w, t = 0f });
                AddCaptionTrack(film, "Hook text", new List<CaptionChunk> { chunk }, HeadlineHeight, 132f, Color.white, 0.18f);
            }

            // Body captions: word-by-word from the voice-over, else each shot's caption.
            List<CaptionChunk> body = vo != null && vo.captions && vo.words != null && vo.words.Count > 0
                ? BuildChunks(vo, s.durationSec)
                : ShotCaptionChunks(s);
            if (body.Count > 0)
                AddCaptionTrack(film, "Captions", body, vo != null ? vo.captionHeight : DefaultCaptionHeight, 112f,
                    new Color(1f, 0.9f, 0.1f), 0.12f);
        }

        /// <summary>Caption line centre (0 = bottom, 1 = top). The bottom ~30% and top ~20% are covered by app UI.</summary>
        public const float DefaultCaptionHeight = 0.42f;
        public const float HeadlineHeight = 0.70f;

        private static void AddCaptionTrack(FilmInstance film, string name, List<CaptionChunk> chunks, float height, float maxSize, Color active, float pop)
        {
            TMP_Text text = CreateCaptionText(film.root.transform, name, height, maxSize);
            var track = film.timeline.CreateTrack<CaptionTrack>(null, name);
            TimelineClip cc = track.CreateClip<CaptionClip>();
            cc.start = 0;
            cc.duration = Mathf.Max(0.1f, film.duration);
            cc.displayName = name;
            var asset = (CaptionClip)cc.asset;
            asset.chunks = chunks;
            asset.activeColor = active;
            asset.pop = pop;
            film.director.SetGenericBinding(track, text);
        }

        /// <summary>Per-shot captions (no voice-over): words appear one after another over the first 70% of the shot.</summary>
        public static List<CaptionChunk> ShotCaptionChunks(Screenplay s)
        {
            var list = new List<CaptionChunk>();
            foreach (Shot shot in s.shots)
            {
                if (string.IsNullOrWhiteSpace(shot.caption)) continue;
                string[] words = shot.caption.Trim().ToUpperInvariant().Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
                var c = new CaptionChunk { start = shot.start, end = shot.start + shot.duration };
                float step = shot.duration * 0.7f / Mathf.Max(1, words.Length);
                for (int i = 0; i < words.Length; i++) c.words.Add(new CaptionWord { text = words[i], t = shot.start + i * step });
                list.Add(c);
            }
            return list;
        }

        /// <summary>Groups words into short caption lines (film time).</summary>
        public static List<CaptionChunk> BuildChunks(VoiceOver vo, float filmEnd)
        {
            var words = new List<VoWord>(vo.words);
            words.Sort((a, b) => a.t.CompareTo(b.t));
            int per = Mathf.Clamp(vo.wordsPerCaption, 1, 6);
            var chunks = new List<CaptionChunk>();
            CaptionChunk cur = null;
            float lastEnd = 0f;
            for (int i = 0; i < words.Count; i++)
            {
                VoWord w = words[i];
                float t = vo.offset + w.t;
                bool gap = cur != null && t - lastEnd > 0.6f;
                if (cur == null || cur.words.Count >= per || gap)
                {
                    if (cur != null) cur.end = gap ? lastEnd + 0.25f : t;
                    cur = new CaptionChunk { start = t };
                    chunks.Add(cur);
                }
                cur.words.Add(new CaptionWord { text = w.text.Trim().ToUpperInvariant(), t = t, emphasis = w.emphasis });
                lastEnd = vo.offset + Mathf.Max(w.end, w.t + 0.05f);
                string trimmed = w.text.Trim();
                bool stop = trimmed.EndsWith(",") || trimmed.EndsWith(".") || trimmed.EndsWith("?") || trimmed.EndsWith("!");
                if (stop && !trimmed.EndsWith("..."))
                {
                    cur.end = lastEnd + 0.2f;
                    cur = null;
                }
            }
            if (cur != null) cur.end = lastEnd + 0.4f;
            // No overlaps, nothing past the end of the film; strip trailing commas/periods for a cleaner line.
            for (int i = 0; i < chunks.Count; i++)
            {
                if (i + 1 < chunks.Count) chunks[i].end = Mathf.Min(chunks[i].end, chunks[i + 1].start);
                chunks[i].end = Mathf.Min(chunks[i].end, filmEnd);
                foreach (CaptionWord cw in chunks[i].words)
                    if (!cw.text.EndsWith("...")) cw.text = cw.text.TrimEnd(',', '.');
            }
            chunks.RemoveAll(c => c.end <= c.start);
            return chunks;
        }

        private static TMP_Text CreateCaptionText(Transform parent, string name, float height, float maxSize)
        {
            var canvasGo = new GameObject(name, typeof(RectTransform));
            canvasGo.transform.SetParent(parent, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = 0f;

            var textGo = new GameObject("Line", typeof(RectTransform));
            textGo.transform.SetParent(canvasGo.transform, false);
            var rt = (RectTransform)textGo.transform;
            float y = Mathf.Clamp01(height);
            rt.anchorMin = new Vector2(0.05f, y);
            rt.anchorMax = new Vector2(0.95f, y);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(0f, maxSize > 120f ? 420f : 260f);
            rt.anchoredPosition = Vector2.zero;

            var text = textGo.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset font = FindCaptionFont();
            if (font != null) text.font = font;
            text.text = "";
            text.alignment = TextAlignmentOptions.Center;
            text.fontStyle = FontStyles.Bold;
            text.enableAutoSizing = true;
            text.fontSizeMin = 60f;
            text.fontSizeMax = maxSize;
            text.color = Color.white;
            text.raycastTarget = false;
            text.outlineWidth = 0.3f;
            text.outlineColor = new Color32(0, 0, 0, 255);
            return text;
        }

        /// <summary>A bold display font: Anton (bundled with Film Studio, made into a static TMP font on first use),
        /// else another heavy font in the project, else TMP's default.</summary>
        private static TMP_FontAsset FindCaptionFont()
        {
            foreach (string name in new[] { "Anton", "Bebas", "Impact", "Oswald", "Montserrat-Black", "Montserrat" })
            foreach (string guid in AssetDatabase.FindAssets($"{name} t:TMP_FontAsset"))
            {
                var f = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(AssetDatabase.GUIDToAssetPath(guid));
                if (f != null) return f;
            }
            foreach (string guid in AssetDatabase.FindAssets("Anton-Regular t:Font"))
            {
                string ttfPath = AssetDatabase.GUIDToAssetPath(guid);
                var ttf = AssetDatabase.LoadAssetAtPath<Font>(ttfPath);
                if (ttf == null) continue;
                try
                {
                    TMP_FontAsset fa = TMP_FontAsset.CreateFontAsset(ttf, 90, 9, UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024);
                    fa.TryAddCharacters(" ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789.,!?'\"*-:;()%&$#@/+…’");
                    fa.atlasPopulationMode = AtlasPopulationMode.Static; // no runtime atlas edits (they cause reimport churn)
                    string path = Path.Combine(Path.GetDirectoryName(ttfPath) ?? "Assets", "Anton SDF.asset").Replace('\\', '/');
                    AssetDatabase.CreateAsset(fa, path);
                    fa.atlasTextures[0].name = "Anton Atlas";
                    AssetDatabase.AddObjectToAsset(fa.atlasTextures[0], fa);
                    fa.material.name = "Anton Material";
                    AssetDatabase.AddObjectToAsset(fa.material, fa);
                    AssetDatabase.SaveAssets();
                    return fa;
                }
                catch (System.Exception e) { Debug.LogWarning($"[FilmStudio] Could not build the Anton caption font: {e.Message}"); }
            }
            return TMP_Settings.defaultFontAsset;
        }

        // ── Transcription ─────────────────────────────────────────────────────────

        /// <summary>Runs faster-whisper on the clip and returns word timings (clip time).</summary>
        public static async Task<List<VoWord>> TranscribeAsync(string clipAssetPath)
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string audio = Path.GetFullPath(Path.Combine(projectRoot, clipAssetPath));
            // Transcripts are cached next to the clip (<clip>.words.json) so each voice-over is transcribed once.
            string cache = Path.ChangeExtension(audio, null) + ".words.json";
            if (File.Exists(cache))
            {
                var cached = JsonConvert.DeserializeAnonymousType(File.ReadAllText(cache), new { words = new List<VoWord>() });
                if (cached?.words != null && cached.words.Count > 0) return cached.words;
            }
            string script = ScriptPath();
            if (script == null) throw new IOException("transcribe_words.py not found next to StudioVoiceOver.cs.");
            string outJson = Path.Combine(Path.GetTempPath(), $"filmstudio_words_{System.Guid.NewGuid():N}.json");
            FilmStudioSettings st = FilmStudioSettings.instance;

            var psi = new ProcessStartInfo
            {
                FileName = string.IsNullOrWhiteSpace(st.pythonPath) ? "python" : st.pythonPath,
                Arguments = $"\"{script}\" \"{audio}\" \"{outJson}\" {st.whisperModel}",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            string stderr = await Task.Run(() =>
            {
                using Process p = Process.Start(psi);
                if (p == null) return "could not start Python";
                string err = p.StandardError.ReadToEnd();
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode == 0 ? null : err;
            });
            if (stderr != null)
            {
                if (stderr.Contains("No module named") && stderr.Contains("faster_whisper"))
                    throw new IOException("Python can't find faster-whisper. Run: pip install faster-whisper (then try again).");
                throw new IOException("Transcription failed:\n" + stderr.Trim());
            }
            string json = File.ReadAllText(outJson);
            var result = JsonConvert.DeserializeAnonymousType(json, new { words = new List<VoWord>() });
            File.Delete(outJson);
            try { File.WriteAllText(cache, json); } catch (IOException) { /* cache is optional */ }
            return result.words ?? new List<VoWord>();
        }

        private static string ScriptPath()
        {
            foreach (string guid in AssetDatabase.FindAssets("transcribe_words"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (p.EndsWith("transcribe_words.py"))
                    return Path.GetFullPath(Path.Combine(Directory.GetParent(Application.dataPath).FullName, p));
            }
            return null;
        }

        // ── Cutting to the voice-over ─────────────────────────────────────────────

        /// <summary>Film-time starts of every word (cut points).</summary>
        public static List<float> WordStarts(VoiceOver vo)
        {
            var list = new List<float>();
            if (vo?.words == null) return list;
            foreach (VoWord w in vo.words) list.Add(vo.offset + w.t);
            list.Sort();
            return list;
        }

        /// <summary>Nearest word start within <paramref name="radius"/> of t, else t.</summary>
        public static float Snap(VoiceOver vo, float t, float radius)
        {
            float best = t, bestD = radius;
            foreach (float w in WordStarts(vo))
            {
                float d = Mathf.Abs(w - t);
                if (d < bestD) { bestD = d; best = w; }
            }
            return best;
        }

        /// <summary>Moves every cut onto the nearest word start (keeping shots at least MinShot long) and makes the
        /// film end with the voice-over.</summary>
        public static void SnapAllCuts(Screenplay s, float radius = 0.35f)
        {
            if (s?.voiceOver == null || s.shots.Count == 0) return;
            s.RecomputeTiming();
            var cuts = new List<float>();
            float t = 0f;
            for (int i = 0; i < s.shots.Count - 1; i++) { t += s.shots[i].duration; cuts.Add(t); }
            float prev = 0f;
            for (int i = 0; i < cuts.Count; i++)
            {
                float c = Snap(s.voiceOver, cuts[i], radius);
                c = Mathf.Max(c, prev + MinShot);
                cuts[i] = c;
                prev = c;
            }
            float end = s.durationSec;
            AudioClip clip = LoadClip(s.voiceOver);
            if (clip != null) end = Mathf.Max(prev + MinShot, s.voiceOver.offset + clip.length + 0.4f);
            prev = 0f;
            for (int i = 0; i < s.shots.Count; i++)
            {
                float next = i < cuts.Count ? cuts[i] : end;
                SetDuration(s.shots[i], next - prev);
                prev = next;
            }
            s.RecomputeTiming();
        }

        /// <summary>Changes a shot's length, keeping its action/SFX times inside it.</summary>
        public static void SetDuration(Shot shot, float duration)
        {
            float old = shot.duration;
            duration = Mathf.Max(MinShot, duration);
            shot.duration = duration;
            if (old <= 0f) return;
            float k = duration / old;
            if (k >= 1f) return;
            // Shrinking: compress timings proportionally so nothing falls past the cut.
            foreach (ActorAction a in shot.actions) a.t = Mathf.Min(a.t * k, duration - 0.02f);
            foreach (SfxCue c in shot.sfx) c.t = Mathf.Min(c.t * k, duration - 0.02f);
        }
    }
}
