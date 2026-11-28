using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace AdvancedMedicine.Items;

/// <summary>Регистрация предметов сразу после загрузки ванильных.</summary>
[HarmonyPatch(typeof(ItemManager), nameof(ItemManager.Init))]
internal static class Patch_ItemManagerInit
{
    static void Postfix()
    {
        try { MedItems.RegisterAll(); }
        catch (Exception e) { Plugin.Logger.LogError($"[Items] init {e}"); }
    }
}

[HarmonyPatch(typeof(ItemCodexIndex), nameof(ItemCodexIndex.IsCollected))]
internal static class Patch_ItemCodexIsCollected
{
    static void Postfix(ItemAttr attr, ref bool __result)
    {
        if (__result || attr == null || attr.modGuid != MedItems.ModGuid) return;
        __result = MedItems.IsOurs(attr.itemId) && !attr.isMissingMod && !attr.hiddenItem &&
            !ItemManager.IsChannelDisabledItem(attr);
    }
}

[HarmonyPatch(typeof(ItemCodexIndex), nameof(ItemCodexIndex.Build))]
internal static class Patch_ItemCodexBuild
{
    private record struct Catalog(ItemManager Manager, Il2CppSystem.Collections.Generic.List<ItemAttr> Items);

    static void Prefix(out Catalog __state)
    {
        __state = default;
        var manager = ItemManager.instance;
        var items = manager?.itemList;
        if (items == null) return;

        // The Codex builds from itemList, which can omit code-registered items still in itemAttrDic.
        Il2CppSystem.Collections.Generic.List<ItemAttr> expanded = null;
        foreach (var def in MedItems.Available)
        {
            if (def.Id < 100000) continue;
            var attr = manager.FindItemAttrById(def.Id);
            if (attr == null || attr.modGuid != MedItems.ModGuid || items.Contains(attr)) continue;
            if (expanded == null)
            {
                expanded = new Il2CppSystem.Collections.Generic.List<ItemAttr>(items.Count + MedItems.All.Count);
                foreach (var item in items) expanded.Add(item);
            }
            expanded.Add(attr);
        }

        if (expanded == null) return;
        __state = new Catalog(manager, items);
        manager.itemList = expanded;
    }

    static void Finalizer(Catalog __state)
    {
        if (__state.Manager != null) __state.Manager.itemList = __state.Items;
    }
}

[HarmonyPatch(typeof(ItemCodexIndex), nameof(ItemCodexIndex.BuildFromItems))]
internal static class Patch_ItemCodexRecipes
{
    static void Postfix()
    {
        var manager = ItemManager.instance;
        if (manager == null) return;

        // The native recipe pass skips mod items even when their cards are in the index.
        foreach (var def in MedItems.Available)
        {
            if (def.Recipe == null) continue;
            var attr = manager.FindItemAttrById(def.Id);
            var recipes = attr?.recipeDataAry;
            if (attr == null || attr.modGuid != MedItems.ModGuid || recipes == null) continue;
            var entry = ItemCodexIndex.Find(def.Id);
            if (entry == null) continue;

            foreach (var recipe in recipes)
            {
                var ingredients = recipe?.recipeItems;
                if (ingredients == null || ingredients.Count == 0 || manager.IsChannelDisabledRecipe(recipe)) continue;
                if (HasRecipe(entry, recipe)) continue;

                entry.sources.Add(new CodexLine { kind = CodexLineKind.Craft, recipe = recipe });
                foreach (var ingredient in ingredients)
                {
                    if (ingredient == null) continue;
                    ItemCodexIndex.AddRef(ingredient.itemId, ItemCodexIndex.Section.Uses, CodexLineKind.UseCraft, def.Id);
                    var alternatives = recipe.GetAcceptedItemIds(ingredient);
                    if (alternatives == null) continue;
                    foreach (int id in alternatives)
                        ItemCodexIndex.AddRef(id, ItemCodexIndex.Section.Uses, CodexLineKind.UseCraft, def.Id);
                }
            }
        }
    }

    private static bool HasRecipe(CodexEntry entry, RecipeData recipe)
    {
        foreach (var source in entry.sources)
            if (source?.kind == CodexLineKind.Craft && source.recipe?.Pointer == recipe.Pointer) return true;
        return false;
    }
}

/// <summary>Наши предметы (кроме обезболивающего) появляются в ванильном списке «Перевязать».</summary>
[HarmonyPatch(typeof(AidTreatUtil), nameof(AidTreatUtil.IsBandageItem))]
internal static class Patch_IsBandageItem
{
    static void Postfix(int m_itemId, ref bool __result)
    {
        if (__result) return;
        var def = MedItems.Get(m_itemId);
        if (def != null && def.LimbTarget) __result = true;
    }
}

