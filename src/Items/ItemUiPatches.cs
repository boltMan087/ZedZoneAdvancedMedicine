using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;
using static AdvancedMedicine.Trauma.TraumaState;

namespace AdvancedMedicine.Items;

internal static class ItemUiPatches
{
    /// <summary>Иконки аптечек, которые сейчас есть в UI. Пополняется из RefreshItemNumber.</summary>
    private static readonly List<BasicItemUI> Tracked = new();
    private static float _nextLabelUpdate;

    public static void Track(BasicItemUI ui)
    {
        foreach (var t in Tracked) if (t != null && !t.WasCollected && t.Pointer == ui.Pointer) return;
        Tracked.Add(ui);
    }

    /// <summary>Записать на иконку аптечки актуальный остаток очков.</summary>
    public static void SetLabel(BasicItemUI ui)
    {
        var item = ui.itemdata;
        var def = item != null ? MedItems.Get(item.itemId) : null;
        if (def == null || def.Kind != MedItems.Kind.Medkit) return;
        var t = ui.stackNumberText;
        if (t == null) return;
        string s = $"{MedItems.GetPoints(item, def)}/{def.Capacity}";
        if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        t.enabled = true;
        if (t.text != s) t.text = s;
    }

    /// <summary>Выбирает подходящий переносимый экземпляр предмета (для аптечек — начатый с наименьшим остатком &gt; 0).</summary>
    public static ItemData BestCarriedItem(HumanCharacterController c, int itemId)
    {
        if (c == null || c.characterData == null) return null;
        try
        {
            var list = BasicCharacterController.GetAllCarriedItemListById(c.characterData, itemId);
            if (list == null || list.Count == 0) return null;
            var def = MedItems.Get(itemId);
            if (def != null && def.Kind == MedItems.Kind.Medkit)
            {
                ItemData best = null;
                int bestPts = int.MaxValue;
                foreach (var it in list)
                {
                    if (it == null) continue;
                    int pts = MedItems.GetPoints(it, def);
                    if (pts <= 0) continue;
                    if (best == null || pts < bestPts) { best = it; bestPts = pts; }
                }
                if (best != null) return best;
            }
            foreach (var it in list) if (it != null) return it;
        }
        catch { }
        return null;
    }

    /// <summary>Обновить текст остатка очков на слоте хотбара, если в нём лежит аптечка.</summary>
    public static void SetShortcutLabel(ShortcutUI slot, HumanCharacterController c)
    {
        if (slot == null || slot.WasCollected || c == null) return;
        var sd = slot.shortcutData;
        if (sd == null || sd.actionType != ActionType.Item || sd.id <= 0) return;
        var def = MedItems.Get(sd.id);
        if (def == null || def.Kind != MedItems.Kind.Medkit) return;
        var best = BestCarriedItem(c, def.Id);
        if (best == null) return;
        var t = slot.numberText;
        if (t == null) return;
        string s = $"{MedItems.GetPoints(best, def)}/{def.Capacity}";
        if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        t.enabled = true;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.resizeTextForBestFit = true;
        t.resizeTextMinSize = 6;
        t.resizeTextMaxSize = 9;
        if (t.text != s) t.text = s;
    }

    /// <summary>Обновляет цифры на всех отслеживаемых иконках и слотах хотбара. Зовётся из тика и после лечения.</summary>
    public static void RefreshAllMedkitNumbers(bool force = true)
    {
        if (!force && Time.unscaledTime < _nextLabelUpdate) return;
        _nextLabelUpdate = Time.unscaledTime + 0.25f;
        for (int i = Tracked.Count - 1; i >= 0; i--)
        {
            var ui = Tracked[i];
            try
            {
                if (ui == null || ui.WasCollected || ui.itemdata == null || !MedItems.IsOurs(ui.itemdata.itemId))
                {
                    Tracked.RemoveAt(i);
                    continue;
                }
                SetLabel(ui);
            }
            catch { Tracked.RemoveAt(i); }
        }

        try
        {
            var sp = ShortcutPanel._instance;
            var c = LocalPlayer.Alive();
            if (sp != null && !sp.WasCollected && sp.grid != null && c != null)
            {
                var gridTr = sp.grid.transform;
                for (int i = 0; i < gridTr.childCount; i++)
                {
                    var slot = gridTr.GetChild(i)?.GetComponent<ShortcutUI>();
                    if (slot != null) SetShortcutLabel(slot, c);
                }
            }
        }
        catch { }
    }

