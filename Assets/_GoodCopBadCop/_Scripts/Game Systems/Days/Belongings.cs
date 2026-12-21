using System;
using System.Collections.Generic;
using Unity.Netcode;

// Decisions persist by slot. The scene pickups replicate their own positions and holders.
[Serializable]
public struct Belongings : INetworkSerializeByMemcpy
{
    public int Sequence, First, Second, Third, Resolved, Errors;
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

    public bool Decide(int sequence, int slot, bool seize, bool prohibited)
    {
        if (sequence != Sequence || !Available(slot)) return false;
        if (seize != prohibited)
        {
            if (Guided) return false;
            Errors++;
        }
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
