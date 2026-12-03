using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

namespace GoodCopBadCop.FilmStudio
{
    /// <summary>
    /// Hands-on editor for a Film Studio short: a preview, a shot inspector and a timeline with the shots (thumbnails,
    /// drag to trim / reorder, split at the playhead), the voice-over waveform, the spoken words and the caption lines.
    /// Cuts snap to word starts. Edits stay in memory until Build, which saves a new revision and rebuilds the Timeline.
    /// </summary>
    public class FilmEditorWindow : EditorWindow
    {
        // ── Layout ────────────────────────────────────────────────────────────────
        private const float LabelW = 78f;
        private const float RulerH = 20f;
        private const float ShotLaneH = 70f;
        private const float VoLaneH = 44f;
        private const float WordLaneH = 22f;
        private const float CapLaneH = 24f;
        private const float LaneGap = 3f;
        private const float TimelineH = RulerH + ShotLaneH + VoLaneH + WordLaneH + CapLaneH + LaneGap * 5f + 18f;
        private const float EdgeGrab = 6f;
        private const float SnapPx = 9f;

        private static readonly Color LaneBg = new(0f, 0f, 0f, 0.22f);
        private static readonly Color ShotCol = new(0.21f, 0.23f, 0.27f);
        private static readonly Color ShotSel = new(0.96f, 0.47f, 0.13f);
        private static readonly Color Playhead = new(1f, 0.25f, 0.25f);
        private static readonly Color Wave = new(0.35f, 0.75f, 1f, 0.9f);
        private static readonly Color WordCol = new(1f, 0.85f, 0.15f, 0.22f);
        private static readonly Color WordEmph = new(0.92f, 0.12f, 0.18f, 0.55f);
        private static readonly Color CapCol = new(1f, 1f, 1f, 0.08f);
        private static readonly Color Blocked = new(0.9f, 0.1f, 0.1f, 0.6f);

        // ── State ─────────────────────────────────────────────────────────────────
        [SerializeField] private string _slug = "";
        [SerializeField] private int _revision;
        [SerializeField] private string _json;
        [SerializeField] private bool _dirty;
        [SerializeField] private float _pxPerSec = 70f;
        [SerializeField] private float _playhead;
        [SerializeField] private int _selected = -1;

        private Screenplay _sp;
        private StudioCatalog _catalog;
        private string _status = "";
        private readonly List<string> _undo = new();
        private string _snapshot;

        private Vector2 _tlScroll, _inspScroll;
        private bool _playing;
        private double _playStartReal;
        private float _playStartTime;
        private bool _audioStarted;

        private readonly Dictionary<int, Texture2D> _thumbs = new();
        private readonly Queue<int> _thumbQueue = new();
        private Texture2D _preview;
        private double _lastPreviewAt;
        private bool _previewStale = true;

        private AudioClip _waveClip;
        private float[] _wave;
        private const int WaveBuckets = 4000;

        private enum DragKind { None, Trim, Move, Playhead }
        private DragKind _drag;
        private int _dragIndex;
        private Vector2 _dragFrom;
        private bool _moveStarted;
        private int _dropIndex = -1;
        private float _dragOrigDur;

        private bool _transcribing;
        private string[] _blockers = new string[0];

        // ── Menu ──────────────────────────────────────────────────────────────────

        [MenuItem("Tools/Film Studio/Film Editor (timeline)", priority = 1)]
        public static void Open()
        {
            var w = GetWindow<FilmEditorWindow>("Film Editor");
            w.minSize = new Vector2(980f, 560f);
            w.Show();
        }

        private void OnEnable()
        {
            if (!string.IsNullOrEmpty(_json))
            {
                try { _sp = JsonConvert.DeserializeObject<Screenplay>(_json); _sp?.RecomputeTiming(); }
                catch (Exception) { _sp = null; }
                _snapshot = _json;
            }
            EditorApplication.update += Tick;
            RefreshBlockers();
        }

        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            StopAudio();
            ClearThumbs();
            if (_preview != null) DestroyImmediate(_preview);
        }

        // ── GUI ───────────────────────────────────────────────────────────────────

