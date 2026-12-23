using System;
using System.Collections;
using System.Collections.Generic;
using GoodCopBadCop.Audio;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.UI;
using UnityEngine.Rendering;

namespace GoodCopBadCop.Cutscenes
{
    // A single seated eye point. Timeline animates the view and broadcast,
    // and owns all audio clips and subtitle markers.
    [ExecuteAlways]
    public sealed class SaplaviIntro : MonoBehaviour, INotificationReceiver
    {
        [SerializeField] private PlayableDirector director;
        [SerializeField] private RawImage screen;
        [SerializeField] private Shader shader;
        [SerializeField] private Texture2D cards;
        [SerializeField] private Texture2D broadcastGraphics;
        [SerializeField] private Material sketchReference;

        [SerializeField] private Transform apartment;
        [SerializeField] private AudioSource television;
        [SerializeField] private Texture2D lightmap;
        [SerializeField] private Vector3 eye = new Vector3(1.32f, 1.14f, -.994f);

        [Header("Animated by Timeline")]
        [SerializeField] private float yaw = 0, elevation = 0, roll = 0;
        [SerializeField] private float verticalFov = 51;
        [SerializeField, Range(0, 1)] private float exposure = 0, channel = 0;
        [SerializeField, Range(0, 1)] private float lampPower = 1;
        [SerializeField] private float seconds = 0;
        [SerializeField, Range(0, 1)] private float eyelids = 0;

        [SerializeField] private GameObject seatedPlayer;
        [SerializeField] private AnimationClip wake;
        [SerializeField] private Mesh landlord;
        [SerializeField] private float shake;
        [SerializeField] private float interference;

        private GameObject _player;
        private readonly List<(SkinnedMeshRenderer skin, Mesh mesh)> _body = new();
        private float _lastPose = -1;
        private static readonly int Hall = Shader.PropertyToID("_SaplaviHall");
        private Material _view, _sketch;
        private int _outlinePass;
        private readonly Dictionary<Texture, Texture2D> _maps = new();
        private readonly List<(Mesh mesh, Matrix4x4 matrix, int submesh, MaterialPropertyBlock props)> _parts = new();
        private static readonly int BasePass = Shader.PropertyToID("_SaplaviBase");
        private static readonly int LitPass = Shader.PropertyToID("_SaplaviLit");
        private static readonly int Bloom = Shader.PropertyToID("_SaplaviBloom");
        private GameObject _subtitle;
        private Canvas _captions;
        private int _originalOrder;

        private RenderTexture _frame;
        private CommandBuffer _draw;

        public bool CanPlay => director && director.playableAsset && screen && apartment && lightmap &&
            shader && shader.isSupported && cards && sketchReference && sketchReference.shader.isSupported;

        // Draw the furnished demo in its own coordinates. This keeps its baked lighting,
        // geometry and overlay independent of the active checkpoint scene and its cameras.
        private void OnEnable()
        {
            if (!CanPlay) return;
            _view = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _view.SetTexture("_Cards", cards);
            _view.SetTexture("_BroadcastGraphics", broadcastGraphics);
            _view.SetTexture("_Light", lightmap);
            _sketch = new Material(sketchReference) { hideFlags = HideFlags.HideAndDontSave };
            _outlinePass = _sketch.FindPass("Outline");
            _sketch.SetColor("_OutlineColorVertex", Color.black);
            _sketch.DisableKeyword("TCP2_SKETCH");
            _sketch.SetFloat("_UseSketch", 0);
            _sketch.SetFloat("_Cull", 0);
            _sketch.SetColor("_BaseColor", Color.white);
            // Reserve a neutral shadow floor for the following baked and local light pass.
            _sketch.SetColor("_SColor", new Color(.79f,.80f,.83f));
            _sketch.SetColor("_HColor", new Color(.97f,.96f,.91f));
            _draw = new CommandBuffer { name = "Saplavi apartment" };
            var previous = RenderTexture.active;
            try { PrepareRoom(); }
            finally { RenderTexture.active = previous; }
            OnDidApplyAnimationProperties();
        }