    /// <summary>Наши предметы во всём, что несёт игрок (рюкзак, карманы, разгрузка).</summary>
    public static List<ItemData> OurItems(HumanCharacterController c)
    {
        var res = new List<ItemData>();
        foreach (var def in MedItems.Available)
        {
            try
            {
                var list = BasicCharacterController.GetAllCarriedItemListById(c.characterData, def.Id);
                if (list == null) continue;
                foreach (var it in list) if (it != null) res.Add(it);
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"[UI] carried {def.Id}: {e.Message}"); }
        }
        return res;
    }

    public static CharacterBodyPartUI FindPartUI(GameObject go)
    {
        if (go == null) return null;
        try { return go.GetComponentInParent<CharacterBodyPartUI>(); } catch { return null; }
    }
}

/// <summary>На иконке аптечки вместо количества — остаток очков «75/100».</summary>
[HarmonyPatch(typeof(BasicItemUI), nameof(BasicItemUI.RefreshItemNumber))]
internal static class Ui_MedkitNumber
{
    static void Postfix(BasicItemUI __instance)
    {
        try
        {
            var item = __instance.itemdata;
            var def = item != null ? MedItems.Get(item.itemId) : null;
            if (def == null || def.Kind != MedItems.Kind.Medkit) return;
            MedItems.EnsureSerial(item); // серийник ставим заранее, до того как игра сделает копию при использовании
            ItemUiPatches.Track(__instance);
            ItemUiPatches.SetLabel(__instance);
        }
        catch { }
    }
}

/// <summary>На иконке аптечки на панели быстрого доступа — остаток очков «75/100».</summary>
[HarmonyPatch(typeof(ShortcutUI), nameof(ShortcutUI.Refresh))]
internal static class Ui_ShortcutMedkitNumber
{
    static void Postfix(ShortcutUI __instance)
    {
        try
        {
            var c = LocalPlayer.Alive();
            if (c != null) ItemUiPatches.SetShortcutLabel(__instance, c);
        }
        catch { }
    }
}

/// <summary>Корутина ShortcutUI.SetIconImage перезаписывает numberText на следующем кадре — сразу возвращаем формат очков.</summary>
[HarmonyPatch(typeof(ShortcutUI._SetIconImage_d__10), "MoveNext")]
internal static class Ui_ShortcutMedkitIconCoroutine
{
    static void Postfix(ShortcutUI._SetIconImage_d__10 __instance)
    {
        try
        {
            var slot = __instance?.__4__this;
            var c = LocalPlayer.Alive();
            if (slot != null && c != null) ItemUiPatches.SetShortcutLabel(slot, c);
        }
        catch { }
    }
}

/// <summary>Перехватываем ванильный DropOn_Default при перетаскивании медицины или бинта на часть тела — лечим через анимацию в OnEndDrag.</summary>
[HarmonyPatch(typeof(BasicItemUI), "DropOn_Default")]
internal static class Ui_DropOnBodyPartIntercept
{
    static bool Prefix(BasicItemUI __instance, GameObject dropObj, ref bool __result)
    {
        try
        {
            if (Ui_DragOntoBody.PendingDrop.Item != null && Ui_DragOntoBody.PendingDrop.Frame == Time.frameCount)
            {
                __result = false;
                return false;
            }
            var item = __instance?.itemdata;
            if (item == null || dropObj == null) return true;
            var part = ItemUiPatches.FindPartUI(dropObj);
            if (part == null || !TraumaUi.IsLocal(part.bodyPartsPanel?.characterData)) return true;

            var def = MedItems.Get(item.itemId);
            bool isVanillaBandage = def == null && AidTreatUtil.IsBandageItem(item.itemId);
            if (def == null && !isVanillaBandage) return true;

            Ui_DragOntoBody.PendingDrop = new Ui_DragOntoBody.DragDropTarget
            {
                Frame = Time.frameCount,
                Item = item,
                Def = def,
                PartId = part.bodyPartId,
                IsVanillaBandage = isVanillaBandage,
                SourceInventory = __instance.inventoryPanel?.inventoryData
            };
            __result = false;
            return false;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[UI] drop intercept {e}"); return true; }
    }
}

/// <summary>Перетаскивание нашего предмета или бинта на часть тела на силуэте запускает анимированное лечение.</summary>
[HarmonyPatch(typeof(BasicItemUI), nameof(BasicItemUI.OnEndDrag))]
internal static class Ui_DragOntoBody
{
    public struct DragDropTarget
    {
        public int Frame;
        public ItemData Item;
        public MedItems.Def Def;
        public int PartId;
        public bool IsVanillaBandage;
        public InventoryData SourceInventory;
    }