        private void OnGUI()
        {
            FilmStudioStyles.Ensure();
            DrawToolbar();
            if (_sp == null)
            {
                GUILayout.FlexibleSpace();
                EditorGUILayout.HelpBox("Pick a film and revision above (or generate one in Tools/Film Studio/Open Film Studio).", MessageType.Info);
                GUILayout.FlexibleSpace();
                return;
            }

            HandleKeys();

            Rect top = new Rect(0, EditorGUIUtility.singleLineHeight + 6f, position.width, position.height - TimelineH - EditorGUIUtility.singleLineHeight - 26f);
            float previewW = Mathf.Min(top.height * 9f / 16f, position.width * 0.32f);
            DrawPreview(new Rect(top.x + 6, top.y + 4, previewW, top.height - 8));
            GUILayout.BeginArea(new Rect(top.x + previewW + 16, top.y + 4, top.width - previewW - 22, top.height - 8));
            _inspScroll = EditorGUILayout.BeginScrollView(_inspScroll);
            if (_selected >= 0 && _selected < _sp.shots.Count) DrawShotInspector(_sp.shots[_selected]);
            else DrawVoicePanel();
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();

            DrawTimeline(new Rect(0, position.height - TimelineH - 20f, position.width, TimelineH));
            DrawStatusBar(new Rect(0, position.height - 20f, position.width, 20f));
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                string[] films = FilmSlugs();
                int fi = Array.IndexOf(films, _slug);
                int nfi = EditorGUILayout.Popup(fi, films, EditorStyles.toolbarPopup, GUILayout.Width(200));
                if (nfi != fi && nfi >= 0 && ConfirmDiscard()) LoadLatest(films[nfi]);

                if (!string.IsNullOrEmpty(_slug))
                {
                    string[] revs = Revisions(_slug);
                    string[] labels = revs.Select(p => "v" + RevisionOf(p)).ToArray();
                    int ri = Array.FindIndex(revs, p => RevisionOf(p) == _revision);
                    int nri = EditorGUILayout.Popup(ri, labels, EditorStyles.toolbarPopup, GUILayout.Width(60));
                    if (nri != ri && nri >= 0 && ConfirmDiscard()) Load(_slug, revs[nri]);
                }
                GUILayout.Space(8);
                using (new EditorGUI.DisabledScope(_sp == null))
                {
                    if (GUILayout.Button(_playing ? "■ Stop" : "▶ Play", EditorStyles.toolbarButton, GUILayout.Width(60))) TogglePlay();
                    if (GUILayout.Button(new GUIContent("Undo", "Ctrl+Z"), EditorStyles.toolbarButton, GUILayout.Width(44))) Undo();
                    if (GUILayout.Button(new GUIContent("Split", "Split the shot under the playhead (S)"), EditorStyles.toolbarButton, GUILayout.Width(40))) SplitAtPlayhead();
                    using (new EditorGUI.DisabledScope(_sp?.voiceOver == null || _sp.voiceOver.words.Count == 0))
                        if (GUILayout.Button(new GUIContent("Cut to VO", "Move every cut onto the nearest spoken word and end the film with the voice-over"), EditorStyles.toolbarButton, GUILayout.Width(66)))
                        { PushUndo(); StudioVoiceOver.SnapAllCuts(_sp); Changed("Cuts snapped to the voice-over."); }
                }
                GUILayout.FlexibleSpace();
                GUILayout.Label("Zoom", EditorStyles.miniLabel);
                _pxPerSec = GUILayout.HorizontalSlider(_pxPerSec, 20f, 260f, GUILayout.Width(110));
                GUILayout.Space(8);
                using (new EditorGUI.DisabledScope(_sp == null || EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    if (GUILayout.Button(_dirty ? "Build ●" : "Build", EditorStyles.toolbarButton, GUILayout.Width(60))) Build();
                    FilmInstance film = CurrentFilm();
                    using (new EditorGUI.DisabledScope(film == null || _dirty || FilmRecorder.IsRecording))
                        if (GUILayout.Button("● Record", EditorStyles.toolbarButton, GUILayout.Width(66))) Record(film);
                }
            }
        }

