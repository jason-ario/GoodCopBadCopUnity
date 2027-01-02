using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    public sealed partial class RadioStudio
    {
        private Transform _chair;
        private Quaternion _chairRest;
        private Vector3 _chairPosition;
        private OperatorKit _kit;
        private double _releasedAt;
        private float BreakoutAge => (float)(Time.timeAsDouble - _releasedAt);

        private void PresentOperator(RadioState before, RadioState after)
        {
            if (!_kit) _kit = Resources.Load<OperatorKit>("OperatorKit");
            if (!_chair)
            {
                _chair = transform.Find("Broadcast equipment/Broadcast chair");
                if (_chair)
                {
                    _chairRest = _chair.rotation;
                    _chairPosition = _chair.position;
                }
            }
            if (!_kit || !ShiftManager.Instance || !ShiftManager.Instance.IsSpawned) return;
            double now = ShiftManager.Instance.NetworkManager.ServerTime.Time;
            // Network time can advance during a long frame or a pause. Once the
            // clip starts, advance its contact and chair fall on Animator time.
            if (after.Released && !before.Released)
                _releasedAt = Time.timeAsDouble - System.Math.Max(0, now - after.BreakAt);
            if (after.Released && !before.Released && now - after.BreakAt < 1)
                AudioSource.PlayClipAtPoint(_kit.Snap, Seat.position, 1f);
            if (after.OverloadAt > before.OverloadAt && now - after.OverloadAt < 1)
                AudioSource.PlayClipAtPoint(_kit.Feedback, Switch.position);
            if (after.Routes != before.Routes && after.Phase is RadioPhase.Patching or RadioPhase.Tuning)
                AudioSource.PlayClipAtPoint(_kit.Creak, Seat.position);
            if (after.Fighting && !before.Fighting)
                AudioSource.PlayClipAtPoint(_kit.Creak, Seat.position);

            if (before.Fighting && after.Phase == RadioPhase.Visited)
                StationLine(Loc.T("The line's clear. We have the district back."), Loc.T("HQ"));
        }

        private void StationLine(string text, string speaker)
        {
            if (!PlayerInstance.Instance || !DialogueManager.Instance || ScriptedDialogueRunner.IsScriptedModeActive ||
                SuspectWorldDialogue.IsLocalPlayerInConversation ||
                (PlayerInstance.Instance.transform.position - Seat.position).sqrMagnitude > 45 * 45) return;
            DialogueManager.Instance.SpawnSubtitles(text, speaker, Color.white);
        }

        private void UpdateChair(double now)
        {
            if (!_chair) return;
            float t = _state.Released ? Mathf.Clamp01(BreakoutAge / .66f) : 0f;
            float fall = t * t;
            float rebound = t < .84f ? 0 : Mathf.Sin((t - .84f) * Mathf.PI / .16f);
            float rock = _state.Rock(now);
            var tilt = Quaternion.AngleAxis(rock, Seat.forward);
            var lift = Vector3.up * (.36f * Mathf.Abs(Mathf.Sin(rock * Mathf.Deg2Rad)));
            _chair.rotation = tilt * Quaternion.AngleAxis(-82f * fall + 5f * rebound, Seat.right) * _chairRest;
            _chair.position = Seat.position + tilt * (_chairPosition - Seat.position) + lift
                              - Seat.forward * (.39f * fall) + Vector3.up * (.62f * fall);
        }
    }
}
