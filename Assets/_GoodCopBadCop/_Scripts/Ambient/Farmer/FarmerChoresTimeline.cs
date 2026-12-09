using System.Collections.Generic;
using UnityEngine;

namespace GoodCopBadCop.Ambient
{
    public enum FarmerChoreAction : byte
    {
        Idle,
        Turn,
        Walk,
        TurnCarry,
        CarryWalk,
        PickUp,
        PutDown,
        BreakBale,
        WipeBrow,
    }

    public struct FarmerChoreSegment
    {
        public FarmerChoreAction Action;
        public float Start;
        public float Duration;
        public float YawFrom;
        public float YawTo;
        public int PathStart;
        public int PathCount;
        public float PathLength;
        public float Speed;
        public Vector3 Position;
        public float End => Start + Duration;
    }

    public struct FarmerChoresPose
    {
        public int SegmentIndex;
        public FarmerChoreAction Action;
        public float LocalTime;
        public Vector3 Position;
        public float Yaw;
    }

    public struct FarmerBaleState
    {
        /// <summary>0 = resting at <see cref="RestPosition"/>, 1 = fully held in the farmer's hands.</summary>
        public float Attach;
        /// <summary>Bottom-centre of the bale when resting.</summary>
        public Vector3 RestPosition;
        public float RestYaw;
        /// <summary>1 = whole bale, 0 = fully broken up into the manger.</summary>
        public float Fill;
    }

    /// <summary>
    /// A spot the bale rests on. Position is the bale's bottom-centre (may be raised, e.g. on a stack or in a manger),
    /// Yaw is the direction the farmer faces when working it, GroundY is the floor the farmer stands on.
    /// </summary>
    public struct FarmerBaleSlot
    {
        public Vector3 Position;
        public float Yaw;
        public float GroundY;
    }

    public sealed class FarmerChoresSettings
    {
        public float LimpSpeed = 1.9f;
        public float CarrySpeed = 1.6f;
        public float TurnSpeed = 150f;
        public float StandDistance = 0.56f;
        public float PickUpLength = 2.8f;
        public float PickUpGrabTime = 1.05f;
        public float PutDownLength = 2.6f;
        public float PutDownReleaseTime = 1.0f;
        public float BreakLength = 3.4f;
        public float BreakShrinkStart = 0.95f;
        public float BreakShrinkEnd = 2.35f;
        public float WipeBrowLength = 2.8f;
        public float RestAfterTrip = 0.8f;
        public float AttachBlend = 0.18f;
        public float WalkLookAhead = 0.8f;
        /// <summary>Loose hay left in the manger just before the next bale is broken into it (0..1).</summary>
        public float HayMinFill = 0.15f;
    }

    /// <summary>
    /// Deterministic, looping feeding run: pick a bale off the hay stack, carry it along the route to the manger, set it in,
    /// break it open and fluff it, wipe brow, limp back. Pure data: every pose and bale/hay state is a function of cycle time,
    /// so all peers that share a clock (Netcode server time) see the same thing, including late joiners.
    /// The bale "respawns" on the stack once broken up (the stack reads as the next bale), and the manger hay slowly drains
    /// over the cycle (eaten) so each delivery visibly tops it up.
    /// </summary>
    public sealed class FarmerChoresTimeline
    {
        readonly List<FarmerChoreSegment> _segments = new List<FarmerChoreSegment>();
        readonly List<Vector3> _path = new List<Vector3>();
        readonly FarmerBaleSlot _pick, _drop;
        readonly FarmerChoresSettings _s;
        readonly float _grab, _release, _shrinkStart, _shrinkEnd;

        public IReadOnlyList<FarmerChoreSegment> Segments => _segments;
        public float CycleLength { get; private set; }