        private void DrawStatusBar(Rect r)
        {
            EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.25f));
            string text = _status;
            if (_blockers.Length > 0) text = $"⚠ {_blockers.Length} shot(s) failed the render check.  " + text;
            GUI.Label(new Rect(r.x + 6, r.y + 2, r.width - 12, r.height), text, EditorStyles.miniLabel);
        }

        // ── Preview ───────────────────────────────────────────────────────────────

        private void DrawPreview(Rect r)
        {
            EditorGUI.DrawRect(r, Color.black);
            FilmInstance film = CurrentFilm();
            if (film == null || _dirty)
            {
                GUI.Label(r, _dirty ? "Edited — Build to preview" : "Not built yet — press Build", CenteredGrey());
                return;
            }
            if (_preview != null) GUI.DrawTexture(r, _preview, ScaleMode.ScaleToFit);
            GUI.Label(new Rect(r.x + 6, r.yMax - 20, r.width, 18), $"{_playhead:0.00}s", EditorStyles.whiteMiniLabel);
        }

        private void RenderPreview()
        {
            FilmInstance film = CurrentFilm();
            if (film == null || _dirty) return;
            if (_preview != null) DestroyImmediate(_preview);
            _preview = StudioShotVerifier.RenderThumbnail(film, _playhead, 270, 480);
            _previewStale = false;
            _lastPreviewAt = EditorApplication.timeSinceStartup;
        }

        // ── Shot inspector ────────────────────────────────────────────────────────

        private void DrawShotInspector(Shot shot)
        {
            EnsureCatalog();
            StudioCatalog.SetEntry set = _catalog != null ? _catalog.FindSet(_sp.setId) : null;
            string[] cast = new[] { "" }.Concat(_sp.cast.Select(c => c.actorId)).ToArray();
            string[] points = new[] { "" }.Concat(set != null ? set.points.Select(p => p.pointId) : Enumerable.Empty<string>())
                .Concat(set != null ? set.marks.Select(m => m.markId) : Enumerable.Empty<string>()).ToArray();
            string[] spots = new[] { "" }.Concat(set != null ? set.cameraSpots.Select(c => c.spotId) : Enumerable.Empty<string>()).ToArray();

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Shot {shot.id}", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Voice-over / captions", EditorStyles.miniButton)) _selected = -1;
                if (GUILayout.Button("Duplicate", EditorStyles.miniButton)) { DuplicateShot(_selected); return; }
                if (GUILayout.Button("Delete", EditorStyles.miniButton)) { DeleteShot(_selected); return; }
            }
            string blocker = _blockers.FirstOrDefault(b => b.StartsWith(shot.id + ":"));
            if (blocker != null) EditorGUILayout.HelpBox(blocker, MessageType.Error);

            EditorGUI.BeginChangeCheck();
            float dur = EditorGUILayout.Slider("Duration", shot.duration, StudioVoiceOver.MinShot, 8f);
            shot.caption = EditorGUILayout.TextField("Caption (no VO)", shot.caption);
            shot.notes = EditorGUILayout.TextField("Notes", shot.notes);

            GUILayout.Space(4);
            GUILayout.Label("Camera", EditorStyles.boldLabel);
            ShotCamera c = shot.camera ??= new ShotCamera();
            c.framing = Pick("Framing", c.framing, ScreenplayVocabulary.Framings);
            c.subjectActorId = Pick("Subject", c.subjectActorId, cast);
            if (c.framing == "over_shoulder" || c.framing == "pov") c.secondaryActorId = Pick("Over shoulder of", c.secondaryActorId, cast);
            c.targetId = Pick("Frame prop / mark", c.targetId, points);
            c.foregroundId = Pick("Shoot past", c.foregroundId, points);
            c.spotId = Pick("Camera spot", c.spotId, spots);
            c.angle = Pick("Angle", string.IsNullOrEmpty(c.angle) ? "eye_level" : c.angle, ScreenplayVocabulary.Angles);
            c.move = Pick("Move", c.move, ScreenplayVocabulary.Moves);
            if (c.move != "static") c.moveAmount = EditorGUILayout.Slider("Move amount", c.moveAmount, 0f, 1f);
            c.shake = EditorGUILayout.Slider("Handheld shake", c.shake, 0f, 1f);
            c.dutch = EditorGUILayout.Slider("Dutch tilt", c.dutch, -30f, 30f);
            c.fov = EditorGUILayout.Slider(new GUIContent("Lens FOV (0 = auto)"), c.fov, 0f, 90f);
            c.blendIn = Pick("Cut in", c.blendIn, ScreenplayVocabulary.Blends);

            GUILayout.Space(6);
            GUILayout.Label("Actions (seconds into the shot)", EditorStyles.boldLabel);
            int remove = -1;
            for (int i = 0; i < shot.actions.Count; i++)
            {
                ActorAction a = shot.actions[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    a.t = EditorGUILayout.FloatField(a.t, GUILayout.Width(44));
                    a.actorId = PickInline(a.actorId, cast.Skip(1).ToArray(), 110);
                    a.type = PickInline(a.type, ScreenplayVocabulary.ActionTypes, 86);
                    switch (a.type)
                    {
                        case "anim":
                            a.clipId = PickInline(a.clipId, ClipsOf(a.actorId), 170);
                            break;
                        case "move":
                            a.toMarkId = PickInline(a.toMarkId, set != null ? set.marks.Select(m => m.markId).ToArray() : new string[0], 170);
                            break;
                        case "face":
                            a.faceTargetId = PickInline(a.faceTargetId, cast.Skip(1).Concat(points.Skip(1)).ToArray(), 170);
                            break;
                        default:
                            GUILayout.Space(174);
                            break;
                    }
                    if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20))) remove = i;
                }
            }
            if (remove >= 0) shot.actions.RemoveAt(remove);
            if (GUILayout.Button("+ action", EditorStyles.miniButton, GUILayout.Width(80)))
                shot.actions.Add(new ActorAction { actorId = c.subjectActorId ?? "", type = "anim", t = 0f });

            GUILayout.Space(6);
            GUILayout.Label("Sound effects", EditorStyles.boldLabel);
            string[] sfxIds = _catalog != null ? _catalog.sfx.Select(x => x.sfxId).ToArray() : new string[0];
            remove = -1;
            for (int i = 0; i < shot.sfx.Count; i++)
            {
                SfxCue cue = shot.sfx[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    cue.t = EditorGUILayout.FloatField(cue.t, GUILayout.Width(44));
                    cue.sfxId = PickInline(cue.sfxId, sfxIds, 260);
                    cue.volume = GUILayout.HorizontalSlider(cue.volume, 0f, 1.5f, GUILayout.Width(70));
                    if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20))) remove = i;
                }
            }
            if (remove >= 0) shot.sfx.RemoveAt(remove);
            if (GUILayout.Button("+ sound", EditorStyles.miniButton, GUILayout.Width(80)) && sfxIds.Length > 0)
                shot.sfx.Add(new SfxCue { t = 0f, sfxId = sfxIds[0], volume = 0.8f });

            if (EditorGUI.EndChangeCheck())
            {
                PushUndo();
                if (Mathf.Abs(dur - shot.duration) > 0.0001f) StudioVoiceOver.SetDuration(shot, dur);
                Changed($"Edited {shot.id}.");
            }
        }

        // ── Voice-over panel ──────────────────────────────────────────────────────

        private void DrawVoicePanel()
        {
            GUILayout.Label(_sp.title, EditorStyles.boldLabel);
            GUILayout.Label($"{_sp.shots.Count} shots · {_sp.durationSec:0.0}s · set '{_sp.setId}'", EditorStyles.miniLabel);
            GUILayout.Space(6);
            GUILayout.Label("Voice-over", EditorStyles.boldLabel);
            VoiceOver vo = _sp.voiceOver;
            AudioClip clip = StudioVoiceOver.LoadClip(vo);
            EditorGUI.BeginChangeCheck();
            var newClip = (AudioClip)EditorGUILayout.ObjectField("Clip", clip, typeof(AudioClip), false);
            if (EditorGUI.EndChangeCheck())
            {
                PushUndo();
                if (newClip == null) _sp.voiceOver = null;
                else
                {
                    vo ??= _sp.voiceOver = new VoiceOver();
                    string path = AssetDatabase.GetAssetPath(newClip);
                    if (path != vo.clipPath) vo.words.Clear();
                    vo.clipPath = path;
                }
                _wave = null;
                Changed("Voice-over clip set." + (newClip != null ? " Press Transcribe for word timings." : ""));
                return;
            }
            if (vo == null)
            {
                EditorGUILayout.HelpBox("Drop a voice-over AudioClip (import the .wav into Assets first). Transcribe it to get word-timed captions, then 'Cut to VO' snaps every cut to the words.", MessageType.Info);
                return;
            }

            EditorGUI.BeginChangeCheck();
            vo.offset = EditorGUILayout.FloatField("Starts at (s)", vo.offset);
            vo.volume = EditorGUILayout.Slider("Volume", vo.volume, 0f, 2f);
            vo.sfxVolume = EditorGUILayout.Slider("Game SFX under VO", vo.sfxVolume, 0f, 1f);
            vo.captions = EditorGUILayout.Toggle("Burn-in captions", vo.captions);
            using (new EditorGUI.DisabledScope(!vo.captions))
            {
                vo.wordsPerCaption = EditorGUILayout.IntSlider("Words per line", vo.wordsPerCaption, 1, 6);
                vo.captionHeight = EditorGUILayout.Slider("Caption height", vo.captionHeight, 0.08f, 0.9f);
            }
            if (EditorGUI.EndChangeCheck()) { PushUndo(); Changed("Voice-over settings changed."); }

            GUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(_transcribing || clip == null))
                    if (GUILayout.Button(_transcribing ? "Transcribing…" : vo.words.Count > 0 ? "Re-transcribe" : "Transcribe", GUILayout.Width(120)))
                        Transcribe();
                GUILayout.Label(vo.words.Count > 0 ? $"{vo.words.Count} words" : "no word timings yet", EditorStyles.miniLabel);
            }
            if (clip != null && _sp.durationSec + 0.05f < vo.offset + clip.length)
                EditorGUILayout.HelpBox($"The film ({_sp.durationSec:0.0}s) is shorter than the voice-over ({vo.offset + clip.length:0.0}s). 'Cut to VO' fixes the end.", MessageType.Warning);
            GUILayout.Space(4);
            EditorGUILayout.HelpBox("Timeline: drag a shot's right edge to trim (snaps to words; hold Shift to stop snapping), drag a shot to reorder, " +
                                    "click the ruler to scrub, double-click a word to make it the emphasis colour, S splits at the playhead, Space plays, Del deletes.", MessageType.None);
        }

        private async void Transcribe()
        {
            VoiceOver vo = _sp?.voiceOver;
            if (vo == null) return;
            _transcribing = true;
            _status = "Transcribing the voice-over (faster-whisper)…";
            Repaint();
            try
            {
                List<VoWord> words = await StudioVoiceOver.TranscribeAsync(vo.clipPath);
                PushUndo();
                vo.words = words;
                Changed($"Transcribed {words.Count} words. Press 'Cut to VO' to snap cuts, then Build.");
            }
            catch (Exception e)
            {
                _status = e.Message.Split('\n')[0];
                Debug.LogError($"[FilmStudio] {e.Message}");
            }
            finally
            {
                _transcribing = false;
                Repaint();
            }
        }

        // ── Timeline ──────────────────────────────────────────────────────────────

        private void DrawTimeline(Rect area)
        {
            EditorGUI.DrawRect(area, new Color(0.13f, 0.13f, 0.14f));
            float y0 = area.y + 2f;
            Rect ruler = new Rect(LabelW, y0, area.width - LabelW, RulerH);
            Rect shots = new Rect(LabelW, ruler.yMax + LaneGap, ruler.width, ShotLaneH);
            Rect vo = new Rect(LabelW, shots.yMax + LaneGap, ruler.width, VoLaneH);
            Rect words = new Rect(LabelW, vo.yMax + LaneGap, ruler.width, WordLaneH);
            Rect caps = new Rect(LabelW, words.yMax + LaneGap, ruler.width, CapLaneH);

            GUI.Label(new Rect(6, shots.y + 4, LabelW, 18), "Shots", EditorStyles.boldLabel);
            GUI.Label(new Rect(6, vo.y + 4, LabelW, 18), "Voice-over", EditorStyles.miniBoldLabel);
            GUI.Label(new Rect(6, words.y + 3, LabelW, 18), "Words", EditorStyles.miniBoldLabel);
            GUI.Label(new Rect(6, caps.y + 4, LabelW, 18), "Captions", EditorStyles.miniBoldLabel);

            float filmLen = Mathf.Max(_sp.durationSec, ClipEnd());
            float contentW = Mathf.Max(ruler.width, filmLen * _pxPerSec + 160f);
            Rect view = new Rect(LabelW, y0, area.width - LabelW, area.height - 4f);
            Rect content = new Rect(0, 0, contentW, view.height - 16f);
            _tlScroll = GUI.BeginScrollView(view, _tlScroll, content, true, false);

            float ox = 0f, oy = -y0; // content-space offsets
            Rect rRuler = Off(ruler, ox, oy, contentW), rShots = Off(shots, ox, oy, contentW), rVo = Off(vo, ox, oy, contentW),
                 rWords = Off(words, ox, oy, contentW), rCaps = Off(caps, ox, oy, contentW);
            foreach (Rect lane in new[] { rShots, rVo, rWords, rCaps }) EditorGUI.DrawRect(lane, LaneBg);

            DrawRuler(rRuler, filmLen);
            DrawShots(rShots);
            DrawWave(rVo);
            DrawWords(rWords);
            DrawCaptions(rCaps);

            // Playhead
            float px = X(_playhead);
            EditorGUI.DrawRect(new Rect(px - 0.5f, rRuler.y, 1.5f, rCaps.yMax - rRuler.y), Playhead);
            HandleTimelineMouse(rRuler, rShots, rWords, rCaps.yMax);
            GUI.EndScrollView();
        }

        private static Rect Off(Rect r, float ox, float oy, float w) => new Rect(0, r.y + oy, w, r.height);

        private float X(float t) => 8f + t * _pxPerSec;
        private float T(float x) => Mathf.Max(0f, (x - 8f) / _pxPerSec);

        private void DrawRuler(Rect r, float len)
        {
            float step = _pxPerSec >= 120 ? 0.5f : _pxPerSec >= 45 ? 1f : 2f;
            for (float t = 0; t <= len + 2f; t += step)
            {
                float x = X(t);
                bool major = Mathf.Abs(t - Mathf.Round(t)) < 0.01f && ((int)Mathf.Round(t)) % (step >= 2f ? 4 : 2) == 0;
                EditorGUI.DrawRect(new Rect(x, r.yMax - (major ? 9 : 5), 1, major ? 9 : 5), new Color(1, 1, 1, 0.35f));
                if (major) GUI.Label(new Rect(x + 2, r.y, 40, 14), $"{t:0}s", EditorStyles.miniLabel);
            }
            EditorGUI.DrawRect(new Rect(X(_sp.durationSec), r.y, 2, r.height), new Color(1, 1, 1, 0.5f));
        }

        private void DrawShots(Rect lane)
        {
            for (int i = 0; i < _sp.shots.Count; i++)
            {
                Shot s = _sp.shots[i];
                Rect r = new Rect(X(s.start) + 1, lane.y + 2, Mathf.Max(4f, s.duration * _pxPerSec - 2), lane.height - 4);
                bool sel = i == _selected;
                EditorGUI.DrawRect(r, sel ? Color.Lerp(ShotCol, ShotSel, 0.35f) : ShotCol);
                if (_blockers.Any(b => b.StartsWith(s.id + ":"))) EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 3), Blocked);
                if (sel) DrawOutline(r, ShotSel);

                float tx = r.x + 2;
                if (_thumbs.TryGetValue(i, out Texture2D th) && th != null && !_dirty && r.width > 40)
                {
                    float tw = (r.height - 4) * 9f / 16f;
                    GUI.DrawTexture(new Rect(r.x + 2, r.y + 2, tw, r.height - 4), th, ScaleMode.ScaleAndCrop);
                    tx += tw + 3;
                }
                if (r.xMax - tx > 24)
                {
                    var labelRect = new Rect(tx, r.y + 2, r.xMax - tx - 2, r.height - 4);
                    string subject = !string.IsNullOrEmpty(s.camera?.targetId) ? s.camera.targetId : s.camera?.subjectActorId;
                    GUI.Label(labelRect, $"<b>{s.id}</b> {s.duration:0.0}s\n{s.camera?.framing}\n{subject}", RichMini());
                }
                // trim handle
                EditorGUI.DrawRect(new Rect(r.xMax - 2, r.y + 8, 2, r.height - 16), new Color(1, 1, 1, sel ? 0.8f : 0.3f));
            }
            if (_drag == DragKind.Move && _moveStarted && _dropIndex >= 0)
            {
                float x = _dropIndex < _sp.shots.Count ? X(_sp.shots[_dropIndex].start) : X(_sp.durationSec);
                EditorGUI.DrawRect(new Rect(x - 1.5f, lane.y, 3, lane.height), ShotSel);
            }
        }

        private void DrawWave(Rect lane)
        {
            VoiceOver vo = _sp.voiceOver;
            AudioClip clip = StudioVoiceOver.LoadClip(vo);
            if (clip == null) { GUI.Label(new Rect(X(0) + 4, lane.y + 12, 400, 18), "no voice-over (set one in the Voice-over panel)", EditorStyles.miniLabel); return; }
            EnsureWave(clip);
            float x0 = X(vo.offset), x1 = X(vo.offset + clip.length);
            EditorGUI.DrawRect(new Rect(x0, lane.y + 1, x1 - x0, lane.height - 2), new Color(0.35f, 0.75f, 1f, 0.08f));
            float mid = lane.center.y, half = lane.height * 0.46f;
            if (_wave == null) { EditorGUI.DrawRect(new Rect(x0, mid - 1, x1 - x0, 2), Wave); return; }
            float vx0 = Mathf.Max(x0, _tlScroll.x), vx1 = Mathf.Min(x1, _tlScroll.x + position.width);
            for (float x = vx0; x < vx1; x += 1f)
            {
                int b = Mathf.Clamp((int)((x - x0) / (x1 - x0) * WaveBuckets), 0, WaveBuckets - 1);
                float a = _wave[b];
                EditorGUI.DrawRect(new Rect(x, mid - a * half, 1, Mathf.Max(1f, 2f * a * half)), Wave);
            }
        }

        private void DrawWords(Rect lane)
        {
            VoiceOver vo = _sp.voiceOver;
            if (vo?.words == null) return;
            foreach (VoWord w in vo.words)
            {
                float x0 = X(vo.offset + w.t), x1 = Mathf.Max(x0 + 3, X(vo.offset + w.end));
                Rect r = new Rect(x0, lane.y + 1, x1 - x0 - 1, lane.height - 2);
                EditorGUI.DrawRect(r, w.emphasis ? WordEmph : WordCol);
                EditorGUI.DrawRect(new Rect(x0, lane.y, 1, lane.height), new Color(1f, 0.85f, 0.15f, 0.7f));
                if (r.width > 14) GUI.Label(r, w.text, EditorStyles.miniLabel);
            }
        }

        private void DrawCaptions(Rect lane)
        {
            VoiceOver vo = _sp.voiceOver;
            if (vo == null || !vo.captions || vo.words.Count == 0) return;
            foreach (CaptionChunk c in StudioVoiceOver.BuildChunks(vo, _sp.durationSec))
            {
                Rect r = new Rect(X(c.start), lane.y + 2, Mathf.Max(3, (c.end - c.start) * _pxPerSec - 2), lane.height - 4);
                EditorGUI.DrawRect(r, CapCol);
                if (r.width > 20) GUI.Label(r, string.Join(" ", c.words.Select(w => w.text)), EditorStyles.miniLabel);
            }
        }

        private void HandleTimelineMouse(Rect ruler, Rect shots, Rect words, float bottom)
        {
            Event e = Event.current;
            Vector2 m = e.mousePosition;

            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (shots.Contains(m))
                {
                    int i = ShotAt(m.x);
                    if (i >= 0)
                    {
                        Shot s = _sp.shots[i];
                        float right = X(s.start + s.duration);
                        _selected = i;
                        _dragIndex = i;
                        _dragFrom = m;
                        if (Mathf.Abs(m.x - right) <= EdgeGrab) { PushUndo(); _drag = DragKind.Trim; _dragOrigDur = s.duration; }
                        else { _drag = DragKind.Move; _moveStarted = false; _dropIndex = -1; }
                        e.Use();
                        return;
                    }
                }
                if (words.Contains(m) && e.clickCount == 2)
                {
                    VoWord w = WordAt(m.x);
                    if (w != null) { PushUndo(); w.emphasis = !w.emphasis; Changed($"'{w.text}' emphasis {(w.emphasis ? "on" : "off")}."); e.Use(); return; }
                }
                if (m.y >= ruler.y && m.y <= bottom)
                {
                    _drag = DragKind.Playhead;
                    SetPlayhead(T(m.x));
                    e.Use();
                }
            }
            else if (e.type == EventType.MouseDrag && _drag != DragKind.None)
            {
                switch (_drag)
                {
                    case DragKind.Playhead:
                        SetPlayhead(T(m.x));
                        break;
                    case DragKind.Trim:
                    {
                        Shot s = _sp.shots[_dragIndex];
                        float end = T(m.x);
                        if (!e.shift && _sp.voiceOver != null) end = StudioVoiceOver.Snap(_sp.voiceOver, end, SnapPx / _pxPerSec);
                        s.duration = Mathf.Max(StudioVoiceOver.MinShot, end - s.start);
                        _sp.RecomputeTiming();
                        _dirty = true;
                        break;
                    }
                    case DragKind.Move:
                        if (!_moveStarted && Mathf.Abs(m.x - _dragFrom.x) > 5f) _moveStarted = true;
                        if (_moveStarted) _dropIndex = DropIndexAt(m.x);
                        break;
                }
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.MouseUp && _drag != DragKind.None)
            {
                if (_drag == DragKind.Trim)
                {
                    Shot s = _sp.shots[_dragIndex];
                    float d = s.duration;
                    s.duration = _dragOrigDur;
                    StudioVoiceOver.SetDuration(s, d); // keeps its actions inside a shorter shot
                    Changed($"{s.id} is now {s.duration:0.00}s.");
                }
                else if (_drag == DragKind.Move && _moveStarted && _dropIndex >= 0)
                {
                    int to = _dropIndex > _dragIndex ? _dropIndex - 1 : _dropIndex;
                    if (to != _dragIndex)
                    {
                        PushUndo();
                        Shot s = _sp.shots[_dragIndex];
                        _sp.shots.RemoveAt(_dragIndex);
                        _sp.shots.Insert(to, s);
                        Renumber();
                        _selected = to;
                        Changed($"Moved shot to position {to + 1}.");
                    }
                }
                _drag = DragKind.None;
                _moveStarted = false;
                _dropIndex = -1;
                e.Use();
                Repaint();
            }
        }

        private int ShotAt(float x)
        {
            float t = T(x);
            for (int i = 0; i < _sp.shots.Count; i++)
            {
                Shot s = _sp.shots[i];
                if (t >= s.start && t < s.start + s.duration + EdgeGrab / _pxPerSec) return i;
            }
            return -1;
        }

        private int DropIndexAt(float x)
        {
            float t = T(x);
            for (int i = 0; i < _sp.shots.Count; i++)
                if (t < _sp.shots[i].start + _sp.shots[i].duration * 0.5f) return i;
            return _sp.shots.Count;
        }

        private VoWord WordAt(float x)
        {
            VoiceOver vo = _sp.voiceOver;
            if (vo?.words == null) return null;
            float t = T(x);
            return vo.words.FirstOrDefault(w => t >= vo.offset + w.t && t <= vo.offset + Mathf.Max(w.end, w.t + 0.08f));
        }

        // ── Keys ──────────────────────────────────────────────────────────────────

        private void HandleKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown || GUIUtility.keyboardControl != 0) return;
            if (e.keyCode == KeyCode.Space) { TogglePlay(); e.Use(); }
            else if (e.keyCode == KeyCode.S && !e.control) { SplitAtPlayhead(); e.Use(); }
            else if ((e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace) && _selected >= 0) { DeleteShot(_selected); e.Use(); }
            else if (e.keyCode == KeyCode.Z && (e.control || e.command)) { Undo(); e.Use(); }
            else if (e.keyCode == KeyCode.LeftArrow) { SetPlayhead(_playhead - 1f / 30f); e.Use(); }
            else if (e.keyCode == KeyCode.RightArrow) { SetPlayhead(_playhead + 1f / 30f); e.Use(); }
        }

        // ── Shot operations ───────────────────────────────────────────────────────

        private void SplitAtPlayhead()
        {
            if (_sp == null) return;
            int i = _sp.shots.FindIndex(s => _playhead > s.start + StudioVoiceOver.MinShot && _playhead < s.start + s.duration - StudioVoiceOver.MinShot);
            if (i < 0) { _status = "Put the playhead inside a shot (at least 0.4s from its edges) to split it."; return; }
            PushUndo();
            Shot a = _sp.shots[i];
            float cut = _playhead - a.start;
            Shot b = JsonConvert.DeserializeObject<Shot>(JsonConvert.SerializeObject(a));
            b.duration = a.duration - cut;
            a.duration = cut;
            b.actions = b.actions.Where(x => x.t >= cut).ToList();
            foreach (ActorAction x in b.actions) x.t -= cut;
            b.sfx = b.sfx.Where(x => x.t >= cut).ToList();
            foreach (SfxCue x in b.sfx) x.t -= cut;
            a.actions = a.actions.Where(x => x.t < cut).ToList();
            a.sfx = a.sfx.Where(x => x.t < cut).ToList();
            _sp.shots.Insert(i + 1, b);
            Renumber();
            _selected = i + 1;
            Changed($"Split {a.id} at {_playhead:0.00}s.");
        }

        private void DuplicateShot(int i)
        {
            PushUndo();
            Shot copy = JsonConvert.DeserializeObject<Shot>(JsonConvert.SerializeObject(_sp.shots[i]));
            copy.locked = false;
            _sp.shots.Insert(i + 1, copy);
            Renumber();
            _selected = i + 1;
            Changed("Shot duplicated.");
        }

        private void DeleteShot(int i)
        {
            if (_sp.shots.Count <= 1) return;
            PushUndo();
            // Keep the blocking intact: hide/show/variant/move actions of a deleted shot move to the next shot's start.
            Shot gone = _sp.shots[i];
            Shot heir = i + 1 < _sp.shots.Count ? _sp.shots[i + 1] : i > 0 ? _sp.shots[i - 1] : null;
            if (heir != null)
                foreach (ActorAction a in gone.actions.Where(a => a.type != "anim"))
                    heir.actions.Insert(0, new ActorAction { actorId = a.actorId, t = 0f, type = a.type, clipId = a.clipId, toMarkId = a.toMarkId, faceTargetId = a.faceTargetId, moveSpeed = a.moveSpeed });
            _sp.shots.RemoveAt(i);
            Renumber();
            _selected = Mathf.Min(i, _sp.shots.Count - 1);
            Changed($"Deleted {gone.id}.");
        }

        private void Renumber()
        {
            for (int i = 0; i < _sp.shots.Count; i++) _sp.shots[i].id = $"s{i + 1:00}";
            _sp.RecomputeTiming();
        }

        // ── Build / record ────────────────────────────────────────────────────────

        private void Build()
        {
            if (!EnsureCatalog()) return;
            StopPlay();
            if (_dirty || _revision <= 0) _revision = NextRevision(_slug);
            ScreenplayValidator.Validate(_sp, _catalog, FilmStudioSettings.instance.maxDurationSec);
            FilmInstance film = FilmBuilder.Build(_sp, _catalog, _slug, _revision);
            if (film == null) { _status = "Build failed — see Console."; return; }
            _dirty = false;
            _json = JsonConvert.SerializeObject(_sp);
            _snapshot = _json;
            RefreshBlockers();
            _status = $"Built {film.OutputBaseName}: {film.warnings.Count} notes" + (film.blockers.Count > 0 ? $", {film.blockers.Count} blocked shot(s) (red)." : ", every shot passed the render check.");
            ClearThumbs();
            for (int i = 0; i < _sp.shots.Count; i++) _thumbQueue.Enqueue(i);
            _previewStale = true;
        }

        private void Record(FilmInstance film)
        {
            if (film == null) return;
            if (_blockers.Length > 0 && !EditorUtility.DisplayDialog("Some shots look blocked",
                    $"{_blockers.Length} shot(s) failed the render check:\n\n{string.Join("\n", _blockers)}\n\nRecord anyway?", "Record anyway", "Cancel"))
                return;
            StopPlay();
            FilmRecorder.Record(film.DirectorPath, film.duration, film.OutputBaseName);
            _status = "Recording… (enters Play Mode and exits by itself). Output goes to " + FilmStudioSettings.instance.recordingsFolder;
        }

        private FilmInstance CurrentFilm()
        {
            if (string.IsNullOrEmpty(_slug)) return null;
            FilmInstance f = FilmBuilder.Find(_slug);
            return f != null && f.revision == _revision ? f : null;
        }

        private void RefreshBlockers() =>
            _blockers = string.IsNullOrEmpty(_slug) ? new string[0] : StudioShotVerifier.StoredBlockers($"{_slug}_v{_revision}");

        // ── Playback ──────────────────────────────────────────────────────────────

        private void TogglePlay()
        {
            if (_playing) { StopPlay(); return; }
            if (_playhead >= _sp.durationSec - 0.05f) _playhead = 0f;
            _playing = true;
            _playStartReal = EditorApplication.timeSinceStartup;
            _playStartTime = _playhead;
            _audioStarted = false;
        }

        private void StopPlay()
        {
            _playing = false;
            StopAudio();
        }

        private void Tick()
        {
            if (_sp == null) return;
            if (_playing)
            {
                float t = _playStartTime + (float)(EditorApplication.timeSinceStartup - _playStartReal);
                if (t >= _sp.durationSec) { t = _sp.durationSec; StopPlay(); }
                _playhead = t;
                MaybeStartAudio();
                if (EditorApplication.timeSinceStartup - _lastPreviewAt > 1.0 / 15.0) RenderPreview();
                Repaint();
                return;
            }
            if (_drag == DragKind.None && _thumbQueue.Count > 0 && !_dirty)
            {
                FilmInstance film = CurrentFilm();
                if (film == null) { _thumbQueue.Clear(); return; }
                int i = _thumbQueue.Dequeue();
                if (i < _sp.shots.Count)
                {
                    Shot s = _sp.shots[i];
                    if (_thumbs.TryGetValue(i, out Texture2D old) && old != null) DestroyImmediate(old);
                    _thumbs[i] = StudioShotVerifier.RenderThumbnail(film, s.start + s.duration * 0.5f, 54, 96);
                }
                if (_thumbQueue.Count == 0) _previewStale = true;
                Repaint();
                return;
            }
            if (_previewStale && EditorApplication.timeSinceStartup - _lastPreviewAt > 0.08) { RenderPreview(); Repaint(); }
        }

        private void SetPlayhead(float t)
        {
            _playhead = Mathf.Clamp(t, 0f, Mathf.Max(_sp.durationSec, ClipEnd()));
            if (_playing) { _playStartTime = _playhead; _playStartReal = EditorApplication.timeSinceStartup; StopAudio(); _audioStarted = false; }
            _previewStale = true;
            Repaint();
        }

        // Editor audio preview through UnityEditor.AudioUtil (internal); silently unavailable if the API changes.
        private static MethodInfo _playClip, _stopClips;

        private void MaybeStartAudio()
        {
            if (_audioStarted) return;
            VoiceOver vo = _sp.voiceOver;
            AudioClip clip = StudioVoiceOver.LoadClip(vo);
            if (clip == null || _playhead < vo.offset || _playhead > vo.offset + clip.length) return;
            _audioStarted = true;
            try
            {
                Type util = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
                _playClip ??= util?.GetMethod("PlayPreviewClip", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(AudioClip), typeof(int), typeof(bool) }, null);
                _playClip?.Invoke(null, new object[] { clip, (int)((_playhead - vo.offset) * clip.frequency), false });
            }
            catch (Exception) { /* preview audio is a nicety */ }
        }

        private static void StopAudio()
        {
            try
            {
                Type util = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
                _stopClips ??= util?.GetMethod("StopAllPreviewClips", BindingFlags.Static | BindingFlags.Public);
                _stopClips?.Invoke(null, null);
            }
            catch (Exception) { /* ignore */ }
        }

        // ── Waveform ──────────────────────────────────────────────────────────────

        private void EnsureWave(AudioClip clip)
        {
            if (_waveClip == clip && _wave != null) return;
            _waveClip = clip;
            _wave = null;
            try
            {
                if (clip.loadState != AudioDataLoadState.Loaded) clip.LoadAudioData();
                int ch = Mathf.Max(1, clip.channels);
                var data = new float[clip.samples * ch];
                if (!clip.GetData(data, 0)) return;
                var wave = new float[WaveBuckets];
                int per = Mathf.Max(1, data.Length / WaveBuckets);
                float max = 0.0001f;
                for (int b = 0; b < WaveBuckets; b++)
                {
                    float peak = 0f;
                    int s0 = b * per, s1 = Mathf.Min(data.Length, s0 + per);
                    for (int s = s0; s < s1; s++) { float a = Mathf.Abs(data[s]); if (a > peak) peak = a; }
                    wave[b] = peak;
                    if (peak > max) max = peak;
                }
                for (int b = 0; b < WaveBuckets; b++) wave[b] /= max;
                _wave = wave;
            }
            catch (Exception)
            {
                _status = "Waveform unavailable: set the clip's Load Type to 'Decompress On Load' to see it.";
            }
        }

        private float ClipEnd()
        {
            AudioClip clip = StudioVoiceOver.LoadClip(_sp?.voiceOver);
            return clip != null ? _sp.voiceOver.offset + clip.length : 0f;
        }

        // ── Load / save / undo ────────────────────────────────────────────────────

        private void LoadLatest(string slug)
        {
            string[] revs = Revisions(slug);
            if (revs.Length > 0) Load(slug, revs[revs.Length - 1]);
        }

        private void Load(string slug, string path)
        {
            try
            {
                StopPlay();
                _sp = JsonConvert.DeserializeObject<Screenplay>(File.ReadAllText(path));
                _sp.RecomputeTiming();
                _slug = slug;
                _revision = RevisionOf(path);
                _json = JsonConvert.SerializeObject(_sp);
                _snapshot = _json;
                _undo.Clear();
                _dirty = false;
                _selected = -1;
                _playhead = 0f;
                _wave = null;
                RefreshBlockers();
                ClearThumbs();
                if (CurrentFilm() != null)
                {
                    for (int i = 0; i < _sp.shots.Count; i++) _thumbQueue.Enqueue(i);
                    _status = $"Loaded {slug} v{_revision} (built).";
                }
                else _status = $"Loaded {slug} v{_revision}. Press Build to preview it.";
                _previewStale = true;
            }
            catch (Exception e) { _status = $"Could not load {path}: {e.Message}"; }
        }

        private void PushUndo()
        {
            _undo.Add(_snapshot ?? JsonConvert.SerializeObject(_sp));
            if (_undo.Count > 100) _undo.RemoveAt(0);
        }

        private void Undo()
        {
            if (_undo.Count == 0) { _status = "Nothing to undo."; return; }
            string json = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            _sp = JsonConvert.DeserializeObject<Screenplay>(json);
            _sp.RecomputeTiming();
            _snapshot = json;
            _json = json;
            _dirty = true;
            if (_selected >= _sp.shots.Count) _selected = _sp.shots.Count - 1;
            _status = "Undone.";
            Repaint();
        }

        private void Changed(string status)
        {
            _sp.RecomputeTiming();
            _snapshot = JsonConvert.SerializeObject(_sp);
            _json = _snapshot;
            _dirty = true;
            _status = status;
            Repaint();
        }

        private bool ConfirmDiscard() =>
            !_dirty || EditorUtility.DisplayDialog("Unsaved edits", "This film has edits that haven't been built yet. Discard them?", "Discard", "Keep editing");

        private bool EnsureCatalog()
        {
            _catalog = _catalog != null ? _catalog : StudioCatalogBuilder.LoadOrCreate();
            return _catalog != null;
        }

        private static string FilmsFolder => FilmStudioSettings.instance.filmsFolder.TrimEnd('/');

        private static string[] FilmSlugs()
        {
            if (!Directory.Exists(FilmsFolder)) return new string[0];
            return Directory.GetDirectories(FilmsFolder).Select(Path.GetFileName)
                .Where(d => Directory.GetFiles(Path.Combine(FilmsFolder, d), "*.json").Length > 0).OrderBy(d => d).ToArray();
        }

        private static string[] Revisions(string slug)
        {
            string dir = Path.Combine(FilmsFolder, slug);
            if (!Directory.Exists(dir)) return new string[0];
            return Directory.GetFiles(dir, "*.json").Where(p => RevisionOf(p) > 0).OrderBy(RevisionOf).Select(p => p.Replace('\\', '/')).ToArray();
        }

        private static int NextRevision(string slug) => Revisions(slug).Select(RevisionOf).DefaultIfEmpty(0).Max() + 1;

        private static int RevisionOf(string path)
        {
            string n = Path.GetFileNameWithoutExtension(path);
            int i = n.LastIndexOf("_v", StringComparison.Ordinal);
            return i >= 0 && int.TryParse(n.Substring(i + 2), out int r) ? r : 0;
        }

        private void ClearThumbs()
        {
            foreach (Texture2D t in _thumbs.Values) if (t != null) DestroyImmediate(t);
            _thumbs.Clear();
            _thumbQueue.Clear();
        }

        // ── GUI helpers ───────────────────────────────────────────────────────────

        private string[] ClipsOf(string actorId)
        {
            StudioCatalog.ActorEntry a = _catalog != null ? _catalog.FindActor(actorId) : null;
            return a != null ? a.clips.Select(c => c.clipId).ToArray() : new string[0];
        }

        private static string Pick(string label, string value, string[] options)
        {
            int i = Array.IndexOf(options, value ?? "");
            string[] shown = i >= 0 ? options : options.Concat(new[] { value ?? "" }).ToArray();
            if (i < 0) i = shown.Length - 1;
            int n = EditorGUILayout.Popup(label, i, shown.Select(o => o == "" ? "—" : o).ToArray());
            return shown[n];
        }

        private static string PickInline(string value, string[] options, float width)
        {
            int i = Array.IndexOf(options, value ?? "");
            string[] shown = i >= 0 ? options : new[] { value ?? "" }.Concat(options).ToArray();
            if (i < 0) i = 0;
            int n = EditorGUILayout.Popup(i, shown.Select(o => o == "" ? "—" : o).ToArray(), GUILayout.Width(width));
            return shown[n];
        }

        private static void DrawOutline(Rect r, Color c)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 2), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 2, r.width, 2), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 2, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - 2, r.y, 2, r.height), c);
        }

        private static GUIStyle _richMini, _centered;

        private static GUIStyle RichMini() => _richMini ??= new GUIStyle(EditorStyles.miniLabel)
            { richText = true, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.UpperLeft, normal = { textColor = new Color(0.92f, 0.92f, 0.92f) } };

        private static GUIStyle CenteredGrey() => _centered ??= new GUIStyle(EditorStyles.centeredGreyMiniLabel) { wordWrap = true };
    }
}
