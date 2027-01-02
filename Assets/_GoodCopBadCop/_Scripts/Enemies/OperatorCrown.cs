using GoodCopBadCop.Broadcast;
using GoodCopBadCop.Enemies;
using UnityEngine;

// The Blender asset contains an open throat, two straight muscle meshes and
// a rigid sickle. Bind the muscle rings to their longitudinal axes once.
// All peers pose the same curve from the host's attack clock.
internal sealed class OperatorCrown
{
    internal const float HeadScale = .6f;
    private const int Joints = 18;
    private readonly Transform[][] _chains = new Transform[6][];
    private readonly Transform _neck, _root, _mouth, _sickle;
    private readonly Mesh _lash, _feeler;
    private readonly Material _tissue;
    private Quaternion _bladeRotation;

    public OperatorCrown(Transform neck, OperatorKit kit)
    {
        _neck = neck;
        _tissue = kit.Tissue;
        _root = new GameObject("Rupture").transform;
        _root.SetParent(neck, false);
        _root.localScale = Vector3.one / Mathf.Abs(neck.lossyScale.x);
        Mesh Part(string name) => kit.Viscera.transform.Find(name).GetComponent<MeshFilter>().sharedMesh;
        _mouth = Rigid(Part("Mantle"));
        _sickle = Rigid(Part("Sickle"));
        _lash = Bind(Part("Lash"), 2.65f);
        _feeler = Bind(Part("Cilia"), 1f);
        for (int i = 0; i < _chains.Length; ++i)
        {
            var skin = new GameObject(i == 0 ? "Whip" : "Feeler").AddComponent<SkinnedMeshRenderer>();
            skin.transform.SetParent(_root, false);
            var chain = new Transform[Joints];
            for (int j = 0; j < Joints; ++j)
            {
                chain[j] = new GameObject("Segment").transform;
                chain[j].SetParent(_root, false);
            }
            _chains[i] = chain;
            skin.sharedMesh = i == 0 ? _lash : _feeler;
            skin.sharedMaterial = _tissue;
            skin.bones = chain;
            skin.rootBone = _root;
            skin.localBounds = new Bounds(Vector3.zero, Vector3.one * (i == 0 ? 14 : 3));
        }
    }

    private Transform Rigid(Mesh mesh)
    {
        var node = new GameObject(mesh.name).transform;
        node.SetParent(_root, false);
        node.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        node.gameObject.AddComponent<MeshRenderer>().sharedMaterial = _tissue;
        return node;
    }

    private static Mesh Bind(Mesh source, float length)
    {
        var skin = Object.Instantiate(source);
        var poses = new Matrix4x4[Joints];
        for (int i = 0; i < Joints; ++i)
            poses[i] = Matrix4x4.Translate(Vector3.down * (length * i / (Joints - 1)));
        var vertices = skin.vertices;
        var weights = new BoneWeight[vertices.Length];
        for (int i = 0; i < vertices.Length; ++i)
        {
            float k = Mathf.Clamp01(vertices[i].y / length) * (Joints - 1);
            int lower = Mathf.Min(Mathf.FloorToInt(k), Joints - 2);
            float f = k - lower;
            weights[i] = new BoneWeight
            {
                boneIndex0 = lower, boneIndex1 = lower + 1, weight0 = 1 - f, weight1 = f
            };
        }
        skin.bindposes = poses;
        skin.boneWeights = weights;
        return skin;
    }

    public void Dispose()
    {
        Object.Destroy(_lash);
        Object.Destroy(_feeler);
    }

