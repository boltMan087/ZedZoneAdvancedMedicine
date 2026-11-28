using System;
using System.Collections.Generic;
using HarmonyLib;

namespace AdvancedMedicine.Items;

internal static class MedkitInventory
{
    private static readonly HashSet<IntPtr> Sorting = new();

    internal static bool IsMedkit(int id) => MedItems.Get(id)?.Kind == MedItems.Kind.Medkit;

    internal static bool HasSharedMedkitCells(InventoryData inventory)
    {
        if (inventory?.itemList == null) return false;
        var occupied = new HashSet<(int, int)>();
        foreach (var item in inventory.itemList)
        {
            if (item == null || item.itemNumberFloat <= 0f || !IsMedkit(item.itemId)) continue;
            var cell = item.inventoryCoordinate;
            if (!occupied.Add((cell.x, cell.y))) return true;
        }
        return false;
    }

    internal static void SeparateLegacyGroups(InventoryData inventory)
    {
        if (inventory == null || Sorting.Contains(inventory.Pointer) || !HasSharedMedkitCells(inventory)) return;
        // Use the same placement and overflow handling as the game's Sort button.
        // This preserves each instance and its property pairs instead of merging charges.
        if (LocalPlayer.Alive() == null || GameController.instance == null) return;
        Sorting.Add(inventory.Pointer);
        try
        {
            inventory.AutoSorting(executeDropFlag: true, playerAccessibleFallback: true);
            if (HasSharedMedkitCells(inventory))
                Plugin.Logger.LogWarning("[Items] Could not separate a saved medkit group with native sorting.");
        }
        finally { Sorting.Remove(inventory.Pointer); }
    }
}

// Food groups are a separate native mechanism from ItemAttr.stackNumber.
[HarmonyPatch(typeof(InventoryData), nameof(InventoryData.IsFoodGroupable), new[] { typeof(ItemAttr) })]
internal static class Patch_MedkitFoodGrouping
{
    private static void Postfix(ItemAttr m_itemAttr, ref bool __result)
    {
        if (__result && m_itemAttr != null && MedkitInventory.IsMedkit(m_itemAttr.itemId)) __result = false;
    }
}

[HarmonyPatch(typeof(InventoryData), nameof(InventoryData.AddItemSharingCell))]
internal static class Patch_MedkitSharedCell
{
    private static bool Prefix(ItemData m_itemData, ref bool __result)
    {
        if (m_itemData == null || !MedkitInventory.IsMedkit(m_itemData.itemId)) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.Refresh))]
internal static class Patch_SeparateSavedMedkits
{
    private static void Prefix(InventoryPanel __instance)
    {
        if (__instance.usesVirtualGrid) return;
        try { MedkitInventory.SeparateLegacyGroups(__instance.inventoryData); }
        catch (Exception e) { Plugin.Logger.LogError($"[Items] separate medkits: {e}"); }
    }
}

// Loot panels repair placements before their first Refresh. Separate the saved
// group before that pass can treat its overlapping instances as invalid items.
[HarmonyPatch(typeof(InventoryData), nameof(InventoryData.RepairInvalidItemPlacement))]
internal static class Patch_SeparateMedkitsBeforePlacementRepair
{
    private static void Prefix(InventoryData __instance)
    {
        try { MedkitInventory.SeparateLegacyGroups(__instance); }
        catch (Exception e) { Plugin.Logger.LogError($"[Items] repair medkit placement: {e}"); }
    }
}
