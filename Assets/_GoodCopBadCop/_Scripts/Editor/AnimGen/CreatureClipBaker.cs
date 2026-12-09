using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace GoodCopBadCop.AnimGen
{
    /// <summary>
    /// AnimPlan for non-humanoid (Generic) creature rigs: quadrupeds, birds, insects, etc.
    /// Creature space: origin at the model root on its own XZ, +Y up, +Z = detected (or overridden) facing, +X = creature's right.
    /// Units are the model root's local units (instance scale applies on top at runtime).
    /// </summary>
    [Serializable]
    public class CreaturePlan
    {
        public string name;
        public float duration = 2f;
        public int fps = 30;
        public bool loop;
        public string interpolation = "smooth";
        /// <summary>Facing override in prefab space: "+z", "-z", "+x", "-x". Empty = auto-detect.</summary>
        public string forward;
        /// <summary>Optional Generic clip made for this rig (sampled, or played along when follow is true).</summary>
        public BasePose basePose;
        /// <summary>position = body drift amplitude (units), rotation = body wobble (degrees).</summary>
        public NoiseSettings noise;
        /// <summary>Legs without a feet track keep their paws where the base pose put them (IK) while the body moves.</summary>
        public bool plantFeet = true;
        /// <summary>Leg aliases excluded from planting (animate them with bone tracks instead).</summary>
        public List<string> freeLegs;
        /// <summary>Whole-body delta (pos in creature units, rot in creature axes) about the body pivot (centre of the leg roots).</summary>
        public List<PlanKey> body;
        /// <summary>Per leg alias ("frontLeft"...): paw pos delta (creature space) and rot delta (creature axes) from the planted pose.</summary>
        public Dictionary<string, List<PlanKey>> feet;
        /// <summary>FK tracks on aliases ("head", "neck", "tail", "chest", "pelvis", "frontLeft", "tail.1", "head.end"), bone names or '*' globs.</summary>
        public List<BoneTrack> bones;
    }

    public sealed class CreatureChain
    {
        public string alias;
        /// <summary>"leg", "head", "tail" or "chain".</summary>
        public string kind;
        /// <summary>Animatable bones root -> effector (the leaf end bone, if any, is <see cref="tip"/>).</summary>
        public List<Transform> links = new List<Transform>();
        public Transform tip;
        public Transform Effector => links[links.Count - 1];
        public Transform End => tip != null ? tip : Effector;
    }

    /// <summary>Script-free copy of a creature prefab/model in a preview scene, with automatically classified chains.</summary>
    public sealed class CreatureRig : IDisposable
    {
        Scene _scene;
        readonly List<(Transform t, Vector3 p, Quaternion r, Vector3 s)> _bind = new List<(Transform, Vector3, Quaternion, Vector3)>();

        public GameObject Root { get; private set; }
        public GameObject PrefabAsset { get; private set; }
        public List<Transform> Bones { get; private set; }
        public List<Transform> AllTransforms { get; private set; }
        public List<CreatureChain> Chains { get; private set; } = new List<CreatureChain>();
        public List<CreatureChain> Legs => Chains.Where(c => c.kind == "leg").ToList();
        public List<Transform> BodyBones { get; private set; } = new List<Transform>();
        public List<Transform> BodyRoots { get; private set; } = new List<Transform>();
        public Transform Chest { get; private set; }
        public Transform Pelvis { get; private set; }
        /// <summary>World rotation of creature space (+Z = facing).</summary>
        public Quaternion Frame { get; private set; } = Quaternion.identity;
        public Vector3 ForwardPrefab { get; private set; } = Vector3.forward;
        public bool ForwardOverridden { get; private set; }
        public float GroundY { get; private set; }
        public float Height { get; private set; }
        /// <summary>World body pivot (centre of leg roots, else bone bounds centre).</summary>
        public Vector3 Pivot { get; private set; }

        public static CreatureRig Create(string rigPath, string forward, AnimationClip baseClip = null, float baseTime = 0f)
        {
            string path = HumanoidRig.ToAssetPath(rigPath);
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("rigPath is required (creature prefab or model asset path).");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) throw new ArgumentException($"Rig prefab/model not found: {path}");

            var rig = new CreatureRig { PrefabAsset = prefab };
            rig._scene = EditorSceneManager.NewPreviewScene();
            var holder = new GameObject("AnimGenHolder");
            holder.SetActive(false);
            SceneManager.MoveGameObjectToScene(holder, rig._scene);
            var inst = Object.Instantiate(prefab, holder.transform);
            inst.name = prefab.name;
            HumanoidRig.StripScripts(inst);
            inst.transform.SetParent(null, false);
            inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            inst.transform.localScale = Vector3.one;
            Object.DestroyImmediate(holder);
            inst.SetActive(true);
            foreach (var t in inst.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.HideAndDontSave;
            foreach (var a in inst.GetComponentsInChildren<Animator>(true))
            {
                a.runtimeAnimatorController = null;
                a.applyRootMotion = false;
                a.enabled = false;
            }
            rig.Root = inst;
            try { rig.Build(forward, baseClip, baseTime); }
            catch { rig.Dispose(); throw; }
            return rig;
        }

        static bool IsMeshNode(Transform t) => t.GetComponent<Renderer>() != null && t.childCount == 0;

        void Build(string forward, AnimationClip baseClip, float baseTime)
        {
            var root = Root.transform;
            AllTransforms = root.GetComponentsInChildren<Transform>(true).Where(t => t != root).ToList();
            foreach (var t in AllTransforms) _bind.Add((t, t.localPosition, t.localRotation, t.localScale));
            Bones = AllTransforms.Where(t => !IsMeshNode(t)).ToList();
            if (Bones.Count == 0) throw new InvalidOperationException("No bones found under the rig root.");
            // Classify on the bind pose so aliases are stable regardless of the base clip (a sitting pose drops the tail to leg height).
            ApplyBase(null, 0f);

            var boneSet = new HashSet<Transform>(Bones);
            List<Transform> Kids(Transform t)
            {
                var l = new List<Transform>();
                foreach (Transform c in t) if (boneSet.Contains(c)) l.Add(c);
                return l;
            }

            // Leaf chains: walk up from each leaf while the parent is a single-child bone.
            foreach (var leaf in Bones.Where(b => Kids(b).Count == 0))
            {
                var list = new List<Transform> { leaf };
                for (var p = leaf.parent; p != null && p != root && boneSet.Contains(p) && Kids(p).Count == 1; p = p.parent)
                    list.Insert(0, p);
                var ch = new CreatureChain();
                if (list.Count > 1) { ch.links = list.Take(list.Count - 1).ToList(); ch.tip = leaf; }
                else ch.links = list;
                Chains.Add(ch);
            }

            float minY = Bones.Min(b => b.position.y), maxY = Bones.Max(b => b.position.y);
            GroundY = minY;
            Height = Mathf.Max(1e-4f, maxY - minY);
            float LowY(CreatureChain c) => Mathf.Min(c.links.Min(l => l.position.y), c.End.position.y);
            float TopY(CreatureChain c) => Mathf.Max(c.links.Max(l => l.position.y), c.End.position.y);

            foreach (var c in Chains)
                if (c.links.Count >= 2 && LowY(c) - GroundY < 0.2f * Height && c.links[0].position.y - LowY(c) > 0.3f * Height)
                    c.kind = "leg";
            var legs = Legs;
            var others = Chains.Where(c => c.kind != "leg").ToList();
            Pivot = legs.Count > 0
                ? legs.Aggregate(Vector3.zero, (s, l) => s + l.links[0].position) / legs.Count
                : Bones.Aggregate(Vector3.zero, (s, b) => s + b.position) / Bones.Count;

            // Facing.
            Vector3 fwd;
            if (TryAxis(forward, out fwd)) ForwardOverridden = true;
            else
            {
                var head = others.OrderByDescending(TopY).FirstOrDefault();
                var tail = head == null ? null : others.Where(c => c != head).OrderByDescending(c => Flat(c.End.position - head.End.position).magnitude).FirstOrDefault();
                Vector3 dir = head != null && tail != null ? head.End.position - tail.End.position
                            : head != null ? head.End.position - Pivot : Vector3.forward;
                dir = Flat(dir);
                fwd = dir.sqrMagnitude < 1e-8f ? Vector3.forward : Snap(dir.normalized, 25f);
            }
            ForwardPrefab = fwd;
            Frame = Quaternion.LookRotation(fwd, Vector3.up);

            // Legs: front/rear by root depth, left/right by effector side.
            if (legs.Count > 0)
            {
                float meanZ = legs.Average(l => C(l.links[0].position).z);
                var used = new HashSet<string>();
                foreach (var l in legs.OrderByDescending(l => C(l.links[0].position).z).ThenBy(l => C(l.Effector.position).x))
                {
                    string side = C(l.Effector.position).x < 0f ? "Left" : "Right";
                    string a = legs.Count == 2 ? side.ToLowerInvariant() : (C(l.links[0].position).z >= meanZ ? "front" : "rear") + side;
                    string unique = a;
                    for (int i = 2; used.Contains(unique); i++) unique = a + i;
                    used.Add(unique);
                    l.alias = unique;
                }
            }
            float pivotZ = C(Pivot).z;
            var headChain = others.Where(c => C(c.End.position).z > pivotZ).OrderByDescending(TopY).FirstOrDefault();
            if (headChain != null) { headChain.kind = "head"; headChain.alias = "head"; }
            var tailChain = others.Where(c => c != headChain && C(c.End.position).z < pivotZ).OrderBy(c => C(c.End.position).z).FirstOrDefault();
            if (tailChain != null) { tailChain.kind = "tail"; tailChain.alias = "tail"; }
            int n = 0;
            foreach (var c in Chains.Where(c => c.kind == null)) { c.kind = "chain"; c.alias = "chain" + n++; }

            var inChain = new HashSet<Transform>(Chains.SelectMany(c => c.links.Concat(c.tip != null ? new[] { c.tip } : Array.Empty<Transform>())));
            BodyBones = Bones.Where(b => !inChain.Contains(b)).ToList();
            var bodySet = new HashSet<Transform>(BodyBones);
            BodyRoots = BodyBones.Where(b => !bodySet.Contains(b.parent)).ToList();
            if (BodyRoots.Count == 0) BodyRoots = Bones.Where(b => b.parent == root).ToList();
            var front = legs.Where(l => l.alias.StartsWith("front")).ToList();
            var rear = legs.Where(l => l.alias.StartsWith("rear")).ToList();
            Chest = front.Select(l => l.links[0].parent).FirstOrDefault(p => bodySet.Contains(p)) ?? headChain?.links[0].parent;
            Pelvis = rear.Select(l => l.links[0].parent).FirstOrDefault(p => bodySet.Contains(p)) ?? tailChain?.links[0].parent;
            if (Chest != null && !bodySet.Contains(Chest)) Chest = null;
            if (Pelvis != null && !bodySet.Contains(Pelvis)) Pelvis = null;
            ApplyBase(baseClip, baseTime);
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        static Vector3 Snap(Vector3 dir, float maxDeg)
        {
            foreach (var a in new[] { Vector3.forward, Vector3.back, Vector3.right, Vector3.left })
                if (Vector3.Angle(dir, a) <= maxDeg) return a;
            return dir;
        }

        static bool TryAxis(string s, out Vector3 v)
        {
            v = Vector3.forward;
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "+z": case "z": v = Vector3.forward; return true;
                case "-z": v = Vector3.back; return true;
                case "+x": case "x": v = Vector3.right; return true;
                case "-x": v = Vector3.left; return true;
                default: return false;
            }
        }

        /// <summary>World point -> creature space.</summary>
        public Vector3 C(Vector3 world) => Quaternion.Inverse(Frame) * (world - Root.transform.position);

        public void ResetToBind()
        {
            foreach (var (t, p, r, s) in _bind)
            {
                if (t == null) continue;
                t.localPosition = p; t.localRotation = r; t.localScale = s;
            }
        }

        public void ApplyBase(AnimationClip clip, float time)
        {
            ResetToBind();
            if (clip != null)
            {
                float len = Mathf.Max(clip.length, 1e-4f);
                // Non-looping clips clamp, so time == length samples the final pose instead of wrapping to frame 0.
                clip.SampleAnimation(Root, clip.isLooping ? Mathf.Repeat(time, len) : Mathf.Clamp(time, 0f, len));
            }
            Root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Root.transform.localScale = Vector3.one;
        }

        public (Vector3 p, Quaternion r, Vector3 s) BindOf(Transform t)
        {
            foreach (var b in _bind) if (b.t == t) return (b.p, b.r, b.s);
            return (t.localPosition, t.localRotation, t.localScale);
        }

        /// <summary>Moves/rotates the whole body (every body root) about the pivot. pos in creature units, rot in creature axes.</summary>
        public void ApplyBody(Vector3 pos, Quaternion rot)
        {
            Quaternion wq = Frame * rot * Quaternion.Inverse(Frame);
            Vector3 wp = Frame * pos;
            foreach (var b in BodyRoots)
            {
                b.position = Pivot + wq * (b.position - Pivot) + wp;
                b.rotation = wq * b.rotation;
            }
        }

        public IEnumerable<string> AliasNames()
        {
            if (Chest != null) yield return "chest";
            if (Pelvis != null) yield return "pelvis";
            foreach (var c in Chains)
            {
                yield return c.alias;
                if (c.kind == "head" && c.links.Count > 1) yield return "neck";
            }
        }

        /// <summary>Resolves a track target to (start bone, chain links from start). Aliases first, then exact name/path, then '*' glob.</summary>
        public List<(Transform start, List<Transform> links)> Resolve(string name)
        {
            var res = new List<(Transform, List<Transform>)>();
            name = (name ?? "").Trim();
            if (name.Length == 0) return res;
            List<Transform> Down(Transform t)
            {
                var ch = Chains.FirstOrDefault(c => c.links.Contains(t));
                if (ch != null) return ch.links.Skip(ch.links.IndexOf(t)).ToList();
                return t.GetComponentsInChildren<Transform>(true).Where(x => Bones.Contains(x) && x.childCount > 0).ToList();
            }

            string baseName = name, suffix = null;
            int dot = name.LastIndexOf('.');
            if (dot > 0)
            {
                string s = name.Substring(dot + 1);
                if (s == "end" || s == "last" || int.TryParse(s, out _)) { baseName = name.Substring(0, dot); suffix = s; }
            }
            if (string.Equals(baseName, "chest", StringComparison.OrdinalIgnoreCase) && Chest != null && suffix == null) { res.Add((Chest, new List<Transform> { Chest })); return res; }
            if (string.Equals(baseName, "pelvis", StringComparison.OrdinalIgnoreCase) && Pelvis != null && suffix == null) { res.Add((Pelvis, new List<Transform> { Pelvis })); return res; }

            var headCh = Chains.FirstOrDefault(c => c.kind == "head");
            if (headCh != null && suffix == null)
            {
                if (string.Equals(baseName, "head", StringComparison.OrdinalIgnoreCase))
                {
                    var h = headCh.Effector;
                    res.Add((h, new List<Transform> { h }));
                    return res;
                }
                if (string.Equals(baseName, "neck", StringComparison.OrdinalIgnoreCase) && headCh.links.Count > 1)
                {
                    res.Add((headCh.links[0], headCh.links.Take(headCh.links.Count - 1).ToList()));
                    return res;
                }
                if (string.Equals(baseName, "headChain", StringComparison.OrdinalIgnoreCase))
                {
                    res.Add((headCh.links[0], headCh.links));
                    return res;
                }
            }
            var chain = Chains.FirstOrDefault(c => string.Equals(c.alias, baseName, StringComparison.OrdinalIgnoreCase));
            if (chain != null)
            {
                int i = suffix == null ? 0 : (suffix == "end" || suffix == "last") ? chain.links.Count - 1 : int.Parse(suffix);
                if (i < 0 || i >= chain.links.Count) throw new ArgumentException($"'{name}': chain '{chain.alias}' has {chain.links.Count} links (0..{chain.links.Count - 1}).");
                res.Add((chain.links[i], chain.links.Skip(i).ToList()));
                return res;
            }

            var exact = Bones.Where(b => b.name == name || AnimationUtility.CalculateTransformPath(b, Root.transform) == name).ToList();
            if (exact.Count == 0 && name.Contains("*"))
            {
                var rx = new Regex("^" + Regex.Escape(name).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);
                exact = Bones.Where(b => rx.IsMatch(b.name)).ToList();
            }
            foreach (var b in exact) res.Add((b, Down(b)));
            return res;
        }

        /// <summary>FABRIK on the leg chain so the effector reaches target; rotations reconstructed with minimal twist. Returns true if out of reach.</summary>
        public static bool SolveChain(CreatureChain leg, Vector3 target)
        {
            var links = leg.links;
            int n = links.Count;
            if (n < 2) return false;
            var p = new Vector3[n];
            var d = new float[n - 1];
            float total = 0f;
            for (int i = 0; i < n; i++) p[i] = links[i].position;
            for (int i = 0; i < n - 1; i++) { d[i] = (p[i + 1] - p[i]).magnitude; total += d[i]; }
            if (total < 1e-6f) return false;
            Vector3 rootP = p[0];
            bool clamped = false;
            if ((target - rootP).magnitude >= total * 0.999f)
            {
                clamped = true;
                Vector3 dir = (target - rootP).normalized;
                for (int i = 0; i < n - 1; i++) p[i + 1] = p[i] + dir * d[i];
            }
            else
            {
                float tol = total * 1e-4f;
                for (int iter = 0; iter < 32; iter++)
                {
                    p[n - 1] = target;
                    for (int i = n - 2; i >= 0; i--)
                    {
                        Vector3 v = p[i] - p[i + 1];
                        p[i] = p[i + 1] + (v.sqrMagnitude > 1e-12f ? v.normalized : Vector3.up) * d[i];
                    }
                    p[0] = rootP;
                    for (int i = 0; i < n - 1; i++)
                    {
                        Vector3 v = p[i + 1] - p[i];
                        p[i + 1] = p[i] + (v.sqrMagnitude > 1e-12f ? v.normalized : Vector3.down) * d[i];
                    }
                    if ((p[n - 1] - target).sqrMagnitude < tol * tol) break;
                }
            }
            for (int i = 0; i < n - 1; i++)
            {
                if (d[i] < 1e-6f) continue;
                Vector3 cur = links[i + 1].position - links[i].position;
                Vector3 want = p[i + 1] - links[i].position;
                links[i].rotation = Quaternion.FromToRotation(cur, want) * links[i].rotation;
            }
            return clamped;
        }

        public Bounds BoneBounds()
        {
            var b = new Bounds(Bones[0].position, Vector3.zero);
            foreach (var t in Bones) b.Encapsulate(t.position);
            return b;
        }

        public void Dispose()
        {
            if (Root != null) Object.DestroyImmediate(Root);
            if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene);
        }
    }

    public static class CreatureClipBaker
    {
        static float R(float f) => Mathf.Round(f * 1000f) / 1000f;
        static float[] V(Vector3 v) => new[] { R(v.x), R(v.y), R(v.z) };

        public static CreaturePlan Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException("planJson is empty.");
            var plan = JsonConvert.DeserializeObject<CreaturePlan>(json) ?? throw new ArgumentException("planJson did not parse.");
            PlanEval.Smooth = !string.Equals(plan.interpolation, "segment", StringComparison.OrdinalIgnoreCase);
            plan.duration = Mathf.Clamp(plan.duration, 0.05f, 30f);
            plan.fps = Mathf.Clamp(plan.fps <= 0 ? 30 : plan.fps, 12, 120);
            plan.body?.Sort((a, b) => a.t.CompareTo(b.t));
            if (plan.feet != null) foreach (var k in plan.feet.Values) k?.Sort((a, b) => a.t.CompareTo(b.t));
            if (plan.bones != null) foreach (var b in plan.bones) b?.keys?.Sort((a, c) => a.t.CompareTo(c.t));
            return plan;
        }

        static AnimationClip LoadGenericBase(string path)
        {
            var clip = HumanoidClipWriter.LoadClip(path);
            if (clip != null && clip.humanMotion) throw new ArgumentException("Base clip is Humanoid; creature rigs need a Generic clip made for this rig.");
            return clip;
        }

        public static string Describe(string rigPath, string forward, string baseClipPath)
        {
            using (var rig = CreatureRig.Create(rigPath, forward, LoadGenericBase(baseClipPath)))
            {
                var root = rig.Root.transform;
                var b = rig.BoneBounds();
                var cs = rig.Bones.Select(t => rig.C(t.position)).ToList();
                float len = cs.Max(p => p.z) - cs.Min(p => p.z), wid = cs.Max(p => p.x) - cs.Min(p => p.x);
                object Chain(CreatureChain c) => new
                {
                    alias = c.alias,
                    kind = c.kind,
                    bones = c.links.Select(l => l.name).ToArray(),
                    tip = c.tip != null ? c.tip.name : null,
                    rootPos = V(rig.C(c.links[0].position)),
                    effectorPos = V(rig.C(c.Effector.position)),
                    endPos = V(rig.C(c.End.position)),
                    reach = R(Enumerable.Range(0, c.links.Count - 1).Sum(i => (c.links[i + 1].position - c.links[i].position).magnitude)),
                };
                var animators = rig.PrefabAsset.GetComponentsInChildren<Animator>(true);
                return JsonConvert.SerializeObject(new
                {
                    rig = rig.PrefabAsset.name,
                    space = "creature space: origin at model root, +Y up, +Z facing, +X creature's right; model-root units",
                    forwardInPrefab = V(rig.ForwardPrefab),
                    forwardSource = rig.ForwardOverridden ? "override" : "auto (highest non-leg chain = head); verify in a preview and pass forward '+z|-z|+x|-x' if wrong",
                    groundY = R(rig.C(new Vector3(0, rig.GroundY, 0)).y),
                    height = R(rig.Height),
                    length = R(len),
                    width = R(wid),
                    pivot = V(rig.C(rig.Pivot)),
                    chest = rig.Chest != null ? rig.Chest.name : null,
                    pelvis = rig.Pelvis != null ? rig.Pelvis.name : null,
                    bodyRoots = rig.BodyRoots.Select(t => t.name).ToArray(),
                    bodyBones = rig.BodyBones.ToDictionary(t => AnimationUtility.CalculateTransformPath(t, root), t => V(rig.C(t.position))),
                    chains = rig.Chains.Select(Chain).ToArray(),
                    aliases = rig.AliasNames().ToArray(),
                    existingAnimator = animators.Length == 0 ? "none (add an Animator on the root to play Generic clips)" :
                        string.Join(", ", animators.Select(a => $"{a.name} avatar={(a.avatar ? a.avatar.name : "none")} controller={(a.runtimeAnimatorController ? a.runtimeAnimatorController.name : "none")}")),
                }, Formatting.Indented);
            }
        }

        public static string Bake(string planJson, string outputClipPath, string rigPath)
        {
            var plan = Parse(planJson);
            outputClipPath = HumanoidClipWriter.ValidateOutputPath(outputClipPath);
            var baseClip = LoadGenericBase(plan.basePose?.clip);
            float baseTime = plan.basePose?.time ?? 0f;
            bool follow = plan.basePose != null && plan.basePose.follow;

            using (var rig = CreatureRig.Create(rigPath, plan.forward, baseClip, baseTime))
            {
                var warnings = new List<string>();
                var legs = rig.Legs;
                string validLegs = string.Join(", ", legs.Select(l => l.alias));

                var free = new HashSet<string>(plan.freeLegs ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                foreach (var f in free)
                    if (!legs.Any(l => string.Equals(l.alias, f, StringComparison.OrdinalIgnoreCase)))
                        throw new ArgumentException($"freeLegs: unknown leg '{f}'. Legs: {validLegs}");
                var feet = new Dictionary<CreatureChain, List<PlanKey>>();
                if (plan.feet != null)
                    foreach (var kv in plan.feet)
                    {
                        var leg = legs.FirstOrDefault(l => string.Equals(l.alias, kv.Key, StringComparison.OrdinalIgnoreCase))
                                  ?? throw new ArgumentException($"feet: unknown leg '{kv.Key}'. Legs: {validLegs}");
                        if (PlanEval.Has(kv.Value)) feet[leg] = kv.Value;
                    }

                var tracks = new List<(BoneTrack bt, List<(Transform start, List<Transform> links)> targets, int depth)>();
                foreach (var bt in plan.bones ?? new List<BoneTrack>())
                {
                    if (bt == null || string.IsNullOrWhiteSpace(bt.bone)) continue;
                    var targets = rig.Resolve(bt.bone);
                    if (targets.Count == 0)
                        throw new ArgumentException($"bones: '{bt.bone}' matched nothing. Aliases: {string.Join(", ", rig.AliasNames())}; or use a bone name/glob.");
                    tracks.Add((bt, targets, targets.Min(x => Depth(x.start))));
                    if (bt.wave != null && plan.loop && Mathf.Abs(bt.wave.frequency * plan.duration - Mathf.Round(bt.wave.frequency * plan.duration)) > 0.02f)
                        warnings.Add($"wave on '{bt.bone}': frequency*duration = {bt.wave.frequency * plan.duration:0.##} is not a whole number, the loop will pop.");
                }
                tracks.Sort((a, b) => a.depth.CompareTo(b.depth));

                int frames = Mathf.Max(2, Mathf.RoundToInt(plan.duration * plan.fps) + 1);
                var all = rig.AllTransforms;
                int nt = all.Count;
                var pos = new Vector3[frames, nt];
                var rot = new Quaternion[frames, nt];
                var scl = new Vector3[frames, nt];
                var legErr = new float[legs.Count];
                var legClamp = new int[legs.Count];
                int belowGround = 0;
                Vector3 bodyMin = Vector3.positiveInfinity, bodyMax = Vector3.negativeInfinity;
                var effTravel = new Bounds[legs.Count];

                for (int f = 0; f < frames; f++)
                {
                    float t = Mathf.Min(f / (float)plan.fps, plan.duration);
                    rig.ApplyBase(baseClip, baseTime + (follow ? t : 0f));
                    var plantPos = legs.Select(l => l.Effector.position).ToArray();
                    var plantRot = legs.Select(l => l.Effector.rotation).ToArray();

                    Vector3 dp = PlanEval.TryVec3(plan.body, k => k.pos, t, out var bp) ? bp : Vector3.zero;
                    Quaternion dq = PlanEval.TryRot(plan.body, t, out var br) ? br : Quaternion.identity;
                    if (plan.noise != null)
                    {
                        dp += PlanEval.Noise3(plan.noise, t, plan.noise.position, 0);
                        dq *= Quaternion.Euler(PlanEval.Noise3(plan.noise, t, plan.noise.rotation, 1));
                    }
                    rig.ApplyBody(dp, dq);
                    bodyMin = Vector3.Min(bodyMin, dp);
                    bodyMax = Vector3.Max(bodyMax, dp);

                    foreach (var tr in tracks) ApplyTrack(rig, tr.bt, tr.targets, t);

                    for (int i = 0; i < legs.Count; i++)
                    {
                        var leg = legs[i];
                        bool hasFoot = feet.TryGetValue(leg, out var keys);
                        if (!hasFoot && !(plan.plantFeet && !free.Contains(leg.alias))) continue;
                        Vector3 target = plantPos[i];
                        Quaternion trot = plantRot[i];
                        if (hasFoot)
                        {
                            if (PlanEval.TryVec3(keys, k => k.pos, t, out var fp)) target += rig.Frame * fp;
                            if (PlanEval.TryRot(keys, t, out var fr)) trot = rig.Frame * fr * Quaternion.Inverse(rig.Frame) * trot;
                        }
                        if (CreatureRig.SolveChain(leg, target)) legClamp[i]++;
                        leg.Effector.rotation = trot;
                        legErr[i] = Mathf.Max(legErr[i], (leg.Effector.position - target).magnitude);
                        if (target.y < rig.GroundY - 0.02f * rig.Height) belowGround++;
                        var c = rig.C(target);
                        if (f == 0) effTravel[i] = new Bounds(c, Vector3.zero); else effTravel[i].Encapsulate(c);
                    }

                    for (int k = 0; k < nt; k++)
                    {
                        var tr = all[k];
                        pos[f, k] = tr.localPosition;
                        rot[f, k] = tr.localRotation;
                        scl[f, k] = tr.localScale;
                    }
                }

                if (plan.loop)
                {
                    float worst = 0f; string worstName = null;
                    for (int k = 0; k < nt; k++)
                    {
                        float a = Quaternion.Angle(rot[0, k], rot[frames - 1, k]);
                        if (a > worst) { worst = a; worstName = all[k].name; }
                        pos[frames - 1, k] = pos[0, k]; rot[frames - 1, k] = rot[0, k]; scl[frames - 1, k] = scl[0, k];
                    }
                    if (worst > 2f) warnings.Add($"loop seam: '{worstName}' differs {worst:0.#}° between t=0 and t=duration (end keys should match the start).");
                }
                if (belowGround > 0) warnings.Add($"{belowGround} paw-frames targeted below the ground.");

                var clip = new AnimationClip { frameRate = plan.fps, name = System.IO.Path.GetFileNameWithoutExtension(outputClipPath) };
                var times = new float[frames];
                for (int f = 0; f < frames; f++) times[f] = Mathf.Min(f / (float)plan.fps, plan.duration);
                var bindings = new List<EditorCurveBinding>();
                var curves = new List<AnimationCurve>();
                var buf = new float[frames];
                int rotCh = 0, posCh = 0, sclCh = 0;
                void Add(string path, string prop, float tol, Func<int, float> val)
                {
                    for (int f = 0; f < frames; f++) buf[f] = val(f);
                    bindings.Add(EditorCurveBinding.FloatCurve(path, typeof(Transform), prop));
                    curves.Add(GenericClipBaker.Reduced(times, buf, tol));
                }
                for (int k = 0; k < nt; k++)
                {
                    var tr = all[k];
                    var (bp0, br0, bs0) = rig.BindOf(tr);
                    string path = AnimationUtility.CalculateTransformPath(tr, rig.Root.transform);
                    float posEps = Mathf.Max(1e-6f, bp0.magnitude * 1e-4f);
                    bool rc = false, pc = false, sc = false;
                    for (int f = 0; f < frames; f++)
                    {
                        if (f > 0 && Quaternion.Dot(rot[f, k], rot[f - 1, k]) < 0f)
                            rot[f, k] = new Quaternion(-rot[f, k].x, -rot[f, k].y, -rot[f, k].z, -rot[f, k].w);
                        rc |= Quaternion.Angle(rot[f, k], br0) > 0.02f;
                        pc |= (pos[f, k] - bp0).magnitude > posEps;
                        sc |= (scl[f, k] - bs0).magnitude > 1e-4f;
                    }
                    int kk = k;
                    if (rc)
                    {
                        rotCh++;
                        Add(path, "m_LocalRotation.x", 1e-3f, f => rot[f, kk].x);
                        Add(path, "m_LocalRotation.y", 1e-3f, f => rot[f, kk].y);
                        Add(path, "m_LocalRotation.z", 1e-3f, f => rot[f, kk].z);
                        Add(path, "m_LocalRotation.w", 1e-3f, f => rot[f, kk].w);
                    }
                    if (pc)
                    {
                        posCh++;
                        float tol = Mathf.Max(1e-6f, bp0.magnitude * 2e-4f);
                        Add(path, "m_LocalPosition.x", tol, f => pos[f, kk].x);
                        Add(path, "m_LocalPosition.y", tol, f => pos[f, kk].y);
                        Add(path, "m_LocalPosition.z", tol, f => pos[f, kk].z);
                    }
                    if (sc)
                    {
                        sclCh++;
                        Add(path, "m_LocalScale.x", 1e-4f, f => scl[f, kk].x);
                        Add(path, "m_LocalScale.y", 1e-4f, f => scl[f, kk].y);
                        Add(path, "m_LocalScale.z", 1e-4f, f => scl[f, kk].z);
                    }
                }
                if (bindings.Count > 0) AnimationUtility.SetEditorCurves(clip, bindings.ToArray(), curves.ToArray());
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = plan.loop;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                HumanoidClipWriter.SaveAsset(clip, outputClipPath);

                return JsonConvert.SerializeObject(new
                {
                    clip = outputClipPath,
                    frames,
                    duration = plan.duration,
                    loop = plan.loop,
                    channels = new { rotation = rotCh, position = posCh, scale = sclCh },
                    bodyPosRange = bindings.Count > 0 && plan.body != null ? new { min = V(bodyMin), max = V(bodyMax) } : null,
                    legs = legs.Select((l, i) => new
                    {
                        leg = l.alias,
                        ik = feet.ContainsKey(l) ? "feet track" : plan.plantFeet && !free.Contains(l.alias) ? "planted" : "free (FK)",
                        maxPawError = R(legErr[i]),
                        outOfReachFrames = legClamp[i],
                        pawRange = effTravel[i].size == Vector3.zero ? null : new { min = V(effTravel[i].min), max = V(effTravel[i].max) },
                    }).ToArray(),
                    warnings,
                }, Formatting.Indented);
            }
        }

        static int Depth(Transform t) { int d = 0; for (var p = t; p != null; p = p.parent) d++; return d; }

        static void ApplyTrack(CreatureRig rig, BoneTrack bt, List<(Transform start, List<Transform> links)> targets, float t)
        {
            bool hasRot = PlanEval.TryRot(bt.keys, t, out var q);
            bool hasPos = PlanEval.TryVec3(bt.keys, k => k.pos, t, out var p);
            bool hasScale = PlanEval.TryScale(bt.keys, t, out var s);
            var wave = bt.wave;
            float gain = wave != null && PlanEval.TryScalar(bt.keys, t, out float g) ? g : 1f;
            Vector3 axis = wave?.axis != null && wave.axis.Length >= 3 ? new Vector3(wave.axis[0], wave.axis[1], wave.axis[2]) : Vector3.up;
            if (axis.sqrMagnitude < 1e-6f) axis = Vector3.up;
            axis.Normalize();

            foreach (var (start, links) in targets)
            {
                var list = bt.chain ? links : new List<Transform> { start };
                for (int i = 0; i < list.Count; i++)
                {
                    var bone = list[i];
                    Quaternion delta = hasRot ? q : Quaternion.identity;
                    if (wave != null && Mathf.Abs(wave.amplitude * gain) > 1e-4f)
                    {
                        float ang = wave.amplitude * gain * Mathf.Pow(Mathf.Max(0f, wave.falloff), i)
                                    * Mathf.Sin(2f * Mathf.PI * wave.frequency * t + wave.phase - i * wave.phaseStep);
                        delta *= Quaternion.AngleAxis(ang, axis);
                    }
                    if (delta == Quaternion.identity) continue;
                    if (bt.IsLocal) bone.localRotation *= delta;
                    else HumanoidRig.RotateInFrame(bone, rig.Frame, delta);
                }
                if (hasPos)
                {
                    if (bt.IsLocal) start.localPosition += p;
                    else start.position += rig.Frame * p;
                }
                if (hasScale) start.localScale = Vector3.Scale(start.localScale, s);
            }
        }
    }
}
