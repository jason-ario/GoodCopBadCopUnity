using UnityEngine;
using VolumetricFogAndMist2;
using UnityEngine.Rendering;

namespace GoodCopBadCop.Broadcast
{
    public sealed partial class RadioStudio : MonoBehaviour
    {
        public Transform Seat, Switch, TowerSwitch, LadderFoot;
        public const string GateLockId = "DistrictRadio.Perimeter";
        public GateController Gate => GateMount.GetComponentInChildren<GateController>(true);
        public Transform GateMount, PadlockMount;
        public PickableItemData GateKey;
        public Material[] YardOriginals, YardSketch;
        [SerializeField] private Transform yardLayout;
        public PatchBay Bay;
        public RadioBreaker Breaker { get; private set; }
        public TreelineWatcher Watcher;

        private PostBox _mailbox;
        public PostBox Mailbox => _mailbox != null ? _mailbox : _mailbox = FindAnyObjectByType<PostBox>();
        [SerializeField] private Transform _entrance;
        [SerializeField] private Bounds boothBounds;
        public GameObject LiveSign;
        public MutantEnemy OperatorPrefab;
        private GoodCopBadCop.Rendering.PointOfInterestLod _lod;
        private void Awake()
        {
            // DistrictRadio is a separate root from the terrain-side radio station POI.
            _lod = GetComponentInParent<GoodCopBadCop.Rendering.PointOfInterestLod>();
            if (!_lod) _lod = gameObject.AddComponent<GoodCopBadCop.Rendering.PointOfInterestLod>();
#if UNITY_EDITOR
            // Builds strip the EditorOnly model. In Play Mode the server owns the real operator.
            var preview = Seat ? Seat.Find("Operator preview") : null;
            if (preview) preview.gameObject.SetActive(false);
#endif
        }
        private NewsReceiver _monitor;
        internal float VoiceLevel => _monitor ? _monitor.VoiceLevel() : 0;
        private Light _practical;
        private Renderer _glass;
        private MaterialPropertyBlock _lampProperties;
        private float _fullIntensity;
        private Color _litColor;
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        // The sign face and the light on the room share one failing power supply.
        // Short dips cluster in pairs, separated by longer uneven holds.
        internal static float LampPower(double time)
        {
            float t = (float)(time % 7.6);
            float Dip(float start, float length)
            {
                float u = t - start;
                return Mathf.SmoothStep(0, 1, u / .045f) *
                       Mathf.SmoothStep(1, 0, (u - length) / .115f);
            }

            float hum = .91f + .055f * Mathf.Sin(17 * t) + .035f * Mathf.Sin(31 * t);
            float sag = .66f * Dip(.42f, .09f) + .31f * Dip(.69f, .06f) +
                        .48f * Dip(1.93f, .14f) + .84f * Dip(3.21f, .24f) +
                        .46f * Dip(3.62f, .08f) + .28f * Dip(4.83f, .12f) +
                        .73f * Dip(6.41f, .16f) + .39f * Dip(6.79f, .06f);
            return Mathf.Max(.045f, hum - sag);
        }

        private void Flicker(double time)
        {
            if (!LiveSign.activeInHierarchy) return;
            if (!_practical)
            {
                _practical = LiveSign.GetComponentInChildren<Light>(true);
                _glass = LiveSign.transform.Find("Lamp").GetComponent<Renderer>();
                _fullIntensity = _practical.intensity;
                _litColor = _glass.sharedMaterial.GetColor(BaseColor);
                _lampProperties = new MaterialPropertyBlock();
            }
            float power = LampPower(time);
            _practical.intensity = _fullIntensity * power;
            _glass.GetPropertyBlock(_lampProperties);
            var tint = _litColor * Mathf.Sqrt(power);
            tint.a = _litColor.a;
            _lampProperties.SetColor(BaseColor, tint);
            _glass.SetPropertyBlock(_lampProperties);
        }

        private Transform _marked;
        private ISystemicThreat _objective;
        private RadioState _state;
        private float _nextCheck;

        public bool InsideBooth(Vector3 point)
        {
            return boothBounds.Contains(transform.InverseTransformPoint(point));
        }