        // Leave the source pack's import settings intact. Share one point-filtered
        // copy per texture across all submeshes and release it with the intro.
        private Texture PointMap(Texture source)
        {
            if (!source) return Texture2D.whiteTexture;
            if (source is not Texture2D original) return source;
            if (_maps.TryGetValue(source, out var map)) return map;
            int limit = source.name.StartsWith("T_Wallpaper_", StringComparison.Ordinal) ? 128 : 2048;
            int mip = 0;
            while (mip + 1 < original.mipmapCount && (Mathf.Max(source.width, source.height) >> mip) > limit)
                mip++;
            if (mip == 0 && original.filterMode == FilterMode.Point) return original;
            // Preserve GPU compression and the authored mip chain.
            map = new Texture2D(Mathf.Max(1, original.width >> mip), Mathf.Max(1, original.height >> mip),
                original.format, original.mipmapCount - mip, !original.isDataSRGB)
            {
                filterMode = FilterMode.Point, wrapMode = original.wrapMode, hideFlags = HideFlags.HideAndDontSave
            };
            map.Apply(false, true);
            for (int i = 0; i < map.mipmapCount; i++)
                Graphics.CopyTexture(original, 0, mip + i, map, 0, i);
            _maps.Add(source, map);
            return map;
        }

        private void PrepareRoom()
        {
            // Sample a private, renderer-disabled rig. The gameplay Animator and
            // network player stay untouched, including when scrubbing in Edit Mode.
            if (seatedPlayer && wake)
            {
                _player = Instantiate(seatedPlayer);
                _player.hideFlags = HideFlags.HideAndDontSave;
                foreach (var skin in _player.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var dynamicMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    dynamicMesh.MarkDynamic();
                    _body.Add((skin, dynamicMesh));
                }
            }
            foreach (var renderer in apartment.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                bool closeUp = false;
                foreach (var part in _body)
                    if (renderer.name == part.skin.name)
                    {
                        mesh = part.mesh;
                        closeUp = true;
                        break;
                    }
                // An overlay canvas can have zero scale until its first layout pass.
                // Only compose the authored transforms inside the apartment.
                var matrix = Matrix4x4.identity;
                for (Transform part = renderer.transform; part != apartment; part = part.parent)
                    matrix = Matrix4x4.TRS(part.localPosition, part.localRotation, part.localScale) * matrix;
                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var material = materials[i];
                    var properties = new MaterialPropertyBlock();
                    // Keep the reference width on the hands right by the lens.
                    if (!closeUp) properties.SetFloat("_OutlineWidth", .65f);
                    var map = PointMap(material.mainTexture);
                    properties.SetTexture("_BaseMap", map);
                    properties.SetTexture("_MainTex", map);
                    Vector2 scale = material.mainTextureScale;
                    Vector2 offset = material.mainTextureOffset;
                    properties.SetVector("_BaseMap_ST", new Vector4(scale.x, scale.y, offset.x, offset.y));
                    properties.SetVector("_MainTex_ST", new Vector4(scale.x, scale.y, offset.x, offset.y));
                    properties.SetVector("_Bake", material.GetVector("_Bake"));
                    properties.SetFloat("_Surface", material.GetFloat("_Surface"));
                    _parts.Add((mesh, matrix, i, properties));
                }
            }
        }

