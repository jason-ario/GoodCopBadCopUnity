using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>The baker shares one serving window with all players. The side shelves never change.</summary>
[RequireComponent(typeof(SpeakingInteraction), typeof(SuspectWorldDialogue), typeof(Animator))]
public sealed class BakeryCounter : Interactable
{
    [SerializeField] private WorldShopItemInteractable bread;
    [SerializeField] private WorldShopItemInteractable[] otherGoods;
    [SerializeField] private Transform tray;
    [SerializeField] private Transform stool;

    private struct StockChange : INetworkSerializable
    {
        public bool Other;
        public double Start;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Other);
            serializer.SerializeValue(ref Start);
        }
    }

    private readonly NetworkVariable<StockChange> _stock = new();
    private SuspectWorldDialogue _dialogue;
    private SpeakingInteraction _speaker;
    private Animator _animator;
    private Vector3 _rest;
    private float _phase;
    private float _nextCheck;
    private bool _showingOther;
    private readonly HashSet<ulong> _shoppers = new();
    private bool _breadRequested;
    private const float Duration = 2.2f;

    protected override string DefaultInteractVerb => Loc.N("Talk");
    protected override bool WhiteHoverOutline => true;
    public override bool IsInteractable => base.IsInteractable && IsSpawned && _approach >= 1f && _phase >= 1f &&
        _dialogue.CanBeginConversation && !SuspectWorldDialogue.IsLocalPlayerInConversation;

    public override void Interact(PlayerInteractionController player)
    {
        if (IsInteractable) _dialogue.BeginConversation();
    }

    protected override void Awake()
    {
        base.Awake();
        _dialogue = GetComponent<SuspectWorldDialogue>();
        _speaker = GetComponent<SpeakingInteraction>();
        _animator = GetComponent<Animator>();
        _rest = tray.localPosition;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _stock.OnValueChanged += BeginExchange;
        _speaker.OnWorldAdvanceGateChanged += OnResponse;
        foreach (var item in otherGoods) item.CheckoutChanged += ReportCheckout;
        if (IsServer)
        {
            _dialogue.ServerChoiceResolved += OnChoice;
            NetworkManager.OnClientDisconnectCallback += EndCheckout;
        }
        // Late joiners catch up to the current point in the exchange.
        ApplyExchange(_stock.Value, true);
    }

    public override void OnNetworkDespawn()
    {
        _stock.OnValueChanged -= BeginExchange;
        _speaker.OnWorldAdvanceGateChanged -= OnResponse;
        _dialogue.ServerChoiceResolved -= OnChoice;
        foreach (var item in otherGoods) item.CheckoutChanged -= ReportCheckout;
        if (NetworkManager) NetworkManager.OnClientDisconnectCallback -= EndCheckout;
        _shoppers.Clear();
        _breadRequested = false;
        if (_dialogue.InConversation) _dialogue.EndConversation();
        base.OnNetworkDespawn();
    }

    private void OnChoice(int index)
    {
        // The first option asks for the other goods. The second requests bread.
        if (_phase < 1f || !CustomerNearby()) return;
        _breadRequested = index != 0 && _shoppers.Count > 0;
        if (!_breadRequested) RequestStock(index == 0);
    }

    private void ReportCheckout()
    {
        if (!IsSpawned || NetworkManager.ShutdownInProgress) return;
        foreach (var item in otherGoods)
            if (item.CheckingOut)
            {
                SetCheckingOutRpc(true);
                return;
            }
        SetCheckingOutRpc(false);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetCheckingOutRpc(bool open, RpcParams rpc = default)
    {
        ulong id = rpc.Receive.SenderClientId;
        if (!open)
        {
            EndCheckout(id);
            return;
        }
        if (_stock.Value.Other && NetworkManager.ConnectedClients.TryGetValue(id, out var client)
            && IsNearby(client.PlayerObject))
            _shoppers.Add(id);
    }

    private void EndCheckout(ulong id)
    {
        if (_shoppers.Remove(id) && _shoppers.Count == 0 && _breadRequested)
        {
            _breadRequested = false;
            RequestStock(false);
        }
    }

    private void OnResponse(bool awaiting)
    {
        // This counter opens directly on the choices. Advancing the reply returns to shopping.
        if (!awaiting && _dialogue.InConversation) _dialogue.EndConversation();
    }

    private bool CustomerNearby()
    {
        foreach (var client in NetworkManager.ConnectedClientsList)
            if (IsNearby(client.PlayerObject)) return true;
        return false;
    }

    private bool IsNearby(NetworkObject player) =>
        player && (player.transform.position - transform.position).sqrMagnitude < 36f;

    private void RequestStock(bool other)
    {
        if (_stock.Value.Other == other) return;
        _stock.Value = new StockChange { Other = other, Start = NetworkManager.ServerTime.Time + .15d };
    }

    private void BeginExchange(StockChange previous, StockChange next) => ApplyExchange(next, true);

    private void SetStock(bool other, bool ready)
    {
        _showingOther = other;
        SetItem(bread, !other, ready);
        foreach (var item in otherGoods) SetItem(item, other, ready);
    }

    private void SetItem(WorldShopItemInteractable item, bool visible, bool ready)
    {
        // Keep NGO roots spawned. Only their display meshes travel with the tray.
        item.SetOnDisplay(visible && ready);
        item.GetComponent<BoxCollider>().enabled = visible && ready;
        item.transform.GetChild(0).gameObject.SetActive(visible);
    }

    private static float Ease(float a, float b, float t) =>
        Mathf.SmoothStep(0, 1, Mathf.InverseLerp(a, b, t));

    private void Update()
    {
        if (!IsSpawned) return;
        UpdateAttendance();
        if (_phase >= 1f)
        {
            if (IsServer && _stock.Value.Other && Time.time >= _nextCheck)
            {
                _nextCheck = Time.time + 1f;
                if (!CustomerNearby())
                {
                    _shoppers.Clear();
                    _breadRequested = false;
                    RequestStock(false);
                }
            }
            return;
        }

        ApplyExchange(_stock.Value, false);
    }

    private void ApplyExchange(StockChange change, bool initialize)
    {
        // NGO buffers server time behind and local time ahead on clients.
        double now = NetworkNow;
        _phase = change.Start == 0 ? 1f : Mathf.Clamp01((float)((now - change.Start) / Duration));
        bool other = _phase >= .5f ? change.Other : !change.Other;
        if (initialize || other != _showingOther || _phase >= 1f)
            SetStock(other, _phase >= 1f);

        float pull = Ease(.19f, .39f, _phase) - Ease(.62f, .85f, _phase);
        float dip = Ease(.35f, .47f, _phase) - Ease(.54f, .66f, _phase);
        Vector3 offset = new Vector3(0, -.48f * dip, -.59f * pull);
        tray.localPosition = _rest + offset;
        bread.transform.GetChild(0).localPosition = offset;
        foreach (var item in otherGoods) item.transform.GetChild(0).localPosition = offset;
    }

    // The interaction collider stays at the window. Move the humanoid inside the booth
    // so its network root, dialogue camera and the tray keep their authored positions.
    private const float ApproachDuration = 2.55f;
    private readonly NetworkVariable<double> _approachStart = new();
    private double _lastVisitor;
    private float _approach;
    private double NetworkNow => (NetworkManager.ServerTime.Time + NetworkManager.LocalTime.Time) * .5d;

    private void UpdateAttendance()
    {
        double now = NetworkNow;
        double start = _approachStart.Value;
        // Positive timestamps count up toward the counter, negative ones back to the seat.
        // A single clock also lets returning customers reverse the motion without a jump.
        _approach = start == 0 ? 0f : Mathf.Clamp01(start > 0
            ? (float)(now - start) / ApproachDuration
            : 1f - (float)(now + start) / ApproachDuration);
        if (!IsServer) return;

        bool present = _phase < 1f || _dialogue.InConversation;
        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            var player = client.PlayerObject;
            if (!player) continue;
            Vector3 delta = player.transform.position - transform.position;
            float forward = Vector3.Dot(delta, transform.parent.forward);
            if (forward > .55f && delta.sqrMagnitude < (start > 0 ? 56.25f : 30.25f))
            {
                present = true;
                break;
            }
        }

        if (present)
        {
            _lastVisitor = now;
            if (start <= 0) _approachStart.Value = now - _approach * ApproachDuration;
        }
        else if (start > 0 && now - _lastVisitor > 4d)
        {
            _approachStart.Value = -now;
        }
    }

    private void ApproachPose()
    {
        var frame = transform.parent;
        Vector3 forward = frame.forward;
        Vector3 right = frame.right;
        Vector3 up = frame.up;
        float t = _approach;
        float notice = Ease(.015f, .16f, t);
        float lean = Ease(.12f, .27f, t) - Ease(.28f, .48f, t);
        float rise = Ease(.23f, .46f, t);
        float seated = 1f - rise;
        float weight = 1f - Ease(.90f, 1f, t);
        float left = Ease(.46f, .64f, t);
        float rightStep = Ease(.62f, .84f, t);
        float close = Ease(.83f, .98f, t);
        float stride = Ease(.41f, .94f, t);
        float shift = (Mathf.Sin(left * Mathf.PI) - Mathf.Sin(rightStep * Mathf.PI)
            + .55f * Mathf.Sin(close * Mathf.PI));

        Vector3 origin = transform.position;
        Vector3 seat = stool.position + forward * .025f;
        Vector3 launch = seat + forward * .35f;
        Vector3 path = Vector3.Lerp(launch, origin, stride);
        Vector3 body = Vector3.Lerp(seat, path, Ease(.14f, .40f, t));
        Vector3 hips = _animator.bodyPosition;
        _animator.bodyPosition = hips + body - origin + right * (.055f * shift)
            - up * (.248f * seated + .035f * lean + .018f * Mathf.Abs(shift));
        _animator.bodyRotation = Quaternion.AngleAxis(lean * 23f + seated * 2f, right) * _animator.bodyRotation;

        float glance = Mathf.Sin(Time.time * 1.17f) * .11f;
        _animator.SetLookAtWeight(.83f * weight, .18f, .85f);
        _animator.SetLookAtPosition(Vector3.Lerp(seat + forward * .61f + right * glance + up * 1.14f,
            origin + forward * 2.9f + up * 1.85f, notice));

        for (int side = -1; side <= 1; side += 2)
        {
            bool isLeft = side < 0;
            var foot = isLeft ? AvatarIKGoal.LeftFoot : AvatarIKGoal.RightFoot;
            var hand = isLeft ? AvatarIKGoal.LeftHand : AvatarIKGoal.RightHand;
            float step = isLeft ? .62f * left + .38f * close : rightStep;
            float lift = isLeft ? Mathf.Sin(left * Mathf.PI) + .65f * Mathf.Sin(close * Mathf.PI)
                : Mathf.Sin(rightStep * Mathf.PI);
            Vector3 ankle = Vector3.Lerp(launch, origin, step) + right * (.125f * side)
                + up * (.14f + .085f * lift);
            _animator.SetIKPositionWeight(foot, weight);
            _animator.SetIKPosition(foot, ankle);
            _animator.SetIKRotationWeight(foot, weight);
            _animator.SetIKRotation(foot, frame.rotation);
            var knee = isLeft ? AvatarIKHint.LeftKnee : AvatarIKHint.RightKnee;
            _animator.SetIKHintPositionWeight(knee, weight);
            _animator.SetIKHintPosition(knee, ankle + forward + up * .32f + right * (side * .09f));

            // Brace on the thighs, then let the hands counter-swing with each step.
            float brace = 1f - Ease(.25f, .47f, t);
            Vector3 lap = seat + up * (.765f + .06f * rise) + forward * (.29f + side * .035f)
                + right * (.18f * side);
            Vector3 swing = path + up * .82f + right * (.36f * side)
                + forward * (.08f + side * (left - rightStep - .45f * (rightStep - close)) * .17f);
            _animator.SetIKPositionWeight(hand, weight);
            _animator.SetIKPosition(hand, Vector3.Lerp(swing, lap, brace));
        }
    }

    private void OnAnimatorIK(int layerIndex)
    {
        if (!IsSpawned) return;
        if (_approach < 1f && stool)
        {
            ApproachPose();
            return;
        }
        if (_phase >= 1f) return;
        float reach = Ease(.03f, .19f, _phase) - Ease(.85f, 1f, _phase);
        float lean = Ease(.05f, .22f, _phase) - Ease(.84f, 1f, _phase);
        Vector3 hips = _animator.bodyPosition;
        _animator.bodyPosition = hips + transform.forward * (.09f * lean) - Vector3.up * (.045f * lean);
        _animator.SetLookAtWeight(lean, .28f, .75f);
        _animator.SetLookAtPosition(tray.position);
        for (int side = -1; side <= 1; side += 2)
        {
            var hand = side < 0 ? AvatarIKGoal.LeftHand : AvatarIKGoal.RightHand;
            _animator.SetIKPositionWeight(hand, reach);
            _animator.SetIKPosition(hand, tray.TransformPoint(new Vector3(side * .52f, .06f, -.13f)));
            var foot = side < 0 ? AvatarIKGoal.LeftFoot : AvatarIKGoal.RightFoot;
            _animator.SetIKPositionWeight(foot, lean);
            _animator.SetIKPosition(foot, _animator.GetIKPosition(foot));
        }
    }
}
