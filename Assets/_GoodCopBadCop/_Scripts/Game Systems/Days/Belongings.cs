using System;
using System.Collections.Generic;
using Unity.Netcode;

// Decisions persist by slot. The scene pickups replicate their own positions and holders.
// Stable indices into the bench's scene pickups and saved tray/evidence.
public enum PersonalEffect
{
    Battery, Camera, Cigarettes, Khinkali, Flashlight, Pencil, RadiationPills, PistolAmmo, Vodka,
    Wallet, Wristwatch, FamilyPhoto, HouseKeys, PocketKnife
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
        PersonalEffect.PocketKnife => InspectionCategory.Blades,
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
        InspectionCategory.Blades => Loc.N("Blades"),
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
    public bool IsReturned(int slot) => (Returned & (1 << slot)) != 0;
    public bool Guided, AtWindow;
    public bool Pending => Sequence > 0 && Resolved != 7;
    public bool Available(int slot) => Pending && slot >= 0 && slot < 3 && (Resolved & (1 << slot)) == 0;
    public int Item(int slot) => slot == 0 ? First : slot == 1 ? Second : Third;

    public static Belongings Draw(int sequence, bool guided, int count, Predicate<int> prohibited)
    {
        var legal = new List<int>();
        var banned = new List<int>();
        for (int i = 0; i < count; i++)
            (prohibited(i) ? banned : legal).Add(i);

        if (count < 3 || (guided && (legal.Count < 2 || banned.Count == 0)))
            throw new InvalidOperationException("Inspection needs two permitted items and one prohibited item.");

        var pool = new List<int>(legal);
        pool.AddRange(banned);
        if (guided)
            pool = new List<int> { Take(legal), Take(legal), Take(banned) };

        return new Belongings { Sequence = sequence, Guided = guided,
            First = Take(pool), Second = Take(pool), Third = Take(pool) };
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
