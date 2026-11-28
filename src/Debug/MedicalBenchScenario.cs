using System;
using System.Linq;
using AdvancedMedicine.Items;
using UnityEngine;
using UnityEngine.UI;

namespace AdvancedMedicine.DebugTools;

internal static class MedicalBenchScenario
{
    internal static object Run()
    {
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("The test player is absent.");
        var bench = new GameObject("AM_TestMedicineBench");
        var panel = CraftPanel.instance;
        var spec = MedItems.Get(AidTreatUtil.itemIdFirstAidKit);
        ItemData selected = null;
        ItemData another = null;
        ItemData bandage = null;
        try
        {
            bench.transform.position = player.transform.position;
            var station = bench.AddComponent<TerrainObject_Furniture_Workbench>();
            station.craftPlatform = CraftPlatform.MedicineBench;
            station.objectData = new TerrainObjectData { craftFinishFlag = true, standVz = player.standVz };
            selected = Add(spec.Id, spec.Capacity - 10);
            another = Add(spec.Id, spec.Capacity - 60);
            bandage = Add(AidTreatUtil.itemIdBandage, null);
            float supplies = player.GetTotalItemNumberByID(AidTreatUtil.itemIdBandage);
            bench.transform.position += new Vector3(4f, 0f, 0f);
            Require(!MedicalBench.Refill(player, selected, bench), "Replenishment worked outside medicine bench range.");
            bench.transform.position = player.transform.position;

            panel.OpenPanel(CraftPlatform.MedicineBench, bench);
            var replenish = panel.outputCollectAllButton?.transform.Find("AM_ReplenishMedkit")?.GetComponent<Button>();
            Require(replenish != null && replenish.gameObject.activeInHierarchy && replenish.interactable,
                "The medicine bench did not show the replenishment button.");
            var craftable = MedItems.Available.FirstOrDefault(def => def.Platform == CraftPlatform.MedicineBench && def.Kind == MedItems.Kind.Medkit);
            var recipes = craftable == null ? null : ItemManager.instance.GetItemAttrById(craftable.Id)?.recipeDataAry;
            if (recipes?.Length > 0) panel.OpenCraftDetail(recipes[0]);
            GameTestBridge.CaptureUi("medicine_bench", panel.gameObject);
            replenish.onClick.Invoke();

            var tools = ToolSelectPanel.instance;
            ToolData choice = null;
            foreach (var option in tools.toolSelectData.toolDataList_topside)
                if (option?.itemData?.Pointer == selected.Pointer)
                {
                    choice = option;
                    break;
                }
            Require(choice?.onSelectToolAction != null, "The replenishment menu did not list the selected kit.");
            choice.onSelectToolAction.Invoke(choice);

            Require(MedItems.GetPoints(selected, spec) == spec.Capacity, "The selected kit was not replenished to its capacity.");
            Require(MedItems.GetPoints(another, spec) == spec.Capacity - 60, "The charge of the other kit changed.");
            Require(player.GetTotalItemNumberByID(AidTreatUtil.itemIdBandage) == supplies - 1,
                "Replenishment did not cost exactly one bandage.");
            Require(!MedicalBench.Refill(player, selected, bench), "A full kit accepted replenishment.");
            return new { passed = true, refilled = 10, bandagesSpent = 1, otherKitUnchanged = true };
        }
        finally
        {
            ToolSelectPanel.instance?.ClosePanel(false);
            panel?.ClosePanel();
            PlayerPanel.CloseAllInventoryUI();
            UnityEngine.Object.Destroy(bench);
            foreach (var item in new[] { selected, another, bandage })
            {
                var remaining = MedLogic.FindAvailableItem(player, item, null, matchSerial: false);
                if (remaining != null) MedLogic.ConsumeCarriedItem(player, remaining);
            }
        }

        ItemData Add(int id, int? points)
        {
            var manager = ItemManager.instance;
            var item = manager.GetRandomDataByAttr(manager.GetItemAttrById(id), false);
            if (points.HasValue) MedItems.SetPoints(item, spec, points.Value, player.characterData);
            Require(player.AddItemToCharacter(item), $"The test inventory has no room for item {id}.");
            var carried = MedLogic.FindAvailableItem(player, item, null, matchSerial: false);
            if (carried != null) return carried;
            var list = BasicCharacterController.GetAllCarriedItemListById(player.characterData, id);
            Require(!points.HasValue && list?.Count > 0, $"Item {id} was not found in the test inventory.");
            return list[0];
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