/// <summary>Наши предметы (включая морфин) считаются медицинскими расходниками в UseFood (звук, без таймера еды).</summary>
[HarmonyPatch(typeof(AidTreatUtil), nameof(AidTreatUtil.IsMedicalConsumable))]
internal static class Patch_IsMedicalConsumable
{
    static void Postfix(int m_itemId, ref bool __result)
    {
        if (!__result && MedItems.IsOurs(m_itemId)) __result = true;
    }
}

/// <summary>Если бинт запущен с выбором части тела (перетаскивание / хотбар) — перевязываем именно её.</summary>
[HarmonyPatch(typeof(AidTreatUtil), nameof(AidTreatUtil.FindBandageTargetPart))]
internal static class Patch_FindBandageTargetPart
{
    static void Postfix(CharacterData m_characterData, ref CharacterBodyPartData __result)
    {
        try
        {
            if (MedLogic.ActiveVanillaBandagePartId < 0 || !Trauma.TraumaUi.IsLocal(m_characterData)) return;
            var d = m_characterData?.bodypartsData?.GetBodyPartDataByID(MedLogic.ActiveVanillaBandagePartId);
            if (d != null) __result = d;
            MedLogic.ClearPendingVanillaBandage();
        }
        catch { }
    }
}

/// <summary>Сбрасываем выбранную часть тела, если анимация лечения отменена.</summary>
[HarmonyPatch(typeof(CharacterActionManager), "OnUseFoodCancel")]
internal static class Patch_OnUseFoodCancel_ClearTarget
{
    static void Postfix(CharacterActionData m_characterActionData)
    {
        try
        {
            if (m_characterActionData != null && LocalPlayer.Is(m_characterActionData.character))
                MedLogic.ClearPendingVanillaBandage();
        }
        catch { }
    }
}

/// <summary>Выбор нашего предмета или бинта в ванильном списке «Перевязать» на части тела — запускаем анимацию.</summary>
[HarmonyPatch(typeof(CharacterBodyPartUI), "OnSelectBandageTool")]
internal static class Patch_SelectBandageTool
{
    public static int HandledFrame = -1;

    static bool Prefix(CharacterBodyPartUI __instance, ToolData toolData)
    {
        try
        {
            var item = toolData?.itemData;
            if (item == null) return true;
            var def = MedItems.Get(item.itemId);
            bool isVanillaBandage = def == null && AidTreatUtil.IsBandageItem(item.itemId);
            if (def == null && !isVanillaBandage) return true;

            var c = LocalPlayer.Alive();
            if (c == null || !Trauma.TraumaUi.IsLocal(__instance.bodyPartsPanel?.characterData)) return true;

            ToolSelectPanel.instance?.ClosePanel(false);
            HandledFrame = Time.frameCount;
            if (def != null) MedLogic.StartUse(c, item, def, __instance.bodyPartId);
            else MedLogic.StartVanillaBandageUse(c, item, __instance.bodyPartId);
            return false;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Items] select tool {e}"); return true; }
    }
}

/// <summary>Если игра всё же дошла до UseBandage с нашим предметом — не даём повесить его как ванильный бинт.</summary>
[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.UseBandage))]
internal static class Patch_UseBandage_OurItems
{
    [HarmonyPriority(Priority.First)]
    static bool Prefix(HumanCharacterController __instance, CharacterBodyPartData bodyPartData, ItemData m_bandageData)
    {
        try
        {
            var def = m_bandageData != null ? MedItems.Get(m_bandageData.itemId) : null;
            if (def == null) return true;
            if (Patch_SelectBandageTool.HandledFrame == Time.frameCount || MedLogic.SettledFrame == Time.frameCount)
                return false;
            if (!LocalPlayer.Is(__instance) || bodyPartData == null) return false;
            MedLogic.StartUse(__instance, m_bandageData, def, bodyPartData.bodyPartId);
            return false;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Items] UseBandage {e}"); return true; }
    }
}

/// <summary>
/// Двойной клик / «использовать» по ячейке инвентаря. Запоминаем настоящий ItemData из ячейки,
/// чтобы списывать очки именно с него, а не с временной копии.
/// </summary>
[HarmonyPatch(typeof(BasicItemUI), "UseItem_Food")]
internal static class Patch_UseItemFoodSource
{
    private static ItemData _item;
    private static InventoryData _sourceInventory;
    private static int _frame = -1;

    static void Prefix(BasicItemUI __instance)
    {
        var it = __instance?.itemdata;
        if (it != null && MedItems.IsOurs(it.itemId))
        {
            _item = it;
            _sourceInventory = __instance.inventoryPanel?.inventoryData;
            _frame = Time.frameCount;
        }
    }

