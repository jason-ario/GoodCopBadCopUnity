using Unity.Netcode;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GoodCopBadCop.Enemies
{
    public enum RoofStage : byte { None, Crawl, Watch, Locked, Leap, Flee, Repelled }

    // Only transitions travel over the wire. Late joiners sample the same pose from server time.
    public struct RoofVisit : INetworkSerializeByMemcpy
    {
        public RoofStage Stage;
        public int Side;
        public double Start;
        public ulong Target, TargetObject;
        public Vector3 Impact;
        public const float DropTime = 2.9f, FlightTime = .24f, EscapeTime = .52f;
        public bool HasTarget => Stage == RoofStage.Locked || Stage == RoofStage.Leap;
        // Both outcomes consume the day. Unity Random.value can include 1.
        public static bool RollForDay(ref bool rolled, float chance, float sample)
        {
            if (rolled) return false;
            rolled = true;
            return chance >= 1f || sample < chance;
        }

        public RoofVisit Enter(RoofStage stage, double now)
        {
            var copy = this;
            copy.Stage = stage;
            copy.Start = now;
            return copy;
        }

        public RoofStage Next(float age, float reaction, bool targetPresent, bool shutterOpen) => Stage switch
        {
            RoofStage.Crawl or RoofStage.Watch or RoofStage.Locked when !shutterOpen => RoofStage.Repelled,
            RoofStage.Crawl when age >= DropTime => RoofStage.Watch,
            RoofStage.Locked or RoofStage.Leap when !targetPresent => RoofStage.Repelled,
            RoofStage.Locked when age >= reaction => RoofStage.Leap,
            RoofStage.Leap when age >= FlightTime => RoofStage.Flee,
            RoofStage.Flee or RoofStage.Repelled when age >= EscapeTime => RoofStage.None,
            _ => Stage
        };
    }

    // Temporary articulated silhouette. The head, jaw, fingers and neck share one sphere mesh.
    internal sealed class RoofWatcherView
    {
        public readonly Vector3 Face;
        public readonly Transform Head;
        private readonly Transform _root, _neck, _jaw, _mouth;
        private readonly Transform[] _hands = new Transform[2];
        private readonly Vector3 _lip;
        private readonly RaycastHit[] _sightHits = new RaycastHit[16];
        private readonly int _side;
        private readonly Material _skin, _black, _ivory, _eyes;
        private readonly Mesh _sphere;
        private readonly AudioClip _scrape, _shriek;
        private RoofStage _last;
        private int _step;

        private readonly bool _ownsSounds, _lowEave;

        public RoofWatcherView(Bounds pane, int side, Material sketch = null, AudioClip grip = null, bool lowEave = false)
        {
            _lowEave = lowEave;
            _side = side;
            _lip = new Vector3(pane.center.x + side * pane.extents.x * .49f, pane.max.y, pane.max.z + .34f);
            Face = _lip + new Vector3(-side * .09f, -.91f, -.04f);
            _root = new GameObject("Roof watcher").transform;
            Head = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
            Head.SetParent(_root);
            Head.name = "Watcher head";
            _sphere = Head.GetComponent<MeshFilter>().sharedMesh;
            Head.GetComponent<MeshRenderer>().enabled = false;
            var collider = Head.GetComponent<SphereCollider>();
            collider.enabled = false;
            Object.Destroy(collider);
            _skin = Surface(new Color(.42f,.43f,.39f), .085f, sketch);
            _black = Surface(new Color(.016f,.009f,.012f), 0, sketch);
            _ivory = Surface(new Color(.78f,.7f,.51f), .25f, sketch);
            _eyes = Surface(new Color(1,.89f,.65f), 3, sketch);
            _neck = Part(_root, _skin, 0,0,0, .14f,1,.14f);
            Part(Head, _skin, 0,.045f,0, .33f,.39f,.30f);
            // Wet strands hang past the inverted forehead.
            for (int i = -6; i <= 6; i++)
            {
                float x = i * .026f;
                float length = .31f + .12f * Mathf.Sin(i * 2.3f);
                var strand = Part(Head, _black, x, .12f + length * .35f, .077f,
                    .02f, length, .021f);
                strand.localRotation = Quaternion.Euler(2, 0, -i * 1.7f);
            }
            _jaw = Part(Head, _skin, 0,-.11f,.013f, .25f,.20f,.23f);
            _mouth = Part(Head, _black, 0,-.09f,.124f, .226f,.044f,.054f);
            for (int i = -5; i <= 5; i++)
                Part(Head, _ivory, i*.017f,-.076f+.0007f*i*i,.148f-.001f*i*i,
                    .013f,.026f+.008f*Mathf.Cos(i*5),.013f);
            for (int s = -1; s <= 1; s += 2)
            {
                var socket = Part(Head, _black, s*.073f,.035f,.128f, .126f,.095f,.064f);
                socket.localRotation = Quaternion.Euler(0, 0, -s * 19);
                Part(Head, _eyes, s*.069f,.035f,.16f, .016f,.017f,.012f);
                Part(Head, _black, s*.016f,-.023f,.15f, .013f,.025f,.01f);
                Part(Head, _black, s*.079f,-.018f,.125f, .016f,.089f,.02f);
                Transform hand = new GameObject("Grip").transform;
                hand.SetParent(_root);
                _hands[(s+1)/2] = hand;
                var arm = Part(hand, _skin, s*.065f,.235f,0,.081f,.52f,.078f);
                arm.localRotation = Quaternion.Euler(0, 0, -s*16);
                if (_lowEave)
                {
                    arm.localPosition = new Vector3(s*.055f,.08f,-.21f);
                    arm.localRotation = Quaternion.Euler(-71,0,-s*14);
                }
                Part(hand,_skin,0,0,0,.14f,.23f,.09f);
                for (int f = -2; f <= 1; f++)
                {
                    float length = .27f - .027f*f*f;
                    var finger = Part(hand,_skin,f*.038f,-length*.65f,0,.031f,length,.039f);
                    finger.localRotation = Quaternion.Euler(14,0,f*6);
                    Part(hand,_black,f*.05f,-length*1.1f,-.036f,.022f,.078f,.025f);
                }
            }
            _ownsSounds = !grip;
            _scrape = grip ? grip : Sound(false);
            _shriek = grip ? null : Sound(true);
        }

        private static Material Surface(Color color, float glow, Material sketch)
        {
            if (sketch)
            {
                var ink = new Material(sketch);
                ink.SetColor("_BaseColor", color * (1 + glow));
                return ink;
            }
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", .28f);
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor", color.linear * glow);
            return mat;
        }

        private Transform Part(Transform parent, Material mat, float x,float y,float z,float w,float h,float d)
        {
            var go = new GameObject("Watcher");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(x,y,z);
            go.transform.localScale = new Vector3(w,h,d);
            go.AddComponent<MeshFilter>().sharedMesh = _sphere;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go.transform;
        }

        public bool Blocked(Vector3 eye)
        {
            Vector3 ray = eye - Face;
            int count = Physics.RaycastNonAlloc(Face, ray, _sightHits, ray.magnitude - .12f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider hit = _sightHits[i].collider;
                if (!hit.GetComponentInParent<PlayerInstance>() &&
                    !hit.GetComponentInParent<BreakableGlassController>()) return true;
            }
            return false;
        }

        public bool InSight(Camera cam)
        {
            Vector3 eye = cam.transform.position;
            Vector3 delta = Head.position - eye;
            return delta.sqrMagnitude < 12.25f && Vector3.Dot(cam.transform.forward, delta.normalized) > .975f &&
                   !Blocked(eye);
        }

        public void Pose(RoofVisit visit, float t, Vector3 eye, float reaction)
        {
            RoofStage stage = visit.Stage;
            bool crawling = stage == RoofStage.Crawl;
            bool locked = stage == RoofStage.Locked;
            bool escaping = stage == RoofStage.Flee || stage == RoofStage.Repelled;
            _root.gameObject.SetActive(!crawling || t > .75f);
            float drop = crawling ? Mathf.SmoothStep(0,1,(t-1.22f)/(RoofVisit.DropTime-1.22f)) : 1;
            float threat = locked ? Mathf.Clamp01(t/reaction) : stage == RoofStage.Leap ? 1 : 0;
            float flight = stage == RoofStage.Leap ? Mathf.Clamp01(t/RoofVisit.FlightTime) : 0;
            float escape = escaping ? Mathf.Clamp01(t/RoofVisit.EscapeTime) : 0;
            if (stage == RoofStage.Flee) threat = 1 - escape;
            // A freestanding roof has no wall behind it. Fold back under the eave.
            Vector3 hidden = _lip + (_lowEave ? new Vector3(0,.16f,-.45f) : Vector3.up*.65f);
            Vector3 head = Vector3.Lerp(hidden, Face, drop);
            head.x += .018f*Mathf.Sin(t*2)*drop + threat*.012f*Mathf.Sin(63*t);
            head.y += threat*.08f;
            head.z -= threat*.05f;
            if (flight > 0)
                head = Vector3.Lerp(head, Vector3.MoveTowards(eye, Face, .36f), flight*flight);
            if (escaping)
                head = Vector3.Lerp(visit.Impact, hidden + Vector3.right*(_side*.74f*escape), Mathf.Sqrt(escape));
            Head.gameObject.SetActive(!crawling || drop > .05f);
            Head.position = head;
            Vector3 look = eye - head;
            if (look.sqrMagnitude > .001f)
                Head.rotation = Quaternion.LookRotation(look) * Quaternion.Euler(0,0,180 + _side*(12+28*threat));
            _jaw.localPosition = new Vector3(0,-.11f-.145f*threat,.013f);
            _mouth.localPosition = new Vector3(0,-.09f-.068f*threat,.124f);
            _mouth.localScale = new Vector3(.226f,.044f+.17f*threat,.054f);
            Vector3 anchor = hidden + Vector3.right*(_side*.24f);
            _neck.position = (anchor+head)*.5f;
            _neck.up = (anchor-head).normalized;
            _neck.localScale = new Vector3(.14f,Vector3.Distance(anchor,head)+.08f,.14f);
            for (int i=0;i<2;i++)
            {
                float grip = crawling ? Mathf.SmoothStep(0,1,(t-.75f-.34f*i)*3) : 1;
                var lift = _lowEave ? new Vector3(0,.12f,-.5f) : Vector3.up*.74f;
                _hands[i].position = _lip + new Vector3((i*2-1)*.32f,-.07f*grip,.08f) + lift*(1-grip+escape);
            }
            if (escaping && t > .18f && _step < 7 && t > .18f + (_step-5)*.12f)
            {
                SFXController.Instance?.PlayAtPosition(_scrape, hidden + Vector3.right*(_side*(_step-4)), .8f, 1.45f);
                _step++;
            }
            if (crawling && _step < 5 && t > _step*.24f)
            {
                SFXController.Instance?.PlayAtPosition(_scrape, hidden + Vector3.back*(4-_step)*.52f, .58f, .78f+.14f*(_step%3));
                _step++;
            }
            if (_last != stage)
            {
                if (locked) SFXController.Instance?.PlayAtPosition(_scrape,head,.9f,.45f);
                if (stage == RoofStage.Leap) SFXController.Instance?.PlayAtPosition(_shriek,head,1,1);
                if (escaping)
                {
                    _step = 5;
                    SFXController.Instance?.PlayAtPosition(_scrape,head,.9f,1.6f);
                }
                _last = stage;
            }
        }

        // Filtered nail scrape and a falling, dissonant two-voice shriek.
        private static AudioClip Sound(bool shriek)
        {
            const int rate = 22050;
            var samples = new float[shriek ? 12500 : 4300];
            var random = new System.Random(57);
            float noise = 0, phase = 0;
            for (int i=0;i<samples.Length;i++)
            {
                float u = (float)i/samples.Length;
                noise = .72f*noise + .28f*((float)random.NextDouble()*2-1);
                phase += 2*Mathf.PI*(shriek ? 650-470*u+38*Mathf.Sin(48*u) : 160-105*u)/rate;
                float voice = shriek ? .31f*Mathf.Sin(phase)+.26f*Mathf.Sin(phase*1.057f) : .42f*Mathf.Sin(phase);
                samples[i] = Mathf.Clamp((voice+noise)*Mathf.Min(1,u*55)*(1-u),-1,1);
            }
            var clip = AudioClip.Create(shriek ? "Watcher cry" : "Roof scrape", samples.Length,1,rate,false);
            clip.SetData(samples,0);
            return clip;
        }

        public void Dispose()
        {
            Object.Destroy(_root.gameObject);
            Object.Destroy(_skin);
            Object.Destroy(_black);
            Object.Destroy(_eyes);
            Object.Destroy(_ivory);
            if (!_ownsSounds) return;
            Object.Destroy(_scrape);
            Object.Destroy(_shriek);
        }
    }
}
