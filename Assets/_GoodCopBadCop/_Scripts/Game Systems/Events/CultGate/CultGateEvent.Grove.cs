using System;
using System.Collections.Generic;
using GoodCopBadCop.Effects;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

public partial class CultGateEvent
{
    // The gate crowd and the permanent grove watch use the same registered NPCs,
    // but resetting a day's gate event must never reset the watch.
    internal int Standing { get; private set; }
    internal int Fallen { get; private set; }
    private int _watchDay;
    private FirstRootInteractable _root;
    private float _nextScan;
    private readonly RaycastHit[] _sightHits = new RaycastHit[32];
    private readonly Dictionary<ulong, float> _warnings = new();
    private const float Notice = 26f, Boundary = 13f, Retreat = 34f;
    private enum Pose : byte { Idle, Walk, Aim, Fire, Dead, Seated, Rest, Stroll }
    private struct SentryState : INetworkSerializeByMemcpy, IEquatable<SentryState>
    {
        public ulong Id;
        public Pose Action;
        public bool Equals(SentryState other) => other.Id == Id && other.Action == Action;
    }
    private NetworkList<SentryState> _sentries;

    private sealed class Post
    {
        public SuspectCharacter Actor;
        public Vector3 Home;
        public Quaternion Facing;
        public PlayerInstance Target;
        public float Health = 60f, FireAt;
        public int Index;
    }
    private readonly Post[] _posts = { new(), new(), new() };

    internal void RecordTrial(LampDayEvent.Verdict verdict)
    {
        if (!IsServer) return;
        Standing = verdict == LampDayEvent.Verdict.Mercy ? 1 : verdict == LampDayEvent.Verdict.Death ? -1 : 0;
        _warnings.Clear();
    }

    internal void RestoreGrove(int standing, int fallen, int day)
    {
        if (!IsServer) return;
        StandDown();
        Standing = Math.Sign(standing);
        Fallen = fallen;
        _watchDay = day;
    }

    private void ClearGrove()
    {
        _views.Clear();
        StopRounds();
        _residents.Clear();
        _warnings.Clear();
        foreach (var post in _posts) post.Actor = null;
        Standing = Fallen = _watchDay = 0;
    }

    private void StandDown()
    {
        foreach (var post in _posts)
        {
            if (post.Actor && post.Actor.IsSpawned) post.Actor.NetworkObject.Despawn(true);
            post.Actor = null;
            post.Target = null;
        }
        StopRounds();
        foreach (var resident in _residents)
            if (resident && resident.IsSpawned) resident.NetworkObject.Despawn(true);
        _residents.Clear();
        _sentries.Clear();
        _warnings.Clear();
    }

    private void UpdateGrove()
    {
        if (Time.time < _nextScan) return;
        _nextScan = Time.time + .12f;
        if (IsServer) TickWatch();
        if (IsClient) PresentWatch();
    }

    private void TickWatch()
    {
        if (!_root) _root = FindAnyObjectByType<FirstRootInteractable>();
        if (!_root || !ShiftManager.Instance) { _nextScan += 1f; return; }
        if (!_camp) _camp = GameObject.Find("Pilgrim camp")?.transform;
        var center = _root.transform.position;
        int day = ShiftManager.Instance.CurrentDay;
        if (day != _watchDay)
        {
            StandDown();
            _watchDay = day;
            Fallen = 0;
        }

        float nearest = float.PositiveInfinity;
        foreach (var client in NetworkManager.ConnectedClientsList)
            if (client.PlayerObject)
            {
                var pos = client.PlayerObject.transform.position;
                nearest = Mathf.Min(nearest, Vector3.Distance(pos, center));
                if (_camp) nearest = Mathf.Min(nearest, Vector3.Distance(pos, _camp.position));
            }
        if (nearest > 100f)
        {
            if (_sentries.Count > 0) StandDown();
            _nextScan += .65f;
            return;
        }
        if (_sentries.Count == 0 && nearest < 85f)
        {
            for (int i = 0; i < _posts.Length; ++i)
            {
                if ((Fallen & (1 << i)) != 0) continue;
                var post = _posts[i];
                post.Facing = Quaternion.Euler(0, 120f * i, 0);
                var spot = center + post.Facing * Vector3.forward * 9f;
                post.Home = NavMesh.SamplePosition(spot, out var hit, 4f, NavMesh.AllAreas)
                    ? hit.position : SnapToGround(spot);
                var prefab = _cultistPrefabVariants is { Length: > 0 }
                    ? _cultistPrefabVariants[i % _cultistPrefabVariants.Length] : _cultistPrefab;
                if (!prefab) continue;
                post.Actor = SpawnMemberServer(prefab, post.Home, post.Facing, "First Root guard");
                if (!post.Actor) continue;
                post.Actor.SetCanInteract(false);
                post.Actor.InitNavigation();
                post.Health = 60;
                post.Index = _sentries.Count;
                _sentries.Add(new SentryState { Id = post.Actor.NetworkObjectId });
            }
            PopulateCamp();
        }
        foreach (var post in _posts)
            if (post.Actor && !post.Actor.IsDead && post.Actor.IsSpawned)
                Patrol(post, center);
    }

