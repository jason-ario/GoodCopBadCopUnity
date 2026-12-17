using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    public sealed class RadioStudio : MonoBehaviour
    {
        public Transform Seat, Switch;
        private Transform _entrance;
        public GameObject LiveSign;
        public MutantEnemy OperatorPrefab;
        private NewsReceiver _monitor;
        private Transform _marked;
        private AnswerPhoneThreat _objective;
        private RadioState _state;
        private float _nextCheck;

        public bool InsideBooth(Vector3 point)
        {
            Vector3 p = transform.InverseTransformPoint(point);
            return Mathf.Abs(p.x) < 4.3f && p.z < .2f && p.z > -4.3f && Mathf.Abs(p.y) < 2f;
        }

        public void Show(RadioState state)
        {
            if (_monitor == null) _monitor = NewsReceiver.Create(Seat, 13);
            LiveSign.SetActive(state.Audible);
            if (_state.Phase != state.Phase)
            {
                ClearObjective();
                if (state.Phase == RadioPhase.Ringing && Telephone.Instance != null)
                {
                    _marked = Telephone.Instance.transform;
                    _objective = new AnswerPhoneThreat();
                }
                else if (state.Phase == RadioPhase.Search)
                {
                    // Mark the destination outside. Finding the studio is up to the officers.
                    if (_entrance == null)
                    {
                        _entrance = new GameObject("Station entrance").transform;
                        _entrance.SetParent(transform, false);
                        _entrance.localPosition = new Vector3(-.42f, 0f, 12.7f);
                    }
                    _marked = _entrance;
                    _objective = new AnswerPhoneThreat(Loc.N("Investigate the radio station"),
                        Loc.N("Check on the operator in the studio under the radio tower."));
                }
                if (_objective != null)
                {
                    TaskRegistry.Instance.AddThreat(_objective);
                    TutorialMarkerManager.Instance?.Mark(_marked, _marked == _entrance ? 2 : .5f);
                }
            }
            _state = state;
        }

        private void Update()
        {
            var shift = ShiftManager.Instance;
            if (shift == null || !shift.IsSpawned || _monitor == null) return;
            bool near = PlayerInstance.Instance != null &&
                (PlayerInstance.Instance.transform.position - Seat.position).sqrMagnitude < 196;
            _monitor.Listen(near, false, _state, shift.NetworkManager.ServerTime.Time);
            if (_marked != null && _marked == _entrance && PlayerInstance.Instance != null &&
                (PlayerInstance.Instance.transform.position - _marked.position).sqrMagnitude < 20)
            {
                TutorialMarkerManager.Instance?.Unmark(_marked);
                _marked = null;
            }
            if (_state.Phase == RadioPhase.Search && shift.IsServer && Time.time >= _nextCheck)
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

        private void OnDestroy() => ClearObjective();
    }
}
