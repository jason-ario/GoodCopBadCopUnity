using GoodCopBadCop.Audio;
using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    // Only transitions cross the network. A committed strike never tracks a dodging player.
    public struct TowerVisit : Unity.Netcode.INetworkSerializeByMemcpy
    {
        public double Start, Noticed;
        public Vector3 Aim;
        public ulong Target;
        public bool Active, Resolved, Caught;
        public const float ChestHeight = 1.45f;
        public const float Stare = 2.3f, Reach = .67f, Lift = 1.85f, Dive = 3.4f;
        public float SinceBite(double now) => (float)(now - Noticed) - Stare - Reach;
        public bool Finished(double now) => Noticed == 0 ? now - Start >= 30 :
            SinceBite(now) >= Lift + Dive;
        public bool InReach(Vector3 feet) => (feet + Vector3.up * ChestHeight - Aim).sqrMagnitude <= 1.15f * 1.15f;
    }

    public sealed class TreelineWatcher : MonoBehaviour
    {
        public Transform Face, Deck;
        [SerializeField] private Transform[] neckBones;
        [SerializeField] private Transform jaw;
        public AudioSource Rustle;
        [SerializeField] private ParticleSystem bloodTrail;
        [SerializeField] private Material unlitBlood;
        [SerializeField] private AudioClip victimCry, biteCrunch;
        private ParticleSystem _blood;
        private Rigidbody _grip;
        private Quaternion _gripRest;
        private Vector3[] _links;
        private Quaternion _jawRest;
        private Vector3 _jawAnchor;
        private SkinnedMeshRenderer _skin;
        private Mesh _expressionMesh;
        private int _socketShape, _grinShape;
        private Quaternion[] _rest;
        private Vector3 _perch;
        private float _gaze;
        private double _start;
        private bool _reported;

        [SerializeField] private GameObject grovePrefab;
        private Transform _grove;
        private Transform[] _trees;
        private Quaternion[] _treeRest;
        private ParticleSystem _leaves, _soil;
        private PlayerCameraController _rumbling;
        private AudioSource _cry;
        private float _lastAge, _lastBite;

        // The watcher sleeps between visits. Its cover must remain in the world.
        public void PlantGrove()
        {
            if (!grovePrefab || _grove) return;
            var towardDeck = Vector3.ProjectOnPlane(Deck.position - transform.position, Vector3.up);
            _grove = Instantiate(grovePrefab, transform.position, Quaternion.LookRotation(towardDeck), transform.parent).transform;
            var row = _grove.Find("Trees");
            _trees = new Transform[row.childCount];
            _treeRest = new Quaternion[row.childCount];
            foreach (var terrain in Terrain.activeTerrains)
            {
                var pos = terrain.transform.position;
                var size = terrain.terrainData.size;
                var offset = _grove.position - pos;
                if (offset.x < 0 || offset.z < 0 || offset.x >= size.x || offset.z >= size.z) continue;
                float y = pos.y + terrain.SampleHeight(_grove.position);
                if (Mathf.Abs(y - transform.position.y) > 12) continue;
                _grove.position = new Vector3(_grove.position.x, y, _grove.position.z);
                foreach (Transform tree in row)
                {
                    var point = tree.position;
                    point.y = pos.y + terrain.SampleHeight(point) - .12f;
                    tree.position = point;
                }
                break;
            }
            for (int i = 0; i < row.childCount; i++)
            {
                _trees[i] = row.GetChild(i);
                _treeRest[i] = _trees[i].localRotation;
            }
            _leaves = _grove.Find("Leaves").GetComponent<ParticleSystem>();
            _soil = _grove.Find("Soil").GetComponent<ParticleSystem>();
        }

        private void Scatter(bool leaves)
        {
            var system = leaves ? _leaves : _soil;
            var rng = new System.Random(leaves ? 71 : 53);
            float Sample() => (float)rng.NextDouble();
            for (int i = 0; i < (leaves ? 130 : 70); i++)
            {
                var radial = Quaternion.Euler(0, 360 * Sample(), 0) * Vector3.forward;
                var origin = _grove.position + radial * (1 + 3 * Sample());
                origin.y += leaves ? 14 + 6 * Sample() : 1;
                system.Emit(new ParticleSystem.EmitParams
                {
                    position = origin,
                    velocity = radial * (2 + 6 * Sample()) + Vector3.up * ((leaves ? 4 : 17) + 10 * Sample()),
                    startSize = (leaves ? 1.1f : .09f) * (.7f + 1.6f * Sample()),
                    rotation3D = new Vector3(360 * Sample(), 360 * Sample(), 360 * Sample())
                }, 1);
            }
        }

        private static float Sway(float t)
        {
            if (t <= 0 || t > 1.55f) return 0;
            if (t < .32f) return Ease(t / .32f);
            float release = t - .32f;
            return Mathf.Cos(release * 9) * Mathf.Exp(-3 * release) * (1 - Ease(release / 1.23f));
        }

        private void DisturbGrove(float age, float bite)
        {
            if (!_grove) return;
            if (_lastAge < .48f && age >= .48f && age < .85f) Scatter(false);
            if (_lastAge < 1.07f && age >= 1.07f && age < 1.45f) Scatter(true);
            if (_lastBite < 3.49f && bite >= 3.49f && bite < 3.86f) Scatter(true);
            _lastAge = age;
            _lastBite = bite;
            for (int i = 0; i < _trees.Length; i++)
            {
                var offset = _trees[i].localPosition;
                offset.y = 0;
                float distance = offset.magnitude;
                float delay = distance * .042f;
                float push = Sway(age - .84f - delay) + .8f * Sway(bite - 3.23f - delay);
                var axis = Vector3.Cross(Vector3.up, offset);
                _trees[i].localRotation = Quaternion.AngleAxis(push * Mathf.Max(0, 21 - distance * 2), axis) * _treeRest[i];
            }

            bool quake = (age > .46f && age < 1.85f) || (bite >= 0 && bite < .25f) ||
                         (bite > 3.48f && bite < 4.92f);
            var player = PlayerInstance.Instance;
            var camera = quake && player && (player.transform.position - Deck.position).sqrMagnitude < 100
                ? player.GetComponent<PlayerCameraController>() : null;
            if (camera && !camera.CameraShakeEnabled) camera = null;
            if (_rumbling == camera) return;
            if (_rumbling) _rumbling.TurnOffRumble();
            _rumbling = camera;
            if (_rumbling) _rumbling.TurnOnRumble();
        }

        private void Arm(double start)
        {
            if (_rest == null)
            {
                _perch = Face.localPosition;
                _jawRest = jaw.localRotation;
                _jawAnchor = jaw.localPosition;
                BindExpressions();
                _rest = new Quaternion[neckBones.Length];
                _links = new Vector3[neckBones.Length];
                for (int i = 0; i < neckBones.Length; i++)
                {
                    _rest[i] = neckBones[i].localRotation;
                    _links[i] = neckBones[i].localPosition;
                }
                GameAudioMixer.Route(Rustle);
            }
            _start = start;
            _lastAge = 0;
            _lastBite = -10;
            _gaze = 0;
            _reported = false;
            gameObject.SetActive(true);
            Face.gameObject.SetActive(true);
            Rustle.Play();
        }

        private void BindExpressions()
        {
            GoodCopBadCop.Effects.ActorRimRenderer.Register(this);
            _skin = Face.GetComponentInChildren<SkinnedMeshRenderer>(true);
            // Build once per watcher. Keep the imported mesh shared by other instances untouched.
            _expressionMesh = Instantiate(_skin.sharedMesh);
            _socketShape = _expressionMesh.blendShapeCount;
            // Face Monster mesh space, scaled by 100 for the FBX import. Z is up and -Y is forward.
            var vertices = _expressionMesh.vertices;
            var delta = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                var point = vertices[i] * 100f;
                if (point.y > -12f) continue; // Exclude the back of the skull and neck.
                var center = point.x < .01f ? new Vector2(-.56f, 4.14f) : new Vector2(.59f, 4.08f);
                var offset = new Vector2(point.x, point.z) - center;
                float radius = new Vector2(offset.x, offset.y * .86f).magnitude;
                float weight = Mathf.SmoothStep(1, 0, Mathf.InverseLerp(.20f, .62f, radius));
                delta[i] = new Vector3(offset.x * .14f, 0, offset.y * .29f) * (weight * .01f);
            }
            _expressionMesh.AddBlendShapeFrame("Widen sockets", 100f, delta, null, null);
            // Curl the lip corners and adjacent cheek together, leaving the central bite clear.
            // Both sides of the jaw seam use the same falloff before skinning.
            _grinShape = _expressionMesh.blendShapeCount;
            var grin = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                var point = vertices[i] * 100f;
                float width = Mathf.Abs(point.x);
                float cheek = Ease((width - .13f) / .72f);
                float depth = Ease((-point.y - 11.1f) / .98f);
                float lip = 1 - Ease(Mathf.Abs(point.z - 2.44f) / 1.22f);
                float curl = cheek * depth * lip;
                float side = Mathf.Sign(point.x);
                grin[i] = new Vector3(.17f * side, .065f, .44f + .055f * side) * (.01f * curl);
            }
            _expressionMesh.AddBlendShapeFrame("Crooked grin", 100f, grin, null, null);
            _skin.sharedMesh = _expressionMesh;
        }

        private void OnDestroy()
        {
            if (_expressionMesh) Destroy(_expressionMesh);
        }

        public bool OnDeck(PlayerInstance player)
        {
            if (!player || !player.IsSpawned || !player.PlayerHealth || player.PlayerHealth.IsDead ||
                player.IsProtectedFromHarm || player.PlayerHealth.IsInvincible) return false;
            var offset = Deck.position - player.transform.position;
            return offset.sqrMagnitude < 25 && Mathf.Abs(offset.y - 1.9f) < 1.1f &&
                   !player.GetComponent<PlayerMovementController>().IsClimbing;
        }

        public void ResetEncounter()
        {
            ResetGrip();
            if (_rumbling) _rumbling.TurnOffRumble();
            _rumbling = null;
            if (_grove)
                for (int i = 0; i < _trees.Length; i++)
                    _trees[i].localRotation = _treeRest[i];
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        private void ResetGrip()
        {
            if (_cry) _cry.Stop();
            if (_blood)
            {
                _blood.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                Destroy(_blood.gameObject, 3);
                _blood = null;
            }
            if (_grip && _grip.GetComponentInParent<RagdollController>() is { IsRagdollActive: true } ragdoll)
                ragdoll.FreezeRagdoll();
            _grip = null;
        }

        // A single local sighting alerts the server. Cameras never drive the shared pose.
        public bool Present(TowerVisit visit, double now, PlayerInstance victim)
        {
            if (!gameObject.activeSelf || visit.Start != _start) Arm(visit.Start);
            float age = Mathf.Max(0, (float)(now - visit.Start));
            float stare = visit.Noticed > 0 ? (float)(now - visit.Noticed) : 0;
            float bite = stare - TowerVisit.Stare - TowerVisit.Reach;
            Pose(visit, age, stare, bite);
            DisturbGrove(age, bite);
            if (visit.Caught && victim && victim.PlayerHealth.IsDead) Carry(victim, bite);

            if (_blood && (!victim || !victim.PlayerHealth.IsDead)) ResetGrip();

            var player = PlayerInstance.Instance;
            if (_reported || visit.Noticed > 0 || age < 1.2f || !OnDeck(player) ||
                DiegeticViewController.IsAnyViewActive) return false;
            var cam = player.PlayerInteractionController.cam;
            if (!cam) return false;
            var eye = cam.transform.position;
            bool seen = Vector3.Dot(cam.transform.forward, (Face.position - eye).normalized) > .942f &&
                !Physics.Linecast(eye, Face.position, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            _gaze = Mathf.MoveTowards(_gaze, seen ? 1 : 0, Time.deltaTime);
            _reported = _gaze >= .34f;
            return _reported;
        }

        private static float Ease(float t) => Mathf.SmoothStep(0, 1, t);

        private void Pose(TowerVisit visit, float age, float stare, float bite)
        {
            float rise = Ease(age / 2.3f);
            float strike = Ease((stare - TowerVisit.Stare) / TowerVisit.Reach);
            float lift = Ease(bite / TowerVisit.Lift);
            float dive = Ease((bite - TowerVisit.Lift) / TowerVisit.Dive);
            float phase = (age - Mathf.Max(0, bite)) * .84f;
            Vector3 Center(float t)
            {
                float curve = t * 11 + phase - 3;
                return new Vector3(_perch.x + t * Mathf.Sin(curve) * 2.5f,
                    Mathf.Lerp(-9, _perch.y, t), _perch.z + t * Mathf.Cos(curve * .68f) * 1.4f);
            }

            var perch = transform.TransformPoint(Center(1));
            var forward = Vector3.ProjectOnPlane(Deck.position - perch, Vector3.up).normalized;
            var aim = visit.Noticed > 0 ? visit.Aim : Deck.position;
            var rest = perch + Vector3.up * ((_perch.y + 7) * (rise - 1));
            var look = Quaternion.LookRotation(aim - rest) * Quaternion.Euler(4, 0,
                -11 + (stare > 0 ? 29 * Ease(stare * 1.4f) : 4 * Mathf.Sin(phase)));

            // Approach above the railing, close on the marked point, then lift clear of the mast.
            var heading = Quaternion.LookRotation(forward);
            var attack = heading * Quaternion.Euler(24, 0, -9);
            var contact = aim - attack * Mouth;
            var peak = Vector3.Lerp(contact, perch, .49f) + Vector3.up * (visit.Caught ? 10 : 3);
            var below = transform.TransformPoint(_perch) - Vector3.up * (_perch.y + 10);
            var position = Vector3.Lerp(rest, contact, strike) + Vector3.up * (24 * strike * (1 - strike));
            position = Vector3.Lerp(position, peak, lift) + Vector3.up * (12 * lift * (1 - lift));
            position = Vector3.Lerp(position, below, dive) - forward * (15 * dive * (1 - dive));
            var rotation = Quaternion.Slerp(look, attack, strike);
            rotation = Quaternion.Slerp(rotation, heading * Quaternion.Euler(-12, 0, 17), lift);
            rotation = Quaternion.Slerp(rotation, heading * Quaternion.Euler(-76, 8, 0), Ease(dive * 2.6f));
            // Keep stretching through the shudder. Settle before the committed bite.
            float flare = Ease(stare / (TowerVisit.Stare - .38f));
            float tension = Ease((flare - .9f) * 10) * (1 - Ease(strike * 2));
            float stretch = Ease((stare - 1.55f) / (TowerVisit.Stare + TowerVisit.Reach * .5f - 1.55f));
            float opening = 43 * flare + 27 * stretch;
            rotation *= Quaternion.Euler(2.4f * tension * Mathf.Sin(stare * 39),
                3.1f * tension * Mathf.Sin(stare * 48), 2 * tension * Mathf.Sin(stare * 32));
            Face.SetPositionAndRotation(position, rotation);

            jaw.localRotation = _jawRest;
            float close = Ease(bite / .16f);
            // Drop the hinge as the teeth rotate back so the gap keeps growing head-on.
            jaw.localPosition = _jawAnchor;
            jaw.position -= Face.up * (1.42f * stretch * (1 - close));
            jaw.Rotate(Face.right, Mathf.Lerp(-22 + opening, -21, close), Space.World);
            _skin.SetBlendShapeWeight(_socketShape, 100 * flare * (1 - dive));
            _skin.SetBlendShapeWeight(_grinShape, 76 + 24 * Ease(stare / .85f) + 18 * stretch * (1 - close));

            // Extend along an arc from the treeline. Leave the skull joint rigid to clear the chin.
            var top = transform.InverseTransformPoint(neckBones[0].position);
            var basePoint = Center(0);
            basePoint.y = Mathf.Min(basePoint.y, top.y - 32);
            var offset = top - Center(1);
            for (int i = 0; i < neckBones.Length - 1; i++)
            {
                var bone = neckBones[i];
                bone.localRotation = _rest[i];
                var next = neckBones[i + 1];
                float t = 1f - (i + 1f) / (neckBones.Length - 1);
                var target = Center(t) + offset * t;
                target.y = Mathf.Lerp(basePoint.y, top.y, t) + 6 * strike * (1 - dive) * Mathf.Sin(t * Mathf.PI);
                var aimLink = transform.TransformPoint(target) - bone.position;
                next.localPosition = _links[i + 1];
                var link = next.position - bone.position;
                bone.rotation = Quaternion.FromToRotation(link, aimLink) * bone.rotation;
                next.localPosition *= aimLink.magnitude / link.magnitude;
            }
        }

        private static readonly Vector3 Mouth = new(.1f, -2.3f, 1.7f);

        private void Carry(PlayerInstance player, float elapsed)
        {
            if (!_grip)
            {
                if (elapsed < .4f && SFXController.Instance)
                {
                    var point = Face.TransformPoint(Mouth);
                    if (victimCry)
                    {
                        if (!_cry)
                        {
                            _cry = new GameObject("Watcher victim").AddComponent<AudioSource>();
                            _cry.transform.SetParent(Face, false);
                            _cry.transform.localPosition = Mouth;
                            _cry.spatialBlend = 1;
                            _cry.minDistance = 6;
                            _cry.maxDistance = 40;
                            _cry.rolloffMode = AudioRolloffMode.Linear;
                            GameAudioMixer.Route(_cry);
                        }
                        _cry.clip = victimCry;
                        _cry.time = .72f;
                        _cry.pitch = .88f;
                        _cry.Play();
                    }
                    SFXController.Instance.PlayAtPosition(biteCrunch, point, .7f, .72f, 36f, 6f);
                }
                var ragdoll = player.GetComponent<RagdollController>();
                if (!ragdoll.IsRagdollActive) ragdoll.ActivateRagdoll();
                _grip = player.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Spine).GetComponent<Rigidbody>();
                _gripRest = _grip.rotation;
                _grip.collisionDetectionMode = CollisionDetectionMode.Discrete;
                _grip.isKinematic = true;
                foreach (var c in ragdoll.RagdollColliders)
                    if (c) c.excludeLayers = ~0;
                _blood = Instantiate(bloodTrail, Face.TransformPoint(Mouth), Quaternion.Euler(90, 0, 0));
                _blood.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                foreach (var system in _blood.GetComponentsInChildren<ParticleSystem>())
                {
                    var renderer = system.GetComponent<ParticleSystemRenderer>();
                    if (renderer.renderMode == ParticleSystemRenderMode.Stretch)
                    {
                        renderer.renderMode = ParticleSystemRenderMode.Billboard;
                        renderer.alignment = ParticleSystemRenderSpace.View;
                    }
                    var main = system.main;
                    main.simulationSpace = ParticleSystemSimulationSpace.World;
                    main.gravityModifier = 1.4f;
                    main.scalingMode = ParticleSystemScalingMode.Shape;
                    var emission = system.emission;
                    emission.rateOverDistance = 0;
                    bool drops = system.name == "Drops";
                    emission.rateOverTime = drops ? 88 : 5;
                    if (system.name == "Cloud")
                    {
                        // Leave a hanging mist along the flight path, clear of the initial bite.
                        main.startDelay = .16f;
                        main.loop = false;
                        main.duration = TowerVisit.Lift - .6f;
                        main.gravityModifier = .42f;
                        main.startSpeed = new ParticleSystem.MinMaxCurve(.6f, 2.6f);
                        main.startLifetime = new ParticleSystem.MinMaxCurve(.48f, .94f);
                        main.startSize3D = false;
                        main.startSize = new ParticleSystem.MinMaxCurve(1.1f, 2.6f);
                        main.startColor = new Color(.62f, 1, 1, .32f);
                        emission.rateOverTime = 6;
                        emission.rateOverDistance = 7;
                        var size = system.sizeOverLifetime;
                        size.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.EaseInOut(0, .35f, 1, 1));
                        var fade = new Gradient();
                        fade.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                            new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, .12f), new GradientAlphaKey(0, 1) });
                        var color = system.colorOverLifetime;
                        color.color = fade;
                    }
                    if (drops)
                    {
                        emission.rateOverDistance = 14;
                        // The trail prefab scales the two axes independently as drops accelerate.
                        var speedSize = system.sizeBySpeed;
                        speedSize.enabled = false;
                        var lifeSize = system.sizeOverLifetime;
                        lifeSize.enabled = false;
                        main.startSize3D = false;
                        main.startSize = new ParticleSystem.MinMaxCurve(.025f, .073f);
                        main.startLifetime = 1.65f;
                        main.startSpeed = new ParticleSystem.MinMaxCurve(1, 4);
                        // Keep the existing drop silhouette readable against the night fog.
                        var properties = new MaterialPropertyBlock();
                        properties.SetTexture("_BaseMap", renderer.sharedMaterial.mainTexture);
                        properties.SetColor("_BaseColor", new Color(.19f, .002f, .004f, 1));
                        renderer.sharedMaterial = unlitBlood;
                        renderer.SetPropertyBlock(properties);
                        main.startColor = Color.white;
                    }
                }
                _blood.Play(true);
            }
            if (_cry) _cry.volume = 1 - Ease((elapsed - .32f) / 1.12f);
            var hold = Face.TransformPoint(Mouth - Vector3.forward * (.5f * Ease(elapsed / .25f)));
            _grip.position = hold;
            // Tuck the upper body behind the teeth while the legs hang free.
            float tuck = Ease(elapsed / .38f);
            _grip.rotation = Quaternion.AngleAxis(-50 * tuck, Face.right) *
                             Quaternion.AngleAxis(30 * tuck, Face.forward) * _gripRest;
            _blood.transform.position = Face.TransformPoint(new Vector3(.06f, -2.75f, 1.95f));
        }
    }
}