    // Residents share the watch's distance and replication lifecycle, but never its weapons or targeting.
    private Transform _camp;
    private readonly List<SuspectCharacter> _residents = new();
    // One visitor at a time. After crossing to the other cabin, they trade
    // places with the person nearest that door, alternating the two seats.
    private Coroutine _rounds;
    private int _firstResident;

    private void StopRounds()
    {
        if (_rounds != null) StopCoroutine(_rounds);
        _rounds = null;
        foreach (var resident in _residents)
            if (resident && resident.IsSpawned) resident.StopNavigation();
    }

    private void PopulateCamp()
    {
        if (!_camp) return;
        var seats = new[] { _camp.Find("East sitter"), _camp.Find("South sitter") };
        var doors = new[] { _camp.Find("Log cabin stop"), _camp.Find("Quarters stop") };
        if (!seats[0] || !seats[1] || !doors[0] || !doors[1]) return;
        _firstResident = _sentries.Count;
        SpawnResident(seats[0], 0, Pose.Seated);
        SpawnResident(seats[1], 1, Pose.Seated);
        SpawnResident(doors[0], 0, Pose.Rest);
        if (_residents.Count == 3) _rounds = StartCoroutine(CampRounds(seats, doors));
    }

    private SuspectCharacter SpawnResident(Transform marker, int variant, Pose action)
    {
        if (!marker) return null;
        var prefab = _cultistPrefabVariants is { Length: > 0 }
            ? _cultistPrefabVariants[variant % _cultistPrefabVariants.Length] : _cultistPrefab;
        if (!prefab) return null;
        Vector3 position = marker.position;
        var actor = SpawnMemberServer(prefab, position, marker.rotation, "Camp " + marker.name);
        if (!actor) return null;
        actor.SetCanInteract(false);
        actor.InitNavigation();
        _residents.Add(actor);
        _sentries.Add(new SentryState { Id = actor.NetworkObjectId, Action = action });
        return actor;
    }

    private void CampPose(int index, Pose pose)
    {
        var state = _sentries[_firstResident + index];
        state.Action = pose;
        _sentries[_firstResident + index] = state;
    }

    private System.Collections.IEnumerator CampRounds(Transform[] seats, Transform[] doors)
    {
        int[] occupants = { 0, 1 };
        int visitor = 2;
        yield return new WaitForSeconds(2f);
        yield return CampWalk(visitor, doors[1].position, doors[1].rotation);
        for (int side = 1; ; side = 1 - side)
        {
            yield return new WaitForSeconds(UnityEngine.Random.Range(3f, 5f));

            int leaving = occupants[side];
            Transform seat = seats[side];
            Vector3 feet = seat.position + seat.forward * .94f;
            yield return ChangeSeat(leaving, seat, feet, false);

            // Walk out on the inside of the bend. The replacement waits at
            // the door until the previous occupant is clear of the fire.
            var aisle = _camp.TransformPoint(new Vector3(1.9f, 0, -1.42f));
            var porch = _camp.TransformPoint(side == 0 ? new Vector3(1.75f, 0, -3.8f) : new Vector3(3.6f, 0, -1.6f));
            var entry = _camp.TransformPoint(side == 0 ? new Vector3(1.55f, 0, 1.94f) : new Vector3(-.98f, 0, -1.9f));
            yield return CampWalk(leaving, doors[1 - side].position, doors[1 - side].rotation, aisle, porch);
            yield return CampWalk(visitor, feet, seat.rotation, entry);
            yield return ChangeSeat(visitor, seat, feet, true);
            occupants[side] = visitor;
            visitor = leaving;
            yield return new WaitForSeconds(UnityEngine.Random.Range(7f, 12f));
        }
    }

