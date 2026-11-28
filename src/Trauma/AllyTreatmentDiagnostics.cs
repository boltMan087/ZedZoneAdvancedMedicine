using System;
using HarmonyLib;
using UnityEngine;

namespace AdvancedMedicine.Trauma;

[HarmonyPatch(typeof(PlayerAidInteract), "StartTreat")]
internal static class Patch_AllyTreatStart
{
    private static (IntPtr Target, int ItemId, float Count, float Time) _start;

    static void Prefix(HumanCharacterController m_target, ItemData m_chosen)
    {
        _start = default;
        if (!TraumaConfig.EnableTestTools.Value || m_target == null || m_chosen == null) return;
        try
        {
            var player = LocalPlayer.Alive();
            if (player == null) return;
            int id = m_chosen.itemId;
            _start = (m_target.Pointer, id, player.GetTotalItemNumberByID(id), Time.unscaledTime);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[AllyTreat] inventory before: {e.Message}"); }
    }

    public static float? TakeCount(IntPtr target, int itemId)
    {
        if (_start.Target != target || _start.ItemId != itemId) return null;
        var start = _start;
        _start = default;
        return Time.unscaledTime - start.Time <= 60f ? start.Count : null;
    }
}

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.UseBandage))]
internal static class Patch_AllyBandageDiagnostics
{
    internal readonly record struct Before(bool Valid, int ItemId, float Hp, bool Bleeding,
        int? BandageId, float? InventoryCount, string Arms);

    internal static string DescribeArms(CharacterData patient)
    {
        var parts = patient?.bodypartsData;
        var left = parts?.GetBodyPartDataByID(TraumaState.LArm);
        var right = parts?.GetBodyPartDataByID(TraumaState.RArm);
        bool shared = left != null && right != null && left.Pointer == right.Pointer;
        return $"LArm[{Describe(left)}] RArm[{Describe(right)}] sharedData={shared}";

        static string Describe(CharacterBodyPartData part) => part == null ? "missing" :
            $"id={part.bodyPartId}, hp={part.hp:0.##}/{part.maxHP:0.##}, bleeding={part.isBleeding}, " +
            $"bandage={part.bandageData?.itemId.ToString() ?? "none"}";
    }

    [HarmonyPriority(Priority.First + 1)]
    static void Prefix(HumanCharacterController __instance, CharacterBodyPartData bodyPartData,
        ItemData m_bandageData, out Before __state)
    {
        __state = default;
        if (!TraumaConfig.EnableTestTools.Value || __instance == null || __instance.isPlayer ||
            __instance.isNetPuppet || bodyPartData == null || m_bandageData == null) return;
        try
        {
            int itemId = m_bandageData.itemId;
            __state = new Before(true, itemId, bodyPartData.hp, bodyPartData.isBleeding,
                bodyPartData.bandageData?.itemId, Patch_AllyTreatStart.TakeCount(__instance.Pointer, itemId),
                DescribeArms(__instance.characterData));
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[AllyTreat] wound before: {e.Message}"); }
    }

    static void Postfix(HumanCharacterController __instance, CharacterBodyPartData bodyPartData, Before __state)
    {
        if (!__state.Valid) return;
        try
        {
            float? remaining = __state.InventoryCount.HasValue
                ? LocalPlayer.Alive()?.GetTotalItemNumberByID(__state.ItemId)
                : null;
            string stock = remaining.HasValue
                ? $", medic inventory={__state.InventoryCount:0.##}->{remaining:0.##}"
                : "";
            Plugin.Logger.LogInfo($"[AllyTreat] patient={__instance.characterData?.characterName}, " +
                                  $"part={LocalPlayer.PartName(bodyPartData.bodyPartId)}, item={__state.ItemId}, " +
                                  $"hp={__state.Hp:0.##}->{bodyPartData.hp:0.##}/{bodyPartData.maxHP:0.##}, " +
                                  $"bleeding={__state.Bleeding}->{bodyPartData.isBleeding}, " +
                                  $"bandage={__state.BandageId?.ToString() ?? "none"}->" +
                                  $"{bodyPartData.bandageData?.itemId.ToString() ?? "none"}{stock}");
            Plugin.Logger.LogInfo($"[AllyTreat] arms before: {__state.Arms} | after: {DescribeArms(__instance.characterData)}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[AllyTreat] wound after: {e.Message}"); }
    }
}
