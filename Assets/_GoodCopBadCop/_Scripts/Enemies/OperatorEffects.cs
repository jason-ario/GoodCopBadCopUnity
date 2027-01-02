using GoodCopBadCop.Broadcast;
using UnityEngine;

// Cosmetic only. Each observer follows the replicated encounter and the local humanoid rig.
public sealed class OperatorEffects : MonoBehaviour
{
    private MutantEnemy _enemy;
    private Animator _rig;
    private OperatorKit _kit;
    private LineRenderer _wire;
    private Transform _hand;
    private readonly Transform[] _growths = new Transform[5];
    private float _growth, _static;
    private bool _lashed;

    private OperatorCrown _crown;
    private Mesh _body, _head;
    private GameObject _looseHead;

    // The attendant has one continuous skin. Split it once at the head weights,
    // preserving all the original bone bindings and UVs on the moving body.
    private void Rupture()
    {
        var skull = _rig.GetBoneTransform(HumanBodyBones.Head);
        var skin = _rig.GetComponentInChildren<SkinnedMeshRenderer>();
        var original = skin.sharedMesh;
        var bones = skin.bones;
        var weights = original.boneWeights;
        var triangles = original.triangles;
        var head = new System.Collections.Generic.List<int>();
        var body = new System.Collections.Generic.List<int>();
        for (int i = 0; i < triangles.Length; i += 3)
        {
            var bone = bones[weights[triangles[i]].boneIndex0];
            var part = bone && bone.IsChildOf(skull) ? head : body;
            part.Add(triangles[i]);
            part.Add(triangles[i + 1]);
            part.Add(triangles[i + 2]);
        }
        _head = new Mesh();
        skin.BakeMesh(_head);
        _head.SetTriangles(head, 0);
        _body = Instantiate(original);
        _body.SetTriangles(body, 0);
        skin.sharedMesh = _body;
        _looseHead = new GameObject("Operator head");
        _looseHead.layer = LayerMask.NameToLayer("Ignore Raycast");
        _looseHead.transform.position = skull.position + Vector3.up * .19f;
        var shell = new GameObject("Shell").transform;
        shell.SetPositionAndRotation(skin.transform.position, skin.transform.rotation);
        shell.localScale = skin.transform.lossyScale;
        shell.SetParent(_looseHead.transform, true);
        shell.gameObject.AddComponent<MeshFilter>().sharedMesh = _head;
        shell.gameObject.AddComponent<MeshRenderer>().sharedMaterial = skin.sharedMaterial;
        var ball = _looseHead.AddComponent<SphereCollider>();
        ball.radius = .19f;
        foreach (var col in GetComponentsInChildren<Collider>())
            if (col.enabled && col.gameObject.activeInHierarchy) Physics.IgnoreCollision(ball, col);
        foreach (var player in FindObjectsByType<PlayerInstance>())
            foreach (var col in player.GetComponentsInChildren<Collider>())
                if (col.enabled && col.gameObject.activeInHierarchy) Physics.IgnoreCollision(ball, col);
        var rb = _looseHead.AddComponent<Rigidbody>();
        rb.linearVelocity = Vector3.up * 4.4f + transform.right * 2.9f - transform.forward * .8f;
        rb.angularVelocity = transform.forward * -9f;
        Destroy(_looseHead, 6);
        _crown = new OperatorCrown(skull, _kit);
        AudioSource.PlayClipAtPoint(_kit.Snap, skull.position);
    }

    private void OnDestroy()
    {
        _crown?.Dispose();
        if (_looseHead) Destroy(_looseHead);
        if (_head) Destroy(_head);
        if (_body) Destroy(_body);
    }

    private void Start()
    {
        _enemy = GetComponent<MutantEnemy>();
        _rig = GetComponentInChildren<Animator>();
        _kit = Resources.Load<OperatorKit>("OperatorKit");
        if (!_kit || !_rig || !_rig.isHuman) { enabled = false; return; }
        // A client joining during pursuit has missed the breakout RPC.
        // Preserve any active attack already restored by OnNetworkSpawn.
        if (_enemy.DispatchAge < 0)
            OperatorKit.BindAttack(_rig, GoodCopBadCop.Enemies.FullMutantStyle.ShoulderCheck);
        _hand = _rig.GetBoneTransform(HumanBodyBones.RightHand);
        _wire = new GameObject("Broken restraint").AddComponent<LineRenderer>();
        _wire.transform.SetParent(transform, false);
        _wire.sharedMaterial = _kit.Cable;
        _wire.startWidth = .025f;
        _wire.endWidth = .016f;
        _wire.positionCount = 9;
    }