    private System.Collections.IEnumerator CampWalk(int index, Vector3 goal, Quaternion facing, params Vector3[] bends)
    {
        var actor = _residents[index];
        CampPose(index, Pose.Stroll);
        foreach (var bend in bends)
            yield return WalkLeg(actor, bend);
        yield return WalkLeg(actor, goal);
        CampPose(index, Pose.Rest);
        var tr = actor.transform;
        var start = tr.rotation;
        for (float t = 0; t < 1; t += Time.deltaTime / .65f)
        {
            tr.rotation = Quaternion.Slerp(start, facing, Mathf.SmoothStep(0, 1, t));
            yield return null;
        }
        tr.rotation = facing;
    }

    private System.Collections.IEnumerator WalkLeg(SuspectCharacter actor, Vector3 goal)
    {
        // The cabin pad is level, but the baked mesh climbs half a metre
        // over the stump rims. Follow the clear aisle using resident walk tweens.
        var tr = actor.transform;
        var facing = Quaternion.LookRotation(goal - tr.position);
        while (Quaternion.Angle(tr.rotation, facing) > 3f)
        {
            tr.rotation = Quaternion.RotateTowards(tr.rotation, facing, 235f * Time.deltaTime);
            yield return null;
        }
        bool arrived = false;
        actor.WalkTo(goal, () => arrived = true);
        while (!arrived && actor && actor.IsSpawned) yield return null;
    }

    private System.Collections.IEnumerator ChangeSeat(int index, Transform seat, Vector3 feet, bool sit)
    {
        var tr = _residents[index].transform;
        Vector3 from = tr.position;
        Vector3 to = sit ? seat.position : feet;
        CampPose(index, sit ? Pose.Seated : Pose.Rest);
        // The seated clip puts the ankles forward of the root. Counter that
        // motion during the crossfade to keep the feet by the fire.
        for (float t = 0; t < 1; t += Time.deltaTime / .84f)
        {
            tr.position = Vector3.Lerp(from, to, Mathf.SmoothStep(0, 1, t));
            yield return null;
        }
        tr.position = to;
    }

    private void SetPose(Post post, Pose pose)
    {
        var state = _sentries[post.Index];
        if (state.Action == pose) return;
        state.Action = pose;
        _sentries[post.Index] = state;
    }

    private bool Visible(Post post, PlayerInstance player)
    {
        Vector3 eye = post.Actor.transform.position + Vector3.up * 1.5f;
        Vector3 ray = player.transform.position + Vector3.up * 1.15f - eye;
        if (ray.sqrMagnitude > 30f * 30f) return false;
        int count = Physics.RaycastNonAlloc(eye, ray.normalized, _sightHits, ray.magnitude,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; ++i)
        {
            var t = _sightHits[i].transform;
            if (!t.IsChildOf(post.Actor.transform) && !t.IsChildOf(player.transform)) return false;
        }
        return count < _sightHits.Length;
    }

