using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoodCopBadCop.FilmStudio
{
    /// <summary>
    /// Render-based shot check. Physics sight lines miss walls without colliders, shutters, opaque "glass" and
    /// subjects that leave the frame (a mutated variant is often much taller), so this renders every shot at a few
    /// moments, once with the subject and once without, and measures how much of the picture the subject covers.
    /// Shots below the threshold get their camera re-aimed around the subject; anything still failing becomes a
    /// blocker that the Record button asks about.
    /// </summary>
    public static class StudioShotVerifier
    {
        private const int W = 72, H = 128;
        private const int PixelDiffThreshold = 36; // sum of |dr|+|dg|+|db| (0..765)
        private static readonly float[] SampleFractions = { 0.2f, 0.5f, 0.85f };
        private static readonly float[] RepairYaws = { 35f, -35f, 70f, -70f, 110f, -110f, 150f, -150f, 180f };
        private static readonly float[] RepairDistances = { 1f, 0.75f, 1.3f, 0.55f, 1.7f, 2.2f };

        private static RenderTexture _rt;
        private static Texture2D _readback;
        private static List<Renderer> _sceneRenderers;

        // ── Public API ────────────────────────────────────────────────────────────

        public static void VerifyAndRepair(FilmInstance film)
        {
            if (film == null || film.director == null || film.shotChecks.Count == 0) return;
            CinemachineBrain brain = StudioSceneUtility.FindBrain(film.root.scene);
            Camera cam = brain != null ? brain.OutputCamera : null;
            if (cam == null) { film.warnings.Add("Shot check skipped: no film camera found."); return; }

            _sceneRenderers = null;
            float baseMin = Mathf.Clamp(FilmStudioSettings.instance.minSubjectCoverage, 0.01f, 0.5f);
            int repaired = 0, total = film.shotChecks.Count, index = 0;
            try
            {
                foreach (ShotCheck check in film.shotChecks)
                {
                    index++;
                    if (EditorUtility.DisplayCancelableProgressBar("Film Studio", $"Checking shot {check.shotId} ({index}/{total})…", index / (float)total))
                    {
                        film.warnings.Add("Shot check cancelled; remaining shots were not checked.");
                        break;
                    }
                    if (check.vcam == null || check.rig == null) continue;

                    List<Renderer> subject = SubjectRenderers(check);
                    float need = baseMin * FramingFactor(check.framing);
                    float score = Score(film, cam, check, subject, out float worstT, out bool detailOnly);
                    if (score >= need) continue;

                    string before = Percent(score);
                    if (Repair(film, cam, check, subject, need, ref score))
                    {
                        repaired++;
                        film.warnings.Add($"{check.shotId}: camera re-aimed after the render check (subject was {before} of the frame, now {Percent(score)}).");
                    }
                    else
                    {
                        string what = check.subject != null ? $"'{check.subject.actorId}'" : check.target != null ? $"'{check.target.name}'" : "the subject";
                        film.blockers.Add(detailOnly || score == 0f
                            ? $"{check.shotId}: the shot looks empty, blocked or the camera is inside the subject at {worstT:0.0}s."
                            : $"{check.shotId}: {what} covers only {Percent(score)} of the frame at {worstT:0.0}s (needs {Percent(need)}); the view is blocked or the subject is out of frame.");
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                cam.ResetAspect();
                _sceneRenderers = null;
            }
            if (repaired > 0) Debug.Log($"[FilmStudio] Shot check re-aimed {repaired} camera(s).");
        }

        /// <summary>Remembers this build's blockers for the Record button (FilmInstance.Find can't rebuild them).</summary>
        public static void StoreReport(FilmInstance film)
        {
            SessionState.SetString(ReportKey(film.OutputBaseName), string.Join("\n", film.blockers));
        }

        public static string[] StoredBlockers(string outputBaseName)
        {
            string s = SessionState.GetString(ReportKey(outputBaseName), "");
            return string.IsNullOrEmpty(s) ? new string[0] : s.Split('\n');
        }

        /// <summary>Renders the film camera at <paramref name="time"/> into a small texture (for timeline thumbnails).</summary>
        public static Texture2D RenderThumbnail(FilmInstance film, float time, int width = 90, int height = 160)
        {
            if (film == null || film.director == null) return null;
            CinemachineBrain brain = StudioSceneUtility.FindBrain(film.root.scene);
            Camera cam = brain != null ? brain.OutputCamera : null;
            if (cam == null) return null;
            StudioSceneUtility.EvaluatePreview(film.director, time);
            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            try
            {
                RenderTo(cam, rt);
                var tex = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply(false);
                RenderTexture.active = prev;
                return tex;
            }
            finally
            {
                RenderTexture.ReleaseTemporary(rt);
                cam.ResetAspect();
            }
        }

        // ── Scoring ───────────────────────────────────────────────────────────────

        /// <summary>Worst subject coverage over the shot's sample moments (0..1).</summary>
        private static float Score(FilmInstance film, Camera cam, ShotCheck check, List<Renderer> subject, out float worstT, out bool detailOnly)
        {
            float worst = float.MaxValue;
            worstT = check.start;
            detailOnly = subject.Count == 0;
            foreach (float f in SampleFractions)
            {
                float t = check.start + check.duration * f;
                if (IsHidden(check, t)) continue;
                float c = CoverageAt(film, cam, check, subject, t);
                if (c < worst) { worst = c; worstT = t; }
            }
            return worst == float.MaxValue ? 1f : worst;
        }

        private static float CoverageAt(FilmInstance film, Camera cam, ShotCheck check, List<Renderer> subject, float t)
        {
            StudioSceneUtility.EvaluatePreview(film.director, t);
            Color32[] with = Capture(cam);
            if (subject.Count == 0) return DetailFraction(with) >= 0.02f ? 1f : 0f;
            if (!FaceReadable(check, cam)) return 0f;

            SetHidden(subject, true);
            Color32[] without = Capture(cam);
            Color32[] without2 = Capture(cam); // post effects with animated noise set the floor
            SetHidden(subject, false);
            float noise = DiffFraction(without, without2);
            float cover = Mathf.Max(0f, DiffFraction(with, without) - noise);
            // Camera inside or pressed against the subject: it fills the frame but shows no readable detail
            // (a red/grey smear). Score it as a miss so the camera gets pulled back.
            if (cover > 0.8f && DetailFraction(with) < 0.03f) return 0f;
            return cover;
        }

        /// <summary>
        /// Character shots must show the face: it has to sit inside the vertical safe zone of the frame and the actor
        /// must not have their back to the lens. Wide shots and prop inserts are exempt.
        /// </summary>
        private static bool FaceReadable(ShotCheck check, Camera cam)
        {
            if (check.subject == null) return true;
            if (check.framing == "wide" || check.framing == "extreme_wide" || check.framing == "insert") return true;
            Transform face = check.subject.GetAnchor("face", check.subject.IsMutated);
            if (face == null) return true;
            Vector3 v = cam.WorldToViewportPoint(face.position);
            if (v.z < 0.05f || v.x < 0.08f || v.x > 0.92f || v.y < 0.22f || v.y > 0.88f) return false;
            Vector3 toCam = cam.transform.position - face.position;
            toCam.y = 0f;
            Vector3 fwd = check.subject.transform.forward;
            fwd.y = 0f;
            if (toCam.sqrMagnitude < 1e-4f || fwd.sqrMagnitude < 1e-4f) return true;
            return Vector3.Dot(fwd.normalized, toCam.normalized) > -0.26f; // up to ~105° (profile ok, back of head not)
        }

        // ── Repair ────────────────────────────────────────────────────────────────

        private static bool Repair(FilmInstance film, Camera cam, ShotCheck check, List<Renderer> subject, float need, ref float score)
        {
            ShotRigClip rig = check.rig;
            var follow = check.vcam.GetComponent<CinemachineFollow>();
            if (follow == null) return false;

            Vector3 from0 = rig.fromOffset, to0 = rig.toOffset;
            float fromFov0 = rig.fromFov, toFov0 = rig.toFov;
            var deoccluder = check.vcam.GetComponent<CinemachineDeoccluder>();

            float bestScore = score, bestCost = float.MaxValue;
            (float yaw, float k)? best = null;
            foreach (float k in RepairDistances)
            foreach (float yaw in RepairYaws)
            {
                Apply(rig, follow, from0, to0, fromFov0, toFov0, yaw, k);
                float s = Score(film, cam, check, subject, out _, out _);
                float cost = Mathf.Abs(yaw) / 180f * 0.04f + Mathf.Abs(1f - k) * 0.05f;
                bool good = s >= need;
                bool bestGood = bestScore >= need && best != null;
                if ((good && (!bestGood || cost < bestCost)) || (!good && !bestGood && s > bestScore))
                {
                    bestScore = s; bestCost = cost; best = (yaw, k);
                }
                if (good && Mathf.Abs(yaw) <= 35f && Mathf.Abs(1f - k) < 0.01f) break;
            }
            // A cheap good candidate early in the list is enough; otherwise keep the best one found.
            if (best != null && bestScore > score)
            {
                Apply(rig, follow, from0, to0, fromFov0, toFov0, best.Value.yaw, best.Value.k);
                if (deoccluder != null && bestScore >= need) deoccluder.enabled = false; // the verified angle is clear as rendered
                EditorUtility.SetDirty(rig);
                score = bestScore;
                return bestScore >= need;
            }
            Apply(rig, follow, from0, to0, fromFov0, toFov0, 0f, 1f);
            return false;
        }

        private static void Apply(ShotRigClip rig, CinemachineFollow follow, Vector3 from0, Vector3 to0, float fromFov0, float toFov0, float yaw, float k)
        {
            Quaternion q = Quaternion.Euler(0f, yaw, 0f);
            rig.fromOffset = Scale(q * from0, k);
            rig.toOffset = Scale(q * to0, k);
            rig.fromFov = RefitFov(fromFov0, k);
            rig.toFov = RefitFov(toFov0, k);
            follow.FollowOffset = rig.fromOffset;
        }

        private static Vector3 Scale(Vector3 offset, float k) => new Vector3(offset.x * k, offset.y, offset.z * k);

        /// <summary>Same picture height at k × the distance.</summary>
        private static float RefitFov(float fov, float k) =>
            Mathf.Clamp(2f * Mathf.Atan(Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) / Mathf.Max(0.2f, k)) * Mathf.Rad2Deg, 10f, 85f);

        // ── Subject renderers ─────────────────────────────────────────────────────

        private static List<Renderer> SubjectRenderers(ShotCheck check)
        {
            var list = new List<Renderer>();
            if (check.subject != null)
            {
                foreach (Renderer r in check.subject.GetComponentsInChildren<Renderer>(true))
                    if (r != null) list.Add(r);
                return list;
            }
            if (check.target == null) return list;

            _sceneRenderers ??= new List<Renderer>(Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None));
            Vector3 p = check.target.position;
            float r0 = Mathf.Max(0.08f, check.targetRadius);
            float maxSize = Mathf.Max(2.5f, r0 * 6f);
            foreach (Renderer r in _sceneRenderers)
            {
                if (r == null || !r.enabled || r is ParticleSystemRenderer) continue;
                if (r.GetComponentInParent<StudioActor>() != null) continue;
                Bounds b = r.bounds;
                if (b.size.magnitude > maxSize) continue; // walls, floors, combined meshes
                if (b.SqrDistance(p) <= r0 * r0) list.Add(r);
            }
            return list;
        }

        private static void SetHidden(List<Renderer> renderers, bool hidden)
        {
            foreach (Renderer r in renderers) if (r != null) r.forceRenderingOff = hidden;
        }

        private static bool IsHidden(ShotCheck check, float t)
        {
            foreach (var span in check.hiddenSpans)
                if (t >= span.from && t < span.to) return true;
            return false;
        }

        private static float FramingFactor(string framing) => framing switch
        {
            "extreme_close_up" => 1.5f,
            "close_up" => 1f,
            "medium" => 0.5f,
            "over_shoulder" => 0.3f,
            "pov" => 0.3f,
            "insert" => 0.3f,
            "wide" => 0.12f,
            "extreme_wide" => 0.03f,
            _ => 0.5f,
        };

        // ── Rendering ─────────────────────────────────────────────────────────────

        private static Color32[] Capture(Camera cam)
        {
            if (_rt == null || !_rt.IsCreated())
            {
                _rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave };
                _rt.Create();
            }
            if (_readback == null) _readback = new Texture2D(W, H, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };

            RenderTo(cam, _rt);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = _rt;
            _readback.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            _readback.Apply(false);
            RenderTexture.active = prev;
            return _readback.GetPixels32();
        }

        private static void RenderTo(Camera cam, RenderTexture rt)
        {
            cam.aspect = rt.width / (float)rt.height;
            var request = new RenderPipeline.StandardRequest { destination = rt };
            if (RenderPipeline.SupportsRenderRequest(cam, request))
            {
                RenderPipeline.SubmitRenderRequest(cam, request);
            }
            else
            {
                RenderTexture old = cam.targetTexture;
                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = old;
            }
        }

        private static float DiffFraction(Color32[] a, Color32[] b)
        {
            if (a == null || b == null || a.Length != b.Length || a.Length == 0) return 0f;
            int n = 0;
            for (int i = 0; i < a.Length; i++)
            {
                int d = Mathf.Abs(a[i].r - b[i].r) + Mathf.Abs(a[i].g - b[i].g) + Mathf.Abs(a[i].b - b[i].b);
                if (d > PixelDiffThreshold) n++;
            }
            return n / (float)a.Length;
        }

        /// <summary>Share of pixels with a visible edge: a blank wall or black frame scores near zero.</summary>
        private static float DetailFraction(Color32[] px)
        {
            if (px == null || px.Length != W * H) return 1f;
            int n = 0;
            for (int y = 0; y < H - 1; y++)
            for (int x = 0; x < W - 1; x++)
            {
                int i = y * W + x;
                int l = Lum(px[i]);
                if (Mathf.Abs(l - Lum(px[i + 1])) + Mathf.Abs(l - Lum(px[i + W])) > 18) n++;
            }
            return n / (float)((W - 1) * (H - 1));
        }

        private static int Lum(Color32 c) => (c.r * 3 + c.g * 6 + c.b) / 10;

        private static string Percent(float v) => $"{v * 100f:0.#}%";

        private static string ReportKey(string baseName) => $"FilmStudio.ShotCheck.{baseName}";
    }
}