        public void Show(RadioState state)
        {
            if (!Breaker)
            {
                var lever = Resources.Load<RadioBreaker>("RadioBreaker");
                var rack = Bay.transform;
                Breaker = Instantiate(lever, rack.position + rack.right * 1.02f + rack.forward * .1f,
                    rack.rotation * Quaternion.Euler(0, 180, 0), transform);
            }
            Breaker.Show(_state, state, Bay);
            if (_monitor == null) _monitor = NewsReceiver.Create(Seat, 13);
            LiveSign.SetActive(state.Audible);
            Bay.Show(state);
            if (_state.Phase != state.Phase && state.NeedsTuning)
            {
                bool relay = state.Phase == RadioPhase.Tower;
                var unit = (relay ? TowerSwitch : Switch).GetComponent<RadioTransmitter>();
                var initial = relay ? RadioTuning.RelayInitial : RadioTuning.Initial;
                unit.Panel.Display(initial, state, 0, 0, false, 0);
            }
            if (_state.Phase != state.Phase)
            {
                ClearObjective();
                if (state.Phase == RadioPhase.Ringing && Telephone.Instance != null)
                {
                    _marked = Telephone.Instance.transform;
                    _objective = new AnswerPhoneThreat();
                }
                else if (state.Phase == RadioPhase.CollectKey)
                {
                    _marked = Mailbox != null ? Mailbox.transform : null;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Collect the station key"),
                        Loc.N("HQ left the radio station key in the postbox."));
                }
                else if (state.Phase == RadioPhase.UnlockGate)
                {
                    _marked = PadlockMount;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Unlock the radio station gate"),
                        Loc.N("Use the key at the gate beneath the radio tower."));
                }
                else if (state.Phase == RadioPhase.Search)
                {
                    // Mark the destination outside. Finding the studio is up to the officers.
                    _marked = _entrance;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Investigate the radio station"),
                        Loc.N("Check on the operator in the studio under the radio tower."));
                }
                else if (state.Phase == RadioPhase.Breaker)
                {
                    _marked = Breaker.transform;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Restore station power"),
                        Loc.N("Throw the breaker beside the patch bay in the tape archive."));
                }
                else if (state.Phase == RadioPhase.Patching)
                {
                    _marked = Bay.transform;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Reconnect the studio"),
                        Loc.N("Find the patch bay in the tape archive. Follow the signal diagram on the panel."));
                }
                else if (state.Phase == RadioPhase.Tuning)
                {
                    _marked = Switch;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Tune the transmitter"),
                        Loc.N("Tune the control room transmitter beside the studio window to 93.7 FM."));
                }
                else if (state.Phase == RadioPhase.ReturnToStudio)
                {
                    _marked = Seat;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Return to the operator"),
                        Loc.N("Go back downstairs and check on the operator in the broadcast booth."));
                }
                else if (state.Fighting)
                {
                    _objective = new ScriptedObjectiveThreat(Loc.N("Stop the radio operator"),
                        Loc.N("Overload the transmitter to stun him. Press Jump to break his grip."));
                }
                else if (state.Phase == RadioPhase.Tower)
                {
                    _marked = LadderFoot;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Align the tower relay"),
                        Loc.N("Climb the tower with empty hands. Use forward and back on the ladder. Tune the relay on the top platform."));
                }
                if (_objective != null)
                {
                    TaskRegistry.Instance.AddThreat(_objective);
                    if (_marked != null)
                        TutorialMarkerManager.Instance?.Mark(_marked, _marked == _entrance ? 2 : .5f);
                }
            }
            PresentOperator(_state, state);
            ShowBreakage(_state, state);
            _state = state;
        }

        private void Update()
        {
            var shift = ShiftManager.Instance;
            if (shift == null || !shift.IsSpawned || _monitor == null) return;
            double now = shift.NetworkManager.ServerTime.Time;
            UpdateChair(now);
            if (_state.Released && shift.IsServer && (_state.Fighting || (_state.BrokenProps & GlassBit) == 0))
                shift.CheckStudioDamage(now);
            if (_fallingDesk) SampleCollapse(BreakoutAge - RadioState.DeskHit);
            if (_state.Fighting && !_lod.IsWholeLocationCulled)
            {
                bool feedback = (_state.ScreamAt > 0 && now - _state.ScreamAt < 1.75) ||
                    (_state.OverloadAt > 0 && now - _state.OverloadAt < 3.6);
                LiveSign.SetActive(!feedback || LampPower(now * 2) > .73f);
                if (feedback) _monitor.Tune();
                Flicker(now);
            }
            else if (_state.Audible && !_lod.IsWholeLocationCulled) Flicker(now);
            bool near = PlayerInstance.Instance != null &&
                (PlayerInstance.Instance.transform.position - Seat.position).sqrMagnitude < 196;
            _monitor.Listen(near && !DiegeticViewController.IsAnyViewActive, false, _state, shift.NetworkManager.ServerTime.Time);
            if (_marked != null && _marked == _entrance && PlayerInstance.Instance != null &&
                (PlayerInstance.Instance.transform.position - _marked.position).sqrMagnitude < 20)
            {
                TutorialMarkerManager.Instance?.Unmark(_marked);
                _marked = null;
            }
            if (_state.Phase == RadioPhase.Tower && PlayerInstance.Instance != null)
            {
                bool above = PlayerInstance.Instance.transform.position.y > LadderFoot.position.y + 3;
                var target = above ? TowerSwitch : LadderFoot;
                if (_marked != target)
                {
                    TutorialMarkerManager.Instance?.Unmark(_marked);
                    _marked = target;
                    TutorialMarkerManager.Instance?.Mark(target, .5f);
                }
            }
            if (_state.Visiting && shift.IsServer && Time.time >= _nextCheck)
            {
                _nextCheck = Time.time + .2f;
                shift.CheckStudioVisit();
            }
        }

        private void ClearObjective()
        {
            if (_marked != null) TutorialMarkerManager.Instance?.Unmark(_marked);
            if (_objective != null) TaskRegistry.Instance?.RemoveThreat(_objective);
            _marked = null;
            _objective = null;
        }

        // Above the canopy the distant fog normally starts closer than the first
        // trees. Blend a local copy of the active weather as the officer climbs.
        private VolumetricFog _volume;
        private VolumetricFogProfile _weather, _aboveTrees;
        private Camera _view;
        private float _clearance, _oldDensity;
        private bool _rendering;

        private void LateUpdate()
        {
            var player = PlayerInstance.Instance;
            // The station can spawn before the terrain is active during scene loading.
            if (player && Watcher) Watcher.PlantGrove();
            var view = player ? player.PlayerInteractionController?.cam : null;
            float distance = view ? Vector3.Distance(view.transform.position, TowerSwitch.position) : 100;
            float amount = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(15, 4, distance));
            if (amount <= 0)
            {
                if (_view || _aboveTrees) ReleaseView();
                return;
            }
            if (!_view)
            {
                _view = view;
                _volume = FindAnyObjectByType<VolumetricFog>();
                RenderPipelineManager.beginCameraRendering += BeginView;
                RenderPipelineManager.endCameraRendering += EndView;
            }
            if (_volume && _volume.profile && _volume.profile != _aboveTrees)
            {
                if (_aboveTrees) Destroy(_aboveTrees);
                _weather = _volume.profile;
                _aboveTrees = Instantiate(_weather);
                _volume.profile = _aboveTrees;
                _clearance = -1;
            }
            if (Mathf.Approximately(_clearance, amount)) return;
            _clearance = amount;
            if (!_aboveTrees || !_weather) return;
            float start = _weather.distantFogStartDistance;
            _aboveTrees.distantFogStartDistance = Mathf.Lerp(start, Mathf.Max(start, 48), amount);
            _volume.UpdateMaterialPropertiesNow();
        }

        private void BeginView(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _view || _rendering) return;
            _rendering = true;
            _oldDensity = RenderSettings.fogDensity;
            RenderSettings.fogDensity = Mathf.Lerp(_oldDensity, Mathf.Min(.018f, _oldDensity), _clearance);
        }

        private void EndView(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _view || !_rendering) return;
            RenderSettings.fogDensity = _oldDensity;
            _rendering = false;
        }

        private void ReleaseView()
        {
            EndView(default, _view);
            RenderPipelineManager.beginCameraRendering -= BeginView;
            RenderPipelineManager.endCameraRendering -= EndView;
            if (_volume && _aboveTrees && _volume.profile == _aboveTrees)
            {
                _volume.profile = _weather;
                _volume.UpdateMaterialPropertiesNow();
            }
            if (_aboveTrees) Destroy(_aboveTrees);
            _aboveTrees = _weather = null;
            _view = null;
            _clearance = 0;
        }

        private void OnDisable() => ReleaseView();
        private void OnDestroy() => ClearObjective();
    }
}
