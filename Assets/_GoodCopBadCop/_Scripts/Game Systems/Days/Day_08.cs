public class Day_08 : MegaphoneBriefingDay
{
    public override void DayActivated()
    {
        base.DayActivated();

        // Share the ward's pickup definition with the normal day-start delivery.
        // The same day instance can be activated again on restart.
        var ward = QuarantineWard.Instance;
        if (!ward || !ward.handcuffs || !ward.handcuffs.PickUpPrefab) return;

        HasSupplyBoxDelivery = true;
        var cuffs = ward.handcuffs.PickUpPrefab;
        if (!SupplyBoxItemPrefabs.Contains(cuffs))
            SupplyBoxItemPrefabs.Add(cuffs);
    }
}
