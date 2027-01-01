using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.Ambient
{
    public sealed partial class FarmerEvacuation
    {
        readonly FieldEscort _escort = new();
        readonly EscortCuffs _cuffs = new();

        public bool IsEscort => Status == FarmStatus.Escorting;
        public bool CanAdmit => IsEscort && QuarantineWard.Instance && QuarantineWard.Instance.AtIntake(transform.position);
        public bool CanAdmitFrom(Vector3 position) => CanAdmit && QuarantineWard.Instance.AtIntake(position);
        public bool CanCuff(PickableObject item) => Status == FarmStatus.AwaitingCuffs && item &&
            QuarantineWard.Instance && item.ItemData == QuarantineWard.Instance.handcuffs;

        public void ApplyCuffs(PickableObject item)
        {
            if (CanCuff(item)) CuffRpc(item.NetworkObject);
        }

        bool OfficerNear(ulong id, out NetworkObject player)
        {
            player = NetworkManager.ConnectedClients.TryGetValue(id, out var client) ? client.PlayerObject : null;
            return player && Vector3.Distance(player.transform.position, transform.position) < 3.6f &&
                (!player.TryGetComponent<PlayerHealth>(out var health) || !health.IsDead);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        void CuffRpc(NetworkObjectReference reference, RpcParams rpc = default)
        {
            ulong id = rpc.Receive.SenderClientId;
            if (!OfficerNear(id, out var player) || !reference.TryGet(out var obj) ||
                !obj.TryGetComponent<PickableObject>(out var item) || !CanCuff(item) || !item.IsHeld ||
                item.HolderClientId != id || !player.GetComponent<PlayerPickupController>().HeldObjectRef.TryGet(out var equipped) ||
                equipped != obj) return;
            var state = _survey.Value;
            state.Cuffed = true;
            Lead(id);
            _status.Value = FarmStatus.Escorting;
            SecureCuffsRpc(reference, id);
            SaveSurvey(state);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void SecureCuffsRpc(NetworkObjectReference reference, ulong officer)
        {
            if (QuarantineWard.Instance && QuarantineWard.Instance.latch)
                SFXController.Instance?.PlayAtPosition(QuarantineWard.Instance.latch, transform.position, .8f, 1f, 9f);
            if (NetworkManager.LocalClientId != officer || !reference.TryGet(out var obj)) return;
            var pickup = NetworkManager.LocalClient.PlayerObject.GetComponent<PlayerPickupController>();
            if (pickup.HeldObject && pickup.HeldObject.NetworkObject == obj) pickup.DestroyEquippedItem();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        void EscortRpc(RpcParams rpc = default)
        {
            ulong id = rpc.Receive.SenderClientId;
            if (!IsEscort || !OfficerNear(id, out var player)) return;
            if (CanAdmitFrom(player.transform.position))
            {
                StopEscort();
                Resolve(FarmerDecision.Quarantined);
            }
            else Lead(id);
        }

        void Lead(ulong id) => _escort.Lead(_farmer, id);
        void StopEscort() => _escort.StopEscort();

        void Update()
        {
            if (IsSpawned && IsServer && IsEscort) _escort.Tick();
        }

        void LateUpdate()
        {
            if (!IsSpawned || !IsEscort || !QuarantineWard.Instance) return;
            Animator a = _farmer.animator;
            if (!a || !a.isHuman || !a.isActiveAndEnabled) return;
            _cuffs.Apply(a, transform, 1);
        }

        void RemoveCuffs() => _cuffs.Clear();
    }

    internal sealed class FieldEscort
    {
        SuspectCharacter _subject;
        const float FollowDistance = 1.55f;
        readonly Queue<Vector3> _trail = new();
        ulong _leader = ulong.MaxValue;
        Vector3 _lastPoint;
        bool _moving, _running;

        public void Lead(SuspectCharacter subject, ulong id)
        {
            _subject = subject;
            _leader = id;
            _trail.Clear();
            _lastPoint = _subject.transform.position;
        }

        public void StopEscort()
        {
            if (!_subject) return;
            Lead(_subject, ulong.MaxValue);
            if (_moving && _subject && _subject.IsSpawned && _subject.IsServer) _subject.SetLocomotionState(false);
            _moving = _running = false;
        }

        // The farm and checkpoint sit on disconnected NavMesh islands. Follow
        // the officer's actual turns through fences and doorways on the server.
        public void Tick()
        {
            if (!_subject || !_subject.IsSpawned || !_subject.IsServer || _leader == ulong.MaxValue) return;
            if (!NetworkManager.Singleton.ConnectedClients.TryGetValue(_leader, out var client) || !client.PlayerObject ||
                (client.PlayerObject.TryGetComponent<PlayerHealth>(out var hp) && hp.IsDead))
            {
                StopEscort();
                return;
            }
            var feet = client.PlayerObject.transform.position;
            float stride = Vector3.Distance(_lastPoint, feet);
            if (stride > 8f || _trail.Count > 300)
            {
                StopEscort();
                return;
            }
            if (stride > .38f)
            {
                if (Physics.Raycast(feet + Vector3.up * .3f, Vector3.down, out var ground, 2.8f,
                        Physics.DefaultRaycastLayers & ~LayerMask.GetMask("Player", "Arms", "Body"), QueryTriggerInteraction.Ignore))
                    feet.y = ground.point.y;
                _lastPoint = feet;
                _trail.Enqueue(feet);
            }
            float gap = Vector3.Distance(_subject.transform.position, feet);
            bool walk = _trail.Count > 0 && gap > (_moving ? FollowDistance : FollowDistance + .35f);
            bool run = walk && gap > (_running ? 3f : 5f);
            if (walk != _moving || run != _running)
            {
                _moving = walk;
                _running = run;
                _subject.SetLocomotionState(walk, run, true);
            }
            if (!walk) return;
            float remaining = (run ? 6.4f : 3.35f) * Time.deltaTime;
            while (remaining > 0 && _trail.Count > 0)
            {
                Vector3 target = _trail.Peek();
                Vector3 delta = target - _subject.transform.position;
                float distance = delta.magnitude;
                _subject.transform.position = Vector3.MoveTowards(_subject.transform.position, target, remaining);
                delta.y = 0;
                if (delta.sqrMagnitude > .001f)
                    _subject.transform.rotation = Quaternion.RotateTowards(_subject.transform.rotation, Quaternion.LookRotation(delta), 420 * Time.deltaTime);
                if (distance > remaining) break;
                remaining -= distance;
                _trail.Dequeue();
            }
        }

    }

    // Shared wrist solve and actual pickup mesh for field and checkpoint arrests.
    internal sealed class EscortCuffs
    {
        Transform _leftBand, _rightBand, _chain;
        float _grip;

        public void Apply(Animator a, Transform root, float amount, float present = 0)
        {
            var left = a.GetBoneTransform(HumanBodyBones.LeftHand);
            var right = a.GetBoneTransform(HumanBodyBones.RightHand);
            var hips = a.GetBoneTransform(HumanBodyBones.Hips);
            if (!left || !right || !hips) return;
            if (!_leftBand)
            {
                if (amount <= 0) return;
                Transform model = QuarantineWard.Instance.handcuffs.PickUpPrefab.transform;
                _leftBand = Object.Instantiate(model.Find("Left band"), root);
                _rightBand = Object.Instantiate(model.Find("Right band"), root);
                _chain = Object.Instantiate(model.Find("Chain"), root);
            }
            _grip = Mathf.MoveTowards(_grip, amount, Time.deltaTime * 4);
            var center = hips.position + root.forward * (.31f + .14f * present)
                         + Vector3.up * (.08f + .44f * present);
            void Fit(Transform hand, Transform band, float sign)
            {
                var pole = -root.up + sign * root.right * .65f;
                SuspectController.Reach(hand, Vector3.Lerp(hand.position, center + sign * root.right * .092f, _grip), pole, .95f);
                Vector3 axis = (hand.position - hand.parent.position).normalized;
                band.SetPositionAndRotation(hand.position - axis * .035f, Quaternion.FromToRotation(Vector3.up, axis));
                band.localScale = Vector3.one * _grip;
            }
            Fit(left, _leftBand, -1);
            Fit(right, _rightBand, 1);
            Vector3 across = _rightBand.position - _leftBand.position;
            _chain.SetPositionAndRotation((_leftBand.position + _rightBand.position) * .5f,
                Quaternion.FromToRotation(Vector3.right, across.normalized));
            _chain.localScale = new Vector3(across.magnitude / .184f, 1, 1) * _grip;
        }

        public void Clear()
        {
            if (_leftBand) Object.Destroy(_leftBand.gameObject);
            if (_rightBand) Object.Destroy(_rightBand.gameObject);
            if (_chain) Object.Destroy(_chain.gameObject);
            _grip = 0;
        }
    }
}