    private PlayerInstance Acquire(Post post, Vector3 center)
    {
        if (Standing > 0) return null;
        PlayerInstance closest = null;
        float best = float.PositiveInfinity;
        foreach (var client in NetworkManager.ConnectedClientsList)
        {
            if (!client.PlayerObject || !client.PlayerObject.TryGetComponent<PlayerInstance>(out var player) ||
                !player.PlayerHealth || player.PlayerHealth.IsDead || player.PlayerHealth.IsInvincible ||
                player.IsProtectedFromHarm) continue;
            float radius = Vector3.Distance(center, player.transform.position);
            bool tracking = player == post.Target;
            if (radius > (tracking ? Retreat : Notice) || !Visible(post, player)) continue;
            if (!tracking && radius > 11f && Vector3.Dot(post.Actor.transform.forward,
                    (player.transform.position - post.Actor.transform.position).normalized) < .15f) continue;
            if (Standing == 0 && !tracking)
            {
                if (!_warnings.TryGetValue(client.ClientId, out float warned) || Time.time - warned > 16f)
                {
                    warned = _warnings[client.ClientId] = Time.time;
                    WarnOutsiderClientRpc(client.ClientId);
                }
                if (radius > Boundary || Time.time - warned < 2.5f) continue;
            }
            float distance = (player.transform.position - post.Actor.transform.position).sqrMagnitude;
            if (distance >= best) continue;
            closest = player;
            best = distance;
        }
        return closest;
    }

    [ClientRpc]
    private void WarnOutsiderClientRpc(ulong clientId)
    {
        if (NetworkManager.LocalClientId != clientId || !DialogueManager.Instance ||
            ScriptedDialogueRunner.IsScriptedModeActive || SuspectWorldDialogue.IsLocalPlayerInConversation ||
            DialogueManager.Instance.IsSpeaking) return;
        DialogueManager.Instance.SpawnSubtitles(Loc.T("Stay back. Come any closer to the First Root and we shoot."),
            Loc.T("Cultist"), Color.white);
    }

    private void Patrol(Post post, Vector3 center)
    {
        var actor = post.Actor;
        var t = actor.transform;
        var target = Acquire(post, center);
        if (post.Target != target)
        {
            post.Target = target;
            post.FireAt = Time.time + 1.1f + .16f * post.Index;
        }

        Vector3 destination = post.Home;
        if (target)
        {
            var offset = Vector3.ClampMagnitude(target.transform.position - center, 15f);
            Vector3 advance = center + offset - post.Home;
            advance.y = 0f;
            destination += Vector3.ClampMagnitude(advance, 5f);
        }
        var agent = actor.NavAgent;
        Vector3 gap = destination - t.position;
        gap.y = 0f;
        bool move = gap.magnitude > (target ? 1f : .45f) &&
                    (!target || Vector3.Distance(t.position, target.transform.position) > 14f);
        if (agent && move && NavMesh.SamplePosition(destination, out var hit, 2f, NavMesh.AllAreas))
        {
            if (!agent.enabled) agent.enabled = true;
            if (agent.isOnNavMesh && (hit.position - t.position).sqrMagnitude > .25f &&
                (agent.pathPending || agent.SetDestination(hit.position)))
            {
                agent.speed = 2.3f;
                agent.stoppingDistance = .25f;
                agent.isStopped = false;
                SetPose(post, Pose.Walk);
                return;
            }
        }
        if (agent && agent.enabled && agent.isOnNavMesh) { agent.ResetPath(); agent.isStopped = true; }
        Vector3 to = target ? target.transform.position - t.position : post.Facing * Vector3.forward;
        to.y = 0;
        if (to.sqrMagnitude > .001f)
            t.rotation = Quaternion.RotateTowards(t.rotation, Quaternion.LookRotation(to), 26f);
        if (!target) { SetPose(post, Pose.Idle); return; }

        if (Time.time >= post.FireAt && Vector3.Dot(t.forward, to.normalized) > .975f)
        {
            post.FireAt = Time.time + 1.8f;
            SetPose(post, Pose.Fire);
            target.PlayerHealth.TakeDamage(9f, EffectKeys.DefaultPlayerDamage, target.transform.position + Vector3.up);
        }
        else if (_sentries[post.Index].Action != Pose.Fire || post.FireAt - Time.time < 1.55f)
            SetPose(post, Pose.Aim);
    }

