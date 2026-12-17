using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    public sealed class RadioStudio : MonoBehaviour
    {
        public Transform Seat, Switch;
        public RadioGate Gate;
        public PickableItemData GateKey;
        public Material[] YardOriginals, YardSketch;
        private Renderer[] _yard;
        private void Start()
        {
            // Only replace the compound's renderers. Imported materials are shared with other locations.
            var yard = GameObject.Find("---ENV_Radio Station");
            if (yard == null || YardOriginals == null) return;
            _yard = yard.GetComponentsInChildren<MeshRenderer>(true);
            SetYardMaterials(YardOriginals, YardSketch);
        }

        private void SetYardMaterials(Material[] from, Material[] to)
        {
            if (_yard == null) return;
            foreach (var renderer in _yard)
            {
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    int index = System.Array.IndexOf(from, materials[i]);
                    if (index < 0) continue;
                    materials[i] = to[index];
                    changed = true;
                }
                if (changed) renderer.sharedMaterials = materials;
            }
        }
        private PostBox _mailbox;
        public PostBox Mailbox => _mailbox != null ? _mailbox : _mailbox = FindAnyObjectByType<PostBox>();
        private bool _initialized;
        private Transform _entrance;
        public GameObject LiveSign;
        public MutantEnemy OperatorPrefab;
        private NewsReceiver _monitor;
        private Transform _marked;
        private ISystemicThreat _objective;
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
            Gate.Apply(state.GateOpen, _initialized);
            _initialized = true;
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
                    _marked = Gate.transform;
                    _objective = new ScriptedObjectiveThreat(Loc.N("Unlock the radio station gate"),
                        Loc.N("Use the key at the gate beneath the radio tower."));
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
                    _objective = new ScriptedObjectiveThreat(Loc.N("Investigate the radio station"),
                        Loc.N("Check on the operator in the studio under the radio tower."));
                }
                if (_objective != null)
                {
                    TaskRegistry.Instance.AddThreat(_objective);
                    if (_marked != null)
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

        private void OnDestroy()
        {
            SetYardMaterials(YardSketch, YardOriginals);
            ClearObjective();
        }
    }
}