    public static DragDropTarget PendingDrop;

    public struct DragFallback
    {
        public ItemData Item;
        public InventoryData SourceInventory;
    }

    static void Prefix(BasicItemUI __instance, out DragFallback __state)
    {
        PendingDrop = default;
        __state = new DragFallback
        {
            Item = __instance?.itemdata,
            SourceInventory = __instance?.inventoryPanel?.inventoryData
        };
    }

    static void Postfix(PointerEventData eventData, DragFallback __state)
    {
        try
        {
            DragDropTarget target = PendingDrop.Item != null && PendingDrop.Frame == Time.frameCount
                ? PendingDrop
                : FindFallbackTarget(__state, eventData);
            PendingDrop = default;
            if (target.Item == null) return;

            var c = LocalPlayer.Alive();
            if (c == null) return;

            if (target.Def != null)
                MedLogic.StartUse(c, target.Item, target.Def, target.Def.Kind == MedItems.Kind.Painkiller ? -1 : target.PartId, target.SourceInventory);
            else if (target.IsVanillaBandage)
                MedLogic.StartVanillaBandageUse(c, target.Item, target.PartId, target.SourceInventory);
        }
        catch (Exception e) { Plugin.Logger.LogError($"[UI] drag {e}"); }
    }

    private static DragDropTarget FindFallbackTarget(DragFallback fb, PointerEventData eventData)
    {
        if (fb.Item == null || eventData == null) return default;
        var def = MedItems.Get(fb.Item.itemId);
        bool isVanillaBandage = def == null && AidTreatUtil.IsBandageItem(fb.Item.itemId);
        if (def == null && !isVanillaBandage) return default;

        CharacterBodyPartUI part = ItemUiPatches.FindPartUI(eventData.pointerCurrentRaycast.gameObject)
                                   ?? ItemUiPatches.FindPartUI(eventData.pointerEnter);
        if (part == null && eventData.hovered != null)
            foreach (var go in eventData.hovered)
                if ((part = ItemUiPatches.FindPartUI(go)) != null) break;
        if (part == null || !TraumaUi.IsLocal(part.bodyPartsPanel?.characterData)) return default;

        return new DragDropTarget
        {
            Frame = Time.frameCount,
            Item = fb.Item,
            Def = def,
            PartId = part.bodyPartId,
            IsVanillaBandage = isVanillaBandage,
            SourceInventory = fb.SourceInventory
        };
    }
}

/// <summary>Use the native scrolling item selector for local limb treatment.</summary>
internal static class Ui_BodyPartMenu
{
    private static ToolSelectData _openMenu;
    private static CharacterBodyPartUI _origin;

    internal static CharacterBodyPartUI Origin(ToolSelectPanel panel) =>
        panel != null && panel.gameObject.activeInHierarchy && _openMenu != null &&
        panel.toolSelectData?.Pointer == _openMenu.Pointer && _origin != null && !_origin.WasCollected
            ? _origin : null;

    internal static void Open(CharacterBodyPartUI part, ToolSelectData menu)
    {
        _openMenu = menu;
        _origin = part;
        ToolSelectManager.instance.SelectTool_Player(menu);
    }

