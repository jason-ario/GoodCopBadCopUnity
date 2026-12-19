using UnityEngine;
using UnityEngine.InputSystem;

namespace GoodCopBadCop.Broadcast
{
    public sealed class PatchBay : Interactable
    {
        public Transform[] Plugs, Docks, Inputs, Sources;
        public MeshFilter[] Leads;
        public Renderer[] Lamps;
        public Material Off, Fault, Live;
        public TMPro.TMP_Text Status;
        public Transform CursorRing;
        private int _held = -1, _row;
        private bool _dragging;
        private RadioState _state;
        private readonly Mesh[] _flex = new Mesh[3];

        public override bool IsInteractable => ShiftManager.Instance && !DiegeticViewController.IsAnyViewActive &&
            ShiftManager.Instance.Broadcast.Phase == RadioPhase.Patching;

        public override string GetInteractVerb(PlayerInteractionController player) => Loc.N("Patch studio cables");

        public override void Interact(PlayerInteractionController player)
        {
            if (IsInteractable) GetComponent<RadioTuner>().OpenPanel(player);
        }

        public void Show(RadioState state)
        {
            _state = state;
            Cancel();
        }

        public void Cancel()
        {
            _held = -1;
            _dragging = false;
            CursorRing.gameObject.SetActive(false);
            int count = 0;
            for (int i = 0; i < 3; i++)
            {
                int socket = _state.Socket(i);
                MovePlug(i, socket < 0 ? Docks[i].localPosition : Inputs[socket].localPosition);
                Lamps[i].sharedMaterial = socket < 0 ? Off : _state.Correct(i) ? Live : Fault;
                if (_state.Correct(i)) count++;
            }
            Status.text = count == 3 ? "В ЭФИРЕ   /   93,7 МГц" : $"СВЯЗИ   {count} / 3";
        }

        private void MovePlug(int i, Vector3 end)
        {
            Plugs[i].localPosition = end;
            if (!_flex[i])
            {
                _flex[i] = Instantiate(Leads[i].sharedMesh);
                _flex[i].MarkDynamic();
                Leads[i].sharedMesh = _flex[i];
            }
            Shape(_flex[i], Sources[i].localPosition, end, i);
        }

        // Sweep a round jacket along a slack curve. Different depths keep crossed cords separate.
        private const int Steps = 36, Sides = 10;
        private readonly Vector3[] _vertices = new Vector3[(Steps + 1) * Sides];
        public void Shape(Mesh mesh, Vector3 start, Vector3 end, int lead)
        {
            start.z -= .079f;
            end.z -= .094f;
            var slack = new Vector3(0, -.041f - Mathf.Abs(end.x - start.x) * .026f, -.033f - .024f * (2 - lead));
            for (int i = 0; i <= Steps; i++)
            {
                float t = i / (float)Steps;
                var center = Vector3.Lerp(start, end, t) + slack * (4 * t * (1 - t));
                var tangent = (end - start + slack * (4 - 8 * t)).normalized;
                var right = Vector3.Cross(tangent, Vector3.up).normalized;
                var up = Vector3.Cross(tangent, right);
                for (int j = 0; j < Sides; j++)
                {
                    float angle = j * Mathf.PI * 2 / Sides;
                    _vertices[i * Sides + j] = center + .009f * (right * Mathf.Cos(angle) + up * Mathf.Sin(angle));
                }
            }
            mesh.vertices = _vertices;
            if (mesh.subMeshCount == 0 || mesh.GetIndexCount(0) == 0)
            {
                var triangles = new int[Steps * Sides * 6];
                int n = 0;
                for (int i = 0; i < Steps * Sides; i++)
                {
                    int next = i % Sides == Sides - 1 ? i + 1 - Sides : i + 1;
                    triangles[n++] = i; triangles[n++] = next; triangles[n++] = i + Sides;
                    triangles[n++] = next; triangles[n++] = next + Sides; triangles[n++] = i + Sides;
                }
                mesh.triangles = triangles;
            }
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }

        private int Hit(Camera lens, Vector2 point, Transform[] targets)
        {
            var ray = lens.ScreenPointToRay(point);
            for (int i = 0; i < 3; i++)
            {
                var center = targets[i].position - transform.forward * (targets == Plugs ? .054f : 0);
                if (Vector3.Cross(center - ray.origin, ray.direction).sqrMagnitude < .055f * .055f) return i;
            }
            return -1;
        }

        private bool Connect(int socket, RadioState state)
        {
            int lead = _held;
            Cancel();
            for (int i = 0; i < 3; i++)
            {
                if (socket < 0 || i == lead || state.Socket(i) != socket) continue;
                Status.text = "ЗАНЯТО   /   REMOVE PLUG";
                return false;
            }
            ShiftManager.Instance.PatchRadioServerRpc(lead, socket, state.Routes);
            return true;
        }

        public bool ReadInput(Camera lens, RadioState state)
        {
            var pad = Gamepad.current;
            var keys = Keyboard.current;
            var mouse = Mouse.current;
            if (mouse?.rightButton.wasPressedThisFrame == true || keys?.backspaceKey.wasPressedThisFrame == true ||
                pad?.buttonNorth.wasPressedThisFrame == true)
                return _held >= 0 && Connect(-1, state);

            int direction = keys?.upArrowKey.wasPressedThisFrame == true || pad?.dpad.up.wasPressedThisFrame == true ? -1 :
                keys?.downArrowKey.wasPressedThisFrame == true || pad?.dpad.down.wasPressedThisFrame == true ? 1 : 0;
            bool accept = keys?.enterKey.wasPressedThisFrame == true || pad?.buttonSouth.wasPressedThisFrame == true;
            if (direction != 0 || accept)
            {
                _row = (_row + direction + 3) % 3;
                if (accept && _held >= 0) return Connect(_row, state);
                if (accept) _held = _row;
                var target = (_held < 0 ? Plugs : Inputs)[_row].localPosition;
                CursorRing.gameObject.SetActive(true);
                CursorRing.localPosition = target - Vector3.forward * .009f;
                if (_held >= 0) MovePlug(_held, target - Vector3.forward * .062f);
                return accept;
            }
            if (mouse == null || (!mouse.leftButton.wasPressedThisFrame && !mouse.leftButton.wasReleasedThisFrame &&
                mouse.delta.ReadValue() == Vector2.zero)) return false;

            var pos = mouse.position.ReadValue();
            int plug = Hit(lens, pos, Plugs);
            int input = Hit(lens, pos, Inputs);
            bool press = mouse.leftButton.wasPressedThisFrame;
            if (_held < 0)
            {
                CursorRing.gameObject.SetActive(plug >= 0);
                if (plug >= 0) CursorRing.localPosition = Plugs[plug].localPosition - Vector3.forward * .01f;
                if (!press || plug < 0) return false;
                _held = plug;
                _dragging = true;
                Status.text = "SELECT INPUT   /   RMB PARK";
            }
            else if (press || (_dragging && mouse.leftButton.wasReleasedThisFrame))
            {
                _dragging = false;
                if (input >= 0 && (press || state.Socket(_held) != input)) return Connect(input, state);
                if (press || Hit(lens, pos, Docks) == _held && state.Socket(_held) >= 0) return Connect(-1, state);
            }
            CursorRing.gameObject.SetActive(input >= 0);
            if (input >= 0) CursorRing.localPosition = Inputs[input].localPosition - Vector3.forward * .01f;
            var ray = lens.ScreenPointToRay(pos);
            var plane = new Plane(transform.forward, transform.position - transform.forward * .10f);
            if (plane.Raycast(ray, out float distance))
            {
                var point = transform.InverseTransformPoint(ray.GetPoint(distance));
                point.x = Mathf.Clamp(point.x, -.23f, .35f);
                point.y = Mathf.Clamp(point.y, -.245f, .18f);
                MovePlug(_held, input >= 0 ? Inputs[input].localPosition - Vector3.forward * .055f : point);
            }
            return press;
        }

        public override void OnDestroy()
        {
            foreach (var mesh in _flex)
            {
                if (!mesh) continue;
                if (Application.isPlaying) Destroy(mesh);
                else DestroyImmediate(mesh);
            }
            base.OnDestroy();
        }
    }
}
