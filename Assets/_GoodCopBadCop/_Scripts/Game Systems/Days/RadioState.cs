namespace GoodCopBadCop.Broadcast
{
    public enum RadioPhase : byte { Idle, Signal, Ringing, Briefing, CollectKey, UnlockGate, Search, Visited, Tuning, Tower, Patching }

    public struct RadioState : Unity.Netcode.INetworkSerializeByMemcpy
    {
        public RadioPhase Phase;
        public bool Investigated, Attacked, Dead, Disabled, GateUnlocked;
        public int TargetGain, TargetTrim;
        public bool Tuned;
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
        public bool Audible => !Disabled && !Dead && !(Visiting && Attacked);
        public bool Repeating => Visiting && Audible && !Tuned;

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
