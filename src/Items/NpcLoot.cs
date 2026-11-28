using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using AdvancedMedicine.Core;

namespace AdvancedMedicine.Items;

/// <summary>Host-only medical loot budgets. Only fresh generation is changed.</summary>
internal static class NpcLoot
{
    private const string NpcKey = "zzMedLootBudget1";
    private const string CorpseKey = "zzMedCorpseBudget1";
    private const string ItemKey = "zzMedFound1";

    public static bool IsClient()
    {
        try { return ZedZone.Net.NetworkManager.isClient; }
        catch { return true; } // Cannot establish authority: do not mutate loot.
    }

    public static bool IsMedicalId(int id) => id is 220 or 221 or 222 or 223 or 234 or 273 or 620 || MedItems.Get(id) != null;

    public static void IntegrateWithVanillaLists()
    {
        try
        {
            // Keep the native medical pool size; mod variants replace already generated slots.
            if (GameConfigs.medicalLootItemIds != null)
                GameConfigs.medicalLootItemIds = new Il2CppStructArray<int>(
                    GameConfigs.medicalLootItemIds.ToArray().Where(id => id < 100000 || !MedItems.IsOurs(id)).ToArray());
            if (GOAPAgent.healingItemIDs != null)
                foreach (var d in MedItems.Available)
                    if (d.Kind is MedItems.Kind.Medkit or MedItems.Kind.Tourniquet or MedItems.Kind.Hemostatic)
                        if (!GOAPAgent.healingItemIDs.Contains(d.Id)) GOAPAgent.healingItemIDs.Add(d.Id);
            ItemManager.instance?.InitializeLootTable();
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Loot] integrate: {e}"); }
    }

    private static bool HasMark(Il2CppSystem.Collections.Generic.List<KeyValueDataPair> pairs, string key)
    {
        if (pairs != null)
            foreach (var kv in pairs) if (kv != null && kv.key == key) return true;
        return false;
    }

    private static void MarkCharacter(CharacterData cd, string key)
    {
        cd.propertyPairs ??= new Il2CppSystem.Collections.Generic.List<KeyValueDataPair>();
        cd.propertyPairs.Add(new KeyValueDataPair { key = key, value = "1" });
    }

    private static void MarkItem(ItemData item)
    {
        item.itemPropertyPairs ??= new Il2CppSystem.Collections.Generic.List<KeyValueDataPair>();
        if (!HasMark(item.itemPropertyPairs, ItemKey))
            item.itemPropertyPairs.Add(new KeyValueDataPair { key = ItemKey, value = "1" });
    }

    public static void InitFoundMedkit(ItemData item)
    {
        var def = item != null ? MedItems.Get(item.itemId) : null;
        if (def == null || def.Kind != MedItems.Kind.Medkit || HasMark(item.itemPropertyPairs, "zzMedPts")) return;
        MedItems.SetPoints(item, def, LootRules.FoundPoints(def.Capacity, UnityEngine.Random.value));
    }

    private static ItemData CreateMedical(MedicalSource source)
    {
        var im = ItemManager.instance;
        int id = LootRules.Pick(source, UnityEngine.Random.value);
        var attr = im?.GetItemAttrById(id);
        if (id >= 100000 && (!MedItems.IsOurs(id) || attr?.modGuid != MedItems.ModGuid))
            attr = im?.GetItemAttrById(AidTreatUtil.itemIdBandage);
        var item = attr != null ? im.GetRandomDataByAttr(attr, false, false) : null;
        if (item == null) return null;
        item.itemNumberFloat = 1f;
        InitFoundMedkit(item);
        MarkItem(item);
        return item;
    }

