using System;
using HarmonyLib;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Localization;

namespace AdvancedMedicine.Trauma;

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.OnHit))]
internal static class Patch_OnHit
{
    static void Prefix(HumanCharacterController __instance, out TraumaSystem.HitSnapshot __state)
    {
        __state = default;
        try
        {
            if (TraumaSystem.InternalDamage || !LocalPlayer.Is(__instance)) return;
            LocalPlayer.Current = __instance;
            TraumaPersistence.EnsureBound(__instance.characterData);
            TestMode.BeforeHit(__instance);
            __state = TraumaSystem.Snapshot(__instance);
        }
        catch (Exception e) { Plugin.Logger.LogError($"[OnHit.pre] {e}"); }
    }

    static void Postfix(HumanCharacterController __instance, float m_damage,
        CharacterBodyPart m_characterBodyPart, bool __result, TraumaSystem.HitSnapshot __state)
    {
        try
        {
            if (TraumaSystem.InternalDamage || !__state.Valid) return;
            TraumaSystem.OnHit(__instance, m_damage, m_characterBodyPart, __result, __state, DamageContext.Current);
        }
        catch (Exception e) { Plugin.Logger.LogError($"[OnHit.post] {e}"); }
    }
}

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.realMoveSpeed), MethodType.Getter)]
internal static class Patch_MoveSpeed
{
    static void Postfix(HumanCharacterController __instance, ref float __result)
    {
        if (!LocalPlayer.Is(__instance)) return;
        LocalPlayer.Current = __instance;
        float m = ModifierPipeline.Compute(__instance).MoveSpeedMult;
        if (m != 1f) __result *= m;
    }
}

/// <summary>Запрет бега (перелом ноги или геморрагический шок).</summary>
[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.RunInput))]
internal static class Patch_RunInput
{
    private static float _nextNotify;

    static bool Prefix(HumanCharacterController __instance)
    {
        if (!LocalPlayer.Is(__instance)) return true;
        var mods = ModifierPipeline.Compute(__instance);
        if (mods.CanRun) return true;

        __instance.isRunning = false;
        if (UnityEngine.Time.realtimeSinceStartup >= _nextNotify)
        {
            _nextNotify = UnityEngine.Time.realtimeSinceStartup + 6f;
            Loc.EnsureLanguage(__instance);
            TraumaUi.NotifyKey(mods.BlockRunReasonKey ?? "notify.run_blocked.leg");
        }
        return false;
    }
}

/// <summary>Roll bypasses RunInput, so guard the actual action before animation/energy use.</summary>
[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.Roll))]
internal static class Patch_Roll
{
    private static float _nextNotify;

    static bool Prefix(HumanCharacterController __instance, ref bool __result)
    {
        if (!LocalPlayer.Is(__instance)) return true;
        var mods = ModifierPipeline.Compute(__instance);
        if (mods.CanRoll) return true;

        __result = false;
        if (UnityEngine.Time.realtimeSinceStartup >= _nextNotify)
        {
            _nextNotify = UnityEngine.Time.realtimeSinceStartup + 6f;
            Loc.EnsureLanguage(__instance);
            TraumaUi.NotifyKey(mods.BlockRollReasonKey);
        }
        return false;
    }
}

/// <summary>Сломанная рука / контузия / кровопотеря: конус прицеливания шире.</summary>
[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.sightAimingAngleFloat), MethodType.Getter)]
internal static class Patch_AimSpread
{
    static void Postfix(HumanCharacterController __instance, ref float __result)
    {
        if (!LocalPlayer.Is(__instance)) return;
        float m = ModifierPipeline.Compute(__instance).AimSpreadMult;
        if (m != 1f) __result *= m;
    }
}