        private void Record(int width, int height, Matrix4x4 view, Matrix4x4 projection)
        {
            _draw.Clear();
            if (!_frame || _frame.width != width || _frame.height != height)
            {
                if (_frame) RenderTexture.ReleaseTemporary(_frame);
                _frame = RenderTexture.GetTemporary(width, height, 0);
                _frame.filterMode = FilterMode.Point;
                screen.texture = _frame;
            }
            // The same Main pass used by gameplay renders the actual meshes first.
            _draw.SetViewProjectionMatrices(view, projection);
            // Project the actual visitor with the seated camera, then diffuse
            // his mask only on the door glass in the lighting pass.
            _draw.GetTemporaryRT(Hall, width / 2, height / 2, 0, FilterMode.Bilinear, RenderTextureFormat.R8);
            _draw.SetRenderTarget(Hall);
            _draw.ClearRenderTarget(false, true, Color.black);
            if (landlord && seconds >= 10 && seconds < 18)
            {
                float turn = Mathf.SmoothStep(0, 1, (seconds - 15.8f) / .8f);
                float exit = Mathf.SmoothStep(0, 1, (seconds - 16.16f) / 1.37f);
                float lean = .033f * Mathf.Sin(seconds * 2.4f) + .019f * Mathf.Sin(seconds * 5.1f);
                var pivot = new Vector3(-.69f + lean - exit * 1.25f,
                    .012f * Mathf.Sin(seconds * 4.7f) + .035f * Mathf.Sin(exit * 9), 3.65f);
                var facing = Quaternion.Euler(2 + 3 * Mathf.Sin(seconds * 4), 146 + turn * 119, -lean * 28);
                _draw.DrawMesh(landlord, Matrix4x4.TRS(pivot, facing, Vector3.one * 1.60f), _view, 0, 3);
            }
            // Sketch mixes the last camera's fog into both Main and Outline.
            // The apartment supplies its own haze. Restore the camera's keywords
            // in the same command buffer before returning to gameplay.
            bool linear = Shader.IsKeywordEnabled("FOG_LINEAR");
            bool exp = Shader.IsKeywordEnabled("FOG_EXP");
            bool exp2 = Shader.IsKeywordEnabled("FOG_EXP2");
            if (linear) _draw.DisableShaderKeyword("FOG_LINEAR");
            if (exp) _draw.DisableShaderKeyword("FOG_EXP");
            if (exp2) _draw.DisableShaderKeyword("FOG_EXP2");
            _draw.GetTemporaryRT(BasePass, width, height, 24, FilterMode.Point, RenderTextureFormat.DefaultHDR);
            _draw.SetRenderTarget(BasePass);
            _draw.ClearRenderTarget(true, true, Color.clear);
            foreach (var part in _parts)
                _draw.DrawMesh(part.mesh, part.matrix, _sketch, part.submesh, 0, part.props);

            _draw.GetTemporaryRT(LitPass, width, height, 24, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR);
            _draw.SetRenderTarget(LitPass);
            _draw.ClearRenderTarget(true, true, Color.black);
            foreach (var part in _parts)
                _draw.DrawMesh(part.mesh, part.matrix, _view, part.submesh, 0, part.props);
            // The offscreen POV bypasses PC_Renderer's RenderObjects feature.
            // Use its Sketch pass against the room depth before compositing bloom.
            if (_outlinePass >= 0)
            {
                // The pack includes single-sided fabric seen from the back.
                // Recede the hull so it cannot paint over the visible cloth.
                // Scale about the eye to preserve alignment at the frame edges.
                view = Matrix4x4.Scale(Vector3.one * 1.012f) * view;
                _draw.SetViewProjectionMatrices(view, projection);
                foreach (var part in _parts)
                    _draw.DrawMesh(part.mesh, part.matrix, _sketch, part.submesh, _outlinePass, part.props);
            }
            if (linear) _draw.EnableShaderKeyword("FOG_LINEAR");
            if (exp) _draw.EnableShaderKeyword("FOG_EXP");
            if (exp2) _draw.EnableShaderKeyword("FOG_EXP2");
            _draw.ReleaseTemporaryRT(BasePass);
            _draw.ReleaseTemporaryRT(Hall);
            _draw.GetTemporaryRT(Bloom, width / 4, height / 4, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR);
            _draw.Blit(LitPass, Bloom, _view, 1);
            _draw.Blit(LitPass, _frame, _view, 2);
            _draw.ReleaseTemporaryRT(Bloom);
            _draw.ReleaseTemporaryRT(LitPass);
        }