    public static void ProcessContainer(InventoryData inv, string name = null)
    {
        if (IsClient() || inv?.itemList == null) return;
        // Iterate a snapshot: base/derived generation hooks can both run. Per-item marks
        // make substitution and resource initialization idempotent across those calls.
        foreach (var original in inv.itemList.ToArray())
        {
            if (original == null || !IsMedicalId(original.itemId) || HasMark(original.itemPropertyPairs, ItemKey)) continue;
            MarkItem(original);
            InitFoundMedkit(original);
            // Exactly one replacement for one original slot; no new medical rolls.
            if (UnityEngine.Random.value >= LootRules.ContainerReplacementChance) continue;
            var source = LootRules.ZombieSource(name, null) == MedicalSource.MilitaryZombie
                ? MedicalSource.MilitaryContainer : MedicalSource.Container;
            var replacement = CreateMedical(source);
            if (replacement == null || !inv.RemoveItem(original, false)) continue;
            if (!inv.TryAddItem(replacement))
            {
                // Original placement is still valid. Restore exactly, even if a larger
                // replacement did not fit the container's feature/size constraints.
                inv.itemList.Add(original);
                inv.SetOccupyDataDirty();
                inv.RefreshTotalItemWeight();
            }
        }
    }

    internal static List<ItemData> CarriedMedicine(CharacterData cd)
    {
        var result = new List<ItemData>();
        var seen = new HashSet<IntPtr>();
        var all = BasicCharacterController.GetAllCarriedItemListByType(cd, ItemType.Food);
        if (all != null)
            foreach (var item in all)
                if (item != null && IsMedicalId(item.itemId) && seen.Add(item.Pointer)) result.Add(item);
        // Healing smoke is not Food, but belongs to the same medical budget.
        var smoke = BasicCharacterController.GetAllCarriedItemListById(cd, 620);
        if (smoke != null)
            foreach (var item in smoke) if (item != null && seen.Add(item.Pointer)) result.Add(item);
        return result;
    }

    public static bool HasExistingMedicine(CharacterData cd) => cd != null && CarriedMedicine(cd).Count > 0;

    private static bool TryAddItemToNpc(CharacterData cd, ItemData item)
    {
        var eq = cd.characterEquipmentData;
        if (eq?.torseItemList != null)
            foreach (var slot in eq.torseItemList) if (slot?.inventoryData?.TryAddItem(item) == true) return true;
        if (eq?.legItemList != null)
            foreach (var slot in eq.legItemList) if (slot?.inventoryData?.TryAddItem(item) == true) return true;
        return eq?.backpackItemData?.inventoryData?.TryAddItem(item) == true ||
            eq?.torseItemData?.inventoryData?.TryAddItem(item) == true ||
            eq?.legItemData?.inventoryData?.TryAddItem(item) == true ||
            cd.inventoryData?.TryAddItem(item) == true;
    }

    public static void GiveNpcItems(CharacterData cd, bool bandit, bool preserveExisting)
    {
        if (cd == null || IsClient() || HasMark(cd.propertyPairs, NpcKey)) return;
        // Existing NPC inventories are never culled when migrating an old save.
        MarkCharacter(cd, NpcKey); // Also persist a failed roll / lack of space.
        if (preserveExisting) return;
        foreach (var item in CarriedMedicine(cd))
        {
            var owner = BasicCharacterController.FindCarriedOwnerInventoryData(cd, item);
            if (owner == null || !owner.RemoveItem(item)) return; // No additive fallback.
        }
        var source = bandit ? MedicalSource.Bandit : MedicalSource.Survivor;
        if (UnityEngine.Random.value >= LootRules.Chance(source)) return;
        var selected = CreateMedical(source);
        if (selected != null) TryAddItemToNpc(cd, selected);
    }

    public static void ProcessZombie(CharacterData cd, MonsterAttr attr, InventoryData inv)
    {
        if (cd == null || inv?.itemList == null || IsClient() || HasMark(cd.propertyPairs, CorpseKey)) return;
        MarkCharacter(cd, CorpseKey);
        // Replace native medicine rather than stacking a second drop on top of it.
        foreach (var item in inv.itemList.ToArray())
            if (item != null && IsMedicalId(item.itemId) && !inv.RemoveItem(item)) return;
        var source = LootRules.ZombieSource(attr?.monsterName_English, attr?.prefabName);
        float scale = Mathf.Max(0f, GameConfigs.medicalDropFloat);
        if (UnityEngine.Random.value >= LootRules.Chance(source, scale)) return;
        var selected = CreateMedical(source);
        if (selected != null) inv.TryAddItem(selected);
    }
}

