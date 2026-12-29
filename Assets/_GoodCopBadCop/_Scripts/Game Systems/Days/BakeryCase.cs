using System;
using Unity.Netcode;

namespace GoodCopBadCop.Bakery
{
    public enum BakeryKeeper : byte { Mzia, Tengiz, None }

    public enum BakeryStage : byte { BreadOnly, Assignment, Interview, Search, Confront, Report, Arrested, Protected }
    public enum BakeryEvidence : byte { Ledger, Weapons, Spirits }

    [Serializable]
    public struct BakeryCase : INetworkSerializeByMemcpy
    {
        public BakeryStage Stage;
        public int Evidence;

        // A replacement in the inspection queue is not the original family member.
        public static BakeryKeeper Keeper(SuspectRecord mzia, SuspectRecord tengiz)
        {
            if (mzia == null || (!mzia.isKilled && !mzia.isReplacement)) return BakeryKeeper.Mzia;
            return tengiz != null && !tengiz.isKilled && !tengiz.isReplacement
                ? BakeryKeeper.Tengiz : BakeryKeeper.None;
        }

        public bool Closed => Stage == BakeryStage.Arrested;
        public bool MarketOpen => Stage == BakeryStage.Protected;
        public bool Resolved => Closed || MarketOpen;
        public bool Found(BakeryEvidence clue) => (Evidence & (1 << (int)clue)) != 0;

        public bool Question()
        {
            if (Stage == BakeryStage.Interview) Stage = BakeryStage.Search;
            else if (Stage == BakeryStage.Confront) Stage = BakeryStage.Report;
            else return false;
            return true;
        }

        public bool Inspect(BakeryEvidence clue)
        {
            if (Stage != BakeryStage.Search || clue > BakeryEvidence.Spirits || Found(clue)) return false;
            if (Evidence != 0) Stage = BakeryStage.Confront;
            Evidence |= 1 << (int)clue;
            return true;
        }

        public bool Resolve(int vote)
        {
            if (Stage != BakeryStage.Report || (vote != 0 && vote != 1)) return false;
            Stage = vote == 0 ? BakeryStage.Arrested : BakeryStage.Protected;
            return true;
        }
    }
}
