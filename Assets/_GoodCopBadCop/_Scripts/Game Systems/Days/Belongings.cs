using System;
using System.Collections.Generic;
using Unity.Netcode;

// Decisions persist by slot. The scene pickups replicate their own positions and holders.
// Stable indices into the bench's scene pickups and saved tray/evidence.
public enum PersonalEffect
{
    Battery, Camera, Cigarettes, Khinkali, Flashlight, Pencil, RadiationPills, PistolAmmo, Vodka,
    Wallet, Wristwatch, FamilyPhoto, HouseKeys, PocketKnife, HumanFinger
}

public enum InspectionCategory
{
    PersonalItems, Ammunition, Blades, Electronics, AlcoholAndTobacco, Medicine, Valuables, Food
}

public static class InspectionOrder
{
    private static readonly InspectionCategory[] Restrictions =
    {
        InspectionCategory.Electronics, InspectionCategory.AlcoholAndTobacco,
        InspectionCategory.Medicine, InspectionCategory.Valuables, InspectionCategory.Food
    };

    public static InspectionCategory Category(PersonalEffect item) => item switch
    {
        PersonalEffect.PistolAmmo => InspectionCategory.Ammunition,
        PersonalEffect.PocketKnife or PersonalEffect.HumanFinger => InspectionCategory.Blades,
        PersonalEffect.Camera or PersonalEffect.Battery or PersonalEffect.Flashlight => InspectionCategory.Electronics,
        PersonalEffect.Cigarettes or PersonalEffect.Vodka => InspectionCategory.AlcoholAndTobacco,
        PersonalEffect.RadiationPills => InspectionCategory.Medicine,
        PersonalEffect.Wallet or PersonalEffect.Wristwatch => InspectionCategory.Valuables,
        PersonalEffect.Khinkali => InspectionCategory.Food,
        _ => InspectionCategory.PersonalItems
    };

    public static string Label(InspectionCategory category) => category switch
    {
        InspectionCategory.Ammunition => Loc.N("Ammunition"),
        InspectionCategory.Blades => Loc.N("Blades & remains"),
        InspectionCategory.Electronics => Loc.N("Electronics"),
        InspectionCategory.AlcoholAndTobacco => Loc.N("Alcohol & tobacco"),
        InspectionCategory.Medicine => Loc.N("Medicine"),
        InspectionCategory.Valuables => Loc.N("Valuables"),
        InspectionCategory.Food => Loc.N("Food"),
        _ => Loc.N("Personal items")
    };

    // Day and row are shared by all peers. Keep saved item IDs independent of the order.
    public static InspectionCategory ListedCategory(int day, int row)
    {
        if (row == 0) return InspectionCategory.Ammunition;
        if (row == 3) return InspectionCategory.Blades;
        int offset = Math.Max(0, day - InspectionBench.FirstDay);
        return Restrictions[(offset + row - 1) % Restrictions.Length];
    }

    public static bool Prohibited(int day, int item)
    {
        if (!InspectionBench.InForce(day)) return false;
        var category = Category((PersonalEffect)item);
        for (int row = 0; row < 4; row++)
            if (category == ListedCategory(day, row)) return true;
        return false;
    }
}

[Serializable]
public struct Belongings : INetworkSerializeByMemcpy
{
    public int Sequence, First, Second, Third, Resolved, Errors;
    // Returned slots remain visible but resolved until this resident leaves.
    public int Returned;
    public bool Guided, AtWindow;
    public int Fourth, Fifth, ItemCount;
    public const int MaxItems = 5;
    // Existing saves predate ItemCount and always had three slots.
    public int Count => Sequence <= 0 ? 0 : ItemCount is >= 1 and <= MaxItems ? ItemCount : 3;
    private int SlotMask => (1 << Count) - 1;
    public bool Pending => (Resolved & SlotMask) != SlotMask;
    public bool IsReturned(int slot) => slot >= 0 && slot < Count && (Returned & (1 << slot)) != 0;
    public bool Available(int slot) => slot >= 0 && slot < Count && (Resolved & (1 << slot)) == 0;
    public int Item(int slot) => slot switch
    {
        0 => First, 1 => Second, 2 => Third, 3 => Fourth, 4 => Fifth,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    public static bool DropsFinger(int score, float roll) =>
        score >= 60 && score < AnomalyController.FULLY_MUTATED_THRESHOLD && roll < .2f;

    public static Belongings VladLesson(int sequence)
    {
        var items = new List<int>
        {
            (int)PersonalEffect.FamilyPhoto, (int)PersonalEffect.HouseKeys, (int)PersonalEffect.PocketKnife
        };
        return new Belongings
        {
            Sequence = sequence, Guided = true, ItemCount = 3,
            First = Take(items), Second = Take(items), Third = Take(items), Fourth = -1, Fifth = -1
        };
    }

    public static Belongings Draw(int sequence, bool guided, int count, Predicate<int> prohibited,
        int infectionScore = 0)
    {
        var legal = new List<int>();
        var banned = new List<int>();
        int finger = (int)PersonalEffect.HumanFinger;
        for (int i = 0; i < count; i++)
        {
            if (i == finger) continue;
            (prohibited(i) ? banned : legal).Add(i);
        }

        var pool = new List<int>(legal);
        pool.AddRange(banned);
        if (pool.Count == 0 || (guided && (legal.Count < 2 || banned.Count == 0)))
            throw new InvalidOperationException("Inspection needs two permitted items and one prohibited item for training.");

        // The first lesson explicitly asks for three items. Only the host rolls later visits.
        int size = guided ? 3 : UnityEngine.Random.Range(1, Math.Min(pool.Count, MaxItems) + 1);
        var selected = new List<int>(size);
        if (guided)
        {
            selected.Add(Take(legal));
            selected.Add(Take(legal));
            selected.Add(Take(banned));
        }
        else
        {
            if (finger < count && DropsFinger(infectionScore, UnityEngine.Random.value))
                selected.Add(finger);
            while (selected.Count < size) selected.Add(Take(pool));
        }

        return new Belongings
        {
            Sequence = sequence, Guided = guided, ItemCount = size,
            First = Take(selected), Second = size >= 2 ? Take(selected) : -1,
            Third = size >= 3 ? Take(selected) : -1, Fourth = size >= 4 ? Take(selected) : -1,
            Fifth = size >= 5 ? Take(selected) : -1
        };
    }

    private static int Take(List<int> pool)
    {
        int index = UnityEngine.Random.Range(0, pool.Count);
        int item = pool[index];
        pool.RemoveAt(index);
        return item;
    }

    public bool TrySteal(int sequence, int slot)
    {
        if (Guided || !AtWindow || sequence != Sequence || !Available(slot)) return false;
        Resolved |= 1 << slot;
        return true;
    }

    public bool Decide(int sequence, int slot, bool seize, bool prohibited)
    {
        if (sequence != Sequence || !Available(slot)) return false;
        if (seize != prohibited)
        {
            if (Guided) return false;
            Errors++;
        }
        if (!seize) Returned |= 1 << slot;
        Resolved |= 1 << slot;
        return true;
    }
}

[Serializable]
public class InspectionSaveState
{
    public Belongings Tray;
    public int[] Evidence;
    public bool Trained;
}