[HarmonyPatch(typeof(GOAPNPCManager), "OfflineUseItem")]
internal static class Patch_OfflineNpcMedkit
{
    static bool Prefix(GOAPNPCData npcData, ItemData itemData)
    {
        if (itemData == null || itemData.itemId != AidTreatUtil.itemIdFirstAidKit ||
            MedItems.Get(itemData.itemId) is not { Kind: MedItems.Kind.Medkit } def)
            return true;
        if (NpcLoot.IsClient()) return false;
        try
        {
            var character = npcData?.characterData;
            if (character?.characterStatusData == null) return false;
            var items = BasicCharacterController.GetAllCarriedItemListById(character, itemData.itemId);
            ItemData carried = null;
            if (items != null)
                foreach (var item in items)
                    if (item != null && item.Pointer == itemData.Pointer)
                    {
                        carried = item;
                        break;
                    }

            float health = npcData.health;
            float maximum = npcData.maxHealth;
            float hpPerPoint = Trauma.TraumaConfig.MedkitGlobalHpPerPoint.Value;
            // The native zero-health recovery branch passes a newly generated kit, outside the inventory.
            if (!float.IsFinite(health) || !float.IsFinite(maximum) || !float.IsFinite(hpPerPoint) ||
                hpPerPoint <= 0f || health >= maximum || (carried == null && health > 0f)) return false;

            int points = MedItems.GetPoints(carried ?? itemData, def);
            int spent = Mathf.CeilToInt(Mathf.Min(points, (maximum - health) / hpPerPoint));
            if (spent <= 0) return false;
            if (carried != null)
            {
                if (spent < points) MedItems.SetPoints(carried, def, points - spent, character);
                else if (!BasicCharacterController.ConsumeOneItemFromCharacter(character, carried, true)) return false;
            }
            npcData.health = Mathf.Min(maximum, health + spent * hpPerPoint);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[NPC] offline medkit: {e.Message}"); }
        return false;
    }
}

[HarmonyPatch(typeof(GameConfigs), nameof(GameConfigs.IsMedicalLootItem))]
internal static class Patch_IsMedicalLootItem
{
    static void Postfix(ItemAttr m_attr, ref bool __result)
    {
        if (__result || m_attr == null) return;
        var d = MedItems.Get(m_attr.itemId);
        if (d != null && d.MedicalLoot) __result = true;
    }
}

// Post-generation substitution preserves the native medical-slot count, regardless
// of whether the native specify list uses independent probabilities or weights.
[HarmonyPatch(typeof(TerrainObject_Furniture_Inventory), nameof(TerrainObject_Furniture_Inventory.GenerateLootItems))]
internal static class Patch_FurnitureGenerateLoot
{
    static void Postfix(TerrainObject_Furniture_Inventory __instance, InventoryData m_inventoryData)
    {
        try { NpcLoot.ProcessContainer(m_inventoryData, __instance?.name); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] furniture: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(TerrainObject_Furniture_Inventory_Shelf), nameof(TerrainObject_Furniture_Inventory_Shelf.GenerateLootItems))]
internal static class Patch_ShelfGenerateLoot
{
    static void Postfix(TerrainObject_Furniture_Inventory_Shelf __instance, InventoryData m_inventoryData)
    {
        try { NpcLoot.ProcessContainer(m_inventoryData, __instance?.name); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] shelf: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(TerrainObject_Production_Fridge), nameof(TerrainObject_Production_Fridge.GenerateLootItems))]
internal static class Patch_FridgeGenerateLoot
{
    static void Postfix(TerrainObject_Production_Fridge __instance, InventoryData m_inventoryData)
    {
        try { NpcLoot.ProcessContainer(m_inventoryData, __instance?.name); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] fridge: {e.Message}"); }
    }
}

/// <summary>Initialize loose/general native loot too, without affecting crafting or existing kits.</summary>
[HarmonyPatch]
internal static class Patch_GeneratedLootMedkitPoints
{
    static IEnumerable<MethodBase> TargetMethods() => typeof(ItemManager)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        .Where(m => m.Name.StartsWith("GetRandomLootItemData", StringComparison.Ordinal) && m.ReturnType == typeof(ItemData));