        private void OnDidApplyAnimationProperties()
        {
            if (!_view || _draw == null) return;
            Rect rect = screen.rectTransform.rect;
            float aspect = rect.height > 0 && rect.width > 0 ? rect.width / rect.height : 16f / 9;
            int width = Mathf.Clamp(Screen.width, 960, 1920);
            int height = Mathf.Clamp(Mathf.RoundToInt(width / aspect), 360, 1920);


            float t = seconds + 3;
            if (_player)
            {
                float pose = Mathf.Clamp(t, 0, wake.length);
                if (pose != _lastPose)
                {
                    wake.SampleAnimation(_player, pose);
                    foreach (var part in _body) part.skin.BakeMesh(part.mesh, false);
                    _lastPose = pose;
                }
            }
            // Deterministic head motion, including the same impact phase on seek.
            var recoil = new Vector3(Mathf.Sin(t * 37) + .32f * Mathf.Sin(t * 61),
                .65f * Mathf.Sin(t * 29), .55f * Mathf.Cos(t * 34)) * shake;
            var rotation = Quaternion.Euler(new Vector3(-elevation, yaw - 90, roll) + recoil);
            // This view has no scene camera or listener. Project the CRT speaker
            // (same position as the light in SeatedView) onto the seated ear axis.
            if (television)
            {
                var toSpeaker = new Vector3(-1.39f, 1.04f, -.994f) - eye;
                var direction = Quaternion.Inverse(rotation) * toSpeaker.normalized;
                television.panStereo = .86f * direction.x;
                // Keep some reflected sound in the far ear as the head turns.
                television.volume = Mathf.Lerp(.69f, 1f, Mathf.Clamp01(direction.z));
            }
            var view = Matrix4x4.TRS(eye, rotation, new Vector3(1, 1, -1)).inverse;
            float fov = Mathf.Max(verticalFov, 1);
            if (aspect < 1.5f) fov = Camera.HorizontalToVerticalFieldOfView(
                Camera.VerticalToHorizontalFieldOfView(fov, 1.5f), aspect);
            var projection = Matrix4x4.Perspective(fov, aspect, .035f, 100);
            Record(width, height, view, projection);
            _view.SetVector("_FrameSize", new Vector4(width, height, 1f / width, 1f / height));
            _view.SetFloat("_Interference", interference);
            _view.SetFloat("_Eyelids", eyelids);
            _view.SetFloat("_LampPower", lampPower);
            _view.SetFloat("_Seconds", seconds);
            _view.SetFloat("_Exposure", exposure);
            _view.SetFloat("_Channel", channel);
            var previous = RenderTexture.active;
            try
            {
                Graphics.ExecuteCommandBuffer(_draw);
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        public IEnumerator Play(Canvas panel, Func<bool> skip)
        {
            var dialogue = DialogueManager.Instance;
            _captions = dialogue ? dialogue.GetComponentInParent<Canvas>() : null;
            if (_captions)
            {
                _originalOrder = _captions.sortingOrder;
                _captions.sortingOrder = panel.sortingOrder + 1;
            }

            foreach (var source in GetComponentsInChildren<AudioSource>())
                GameAudioMixer.Route(source);

            director.Play();
            while (director.state == PlayState.Playing)
            {
                if (director.time > .55 && skip()) break;
                yield return null;
            }
            director.Stop();
            gameObject.SetActive(false);
        }

        public void OnNotify(Playable origin, INotification notification, object context)
        {
            if (!Application.isPlaying || notification is not SaplaviSubtitle cue) return;
            if (string.IsNullOrEmpty(cue.line))
            {
                if (_subtitle) Destroy(_subtitle);
                return;
            }
            var dialogue = DialogueManager.Instance;
            if (!dialogue || dialogue.IsSpeaking || ScriptedDialogueRunner.IsScriptedModeActive ||
                SuspectWorldDialogue.IsLocalPlayerInConversation || (dialogue.HasActiveSubtitles && !_subtitle))
                return;

            _subtitle = dialogue.SpawnSubtitles(cue.line, Loc.TranslateSource(cue.speaker),
                cue.speaker == "Landlord" ? new Color(1, .72f, .38f) : new Color(.66f, .89f, 1));
        }

        private void OnDisable()
        {
            if (_captions) _captions.sortingOrder = _originalOrder;
            if (_subtitle) Destroy(_subtitle);
            if (!_view) return;
            if (screen) screen.texture = null;
            _draw?.Release();
            _draw = null;
            if (_frame) RenderTexture.ReleaseTemporary(_frame);
            _frame = null;
            _parts.Clear();
            foreach (var part in _body)
            {
                if (Application.isPlaying) Destroy(part.mesh);
                else DestroyImmediate(part.mesh);
            }
            _body.Clear();
            _lastPose = -1;
            if (_player)
            {
                if (Application.isPlaying) Destroy(_player);
                else DestroyImmediate(_player);
                _player = null;
            }
            foreach (var map in _maps.Values)
            {
                if (Application.isPlaying) Destroy(map);
                else DestroyImmediate(map);
            }
            _maps.Clear();
            if (Application.isPlaying) { Destroy(_view); Destroy(_sketch); }
            else { DestroyImmediate(_view); DestroyImmediate(_sketch); }
        }
    }
}