        public FarmerChoresTimeline(FarmerBaleSlot pick, FarmerBaleSlot drop, IReadOnlyList<Vector3> route, FarmerChoresSettings settings)
        {
            _s = settings ?? new FarmerChoresSettings();
            _pick = pick;
            _drop = drop;
            route ??= new Vector3[0];

            Vector3 pos = StandPoint(pick);
            float yaw = pick.Yaw;
            float t = 0f;

            t = AddAction(t, FarmerChoreAction.PickUp, _s.PickUpLength, pos, yaw);
            _grab = Mathf.Min(_s.PickUpGrabTime, _s.PickUpLength);

            var there = new List<Vector3>(route);
            t = AddTravel(t, ref pos, ref yaw, there, StandPoint(drop), drop.Yaw, true);

            float putStart = t;
            t = AddAction(t, FarmerChoreAction.PutDown, _s.PutDownLength, pos, yaw);
            _release = putStart + Mathf.Min(_s.PutDownReleaseTime, _s.PutDownLength);

            float breakStart = t;
            t = AddAction(t, FarmerChoreAction.BreakBale, _s.BreakLength, pos, yaw);
            _shrinkStart = breakStart + Mathf.Clamp(_s.BreakShrinkStart, 0f, _s.BreakLength);
            _shrinkEnd = breakStart + Mathf.Clamp(_s.BreakShrinkEnd, _s.BreakShrinkStart + 0.01f, _s.BreakLength);

            t = AddAction(t, FarmerChoreAction.WipeBrow, _s.WipeBrowLength, pos, yaw);
            if (_s.RestAfterTrip > 0f) t = AddAction(t, FarmerChoreAction.Idle, _s.RestAfterTrip, pos, yaw);

            var back = new List<Vector3>(route);
            back.Reverse();
            t = AddTravel(t, ref pos, ref yaw, back, StandPoint(pick), pick.Yaw, false);

            CycleLength = Mathf.Max(t, 0.01f);
        }

        Vector3 StandPoint(FarmerBaleSlot slot)
        {
            Vector3 p = slot.Position - YawForward(slot.Yaw) * _s.StandDistance;
            p.y = slot.GroundY;
            return p;
        }

        public static Vector3 YawForward(float yaw) => Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;

        static float YawOf(Vector3 dir) => Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        float AddAction(float t, FarmerChoreAction action, float duration, Vector3 pos, float yaw)
        {
            _segments.Add(new FarmerChoreSegment { Action = action, Start = t, Duration = duration, YawFrom = yaw, YawTo = yaw, Position = pos, PathStart = -1 });
            return t + duration;
        }

        float AddTurn(float t, Vector3 pos, ref float yaw, float targetYaw, bool carrying)
        {
            float delta = Mathf.Abs(Mathf.DeltaAngle(yaw, targetYaw));
            if (delta < 8f) { yaw = targetYaw; return t; }
            float duration = Mathf.Max(0.3f, delta / Mathf.Max(1f, _s.TurnSpeed));
            _segments.Add(new FarmerChoreSegment
            {
                Action = carrying ? FarmerChoreAction.TurnCarry : FarmerChoreAction.Turn,
                Start = t, Duration = duration, YawFrom = yaw, YawTo = yaw + Mathf.DeltaAngle(yaw, targetYaw),
                Position = pos, PathStart = -1,
            });
            yaw = targetYaw;
            return t + duration;
        }

        float AddTravel(float t, ref Vector3 pos, ref float yaw, List<Vector3> via, Vector3 target, float finalYaw, bool carrying)
        {
            int start = _path.Count;
            _path.Add(pos);
            foreach (var v in via) { var p = v; p.y = pos.y; _path.Add(p); }
            _path.Add(target);
            int count = _path.Count - start;

            float length = 0f;
            for (int k = 1; k < count; k++) length += Flat(_path[start + k] - _path[start + k - 1]).magnitude;

            if (length > 0.05f)
            {
                t = AddTurn(t, pos, ref yaw, YawOf(Flat(_path[start + 1] - _path[start])), carrying);
                float speed = Mathf.Max(0.1f, carrying ? _s.CarrySpeed : _s.LimpSpeed);
                _segments.Add(new FarmerChoreSegment
                {
                    Action = carrying ? FarmerChoreAction.CarryWalk : FarmerChoreAction.Walk,
                    Start = t, Duration = length / speed, PathStart = start, PathCount = count, PathLength = length,
                    Speed = speed, Position = pos, YawFrom = yaw,
                });
                t += length / speed;
                yaw = YawOf(Flat(_path[start + count - 1] - _path[start + count - 2]));
            }
            else _path.RemoveRange(start, count);

            pos = target;
            return AddTurn(t, pos, ref yaw, finalYaw, carrying);
        }