/// <summary>Средняя кровопотеря и хуже: общий HP сам не восстанавливается.</summary>
[HarmonyPatch(typeof(BasicCharacterController), nameof(BasicCharacterController.hpRecoverScale), MethodType.Getter)]
internal static class Patch_HpRecoverScale
{
    static void Postfix(BasicCharacterController __instance, ref float __result)
    {
        var h = __instance?.TryCast<HumanCharacterController>();
        if (h == null || !LocalPlayer.Is(h)) return;
        float m = ModifierPipeline.Compute(h).HpRegenMult;
        if (m != 1f) __result *= m;
    }
}

/// <summary>Лёгкая кровопотеря и хуже: выносливость восстанавливается медленнее.</summary>
[HarmonyPatch(typeof(BasicCharacterController), nameof(BasicCharacterController.staminaRegenScale), MethodType.Getter)]
internal static class Patch_StaminaRegenScale
{
    static void Postfix(BasicCharacterController __instance, ref float __result)
    {
        var h = __instance?.TryCast<HumanCharacterController>();
        if (h == null || !LocalPlayer.Is(h)) return;
        float m = ModifierPipeline.Compute(h).StaminaRegenMult;
        if (m != 1f) __result *= m;
    }
}

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.UseBandage))]
internal static class Patch_UseBandage
{
    static void Postfix(HumanCharacterController __instance, CharacterBodyPartData bodyPartData, ItemData m_bandageData)
    {
        try
        {
            if (!LocalPlayer.Is(__instance) || bodyPartData == null) return;
            if (m_bandageData != null && Items.MedItems.IsOurs(m_bandageData.itemId)) return;
            if (Plugin.DebugLog.Value)
                Plugin.Logger.LogInfo($"[Bandage] part={LocalPlayer.PartName(bodyPartData.bodyPartId)} item={m_bandageData?.itemId} " +
                                      $"hp={bodyPartData.hp:0}/{bodyPartData.maxHP:0} vanillaBleeding={bodyPartData.isBleeding}");
            TraumaSystem.OnBandage(bodyPartData.bodyPartId);
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Bandage] {e}"); }
    }
}

[HarmonyPatch(typeof(CharacterActionManager), nameof(CharacterActionManager.ApplyFoodNutrition))]
internal static class Patch_ApplyFoodNutrition
{
    static void Postfix(HumanCharacterController character, ItemData foodItemData)
    {
        try
        {
            if (!LocalPlayer.Is(character) || foodItemData == null) return;
            if (Items.MedItems.IsOurs(foodItemData.itemId)) return;
            var attr = ItemManager.instance?.GetItemAttrById(foodItemData.itemId);
            if (TraumaSystem.IsPainkiller(attr))
            {
                TraumaPersistence.EnsureBound(character.characterData);
                TraumaSystem.UsePainkiller(attr.itemName);
            }
            var food = attr?.TryCast<ItemAttr_Food>();
            if (food == null) return;
            bool medical = food.stopBleeding || food.healAllInjuries || food.bloodVolumeRecover > 0f;
            if (medical && Plugin.DebugLog.Value)
                Plugin.Logger.LogInfo($"[Med] item={foodItemData.itemId} '{attr.itemName}' stopBleeding={food.stopBleeding} " +
                                      $"healAll={food.healAllInjuries} blood={food.bloodVolumeRecover:0.0} hp={food.hp:0.0}");
            if (food.healAllInjuries) TraumaSystem.HealAll($"item {foodItemData.itemId}");
            else if (food.stopBleeding) TraumaSystem.StopOneHeavyBleed(character);
        }
        catch (Exception e) { Plugin.Logger.LogError($"[ApplyFoodNutrition] {e}"); }
    }
}

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.HealAllBodyPartInjuries))]
internal static class Patch_HealAllParts
{
    static void Postfix(HumanCharacterController __instance)
    {
        if (LocalPlayer.Is(__instance)) TraumaSystem.HealAll("HealAllBodyPartInjuries");
    }
}

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.FullyHealInjuries))]
internal static class Patch_FullyHeal
{
    static void Postfix(HumanCharacterController __instance)
    {
        if (LocalPlayer.Is(__instance)) TraumaSystem.HealAll("FullyHealInjuries");
    }
}
