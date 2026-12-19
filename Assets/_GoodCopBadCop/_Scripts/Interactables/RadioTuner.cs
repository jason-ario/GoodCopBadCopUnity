using GoodCopBadCop.Audio;
using UnityEngine;
using UnityEngine.InputSystem;

namespace GoodCopBadCop.Broadcast
{
    public sealed class RadioTuner : DiegeticViewController
    {
        protected override bool HideHeldItems => true;
        // Keep the hit targets stationary while dragging leads or adjusting dials.
        protected override bool SuppressCameraMovement => true;

        protected override string ActionPromptText => _bay
            ? Loc.N("{0} drag cable")
            : Loc.N("{0} drag or scroll");
        protected override string GamepadActionPromptText => _bay
            ? Loc.N("D-pad / A plug / Y park")
            : Loc.N("LB RB / D-pad turn");

        private PlayerHealth _health;
        private TunerPanel _panel;
        private PatchBay _bay;
        private RadioState _opened;
        private float _readyAt;
        private RadioTuning _settings = RadioTuning.Initial;
        private int _selected, _drag = -1, _heldDirection;
        private float _fraction, _startY, _repeat, _stable, _retry, _closeAt, _lastClick;
        private int _startValue;
        private AudioSource _noise, _beat, _speaker, _switch;
        private AudioClip _click, _locked;
        private int _voiceIndex = -1;

        public void OpenPanel(PlayerInteractionController player)
        {
            if (IsAnyViewActive || !player.IsOwner || !player.CanInteract || UIController.Instance.IsPaused) return;
            if (!player.pickupController.CanPickUpAndPlace || !player.playerMovementController.CanControl) return;
            _bay = GetComponent<PatchBay>();
            if (!_bay) _panel = GetComponent<RadioTransmitter>().Panel;
            if (!ViewCamera || (!_panel && !_bay)) return;

            var lens = player.cam;
            float halfHeight = _bay ? Mathf.Max(.44f, .65f / lens.aspect)
                : Mathf.Max(915, 1390 / lens.aspect) * _panel.transform.lossyScale.y * .5f;
            var surface = _bay ? _bay.transform : _panel.transform;
            float distance = halfHeight / Mathf.Tan(ViewCamera.Lens.FieldOfView * Mathf.Deg2Rad * .5f);
            ViewCamera.transform.SetPositionAndRotation(surface.position - surface.forward * distance, surface.rotation);
            base.Open(player);
        }

        protected override void OnOpened()
        {
            if (!_switch)
            {
                if (_panel && _panel.Relay) _settings = RadioTuning.RelayInitial;
                PrepareSound();
            }

            TutorialMarkerManager.Instance?.Unmark(transform);
            _health = Player.GetComponent<PlayerHealth>();
            _stable = _closeAt = _fraction = _repeat = 0;
            _drag = _voiceIndex = -1;
            _heldDirection = 0;
            _opened = ShiftManager.Instance.Broadcast;
            _readyAt = Time.unscaledTime + .33f;
            if (_bay) return;
            _panel.Focus(RaycastCamera);
            _noise.volume = .08f;
            _speaker.volume = 0;
            _noise.Play();
            _beat.Play();
            Refresh(ShiftManager.Instance.Broadcast, false);
        }

