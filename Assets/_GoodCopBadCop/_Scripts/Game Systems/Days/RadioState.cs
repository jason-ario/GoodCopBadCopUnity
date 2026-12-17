namespace GoodCopBadCop.Broadcast
{
    public enum RadioPhase : byte { Idle, Signal, Ringing, Briefing, Search, Visited }

    public struct RadioState : Unity.Netcode.INetworkSerializeByMemcpy
    {
        public RadioPhase Phase;
        public bool Investigated, Attacked, Dead, Disabled;
        public bool Visiting => Phase != RadioPhase.Idle;
        public bool Audible => !Disabled && !Dead && !(Visiting && Attacked);
        public bool Repeating => Visiting && Audible;

        public static RadioState Load(SaveSlot slot) => slot == null ? default : new RadioState
        {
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
