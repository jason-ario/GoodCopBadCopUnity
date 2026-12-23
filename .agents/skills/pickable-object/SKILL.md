---
name: pickable-object
description: Create, update, and test physical pickups and their shop displays in GoodCopBadCopUnity. Use for PickableObject prefabs, inventory and placement setup, and white Highlight Plus hover feedback.
---

# Pickable objects

Read the project guidance and inspect a comparable working prefab, data asset, and scene instance. Bread in `Assets/_GoodCopBadCop/_Prefabs/Equipment/Pickups` is a simple carryable example. Use Unity to author assets and preserve existing serialized references.

## White hover

- Put `HighlightPlus.HighlightEffect` on the interactable root. Assign and apply the shared `Assets/_GoodCopBadCop/Resources/Highlight/Highlighted.asset` profile. In Unity editor tooling use `effect.ProfileLoad(Resources.Load<HighlightPlus.HighlightProfile>("Highlight/Highlighted"))`, then preserve any deliberate renderer group or filter. Keep the profile reference on the prefab and each separate shop display.
- Use the existing `Interactable.Highlight` path. `WhiteHoverOutline` makes the outline white while targeted and restores the previous color on exit. PickableObject, WorldShopItemInteractable and BakeryCounter already opt in. Keep the shared asset unchanged so objective pulses, placement and selection retain their own styling.
- Check that children with the visible meshes are included. Test first hover, looking away, repeated hover after a popup, and any hidden or reactivated displays. Verify the visible outline is white and limited to the intended target.

## Pickup wiring and Play Mode

- Reuse the existing pickup, carry, placement, throw, inventory and shop systems. Link PickableItemData and its pickup prefab both ways. Set the inventory icon, grip, valid animation parameter and collider sizes. Check an existing placement pose or add a PlacementAnchor at the support surface.
- For spawned goods check the network prefab list and Main's Item Database instance overrides. Append new entries to preserve saved indices. Give scene displays distinct network IDs. Test a purchase, actual item ownership, coupon deduction, placing and picking up again. Check host and client visibility for shared stock.
