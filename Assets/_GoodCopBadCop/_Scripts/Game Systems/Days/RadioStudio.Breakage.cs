using UnityEngine;

namespace GoodCopBadCop.Broadcast
{
    public sealed partial class RadioStudio
    {
        // These bit positions are also used by SaveSlot.RadioBrokenProps. Append only.
        public enum Prop
        {
            Desk = 0, Glass = 1, Chair = 2, ProducerDesk = 3, OfficeChair = 4, GuestSofa = 5,
            Playback = 6, TapeVault = 7, Continuity = 8, HallFiles = 9, ArchiveFiles = 10,
            TapeLibrary = 11, Television = 12, LoungeChair = 13, LoungeFiles = 14,
            ReceptionSofa = 15, PhoneTable = 16, Cupboard = 17, ArchiveDesk = 18, TypistChair = 19
        }

        [System.Serializable]
        public sealed class Breakable
        {
            public Prop Id;
            public GameObject[] Parts;
            public Bounds LocalBounds;
            public Material Surface;
            public GameObject Remains;
            public int Bit => 1 << (int)Id;
        }

        // Each entry owns the visual model, all the things resting on it and
        // the separate collision / NavMesh blockers on DistrictRadio.
        [SerializeField] private Breakable[] _furniture;
        [SerializeField] private AnimationClip _collapse;
        private GameObject _fallingDesk;
        private float _lastContact;
        private Vector3 _lastBody;
        private bool _moving;
        private const int DeskBit = 1 << (int)Prop.Desk, GlassBit = 1 << (int)Prop.Glass;

        internal bool IsFurniture(Transform part)
        {
            if (!part.IsChildOf(transform)) return false;
            foreach (var group in _furniture)
                foreach (var root in group.Parts)
                    if (part.IsChildOf(root.transform)) return true;
            return false;
        }

        // Run on the host every frame. Trace the same segment as the hook,
        // including the end of its travel when it connects with a player.
        internal int CollectDamage(RadioState state, MutantEnemy enemy)
        {
            int mask = state.BrokenProps;
            float t = BreakoutAge;
            if (t < RadioState.DeskHit) return mask;
            mask |= DeskBit;
            if (t >= RadioState.DeskHit + RadioState.FanFlight) mask |= GlassBit;
            if (!enemy || !enemy.IsSpawned || enemy.IsDead || !state.Fighting || t < 1.8) return mask;

            var actor = enemy.transform;
            var chest = actor.position + Vector3.up * 1.05f + actor.forward * .32f;
            if (!_moving || (chest - _lastBody).sqrMagnitude > 4f) _lastBody = chest;
            _moving = true;
            if (Mathf.Abs(chest.y - Seat.position.y) < 3 && (chest - Seat.position).sqrMagnitude < 36 * 36)
                HitFurniture(enemy, _lastBody, chest, .58f, ref mask);
            _lastBody = chest;

            var strike = enemy.OperatorStrike;
            float age = enemy.DispatchAge;
            if (!strike.Sweeps || age < strike.ContactTime)
            {
                _lastContact = 0;
                return mask;
            }
            float from = Mathf.Max(strike.ContactTime, _lastContact);
            float end = Mathf.Min(strike.ExtensionEnd(enemy.OperatorLashHit), age);
            if (from > end || _lastContact >= end) return mask;
            var point = OperatorKit.Contact(actor, strike, from);
            do
            {
                from = Mathf.Min(end, from + 1f / 30f);
                var next = OperatorKit.Contact(actor, strike, from);
                HitFurniture(enemy, point, next, strike.HalfWidth, ref mask);
                point = next;
            } while (from < end);
            _lastContact = end;
            return mask;
        }

        private void HitFurniture(MutantEnemy enemy, Vector3 start, Vector3 end, float radius, ref int mask)
        {
            Vector3 a = Seat.InverseTransformPoint(start), b = Seat.InverseTransformPoint(end);
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / .18f));
            foreach (var group in _furniture)
            {
                if ((mask & group.Bit) != 0) continue;
                var box = group.LocalBounds;
                for (int i = 0; i <= steps; ++i)
                {
                    var sample = Vector3.Lerp(a, b, (float)i / steps);
                    if (box.SqrDistance(sample) > radius * radius) continue;
                    if (enemy.CanSmash(Seat.TransformPoint(box.ClosestPoint(sample)))) mask |= group.Bit;
                    break;
                }
            }
        }

        private void ShowBreakage(RadioState before, RadioState after)
        {
            if (!after.Released) { _moving = false; _lastContact = 0; }
            int changed = before.BrokenProps ^ after.BrokenProps;
            if (changed == 0) return;
            var shift = ShiftManager.Instance;
            bool live = before.Released && after.ImpactAt > 0 && shift && shift.IsSpawned &&
                        shift.NetworkManager.ServerTime.Time - after.ImpactAt < .5 && !_lod.IsWholeLocationCulled;
            foreach (var group in _furniture)
            {
                if ((changed & group.Bit) == 0) continue;
                bool broken = (after.BrokenProps & group.Bit) != 0;
                if (broken && live) Impact(group);
                foreach (var root in group.Parts) root.SetActive(!broken);
                if (group.Remains) group.Remains.SetActive(broken);
                if (group.Id == Prop.Desk && _collapse)
                {
                    _fallingDesk = broken ? group.Remains : null;
                    // Loading a previous day's damage should show the wreckage
                    // immediately. A join during the break picks up mid-flight.
                    if (_fallingDesk && !after.Released) SampleCollapse(_collapse.length);
                }
            }
            // The wreckage may still carry the distant station's culling flag.
            // Show it on the same frame the intact model disappears.
            _lod.RequestRefresh();
        }

        private void Impact(Breakable group)
        {
            bool pane = group.Id == Prop.Glass;
            bool desk = group.Id == Prop.Desk;
            var local = group.LocalBounds;
            var at = Seat.TransformPoint(local.center);
            var away = (at - Seat.position).normalized;
            if (pane || desk) away = Seat.forward;
            var sound = pane ? _kit.Glass : _kit.Smash;
            SFXController.Instance?.PlayAtPosition(sound, at, pane || desk ? 1f : .62f,
                pane || desk ? 1f : Random.Range(.82f, 1.15f), 26f, 4f);

            // Use several narrow bursts across the long pane. A single world
            // AABB would spray glass through both sides of the divider.
            int bursts = pane ? 9 : desk ? 4 : 1;
            for (int i = 0; i < bursts; ++i)
            {
                var centre = at + Seat.right * (local.size.x * ((i + .5f) / bursts - .5f));
                var size = pane ? new Vector3(.14f, 2.35f, 2f) : Vector3.one * 1.25f;
                ShatterableProp.SpawnShards(group.Id.ToString(), new Bounds(centre, size), away,
                    group.Surface, pane ? 21 : 27, new Vector2(.08f, pane ? .38f : .5f), pane ? 5.5f : 4.3f);
            }
        }

        private void SampleCollapse(float age)
        {
            if (!_fallingDesk) return;
            _collapse.SampleAnimation(_fallingDesk, Mathf.Clamp(age, 0, _collapse.length));
            if (age >= _collapse.length) _fallingDesk = null;
        }
    }
}