    /// <summary>Вернуть запомненный предмет, если он того же вида и запомнен недавно (UseFood может прийти через пару кадров).</summary>
    public static ItemData Take(int itemId, out InventoryData sourceInventory)
    {
        var it = _item;
        sourceInventory = _sourceInventory;
        _item = null;
        _sourceInventory = null;
        if (it == null || it.itemId != itemId || Time.frameCount - _frame > 120) return null;
        return it;
    }
}

/// <summary>
/// Использование медицины через UseFood: перед стартом анимации проверяем применимость,
/// а само лечение и списание очков/предмета выполняем в колбэке по окончании анимации.
/// </summary>
[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.UseFood))]
internal static class Patch_UseFood_OurItems
{
    [HarmonyPriority(Priority.First)]
    static bool Prefix(HumanCharacterController __instance, ItemData m_itemdata, ref Il2CppSystem.Func<bool> consumeFood)
    {
        try
        {
            var def = m_itemdata != null ? MedItems.Get(m_itemdata.itemId) : null;
            if (def == null)
            {
                if (LocalPlayer.Is(__instance) && MedLogic.ActiveVanillaBandageStartFrame != Time.frameCount)
                    MedLogic.ClearPendingVanillaBandage();
                return true;
            }
            if (!LocalPlayer.Is(__instance))
            {
                // Сетевая «кукла» другого игрока: лечение считается у него на машине
                if (__instance.isNetPuppet) return false;
                if (NpcLoot.IsClient()) return false;
                if (__instance.GetCachedGOAPAgent()?.IsPlayerTeammate() == true) return false;
                // NPC (бандит, выживший): упрощённое лечение, ванильная анимация
                var npcFood = ItemManager.instance?.GetItemAttrById(m_itemdata.itemId)?.TryCast<ItemAttr_Food>();
                if (npcFood != null) npcFood.hp = 0f; // сбрасываем временный вес из GOAPAction_HealSelf, чтобы ваниль не лечила повторно
                var npc = __instance;
                var npcConsume = consumeFood;
                bool npcSettled = false;
                consumeFood = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(new Func<bool>(() =>
                {
                    if (npcSettled) return false;
                    npcSettled = true;
                    try
                    {
                        if (npc == null || npc.WasCollected || npc.Pointer == IntPtr.Zero) return false;
                        var npcItem = MedLogic.FindAvailableItem(npc, m_itemdata, null);
                        if (npcItem == null) return false;
                        var res = MedLogic.ApplyNpc(npc, npcItem, def,
                            () => npcConsume != null ? npcConsume.Invoke() : MedLogic.ConsumeOne(npc, npcItem));
                        return res.Used;
                    }
                    catch (Exception e) { Plugin.Logger.LogError($"[NPC] settle UseFood {e}"); return false; }
                }));
                return true;
            }

            MedLogic.TakePendingTarget(m_itemdata.itemId, out var pendingItem, out int targetPartId, out var sourceInventory);
            var real = pendingItem ?? Patch_UseItemFoodSource.Take(m_itemdata.itemId, out sourceInventory) ?? m_itemdata;
            int partId = pendingItem != null ? targetPartId : -1;

            bool canUse = partId >= 0
                ? MedLogic.CanApplyToPart(__instance, real, def, partId, out var failKey, out var failArgs)
                : MedLogic.CanApplyAuto(__instance, real, def, out failKey, out failArgs);
            if (!canUse)
            {
                if (!string.IsNullOrEmpty(failKey)) Trauma.TraumaUi.NotifyKey(failKey, failArgs);
                return false;
            }

            var targetChar = __instance;
            var origConsume = consumeFood;
            bool settled = false;
            consumeFood = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(new Func<bool>(() =>
            {
                if (settled) return false;
                settled = true;
                try
                {
                    if (targetChar == null || targetChar.WasCollected || targetChar.Pointer == IntPtr.Zero || targetChar.hp <= 0f) return false;
                    var available = MedLogic.FindAvailableItem(targetChar, real, sourceInventory);
                    if (available == null) return false;
                    MedLogic.SettledFrame = Time.frameCount;
                    var res = MedLogic.SettleUse(targetChar, available, def, partId,
                        () => origConsume != null ? origConsume.Invoke() : MedLogic.ConsumeOne(targetChar, available, sourceInventory));
                    if (res.Consumed)
                    {
                        if (ShortcutManager.instance != null && ShortcutManager.instance.IsSelectedShortcutItem(real.itemId))
                            ShortcutManager.instance.OnRemoveItem();
                    }
                    MedLogic.AfterChange();
                    ShortcutPanel.RefreshAllItemShortcutsIfExists();
                    return res.Used;
                }
                catch (Exception ex)
                {
                    Plugin.Logger.LogError($"[Items] settle UseFood {ex}");
                    return false;
                }
            }));

            return true;                           // ванильная анимация/звук; эффекты еды у наших предметов нулевые
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Items] UseFood {e}"); return true; }
    }
}
