using System.Collections.Generic;
using Unity.Netcode;
using GoodCopBadCop.Bakery;
using UnityEngine;

/// <summary>The baker shares one serving window with all players. The serving tray and side shelves close together on arrest.</summary>
[RequireComponent(typeof(SpeakingInteraction), typeof(SuspectWorldDialogue), typeof(Animator))]
public sealed partial class BakeryCounter : Interactable, IDailyTask
{
    [SerializeField] private WorldShopItemInteractable bread;
    [SerializeField] private WorldShopItemInteractable[] otherGoods;
    [SerializeField] private Transform tray;
    [SerializeField] private Transform stool;

    [SerializeField] private Transform knitting;
    [SerializeField] private Transform leftNeedle;
    [SerializeField] private Transform rightNeedle;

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
    public override bool IsInteractable => !ShopClosed && base.IsInteractable && IsSpawned && _approach >= 1f && _phase >= 1f &&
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
        _originalTarget = _speaker.LookTarget;
        _originalName = interactText;
        _originalRenderers = GetComponentsInChildren<Renderer>(true);
        if (knitting)
        {
            _tablePosition = knitting.localPosition;
            _tableRotation = knitting.localRotation;
        }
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
        _keeper.OnValueChanged += ChangeKeeper;
        RefreshKeeper();
        StartInvestigationSync();
        // Late joiners catch up to the current point in the exchange.
        ApplyExchange(_stock.Value, true);
    }

    public override void OnNetworkDespawn()
    {
        _keeper.OnValueChanged -= ChangeKeeper;
        StopInvestigationSync();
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

    private void OnChoice(SuspectWorldDialogue.DialogueOption choice)
    {
        // A partner may have answered HQ while this customer was still choosing bread.
        int index = System.Array.IndexOf(_currentOptions, choice);
        if (index < 0 || _phase < 1f || !CustomerNearby() || ShopClosed) return;
        if (!Case.MarketOpen)
        {
            QuestionBaker(index);
            return;
        }
        // The first option asks for the other goods. The second requests bread.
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
        if (ShopClosed || (other && !Case.MarketOpen) || _stock.Value.Other == other) return;
        _stock.Value = new StockChange { Other = other, Start = NetworkManager.ServerTime.Time + .15d };
    }

    private void BeginExchange(StockChange previous, StockChange next) => ApplyExchange(next, true);

    private void SetStock(bool other, bool ready)
    {
        _showingOther = other;
        SetItem(bread, !ShopClosed && !other, ready);
        foreach (var item in otherGoods) SetItem(item, !ShopClosed && Case.MarketOpen && other, ready);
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

    private readonly NetworkVariable<BakeryKeeper> _keeper = new();
    private Renderer[] _originalRenderers;
    private Transform _originalTarget;
    private string _originalName;
    private Animator _butcher;
    private float _nextKeeperCheck;
    private bool ShopClosed => Case.Closed || _keeper.Value == BakeryKeeper.None;

    private void RefreshKeeper()
    {
        var records = SuspectRunRecords.Instance;
        if (!IsServer || !records) return;
        _keeper.Value = BakeryCase.Keeper(records.GetRecordByName("Mzia"), records.GetRecordByName("Tengiz Kakulia"));
    }

    private void ChangeKeeper(BakeryKeeper previous, BakeryKeeper next)
    {
        if (_dialogue.InConversation) _dialogue.EndConversation();
        PresentCase(default, Case);
        if (IsServer && next == BakeryKeeper.None && !Case.Resolved && Case.Stage != BakeryStage.BreadOnly)
        {
            CancelCall();
            OnDailyTaskCompleted?.Invoke();
        }
    }

    private void ShowKeeper()
    {
        bool original = _keeper.Value == BakeryKeeper.Mzia;
        bool serving = _keeper.Value == BakeryKeeper.Tengiz && !ShopClosed;
        foreach (var r in _originalRenderers) if (r) r.enabled = original && !ShopClosed;
        if (knitting) knitting.gameObject.SetActive(original && !ShopClosed);
        _animator.enabled = original && !ShopClosed;
        if (_butcher) _butcher.gameObject.SetActive(serving);
        var records = SuspectRunRecords.Instance;
        if (!records) return; // Scene NetworkObjects can spawn before Start populates the roster.
        var data = records.GetRecordByName(serving ? "Tengiz Kakulia" : "Mzia")?.SuspectData;
        if (!data) return;
        if (serving && !_butcher)
        {
            // Clone just the civilian rig. The existing counter owns the network, tray and interaction.
            _butcher = Instantiate(data.CharacterPrefab.animator, transform, false);
            _butcher.runtimeAnimatorController = _animator.runtimeAnimatorController;
            _butcher.gameObject.AddComponent<BakeryTrayIK>().Counter = this;
        }
        interactText = serving ? data.FirstName : _originalName;
        _speaker.SetWorldSpeaker(data, interactText,
            serving ? _butcher.GetBoneTransform(HumanBodyBones.Head) : _originalTarget);
    }

    private void Update()
    {
        if (!IsSpawned) return;
        if (IsServer && Time.time >= _nextKeeperCheck)
        {
            _nextKeeperCheck = Time.time + .5f;
            RefreshKeeper();
        }
        if (ShopClosed) return;
        if (_keeper.Value == BakeryKeeper.Tengiz)
        {
            if (!_butcher) ShowKeeper();
            _approach = 1f;
        }
        else
        {
            UpdateAttendance();
            PoseKnitting();
        }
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
    private const float ApproachDuration = PutDownDuration + 2.55f;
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

    // Both peers sample the same reversible sequence. The scarf stays on the table
    // throughout service, even for clients joining after she has reached the window.
    private const float PutDownDuration = 1.05f;
    private Vector3 _tablePosition;
    private Quaternion _tableRotation;
    private float _stitch;
    private float _putDown;

    private void PoseKnitting()
    {
        if (!knitting || (_putDown >= 1f && _approach * ApproachDuration >= .98f)) return;
        float seconds = _approach * ApproachDuration;
        _putDown = Ease(.30f, .98f, seconds);
        float working = 1f - Ease(.01f, .34f, seconds);
        float beat = (float)(NetworkNow % 60d) * (Mathf.PI * 2f);
        _stitch = Mathf.Sin(beat + .24f * Mathf.Sin(beat * 2f)) * working;
        float draw = Mathf.Cos(beat) * working;
        Vector3 held = stool.localPosition + new Vector3(.02f * _stitch, 1.455f + .016f * draw, .56f);
        Vector3 arc = new Vector3(.04f, .13f, .08f) * Mathf.Sin(_putDown * Mathf.PI);
        knitting.localPosition = Vector3.Lerp(held, _tablePosition, _putDown) + arc;
        var tilt = Quaternion.Euler(-12f + 4f * draw, -5f * _stitch, 4f * _stitch);
        knitting.localRotation = Quaternion.Slerp(tilt, _tableRotation, _putDown);
        leftNeedle.localRotation = Quaternion.Euler(0, 0, 111f + 6f * _stitch);
        rightNeedle.localRotation = Quaternion.Euler(0, 0, -111f + 14f * _stitch);
    }

    private float Release(bool left)
    {
        float seconds = _approach * ApproachDuration;
        return left ? Ease(.98f, 1.36f, seconds) : Ease(.27f, .65f, seconds);
    }

    private Vector3 GripDirection(bool left) =>
        Quaternion.AngleAxis(left ? -42f * _putDown : 0f, Vector3.up) * transform.parent.forward;

    // Mzia’s hand bones point along local Y. Curl the three joints of each finger
    // after humanoid IK so the palm stays wrapped around the moving shaft.
    private void LateUpdate()
    {
        if (_keeper.Value != BakeryKeeper.Mzia || ShopClosed || !IsSpawned || !knitting || _approach * ApproachDuration >= 1.36f) return;
        PoseGrip(true);
        PoseGrip(false);
    }

    private void PoseGrip(bool left)
    {
        float hold = 1f - Release(left);
        if (hold <= 0f) return;
        Transform hand = _animator.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
        hand.rotation = Quaternion.Slerp(hand.rotation, Quaternion.LookRotation(Vector3.down, GripDirection(left)), hold);
        var index = left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal;
        for (int finger = 0; finger < 4; finger++)
        {
            for (int joint = 0; joint < 3; joint++)
            {
                var bone = _animator.GetBoneTransform(index + finger * 3 + joint);
                if (!bone) continue;
                float bend = joint == 0 ? 62f : joint == 1 ? 78f : 46f;
                bone.localRotation = Quaternion.Slerp(bone.localRotation, Quaternion.Euler(bend, 0, 0), hold);
            }
        }
    }

    private Vector3 KnitHand(bool left, Vector3 rest)
    {
        if (!knitting) return rest;
        float release = Release(left);
        Transform needle = left ? leftNeedle : rightNeedle;
        float grip = left ? Mathf.Lerp(.165f, .035f, _putDown) : .165f;
        Vector3 wrist = needle.position + needle.up * grip - GripDirection(left) * .14f;
        wrist += Vector3.up * (.058f + .024f * _putDown + .085f * Mathf.Sin(release * Mathf.PI));
        return Vector3.Lerp(wrist, rest, release);
    }

    private void ApproachPose()
    {
        var frame = transform.parent;
        Vector3 forward = frame.forward;
        Vector3 right = frame.right;
        Vector3 up = frame.up;
        float seconds = _approach * ApproachDuration;
        float t = Mathf.InverseLerp(PutDownDuration, ApproachDuration, seconds);
        float notice = Ease(.06f, .34f, seconds);
        float turn = Ease(.34f, .95f, seconds) - Ease(1f, 1.47f, seconds);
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
        _animator.bodyPosition = hips + body - origin + right * (.055f * shift - .062f * turn)
            - up * (.248f * seated + .035f * lean + .018f * Mathf.Abs(shift));
        _animator.bodyRotation = Quaternion.AngleAxis(-29f * turn + 2f * _stitch, up)
            * Quaternion.AngleAxis(lean * 23f + seated * 2f + 7f * turn, right) * _animator.bodyRotation;

        Vector3 work = knitting ? knitting.position : seat + forward * .61f + up * 1.14f;
        Vector3 visitor = origin + forward * 2.9f + up * 1.85f;
        float follow = Ease(.45f, .77f, seconds) - Ease(.96f, 1.32f, seconds);
        _animator.SetLookAtWeight(.83f * weight, .18f, .85f);
        _animator.SetLookAtPosition(Vector3.Lerp(work, visitor, notice * (1f - follow)));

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
            _animator.SetIKPosition(hand, KnitHand(isLeft, Vector3.Lerp(swing, lap, brace)));
        }
    }

    private void OnAnimatorIK(int layerIndex)
    {
        if (!IsSpawned || ShopClosed) return;
        if (_approach < 1f && stool)
        {
            ApproachPose();
            return;
        }
        PoseTray(_animator);
    }

    internal void PoseTray(Animator actor)
    {
        if (!IsSpawned || ShopClosed || _phase >= 1f) return;
        float reach = Ease(.03f, .19f, _phase) - Ease(.85f, 1f, _phase);
        float lean = Ease(.05f, .22f, _phase) - Ease(.84f, 1f, _phase);
        Vector3 hips = actor.bodyPosition;
        actor.bodyPosition = hips + transform.forward * (.09f * lean) - Vector3.up * (.045f * lean);
        actor.SetLookAtWeight(lean, .28f, .75f);
        actor.SetLookAtPosition(tray.position);
        for (int side = -1; side <= 1; side += 2)
        {
            var hand = side < 0 ? AvatarIKGoal.LeftHand : AvatarIKGoal.RightHand;
            actor.SetIKPositionWeight(hand, reach);
            actor.SetIKPosition(hand, tray.TransformPoint(new Vector3(side * .52f, .06f, -.13f)));
            var foot = side < 0 ? AvatarIKGoal.LeftFoot : AvatarIKGoal.RightFoot;
            actor.SetIKPositionWeight(foot, lean);
            actor.SetIKPosition(foot, actor.GetIKPosition(foot));
        }
    }
}
