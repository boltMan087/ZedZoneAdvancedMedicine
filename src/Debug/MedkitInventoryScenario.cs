using System;
using System.Collections.Generic;
using AdvancedMedicine.Items;
using UnityEngine;

namespace AdvancedMedicine.DebugTools;

internal sealed class MedkitInventoryScenario : IDisposable
{
    private LootInventoryPanel _panel;
    private HashSet<string> _visibleSerials;
    private int _variants;
    private int _overflow;
    private float _readyAt;

    internal object Tick()
    {
        if (_panel == null)
        {
            Run();
            _readyAt = Time.realtimeSinceStartup + 0.5f;
            return null;
        }
        if (Time.realtimeSinceStartup < _readyAt) return null;
        var shown = new HashSet<string>();
        var rows = _panel.itemUIParent.GetComponentsInChildren<BasicItemUI>(true);
        foreach (var ui in rows)
        {
            string serial = ui.itemdata != null ? MedItems.GetSerial(ui.itemdata) : null;
            if (!ui.gameObject.activeSelf || serial == null || !_visibleSerials.Contains(serial)) continue;
            Require(!ui.isFoodGroup, "The visible inventory still groups medkits.");
            shown.Add(serial);
        }
        Require(shown.Count == 6, $"The native inventory displays {shown.Count} of six medkits; rows={rows.Length}, active={_panel.gameObject.activeInHierarchy}.");
        return new { passed = true, variants = _variants, overflowPreserved = _overflow, nativeFoodGrouping = true, visibleKits = shown.Count };
    }

    public void Dispose() => _panel?.ClosePanel();

    private void Run()
    {
        int variants = 0;
        foreach (var def in MedItems.Available)
        {
            if (def.Kind != MedItems.Kind.Medkit) continue;
            var attr = ItemManager.instance.GetItemAttrById(def.Id);
            Require(attr.stackNumber == 1 && !InventoryData.IsFoodGroupable(attr), "A medkit attribute still permits grouping.");
            var bag = Bag(attr.itemSize.x * 3, attr.itemSize.y * 2);
            var first = Kit(def, def.Capacity);
            var used = Kit(def, Math.Max(1, def.Capacity / 2));
            Require(!InventoryData.IsFoodGroupable(first) && !InventoryData.CanGroupFood(first, used),
                "The item-level grouping path still accepts medkits.");
            Require(bag.TryAddItem(first) && bag.TryAddItem(used), "Could not place two medkits.");
            Require(bag.itemList.Count == 2 && first.inventoryCoordinate != used.inventoryCoordinate,
                "Adding medkits grouped them in one inventory slot.");
            Require(!bag.AddItemSharingCell(Kit(def, 1), first), "The shared-cell entry point still accepts a medkit.");
            used.inventoryCoordinate = first.inventoryCoordinate; // A group saved by 0.10.1.
            bag.SetOccupyDataDirty();
            Require(MedkitInventory.HasSharedMedkitCells(bag), "The saved-group fixture is invalid.");
            bag.RepairInvalidItemPlacement();
            Require(!MedkitInventory.HasSharedMedkitCells(bag) && bag.itemList.Count == 2,
                "The saved medkit group was not separated.");
            Require(MedItems.GetPoints(first, def) == def.Capacity &&
                MedItems.GetPoints(used, def) == Math.Max(1, def.Capacity / 2), "Separating a group changed its resource points.");
            var copy = bag.CopyInventoryData();
            Require(!MedkitInventory.HasSharedMedkitCells(copy) && copy.itemList.Count == 2,
                "Copying inventory regrouped or lost a medkit.");
            variants++;
        }

        // An old full bag must retain every instance, including native overflow pickups.
        var spec = MedItems.Get(AidTreatUtil.itemIdFirstAidKit);
        var size = ItemManager.instance.GetItemAttrById(spec.Id).itemSize;
        var full = Bag(size.x, size.y);
        var points = new Dictionary<string, int>();
        for (int n = 1; n <= 3; n++)
        {
            var kit = Kit(spec, n * 10);
            kit.inventoryCoordinate = Vector2Int.zero;
            full.itemList.Add(kit);
            points.Add(MedItems.GetSerial(kit), n * 10);
        }
        full.SetOccupyDataDirty();
        full.RepairInvalidItemPlacement();
        Require(!MedkitInventory.HasSharedMedkitCells(full), "The full-bag migration left overlapping kits.");
        var found = new HashSet<string>();
        foreach (var kit in full.itemList) Check(kit);
        int overflow = 0;
        foreach (var pickup in BasicItem.GetSnapshot())
        {
            if (pickup?.itemData == null || !points.ContainsKey(MedItems.GetSerial(pickup.itemData) ?? "")) continue;
            Check(pickup.itemData);
            overflow++;
            UnityEngine.Object.Destroy(pickup.gameObject);
        }
        Require(found.Count == points.Count, "A kit disappeared while migrating a full bag.");
        Require(overflow == 2, "Native overflow did not preserve two kits as ground pickups.");

        // Ordinary food keeps the native grouping behavior.
        bool checkedFood = false;
        foreach (var attr in ItemManager.instance.itemList)
        {
            if (attr == null || attr.itemType != ItemType.Food || MedItems.IsOurs(attr.itemId) || !InventoryData.IsFoodGroupable(attr)) continue;
            var bag = Bag(attr.itemSize.x, attr.itemSize.y);
            var first = ItemManager.instance.GetRandomDataByAttr(attr, false);
            var second = first.CopyItemData();
            first.itemNumberFloat = second.itemNumberFloat = 1f;
            Require(bag.TryAddItem(first) && bag.TryAddItem(second), "The change disabled native food grouping.");
            checkedFood = true;
            break;
        }
        Require(checkedFood, "No native food grouping control was tested.");

        // Exercise the game's actual grid renderer with explicit inventory data.
        var display = Bag(size.x * 3, size.y * 2);
        var visibleSerials = new HashSet<string>();
        for (int n = 0; n < 6; n++)
        {
            var kit = Kit(spec, n == 0 ? 74 : spec.Capacity);
            kit.inventoryCoordinate = Vector2Int.zero;
            display.itemList.Add(kit);
            visibleSerials.Add(MedItems.GetSerial(kit));
        }
        display.SetOccupyDataDirty();
        _variants = variants;
        _overflow = overflow;
        _visibleSerials = visibleSerials;
        _panel = LootInventoryPanel.instance;
        Require(_panel != null, "The native inventory panel is unavailable.");
        _panel.OpenPanel(display, spec.GetName());
        for (var parent = _panel.transform; parent != null; parent = parent.parent)
        {
            parent.gameObject.SetActive(true);
            if (parent.GetComponent<Canvas>() != null) break;
        }
        _panel.Refresh();
        Require(!MedkitInventory.HasSharedMedkitCells(display) && display.itemList.Count == 6,
            "Opening the inventory did not migrate the old six-medkit group.");

        void Check(ItemData kit)
        {
            string serial = MedItems.GetSerial(kit);
            Require(serial != null && points.TryGetValue(serial, out int expected) &&
                MedItems.GetPoints(kit, spec) == expected && found.Add(serial), "Migration changed or duplicated a medkit instance.");
        }
    }

    private static InventoryData Bag(int width, int height) => new()
    {
        inventorySizeX = width, inventorySizeY = height, isPlayerInventory = true,
    };

    private static ItemData Kit(MedItems.Def def, int points)
    {
        var item = ItemManager.instance.GetRandomDataByAttr(ItemManager.instance.GetItemAttrById(def.Id), false);
        item.itemNumberFloat = 1f;
        MedItems.SetPoints(item, def, points);
        return item;
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