    public void Pose(Transform actor, float growth, FullMutantAttack strike, float age, float hit)
    {
        float time = Time.time;
        var origin = _neck.position;
        var up = Vector3.up;
        var right = actor.right;
        var forward = actor.forward;
        growth = Mathf.Max(.003f, growth);
        float size = growth * HeadScale;
        _mouth.SetPositionAndRotation(origin + up * (.065f * size),
            actor.rotation * Quaternion.Euler(-8 + 5 * Mathf.Sin(3 * time), 9 * Mathf.Sin(4 * time), -13));
        float pulse = Mathf.Sin(6.1f * time);
        _mouth.localScale = size * new Vector3(1.03f - .046f * pulse, 1.04f + .07f * pulse, 1.02f);
        for (int i = 0; i < _chains.Length; ++i)
        {
            var chain = _chains[i];
            bool lead = i == 0;
            float side = i % 2 == 0 ? 1 : -1;
            float wave = time * (lead ? 3.15f : 3.73f + i * .36f) + i * 2.47f;
            float curl = Mathf.Sin(wave);
            float width = lead ? 1.03f : i == 1 ? 1.19f : .92f - i * .067f;
            var basePoint = origin + size * (right * (.16f * side) + up * (lead ? .21f : .17f - .05f * i));
            var first = up * (lead ? 1.44f : i == 1 ? .84f : .38f * Mathf.Sin(i * 4.2f))
                - right * (.26f * side) + forward * (.19f * curl);
            var second = up * ((lead ? 1.21f : .31f) + .28f * curl) +
                right * (side * (lead ? 1.26f : .72f)) - forward * .37f;
            var tip = right * (side * ((lead ? 1.32f : .61f) + .25f * Mathf.Cos(wave))) +
                up * ((lead ? .79f : .23f) + .31f * Mathf.Sin(wave - 1.35f) - .146f * i) +
                forward * (.32f + .29f * Mathf.Sin(wave + 1));

            if (age >= 0 && strike.Lashes)
            {
                float t = age - i * .042f;
                float coil = Mathf.SmoothStep(0, 1, t / .48f) * (1 - Mathf.SmoothStep(0, 1, (t - .55f) / .35f));
                float recoil = Mathf.Sin(Mathf.Clamp01((t - strike.ExtensionEnd(hit)) / .71f) * Mathf.PI);
                first += width * (up * (.42f * coil) - forward * (.75f * coil));
                second += width * (right * (.57f * coil - .41f * recoil) + up * (.42f * recoil));
                tip += width * (right * (.74f * coil - recoil * .7f) - forward * (.87f * coil));
            }
            // Scale the resting coil and windup together. The attack still unfurls
            // to the server's world-space sweep, allowing for the smaller hook.
            first *= HeadScale;
            second *= HeadScale;
            tip *= HeadScale;
            if (lead && strike.Lashes && age >= 0)
            {
                float end = strike.ExtensionEnd(hit);
                float sample = Mathf.Min(age, end);
                float lash = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(strike.ContactTime - .26f, strike.ContactTime, age)) *
                    Mathf.SmoothStep(1, 0, Mathf.InverseLerp(end + .04f, end + .51f, age));
                var target = OperatorKit.Contact(actor, strike, sample) - basePoint;
                float snap = Mathf.InverseLerp(strike.ContactTime, strike.SweepEnd, sample);
                float bend = Mathf.Sin(snap * Mathf.PI);
                // The hook leads the extension. A travelling bend rolls down the
                // muscle and straightens under tension at maximum reach.
                var hookOffset = (target.normalized * .21f - up * .22f) * HeadScale;
                tip = Vector3.Lerp(tip, target - hookOffset, lash);
                first = Vector3.Lerp(first, target * .28f + up * (.81f - .96f * snap)
                    - right * (.42f * bend), lash);
                second = Vector3.Lerp(second, target * .66f + up * (.16f + .28f * bend)
                    + right * (.71f * (1 - snap)), lash);
            }

            // Parallel transport keeps the ridges from flipping on an inflection.
            var axis = forward;
            for (int j = 0; j < Joints; ++j)
            {
                float u = j / (float)(Joints - 1), v = 1 - u;
                var p = (3 * v * v * u) * first + (3 * v * u * u) * second + (u * u * u) * tip;
                var tangent = v * v * first + (2 * v * u) * (second - first) + u * u * (tip - second);
                axis = Vector3.ProjectOnPlane(axis, tangent).normalized;
                if (axis.sqrMagnitude < .01f) axis = Vector3.Cross(right, tangent).normalized;
                chain[j].SetPositionAndRotation(basePoint + growth * p, Quaternion.LookRotation(axis, tangent));
                chain[j].localScale = Vector3.one * (width * size);
            }
            if (!lead) continue;
            var edge = Vector3.ProjectOnPlane(-up - right * .61f + forward * .22f, tip - second);
            var rotation = Quaternion.LookRotation(edge, tip - second);
            _bladeRotation = growth < .05f || _bladeRotation == default ? rotation :
                Quaternion.Slerp(_bladeRotation, rotation, 1 - Mathf.Exp(-23 * Time.deltaTime));
            _sickle.SetPositionAndRotation(basePoint + growth * tip, _bladeRotation);
            _sickle.localScale = Vector3.one * (.88f * size);
        }
    }
}