        Vector3 PathPoint(in FarmerChoreSegment seg, float s)
        {
            s = Mathf.Clamp(s, 0f, seg.PathLength);
            for (int k = 1; k < seg.PathCount; k++)
            {
                Vector3 a = _path[seg.PathStart + k - 1], b = _path[seg.PathStart + k];
                float len = Flat(b - a).magnitude;
                if (s <= len || k == seg.PathCount - 1) return len > 1e-4f ? Vector3.Lerp(a, b, Mathf.Clamp01(s / len)) : b;
                s -= len;
            }
            return _path[seg.PathStart + seg.PathCount - 1];
        }

        public float Wrap(double time)
        {
            double c = CycleLength;
            double m = time % c;
            if (m < 0) m += c;
            return (float)m;
        }

        public int FindSegment(float cycleTime)
        {
            int lo = 0, hi = _segments.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (_segments[mid].Start <= cycleTime) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        public FarmerChoresPose Evaluate(float cycleTime)
        {
            var pose = new FarmerChoresPose();
            if (_segments.Count == 0) return pose;
            int i = FindSegment(cycleTime);
            var seg = _segments[i];
            float local = Mathf.Clamp(cycleTime - seg.Start, 0f, seg.Duration);
            pose.SegmentIndex = i;
            pose.Action = seg.Action;
            pose.LocalTime = local;

            if (seg.Action == FarmerChoreAction.Walk || seg.Action == FarmerChoreAction.CarryWalk)
            {
                float s = local * seg.Speed;
                pose.Position = PathPoint(seg, s);
                Vector3 ahead = Flat(PathPoint(seg, s + _s.WalkLookAhead) - PathPoint(seg, s - _s.WalkLookAhead * 0.25f));
                pose.Yaw = ahead.sqrMagnitude > 1e-6f ? YawOf(ahead) : seg.YawFrom;
            }
            else
            {
                pose.Position = seg.Position;
                float k = seg.Duration > 0f ? local / seg.Duration : 1f;
                pose.Yaw = Mathf.LerpAngle(seg.YawFrom, seg.YawTo, Mathf.SmoothStep(0f, 1f, k));
            }
            return pose;
        }

        public FarmerBaleState EvaluateBale(float t)
        {
            float blend = Mathf.Max(0.01f, _s.AttachBlend);
            if (t < _grab || t >= _shrinkEnd) return Rest(_pick, 1f);
            if (t < _release)
            {
                float inK = Mathf.Clamp01((t - _grab) / blend);
                float outK = Mathf.Clamp01((_release - t) / blend);
                var slot = (_release - t) < (t - _grab) ? _drop : _pick;
                var st = Rest(slot, 1f);
                st.Attach = Mathf.SmoothStep(0f, 1f, Mathf.Min(inK, outK));
                return st;
            }
            if (t < _shrinkStart) return Rest(_drop, 1f);
            float k = Mathf.InverseLerp(_shrinkStart, _shrinkEnd, t);
            return Rest(_drop, 1f - Mathf.SmoothStep(0f, 1f, k));
        }

        /// <summary>Loose hay in the manger (0..1): fills while the bale is broken up, then drains until the next delivery.</summary>
        public float EvaluateHay(float t)
        {
            float grow = _shrinkEnd - _shrinkStart;
            float drain = Mathf.Max(0.01f, CycleLength - grow);
            float u = Wrap(t - _shrinkEnd);
            float min = Mathf.Clamp01(_s.HayMinFill);
            if (u < drain) return Mathf.Lerp(1f, min, u / drain);
            return Mathf.Lerp(min, 1f, Mathf.SmoothStep(0f, 1f, (u - drain) / grow));
        }

        static FarmerBaleState Rest(FarmerBaleSlot slot, float fill) => new FarmerBaleState { Attach = 0f, RestPosition = slot.Position, RestYaw = slot.Yaw, Fill = fill };
    }
}