        protected override void OnUpdate()
        {
            var shift = ShiftManager.Instance;
            if (!shift || !shift.IsSpawned || !Player || !RaycastCamera || (_health && _health.IsDead) ||
                (Player.transform.position - transform.position).sqrMagnitude > 16 ||
                Gamepad.current?.buttonEast.wasPressedThisFrame == true)
            {
                Close();
                return;
            }

            var state = shift.Broadcast;
            if (_bay)
            {
                if (state.Phase == RadioPhase.Tuning)
                {
                    if (_closeAt == 0)
                    {
                        _closeAt = Time.unscaledTime + 1.2f;
                        _switch.pitch = 1;
                        _switch.PlayOneShot(_locked);
                    }
                    if (Time.unscaledTime >= _closeAt) Close();
                }
                else if (state.Phase != RadioPhase.Patching)
                    Close();
                else if (Time.unscaledTime >= _readyAt && _bay.ReadInput(RaycastCamera, state))
                {
                    _switch.pitch = .65f;
                    _switch.PlayOneShot(_click);
                }
                return;
            }
            if (state.Phase != _opened.Phase)
            {
                if (state.Phase != RadioPhase.Tower && !(state.Phase == RadioPhase.Visited && state.Tuned)) { Close(); return; }
                if (_closeAt == 0)
                {
                    _closeAt = Time.unscaledTime + 1.6f;
                    _settings = new RadioTuning { Frequency = RadioTuning.Channel, Gain = _opened.TargetGain, Trim = _opened.TargetTrim };
                    _stable = RadioTuning.LockTime;
                    _switch.pitch = 1;
                    _switch.PlayOneShot(_locked);
                }
                Refresh(_opened, true);
                if (Time.unscaledTime >= _closeAt) Close();
                return;
            }

            if (Time.unscaledTime >= _readyAt) ReadDials();
            if (_settings.Aligned(state))
            {
                bool begin = _stable == 0;
                _stable += Time.unscaledDeltaTime;
                if (begin || _stable >= _retry)
                {
                    _retry = begin ? RadioTuning.LockTime : _stable + .25f;
                    shift.TuneRadioServerRpc(_settings.Frequency, _settings.Gain, _settings.Trim, begin);
                }
            }
            else _stable = 0;
            Refresh(state, false);
        }

        private void ReadDials()
        {
            var mouse = Mouse.current;
            var keyboard = Keyboard.current;
            var pad = Gamepad.current;
            int delta = 0;
            if (mouse != null)
            {
                var pointer = mouse.position.ReadValue();
                int hover = _panel.DialAt(pointer);
                if (mouse.leftButton.wasPressedThisFrame && hover >= 0)
                {
                    _selected = _drag = hover;
                    _startY = pointer.y;
                    _startValue = _settings.Read(_selected);
                }
                if (!mouse.leftButton.isPressed) _drag = -1;
                if (_drag >= 0)
                {
                    float steps = (pointer.y - _startY) / _panel.Scale / (_drag == 0 ? 2f : 3f);
                    delta = _startValue + Mathf.RoundToInt(steps) - _settings.Read(_drag);
                }
                else if (hover >= 0 && Mathf.Abs(mouse.scroll.y.ReadValue()) > .01f)
                {
                    _selected = hover;
                    delta = mouse.scroll.y.ReadValue() > 0 ? 1 : -1;
                }
            }
            if (_drag < 0)
            {
                if (keyboard?.tabKey.wasPressedThisFrame == true || pad?.rightShoulder.wasPressedThisFrame == true)
                    _selected = (_selected + 1) % 3;
                if (pad?.leftShoulder.wasPressedThisFrame == true) _selected = (_selected + 2) % 3;
                if (keyboard?.digit1Key.wasPressedThisFrame == true) _selected = 0;
                if (keyboard?.digit2Key.wasPressedThisFrame == true) _selected = 1;
                if (keyboard?.digit3Key.wasPressedThisFrame == true) _selected = 2;
                float axis = pad?.leftStick.x.ReadValue() ?? 0;
                int direction = keyboard?.rightArrowKey.isPressed == true || pad?.dpad.right.isPressed == true || axis > .45f ? 1 :
                    keyboard?.leftArrowKey.isPressed == true || pad?.dpad.left.isPressed == true || axis < -.45f ? -1 : 0;
                if (direction != _heldDirection)
                {
                    _repeat = -.25f;
                    _fraction = 0;
                    _heldDirection = direction;
                    delta += direction;
                }
                else if (direction != 0)
                {
                    _repeat += Time.unscaledDeltaTime;
                    if (_repeat > 0)
                    {
                        _fraction += Time.unscaledDeltaTime * Mathf.Lerp(10, 48, _repeat);
                        delta += (int)_fraction * direction;
                        _fraction -= (int)_fraction;
                    }
                }
            }
            int old = _settings.Read(_selected);
            _settings.Turn(_selected, delta);
            if (old == _settings.Read(_selected) || Time.unscaledTime < _lastClick + .04f) return;
            _switch.pitch = 1f + _selected * .1f;
            _switch.PlayOneShot(_click);
            _lastClick = Time.unscaledTime;
        }