    static void Postfix(ItemData __result)
    {
        if (NpcLoot.IsClient()) return;
        try { NpcLoot.InitFoundMedkit(__result); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] generated medkit: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(BasicCharacterController), "CreateCharacterLootObject")]
internal static class Patch_CharacterCorpseLoot
{
    static void Postfix(BasicCharacterController __instance, CharacterLootObject __result)
    {
        if (NpcLoot.IsClient() || __instance?.TryCast<ZombieController>() == null) return;
        try { NpcLoot.ProcessZombie(__instance.characterData, __result?.attr, __result?.inventoryData); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] corpse: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(GOAPAgent_Looter), "InitLooterItems")]
internal static class Patch_LooterItems
{
    static CharacterData Data(GOAPAgent_Looter agent) => agent.humanCharacter?.characterData ?? agent.character?.characterData;
    static void Prefix(GOAPAgent_Looter __instance, out bool __state)
    {
        __state = true;
        if (NpcLoot.IsClient()) return;
        try { __state = __instance.npcData?.npcSavedFlag == true || NpcLoot.HasExistingMedicine(Data(__instance)); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] looter pre: {e.Message}"); }
    }
    static void Postfix(GOAPAgent_Looter __instance, bool __state)
    {
        try { NpcLoot.GiveNpcItems(Data(__instance), true, __state); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] looter: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(GOAPNPCManager), nameof(GOAPNPCManager.InitNPC))]
internal static class Patch_InitNpc
{
    static void Prefix(GOAPNPCData npcData, out bool __state)
    {
        __state = true;
        if (NpcLoot.IsClient() || npcData == null) return;
        try { __state = npcData.npcSavedFlag || NpcLoot.HasExistingMedicine(npcData.characterData); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] survivor pre: {e.Message}"); }
    }
    static void Postfix(GOAPNPCData npcData, bool __state)
    {
        try
        {
            if (npcData == null || npcData.isBandit || npcData.agentCache?.TryCast<GOAPAgent_Looter>() != null) return;
            NpcLoot.GiveNpcItems(npcData.characterData, false, __state);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Loot] npc: {e.Message}"); }
    }
}

/// <summary>
/// GOAPAction_HealSelf.Execute выбирает лучший предмет по ItemAttr_Food.hp &gt; 0.
/// У наших предметов и переработанной ванильной аптечки (221) foodAttr.hp == 0,
/// чтобы ванильный UseFood не лечил поверх нашей логики — временно выставляем вес на время выбора NPC.
/// </summary>
[HarmonyPatch(typeof(GOAPAction_HealSelf), nameof(GOAPAction_HealSelf.Execute))]
internal static class Patch_NpcHealSelf
{
    static void Prefix(GOAPAgent agent, out List<(ItemAttr_Food Food, float Hp)> __state)
    {
        __state = new List<(ItemAttr_Food, float)>();
        try
        {
            var im = ItemManager.instance;
            if (im == null) return;
            if (agent?.IsPlayerTeammate() == true) return;
            var hc = agent?.humanCharacter;
            bool bleeding = hc != null && Trauma.BloodState.AnyBleeding(hc, null);
            foreach (var d in MedItems.Available)
            {
                var food = im.GetItemAttrById(d.Id)?.TryCast<ItemAttr_Food>();
                if (food == null) continue;
                __state.Add((food, food.hp));
                food.hp = d.Kind switch
                {
                    MedItems.Kind.Medkit => 200f + d.Capacity,
                    MedItems.Kind.Tourniquet or MedItems.Kind.Hemostatic => bleeding ? 320f : 0f,
                    _ => 0f,
                };
            }
        }
        catch { }
    }

    static void Finalizer(List<(ItemAttr_Food Food, float Hp)> __state)
    {
        if (__state == null) return;
        foreach (var (food, hp) in __state)
        {
            try { if (food != null && !food.WasCollected && food.Pointer != IntPtr.Zero) food.hp = hp; }
            catch (Exception e) { Plugin.Logger.LogWarning($"[NPC] restore medical weight: {e.Message}"); }
        }
    }
}