    private void Grow(int i, HumanBodyBones bone, Vector3 offset, float size)
    {
        var joint = _rig.GetBoneTransform(bone);
        if (!joint) joint = _rig.GetBoneTransform(HumanBodyBones.Spine);
        var lump = Instantiate(_kit.Growth, joint.position + transform.rotation * offset, joint.rotation);
        foreach (var col in lump.GetComponentsInChildren<Collider>()) col.enabled = false;
        float width = lump.GetComponentInChildren<Renderer>().bounds.size.magnitude;
        lump.transform.localScale *= size / Mathf.Max(.001f, width);
        lump.transform.SetParent(joint, true);
        _growths[i] = lump.transform;
    }

    private void LateUpdate()
    {
        _static = 0;
        var shift = ShiftManager.Instance;
        if (!shift || !shift.IsSpawned || !shift.Broadcast.Fighting || _enemy.BossHealthNormalized <= 0)
        {
            _wire.enabled = false;
            return;
        }
        var state = shift.Broadcast;
        if (state.ScreamAt > 0 && PlayerInstance.Instance &&
            (PlayerInstance.Instance.transform.position - transform.position).sqrMagnitude < 144)
            _static = Mathf.Clamp01(1 - (float)(shift.NetworkManager.ServerTime.Time - state.ScreamAt) / 1.6f);

        _wire.enabled = true;
        float speed = (_hand.position - _wire.GetPosition(0)).magnitude / Mathf.Max(.001f, Time.deltaTime);
        var trail = Vector3.ClampMagnitude(_wire.GetPosition(0) - _hand.position, .1f).normalized;
        var direction = Vector3.Lerp(Vector3.down, trail, Mathf.Clamp01(speed * .12f) * .75f);
        for (int i = 0; i < 9; i++)
        {
            float t = i / 8f;
            _wire.SetPosition(i, _hand.position + direction * (.62f * t) + Vector3.down * (.14f * t * t));
        }
        if (!state.Enraged) return;
        if (!_growths[0])
        {
            if (!_body) Rupture();
            Grow(0, HumanBodyBones.LeftUpperArm, new Vector3(-.04f,.09f,0), .69f);
            Grow(1, HumanBodyBones.Chest, new Vector3(-.13f,.08f,.12f), .44f);
            Grow(2, HumanBodyBones.Head, new Vector3(0,.03f,0), .67f * OperatorCrown.HeadScale);
            Grow(3, HumanBodyBones.Chest, new Vector3(-.09f,.11f,-.12f), .55f);
            Grow(4, HumanBodyBones.LeftUpperArm, new Vector3(-.13f,0,.04f), .38f);
            foreach (var lump in _growths) lump.localScale *= .01f;
            _growth = .01f;
        }
        float next = Mathf.MoveTowards(_growth, 1f, Time.deltaTime * .85f);
        var strike = _enemy.OperatorStrike;
        float age = _enemy.DispatchAge;
        bool lashing = strike.Lashes && age >= strike.ContactTime - .1f;
        if (lashing && !_lashed && age < strike.SweepEnd && _kit.Lash)
            SFXController.Instance?.PlayAtPosition(_kit.Lash, transform.position + Vector3.up * 2f,
                1f, .82f, 19f, 5f);
        _lashed = lashing;
        _crown.Pose(transform, Mathf.SmoothStep(0, 1, next), strike, age, _enemy.OperatorLashHit);
        if (next == _growth) return;
        foreach (var lump in _growths) lump.localScale *= next / _growth;
        _growth = next;
    }

    private void OnGUI()
    {
        if (_static <= 0 || Event.current.type != EventType.Repaint) return;
        var tint = GUI.color;
        GUI.color = new Color(.93f,.92f,.89f,.26f * _static);
        for (int i = 0; i < 34; i++)
        {
            float y = Mathf.Repeat(i * .037f + Time.time * .83f, 1) * Screen.height;
            GUI.DrawTexture(new Rect(0, y, Screen.width, i % 6 == 0 ? 5 : 1), Texture2D.whiteTexture);
        }
        GUI.color = tint;
    }
}