        private void Refresh(RadioState state, bool locked)
        {
            _panel.Display(_settings, state, _selected, _stable / RadioTuning.LockTime, locked, Time.unscaledTime);
            float clarity = _settings.Clarity(state);
            float blend = 1 - Mathf.Exp(-Time.unscaledDeltaTime * 14);
            _noise.volume = Mathf.Lerp(_noise.volume, .23f * (1 - clarity), blend);
            _beat.pitch = .4f + Mathf.Min(2f, Mathf.Abs(_settings.Frequency - RadioTuning.Channel) * .065f
                + Mathf.Abs(_settings.Trim - state.TargetTrim) * .016f);
            _beat.volume = Mathf.Lerp(_beat.volume, .075f * (1 - clarity) * (.3f + _settings.Carrier), blend);
            var voices = Telephone.Instance?.ScriptedCallVoiceClips;
            if (!state.Audible || voices == null || voices.Length == 0) { _speaker.Stop(); return; }
            _speaker.volume = Mathf.Lerp(_speaker.volume, .6f * clarity * clarity, blend);
            if (!_speaker.isPlaying && clarity > .15f)
            {
                _voiceIndex = (_voiceIndex + 1) % voices.Length;
                _speaker.clip = voices[_voiceIndex];
                _speaker.Play();
            }
        }

        private void PrepareSound()
        {
            AudioSource Source(AudioClip loop = null)
            {
                var source = gameObject.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0;
                source.loop = loop != null;
                source.clip = loop;
                source.volume = 0;
                GameAudioMixer.Route(source);
                return source;
            }

            var random = new System.Random(937);
            _noise = Source(Sound("Band noise", 2, t => (float)random.NextDouble() - .5f));
            _beat = Source(Sound("Beat tone", 1, t => Mathf.Sin(2 * Mathf.PI * 420 * t)));
            _speaker = Source();
            _switch = Source();
            _switch.volume = .42f;
            _click = Sound("Dial detent", .025f, t => Mathf.Sin(t * 8400) * Mathf.Exp(-230 * t));
            _locked = Sound("Carrier lock", .38f, t => Mathf.Sin(2 * Mathf.PI * (t < .14f ? 640 : 960) * t)
                * Mathf.Exp(-18 * (t < .14f ? t : t - .14f)) * .46f);
        }

        private static AudioClip Sound(string label, float seconds, System.Func<float, float> sample)
        {
            const int rate = 24000;
            var data = new float[Mathf.RoundToInt(rate * seconds)];
            for (int i = 0; i < data.Length; i++) data[i] = sample(i / (float)rate);
            var clip = AudioClip.Create(label, data.Length, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        protected override void OnClosed()
        {
            var shift = ShiftManager.Instance;
            if (shift && shift.IsSpawned && shift.Broadcast.Phase == _opened.Phase)
                TutorialMarkerManager.Instance?.Mark(transform, .5f);
            if (_panel) _panel.Focus(null);
            if (_bay) _bay.Cancel();
            _speaker.Stop();
            _beat.Stop();
            _noise.Stop();
            _switch.Stop();
        }

        private void OnDisable() => Close();

        private void OnDestroy()
        {
            if (_noise) Destroy(_noise.clip);
            if (_beat) Destroy(_beat.clip);
            if (_click) Destroy(_click);
            if (_locked) Destroy(_locked);
        }
    }
}
