using System;
using Unity.Netcode;

namespace GoodCopBadCop.Ambient
{
    public enum FarmSite : byte { House, Trough, Garden, Well, Tank, Outlet, None }
    public enum FarmTap : byte { Well, Tank, Drain }

    public enum FarmRabbit : byte { Waiting, Attacking, Defeated }

    [Serializable]
    public struct FarmSurvey : INetworkSerializeByMemcpy
    {
        public bool Interviewed;
        public byte Samples;
        public bool WellClosed, TankOpen, DrainOpen, Rinsed;
        public bool GiftDelivered;

        public const int NestCount = 5;
        public const int RoachCount = 5;
        public byte DugNests;
        public byte ActiveNest;
        public int NestsFound => Unity.Mathematics.math.countbits((uint)DugNests);
        public bool Dug(int index) => (DugNests & (1 << index)) != 0;

        public bool Dig(int index)
        {
            if (!Interviewed || Roaches != 0 || (uint)index >= NestCount || Dug(index)) return false;
            ActiveNest = (byte)index;
            DugNests |= (byte)(1 << index);
            // Distinct bits keep successive waves separate even if a client misses the empty frame.
            Roaches = ((1u << RoachCount) - 1) << (index * RoachCount);
            return true;
        }

        public uint Roaches;
        public int ExposureSeed;
        public FarmRabbit Rabbit;
        public int BugsLeft => Unity.Mathematics.math.countbits(Roaches);
        public int RoachesKilled => DugNests == 0 ? 0 : RoachCount - BugsLeft;
        public bool Complete => NestsFound == NestCount && Roaches == 0;
        // Saved retains its serialized value for older slots. The repair buys two nights.
        public static int MutationDay(FarmerDecision decision) => decision switch
        {
            FarmerDecision.Stay => 13,
            FarmerDecision.Saved => 15,
            _ => 0
        };

        // This story NPC isn't in the booth roster. Replay the same nightly rolls
        // from the saved exposure seed, including when the campaign resumes mid-week.
        public int InfectionOn(int day, FarmerDecision decision, int initial, UnityEngine.Vector2Int growth)
        {
            int mutationDay = MutationDay(decision);
            if (mutationDay == 0 || day <= mutationDay - 5) return 0;
            if (day >= mutationDay) return AnomalyController.FULLY_MUTATED_THRESHOLD;
            var rng = new Random(ExposureSeed);
            int score = initial;
            for (int night = mutationDay - 5; night < day; night++) score += rng.Next(growth.x, growth.y + 1);
            return Math.Min(score, AnomalyController.FULLY_MUTATED_THRESHOLD - 1);
        }

        public bool CleanSupply => WellClosed && TankOpen;
        public bool Restored => CleanSupply && Rinsed && !DrainOpen;
        public bool Sampled(FarmSite site) => site <= FarmSite.Garden && (Samples & (1 << (int)site)) != 0;

        public bool Record(FarmSite site)
        {
            if (!Interviewed || site > FarmSite.Garden || Sampled(site)) return false;
            Samples |= (byte)(1 << (int)site);
            return true;
        }

        public bool IsOpen(FarmTap tap) => tap switch
        {
            FarmTap.Well => !WellClosed,
            FarmTap.Tank => TankOpen,
            FarmTap.Drain => DrainOpen,
            _ => false
        };

        public bool Turn(FarmTap tap)
        {
            if (!Interviewed) return false;
            switch (tap)
            {
                case FarmTap.Well: WellClosed = !WellClosed; break;
                case FarmTap.Tank: TankOpen = !TankOpen; break;
                case FarmTap.Drain: DrainOpen = !DrainOpen; break;
                default: return false;
            }
            // The pipe retains dirty water until a clean supply runs through the open drain.
            if (!WellClosed) Rinsed = false;
            else if (TankOpen && DrainOpen) Rinsed = true;
            return true;
        }

        public float Reading(FarmSite site) => site switch
        {
            FarmSite.House => 12f,
            FarmSite.Trough => Restored ? 17f : 76f,
            FarmSite.Garden => Restored ? 23f : 134f,
            FarmSite.Well => 138f,
            FarmSite.Tank => 8f,
            FarmSite.Outlet => Rinsed ? 10f : 126f,
            _ => 0f
        };

        public bool StartAmbush()
        {
            if (!Complete || Rabbit != FarmRabbit.Waiting) return false;
            Rabbit = FarmRabbit.Attacking;
            return true;
        }

        public bool ArrestOrdered, Cuffed;
        public FarmStatus PendingOrder => Cuffed ? FarmStatus.Escorting :
            ArrestOrdered ? FarmStatus.AwaitingCuffs : FarmStatus.AwaitingOrder;
    }
}
