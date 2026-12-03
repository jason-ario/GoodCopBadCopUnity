using System;
using UnityEngine;

namespace GoodCopBadCop.Ambient
{
    /// <summary>Behaviour states of the ambient farm dog. Byte-backed so it can ride a NetworkVariable.</summary>
    public enum FarmDogState : byte
    {
        Idle = 0,
        Walking = 1,
        Turning = 2,
        SittingDown = 3,
        Sitting = 4,
        Licking = 5,
        StandingUp = 6,
    }

    /// <summary>Tunables for <see cref="FarmDogBrain"/>. Durations of one-shot states must match their clips.</summary>
    [Serializable]
    public class FarmDogBrainSettings
    {
        [Header("Idle")]
        public Vector2 idleTime = new Vector2(3f, 8f);
        [Range(0f, 1f)] public float wanderChance = 0.5f;
        [Range(0f, 1f)] public float sitChance = 0.35f;

        [Header("Walking")]
        public float maxWalkTime = 15f;

        [Header("Sitting")]
        public Vector2 sitTime = new Vector2(10f, 22f);
        public Vector2 lickDelay = new Vector2(3f, 7f);
        public float sitDownDuration = 1.6f;
        public float lickDuration = 4f;
        public float standUpDuration = 1.3f;

        [Header("Player awareness")]
        public float noticeRadius = 6f;
        public float loseRadius = 8f;
        /// <summary>Standing dog turns its body when the player is further than this off its nose (degrees).</summary>
        public float turnToPlayerAngle = 70f;
        public float turnDoneAngle = 12f;
        public float maxTurnTime = 3f;
    }

    /// <summary>What the controller senses each tick.</summary>
    public struct FarmDogSenses
    {
        /// <summary>Distance to the nearest living player (float.MaxValue if none).</summary>
        public float PlayerDistance;
        /// <summary>Signed yaw from the dog's facing to that player, degrees.</summary>
        public float PlayerYaw;
        public bool Arrived;
        public bool Blocked;
    }

    /// <summary>
    /// Pure decision logic for the ambient farm dog: idles, wanders, sits, licks its paw and stops to watch nearby players.
    /// Movement, sensing, animation and networking live in <see cref="FarmDogController"/>.
    /// </summary>
    public sealed class FarmDogBrain
    {
        readonly FarmDogBrainSettings _s;
        readonly System.Random _rng;
        float _timer;
        float _lickTimer;

        public FarmDogState State { get; private set; } = FarmDogState.Idle;
        public float StateTime { get; private set; }
        public bool PlayerNear { get; private set; }
        /// <summary>Raised when the brain enters Walking; the controller must supply a target or call <see cref="CancelWalk"/>.</summary>
        public event Action WalkRequested;

        public FarmDogBrain(FarmDogBrainSettings settings, int seed)
        {
            _s = settings ?? throw new ArgumentNullException(nameof(settings));
            _rng = new System.Random(seed);
            _timer = Range(_s.idleTime);
        }

        float Range(Vector2 r) => r.x + (float)_rng.NextDouble() * Mathf.Max(0f, r.y - r.x);

        void Enter(FarmDogState next)
        {
            State = next;
            StateTime = 0f;
            switch (next)
            {
                case FarmDogState.Idle: _timer = Range(_s.idleTime); break;
                case FarmDogState.Sitting: _timer = _timer > 0f ? _timer : Range(_s.sitTime); _lickTimer = Range(_s.lickDelay); break;
                case FarmDogState.SittingDown: _timer = Range(_s.sitTime); break;
                case FarmDogState.Walking: WalkRequested?.Invoke(); break;
            }
        }

        /// <summary>The controller found no valid wander target.</summary>
        public void CancelWalk()
        {
            if (State == FarmDogState.Walking) Enter(FarmDogState.Idle);
        }

        public FarmDogState Tick(float dt, FarmDogSenses senses)
        {
            StateTime += dt;
            PlayerNear = senses.PlayerDistance < _s.noticeRadius || (PlayerNear && senses.PlayerDistance < _s.loseRadius);
            float absYaw = Mathf.Abs(senses.PlayerYaw);

            switch (State)
            {
                case FarmDogState.Idle:
                    if (PlayerNear)
                    {
                        if (absYaw > _s.turnToPlayerAngle) Enter(FarmDogState.Turning);
                        break; // stays put and watches; the idle timer doesn't run while watched
                    }
                    _timer -= dt;
                    if (_timer <= 0f)
                    {
                        double roll = _rng.NextDouble();
                        if (roll < _s.wanderChance) Enter(FarmDogState.Walking);
                        else if (roll < _s.wanderChance + _s.sitChance) Enter(FarmDogState.SittingDown);
                        else Enter(FarmDogState.Idle);
                    }
                    break;

                case FarmDogState.Walking:
                    if (PlayerNear || senses.Arrived || senses.Blocked || StateTime >= _s.maxWalkTime) Enter(FarmDogState.Idle);
                    break;

                case FarmDogState.Turning:
                    if (!PlayerNear || absYaw < _s.turnDoneAngle || StateTime >= _s.maxTurnTime) Enter(FarmDogState.Idle);
                    break;

                case FarmDogState.SittingDown:
                    if (StateTime >= _s.sitDownDuration) Enter(FarmDogState.Sitting);
                    break;

                case FarmDogState.Sitting:
                    if (PlayerNear) break; // sits still and watches
                    _timer -= dt;
                    _lickTimer -= dt;
                    if (_timer <= 0f) { _timer = 0f; Enter(FarmDogState.StandingUp); }
                    else if (_lickTimer <= 0f) Enter(FarmDogState.Licking);
                    break;

                case FarmDogState.Licking:
                    if (StateTime >= _s.lickDuration) Enter(FarmDogState.Sitting);
                    break;

                case FarmDogState.StandingUp:
                    if (StateTime >= _s.standUpDuration) Enter(FarmDogState.Idle);
                    break;
            }
            return State;
        }
    }
}
