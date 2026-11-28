using System;
using AdvancedMedicine.Localization;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace AdvancedMedicine.Items;

internal static class MedicalBench
{
    private const int PointsPerBandage = 25;
    private const float Range = 3f;
    private const string ButtonName = "AM_ReplenishMedkit";

    private static GameObject ActiveStation(HumanCharacterController player)
    {
        var panel = CraftPanel.instance;
        var target = panel != null && panel.gameObject.activeInHierarchy ? panel.CurrentTargetObject : null;
        return CanUseStation(player, target) ? target : null;
    }

    private static bool CanUseStation(HumanCharacterController player, GameObject target)
    {
        if (!LocalPlayer.Is(player) || !CompanionTreatment.CanAct(player) || target == null || !target.activeInHierarchy ||
            ((Vector2)(target.transform.position - player.transform.position)).sqrMagnitude > Range * Range) return false;
        var station = target.GetComponent<TerrainObject_Furniture_Workbench>();
        return station != null && station.objectData?.craftFinishFlag == true &&
            station.standVz == player.standVz && station.craftPlatform == CraftPlatform.MedicineBench;
    }

    private static ItemData FindBandage(HumanCharacterController player)
    {
        var carried = BasicCharacterController.GetAllCarriedItemListById(player.characterData, AidTreatUtil.itemIdBandage);
        if (carried != null)
            foreach (var bandage in carried)
                if (bandage != null && bandage.itemNumberFloat >= 1f) return bandage;
        return null;
    }

    private static int RefillAmount(ItemData item, MedItems.Def def) =>
        def?.Kind == MedItems.Kind.Medkit ? Math.Min(PointsPerBandage, def.Capacity - MedItems.GetPoints(item, def)) : 0;

    internal static bool Refill(HumanCharacterController player, ItemData selected, GameObject station)
    {
        if (!CanUseStation(player, station)) return false;
        var kit = MedLogic.FindAvailableItem(player, selected, null, matchSerial: false);
        var def = kit == null ? null : MedItems.Get(kit.itemId);
        int amount = RefillAmount(kit, def);
        if (amount <= 0) return false;

        var bandage = FindBandage(player);
        if (bandage == null || !MedLogic.ConsumeCarriedItem(player, bandage)) return false;
        int total = MedItems.GetPoints(kit, def) + amount;
        MedItems.SetPoints(kit, def, total, player.characterData);
        return true;
    }

    internal static void UpdateButton(CraftPanel panel)
    {
        var title = panel.titleText;
        var collect = panel.outputCollectAllButton;
        if (title == null || collect == null) return;
        var existing = collect.transform.Find(ButtonName);
        var player = LocalPlayer.Alive();
        var station = ActiveStation(player);
        if (station == null)
        {
            if (existing != null) existing.gameObject.SetActive(false);
            return;
        }
        Loc.EnsureLanguage(player);
        var button = existing == null ? CreateButton(collect.transform, title.font) : existing.GetComponent<Button>();
        button.gameObject.SetActive(true);
        button.onClick = new Button.ButtonClickedEvent();
        button.GetComponentInChildren<Text>().text = Loc.Get("bench.open");
        button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(() =>
        {
            try { OpenMenu(player, station); }
            catch (Exception e) { Plugin.Logger.LogError($"[MedicalBench] menu: {e}"); }
        })));
    }

    private static Button CreateButton(Transform parent, Font font)
    {
        var obj = new GameObject(ButtonName);
        var rect = obj.AddComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
        rect.pivot = new Vector2(1f, 0.5f);
        rect.anchoredPosition = new Vector2(-8f, 0f);
        rect.sizeDelta = new Vector2(142f, 22f);
        var image = obj.AddComponent<Image>();
        image.color = new Color(0.28f, 0.22f, 0.16f, 0.97f);
        var button = obj.AddComponent<Button>();
        button.targetGraphic = image;

        var labelObject = new GameObject("Label");
        var labelRect = labelObject.AddComponent<RectTransform>();
        labelRect.SetParent(rect, false);
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(4f, 0f);
        labelRect.offsetMax = new Vector2(-4f, 0f);
        var label = labelObject.AddComponent<Text>();
        label.font = font;
        label.fontSize = 13;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 9;
        label.resizeTextMaxSize = 13;
        label.color = Color.white;
        label.alignment = TextAnchor.MiddleCenter;
        label.raycastTarget = false;
        return button;
    }

    private static void OpenMenu(HumanCharacterController player, GameObject station)
    {
        var active = ActiveStation(player);
        if (active == null || active.Pointer != station.Pointer || ToolSelectManager.instance == null) return;
        if (FindBandage(player) == null)
        {
            Trauma.TraumaUi.NotifyKey("bench.needs_bandage");
            return;
        }
        var menu = new ToolSelectData { targetGameObject = station, targetStr = Loc.Get("bench.open") };
        foreach (var item in CompanionTreatment.CarriedTreatmentItems(player))
        {
            var def = MedItems.Get(item.itemId);
            int amount = RefillAmount(item, def);
            if (amount <= 0) continue;
            menu.toolDataList_topside.Add(new ToolData
            {
                character = player,
                itemData = item,
                interactStr = def.GetName(),
                extraPropertys = new Il2CppStringArray(new[]
                {
                    $"{MedItems.GetPoints(item, def)}/{def.Capacity}",
                    Loc.Format("bench.refill", amount),
                }),
                onSelectToolAction = DelegateSupport.ConvertDelegate<ToolData.OnSelectToolDelegate>(
                    new Action<ToolData>(_ => CompleteRefill(player, item, def, station))),
            });
        }
        if (menu.toolDataList_topside.Count > 0) ToolSelectManager.instance.SelectTool_Player(menu);
        else Trauma.TraumaUi.NotifyKey("bench.no_kit");
    }

    private static void CompleteRefill(HumanCharacterController player, ItemData item, MedItems.Def def, GameObject station)
    {
        try
        {
            ToolSelectPanel.instance?.ClosePanel(false);
            if (!Refill(player, item, station)) return;
            Trauma.TraumaUi.NotifyKey("bench.refilled", MedItems.GetPoints(item, def), def.Capacity);
            GameController.instance?.RefreshInventoryPanels();
            ShortcutPanel.RefreshAllItemShortcutsIfExists();
            MedLogic.AfterChange();
        }
        catch (Exception e) { Plugin.Logger.LogError($"[MedicalBench] refill: {e}"); }
    }
}

[HarmonyPatch(typeof(CraftPanel), nameof(CraftPanel.OpenPanel))]
internal static class Patch_MedicalBenchRefillButton
{
    private static void Postfix(CraftPanel __instance)
    {
        try { MedicalBench.UpdateButton(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[MedicalBench] button: {e.Message}"); }
    }
}