    internal static ToolSelectData Build(CharacterBodyPartUI part, HumanCharacterController player)
    {
        int id = part.bodyPartId;
        var wound = player.characterData?.bodypartsData?.GetBodyPartDataByID(id);
        var menu = new ToolSelectData
        {
            // ToolSelectPanel projects this through the world camera. A UI transform
            // sends the card off screen; keep limb identity separate from the world anchor.
            targetGameObject = player.gameObject,
            targetIconSprite = player.GetAuthoredHeadSprite(),
            targetStr = wound != null ? TraumaUi.PartName(wound) : Loc.Part(id),
        };
        if (wound == null || id < 0 || id >= Count) return menu;
        Loc.EnsureLanguage(player);

        // One row per type; prefer a started, non-empty medkit.
        var best = new Dictionary<int, ItemData>();
        foreach (var item in CompanionTreatment.CarriedTreatmentItems(player))
        {
            var def = MedItems.Get(item.itemId);
            bool usable = def != null
                ? def.LimbTarget && MedLogic.CanApplyToPart(player, item, def, id, out _, out _)
                : wound.isWounded && wound.bandageData == null && AidTreatUtil.IsBandageItem(item.itemId);
            if (!usable) continue;
            if (!best.TryGetValue(item.itemId, out var current) ||
                (def?.Kind == MedItems.Kind.Medkit && MedItems.GetPoints(item, def) < MedItems.GetPoints(current, def)))
                best[item.itemId] = item;
        }
        foreach (var item in best.Values)
        {
            var def = MedItems.Get(item.itemId);
            string stock = def?.Kind == MedItems.Kind.Medkit
                ? $"{MedItems.GetPoints(item, def)}/{def.Capacity}" : $"×{item.itemNumberFloat:0}";
            string preview = def != null ? MedLogic.DescribePartUse(player, item, def, id) : null;
            menu.toolDataList_topside.Add(new ToolData
            {
                character = player,
                itemData = item,
                interactStr = def?.GetName() ?? item.GetItemName(),
                extraPropertys = new Il2CppStringArray(preview == null ? new[] { stock } : new[] { stock, preview }),
                onSelectToolAction = DelegateSupport.ConvertDelegate<ToolData.OnSelectToolDelegate>(
                    new Action<ToolData>(_ =>
                    {
                        ToolSelectPanel.instance?.ClosePanel(false);
                        if (!TraumaUi.IsLocal(part.bodyPartsPanel?.characterData)) return;
                        if (def != null) MedLogic.StartUse(player, item, def, id);
                        else MedLogic.StartVanillaBandageUse(player, item, id);
                    })),
            });
        }
        // Keep native bandage removal, without a second generic treatment submenu.
        if (wound.bandageData != null)
            menu.toolDataList_rightside.Add(new ToolData
            {
                character = player,
                interactStr = Loc.Get("med.remove_bandage"),
                onSelectToolAction = DelegateSupport.ConvertDelegate<ToolData.OnSelectToolDelegate>(
                    new Action<ToolData>(_ =>
                    {
                        ToolSelectPanel.instance?.ClosePanel(false);
                        if (TraumaUi.IsLocal(part.bodyPartsPanel?.characterData) && wound.bandageData != null)
                            part.RemoveBandageButtonOnClick();
                    })),
            });
        return menu;
    }
}

[HarmonyPatch(typeof(CharacterBodyPartUI), nameof(CharacterBodyPartUI.OnPointerClick))]
internal static class Ui_BodyPartClick
{
    static bool Prefix(CharacterBodyPartUI __instance, PointerEventData eventData)
    {
        if (!TraumaUi.IsLocal(__instance.bodyPartsPanel?.characterData)) return true;
        if (eventData != null && eventData.button != PointerEventData.InputButton.Left) return false;
        if (!__instance.isInteractable) return false;
        try
        {
            var panel = ToolSelectPanel.instance;
            var tools = ToolSelectManager.instance;
            var player = LocalPlayer.Alive();
            if (panel == null || tools == null || player == null) return true;
            if (Ui_BodyPartMenu.Origin(panel)?.Pointer == __instance.Pointer)
            {
                panel.ClosePanel(false);
                return false;
            }
            var menu = Ui_BodyPartMenu.Build(__instance, player);
            panel.ClosePanel(false);
            ButtonsPanel.instance?.ClosePanel();
            if (menu.toolDataList_topside.Count + menu.toolDataList_rightside.Count > 0)
                Ui_BodyPartMenu.Open(__instance, menu);
            return false;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[UI] limb menu {e}"); return true; }
    }
}

/// <summary>Keep the full forecast in the native hover tooltip instead of enlarging every row.</summary>
[HarmonyPatch(typeof(ToolSelectUI), nameof(ToolSelectUI.OnPointerEnter))]
internal static class Ui_TreatmentTooltip
{
    static void Postfix(ToolSelectUI __instance)
    {
        try
        {
            var panel = ToolSelectPanel.instance;
            var part = Ui_BodyPartMenu.Origin(panel);
            if (panel == null || !panel.gameObject.activeInHierarchy ||
                part == null || !TraumaUi.IsLocal(part.bodyPartsPanel?.characterData)) return;
            var tool = __instance.toolData;
            if (tool?.itemData == null || tool.extraPropertys == null) return;
            string text = tool.interactStr;
            foreach (string detail in tool.extraPropertys)
                if (!string.IsNullOrEmpty(detail)) text += "\n" + detail;
            DescriptionTipPanel.instance?.ShowDescription(__instance.GetComponent<RectTransform>(), text);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[UI] treatment tooltip: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(ToolSelectUI), nameof(ToolSelectUI.OnPointerExit))]
internal static class Ui_TreatmentTooltipExit
{
    static void Postfix(ToolSelectUI __instance) =>
        DescriptionTipPanel.CloseIfTarget(__instance.GetComponent<RectTransform>());
}
