namespace GoodCopBadCop.Broadcast
{
    public enum RadioPhase : byte { Idle, Signal, Ringing, Briefing, CollectKey, UnlockGate, Search, Visited, Tuning, Tower, Patching, Operator, ReturnToStudio, Breaker }

    public struct RadioState : Unity.Netcode.INetworkSerializeByMemcpy
    {
        public RadioPhase Phase;
        public bool Investigated, Attacked, Dead, Disabled, GateUnlocked;
        public int TargetGain, TargetTrim;
        public bool Tuned;
        public bool Released, Enraged;
        public double BreakAt, OverloadAt, ScreamAt;
        public bool Fighting => Phase == RadioPhase.Operator;
        public bool CanOverload(double now) => Fighting && Released && !Dead &&
            (OverloadAt == 0 || now >= OverloadAt + 14);
        public void LockRelay()
        {
            if (Phase != RadioPhase.Tower) return;
            Tuned = true;
            // Old saves can already have a dead operator.
            Phase = Dead ? RadioPhase.Visited : RadioPhase.ReturnToStudio;
            Investigated = Dead;
        }

        public const float StruggleSeconds = 4.2f;
        public void StartStruggle(double now)
        {
            if (Phase != RadioPhase.ReturnToStudio || Dead || !Tuned) return;
            Released = Enraged = false;
            ScreamAt = OverloadAt = 0;
            BreakAt = now + StruggleSeconds;
            Phase = RadioPhase.Operator;
        }

        public float Rock(double now)
        {
            if (!Fighting || Released) return 0;
            float t = UnityEngine.Mathf.Clamp01(1 - (float)(BreakAt - now) / StruggleSeconds);
            float envelope = UnityEngine.Mathf.SmoothStep(0, 1, t * 5) * UnityEngine.Mathf.SmoothStep(1, 0, (t - .91f) / .09f);
            return (6 + 9 * t) * envelope * UnityEngine.Mathf.Sin(2 * UnityEngine.Mathf.PI * (3 * t + 1.6f * t * t));
        }

        public void LoseOperator()
        {
            Dead = Attacked = true;
            if (!Fighting) return;
            Investigated = true;
            Phase = RadioPhase.Visited;
        }

        // Two bits per output. Zero parks the plug, 1..3 are TX, FILTER and AMP.
        public byte Routes;
        public int Socket(int lead) => ((Routes >> (lead * 2)) & 3) - 1;
        public bool Correct(int lead) => Socket(lead) == (lead + 1) % 3;
        public bool Patched => Correct(0) && Correct(1) && Correct(2);

        public bool TryPatch(int lead, int socket)
        {
            if (Phase != RadioPhase.Patching || lead < 0 || lead >= 3 || socket < -1 || socket >= 3 ||
                Socket(lead) == socket) return false;
            for (int i = 0; socket >= 0 && i < 3; i++)
                if (Socket(i) == socket) return false;
            int shift = lead * 2;
            Routes = (byte)((Routes & ~(3 << shift)) | ((socket + 1) << shift));
            if (Patched) Phase = RadioPhase.Tuning;
            return true;
        }

        public bool NeedsTuning => Phase is RadioPhase.Tuning or RadioPhase.Tower;
        public bool Visiting => Phase != RadioPhase.Idle;
        public bool Audible => !(Fighting && Released) && !Disabled && !Dead && !(Visiting && Attacked);
        // The same broadcast runs before the call, during repairs and until the belts break.
        public bool Repeating => Audible && !Investigated &&
            (!Tuned || Phase == RadioPhase.ReturnToStudio || Fighting);

        public static RadioState Load(SaveSlot slot) => slot == null ? default : new RadioState
        {
            // Stations already visited in older campaigns remain accessible.
            GateUnlocked = slot.RadioStationInvestigated ||
                System.Array.IndexOf(slot.UnlockedLockIds ?? System.Array.Empty<string>(), RadioStudio.GateLockId) >= 0,
            Investigated = slot.RadioStationInvestigated,
            Attacked = slot.RadioOperatorAttacked,
            Dead = slot.RadioOperatorDead,
            Disabled = slot.RadioTransmitterDisabled
        };

        public void Save(SaveSlot slot)
        {
            if (slot == null) return;
            slot.RadioStationInvestigated = Investigated || Phase == RadioPhase.Visited;
            slot.RadioOperatorAttacked = Attacked;
            slot.RadioOperatorDead = Dead;
            slot.RadioTransmitterDisabled = Disabled;
        }
    }
}