    internal bool HitSentry(SuspectCharacter actor, float damage, Vector3 point)
    {
        if (!IsServer || !actor || actor.IsDead || damage <= 0) return false;
        for (int i = 0; i < _posts.Length; ++i)
        {
            var post = _posts[i];
            if (actor != post.Actor) continue;
            Standing = -1;
            post.Health -= damage;
            if (post.Health > 0) actor.PlayHarmlessHitReaction(point);
            else
            {
                Fallen |= 1 << i;
                actor.StopNavigation();
                if (actor.NavAgent) actor.NavAgent.enabled = false;
                actor.KillAsGuard();
                SetPose(post, Pose.Dead);
            }
            return true;
        }
        return false;
    }

    private sealed class View
    {
        public SuspectCharacter Actor;
        public ParticleSystem Flash;
        public AudioClip Shot;
        public AudioSource Source;
        public Renderer[] Parts;
        public Pose? Last;
        public bool Hidden;
    }
    private readonly Dictionary<ulong, View> _views = new();
    private SoldierMutantResponder _armory;

    private void PresentWatch()
    {
        if (_sentries.Count == 0) { _views.Clear(); return; }
        if (!_armory)
        {
            var point = FindAnyObjectByType<GuardPurchasePoint>(FindObjectsInactive.Include);
            if (point && point.GuardPrefab) _armory = point.GuardPrefab.GetComponent<SoldierMutantResponder>();
        }
        var player = PlayerInstance.Instance;
        foreach (var state in _sentries)
        {
            if (!_views.TryGetValue(state.Id, out var view) || !view.Actor)
            {
                if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(state.Id, out var obj) ||
                    !obj.TryGetComponent<SuspectCharacter>(out var actor) || !actor.animator) continue;
                actor.SetCanInteract(false);
                if (actor.lookAnimator) actor.lookAnimator.enabled = false;
                view = _views[state.Id] = new View { Actor = actor };
                if (state.Action is not (Pose.Seated or Pose.Rest or Pose.Stroll))
                {
                    if (_armory) _armory.FitSentryRifle(actor.animator, out view.Flash, out view.Shot);
                    view.Source = obj.gameObject.AddComponent<AudioSource>();
                    view.Source.spatialBlend = 1f;
                    view.Source.minDistance = 5f;
                    view.Source.maxDistance = 55f;
                }
                view.Parts = obj.GetComponentsInChildren<Renderer>(true);
            }
            bool hidden = player && Vector3.Distance(player.transform.position, view.Actor.transform.position) > 70f;
            if (hidden != view.Hidden)
            {
                foreach (var part in view.Parts) if (part) part.forceRenderingOff = hidden;
                view.Hidden = hidden;
            }
            if (state.Action == view.Last) continue;
            var previous = view.Last;
            view.Last = state.Action;
            var anim = view.Actor.animator;
            anim.SetBool("Walking", state.Action is Pose.Walk or Pose.Stroll);
            if (state.Action == Pose.Seated)
            {
                anim.SetBool("Sitting", true);
                if (previous == null) anim.Play("Base Layer.Sitting Idle", 0, (state.Id % 7) / 7f);
                else anim.CrossFadeInFixedTime("Base Layer.Sitting Idle", .84f, 0);
            }
            else if (previous == Pose.Seated)
            {
                anim.SetBool("Sitting", false);
                anim.CrossFadeInFixedTime("Base Layer.Idle", .84f, 0);
            }
            anim.SetBool("Aiming Rifle", state.Action is Pose.Aim or Pose.Fire);
            anim.SetBool("FiringRifle", state.Action == Pose.Fire);
            if (state.Action == Pose.Fire && !hidden)
            {
                if (view.Flash) view.Flash.Play();
                if (view.Shot) view.Source.PlayOneShot(view.Shot);
            }
            if (state.Action == Pose.Dead)
            {
                // These robes use the resident death clip. Late joiners missed the kill RPC.
                view.Actor.RestoreFallenVillager();
                if (view.Actor.TryGetComponent<CapsuleCollider>(out var body)) body.enabled = false;
            }
        }
    }
}
