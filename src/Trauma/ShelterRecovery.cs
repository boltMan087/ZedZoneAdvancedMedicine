using AdvancedMedicine.Trauma.Conditions;
using HarmonyLib;

namespace AdvancedMedicine.Trauma;

internal static class ShelterRecovery
{
    internal const float Multiplier = 2f;

    internal static bool CanRecover(HumanCharacterController character, CharacterTrauma state)
    {
        if (!LocalPlayer.Is(character) || !character.isSleeping || TraumaSystem.IsDowned(character) ||
            character.drivingVehicle != null || !WeatherController.IsShelteredFromSky(character))
            return false;
        var parts = character.characterData?.bodypartsData;
        return parts != null && !VitalZeroCondition.IsCriticalPart(state, parts, TraumaState.Head) &&
            !VitalZeroCondition.IsCriticalPart(state, parts, TraumaState.Torso) && !BloodState.AnyBleeding(character, state);
    }
}

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.GetBodyPartRecoverMultiplier))]
internal static class Patch_ShelteredLimbRecovery
{
    private static void Postfix(HumanCharacterController __instance, bool sleeping, ref float __result)
    {
        if (sleeping && LocalPlayer.Is(__instance) && ShelterRecovery.CanRecover(__instance, TraumaState.For(__instance)))
            __result *= ShelterRecovery.Multiplier;
    }
}
