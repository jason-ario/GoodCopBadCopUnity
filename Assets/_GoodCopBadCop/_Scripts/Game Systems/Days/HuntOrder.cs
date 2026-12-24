using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace GoodCopBadCop.Hunting
{
    public enum Quarry { SeaMonster, MutantRabbit }

    [Serializable]
    public struct HuntOrder
    {
        public const int FirstDay = 8;
        [Tooltip("Permanent save ID. Never reuse or renumber a published hunt.")]
        [Min(1)] public int Id;
        [Min(FirstDay)] public int Day;
        public Quarry Target;
        [Min(1)] public int Goal, Reward;

        public bool PostedBy(int day) => Id > 0 && Day >= FirstDay && day >= Day && Goal > 0 && Reward > 0;

        public string Objective => Target == Quarry.SeaMonster
            ? Goal == 1 ? Loc.T("Kill 1 sea monster") : Loc.T("Kill {0} sea monsters", Goal)
            : Goal == 1 ? Loc.T("Kill 1 mutant rabbit") : Loc.T("Kill {0} mutant rabbits", Goal);
    }

    [Serializable]
    public struct HuntProgress : INetworkSerializeByMemcpy, IEquatable<HuntProgress>
    {
        public int Id, Kills;
        public bool Paid;

        // Build the same roster for day transitions, direct starts and restored checkpoints.
        public static IEnumerable<HuntProgress> ForDay(int day, HuntOrder[] orders, HuntProgress[] saved)
        {
            var issued = new HashSet<int>();
            foreach (var order in orders)
            {
                if (!order.PostedBy(day) || !issued.Add(order.Id)) continue;
                var prior = saved == null ? default : Array.Find(saved, h => h.Id == order.Id);
                yield return prior.Id == order.Id ? prior : new HuntProgress { Id = order.Id };
            }
        }

        public bool Ready(HuntOrder order) => Id == order.Id && !Paid && Kills >= order.Goal;

        public bool RecordKill(HuntOrder order, Quarry target)
        {
            if (Id != order.Id || Paid || target != order.Target || Kills >= order.Goal) return false;
            ++Kills;
            return true;
        }

        public int Claim(HuntOrder order)
        {
            if (!Ready(order)) return 0;
            Paid = true;
            return order.Reward;
        }

        public bool Equals(HuntProgress other) => Id == other.Id && Kills == other.Kills && Paid == other.Paid;
    }
}
