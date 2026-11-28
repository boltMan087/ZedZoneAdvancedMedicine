using System;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;
using HarmonyLib;
using UnityEngine;

namespace AdvancedMedicine.DebugTools;

internal static class ShelterRecoveryScenario
{
    internal static object Run()
    {
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("The test player is absent.");
        var data = player.characterData.bodypartsData;
        var state = TraumaState.For(player);
        const int leg = TraumaState.RLeg;
        bool wasFractured = state.Parts[leg].Fracture;
        float oldTimer = state.Parts[leg].FractureHealLeft;
        Require(!player.isSleeping && !BloodState.AnyBleeding(player, state),
            "The test player must be awake and stable.");

        var shelterCheck = AccessTools.Method(typeof(WeatherController), nameof(WeatherController.IsShelteredFromSky));
        var fixture = new Harmony(Plugin.Guid + ".shelterfixture");
        fixture.Patch(shelterCheck, prefix: new HarmonyMethod(typeof(ShelterRecoveryScenario), nameof(UseTestShelter)));
        try
        {
            player.StartSleeping(600f, player.transform.position, 0, 0f);
            Require(player.isSleeping && ShelterRecovery.CanRecover(player, state),
                "The game did not start sheltered sleep.");
            float restedMultiplier = player.GetBodyPartRecoverMultiplier(true);
            var ctx = new ConditionContext(player, player.characterData, data, state, false);
            state.SetFracture(leg, true, 100f);
            var fracture = new FractureCondition();
            fracture.Tick(ctx, 5f);
            Require(Mathf.Approximately(state.Parts[leg].FractureHealLeft, 90f),
                "Sheltered rest did not accelerate fracture recovery.");

            var wound = data.GetBodyPartDataByID(leg);
            float previousBleed = wound.bleedingStopTime;
            try
            {
                wound.bleedingStopTime = GameController.instance.gameData.inGameTime + 60f;
                float bleedingMultiplier = player.GetBodyPartRecoverMultiplier(true);
                Require(restedMultiplier > 0f && Mathf.Approximately(restedMultiplier, bleedingMultiplier * 2f),
                    "Sheltered limb recovery did not double, or the bonus worked while bleeding.");
                fracture.Tick(ctx, 5f);
                Require(Mathf.Approximately(state.Parts[leg].FractureHealLeft, 85f),
                    "Fracture recovery was still accelerated while bleeding.");
                return new { passed = true, restedMultiplier, bleedingMultiplier, fractureTimer = 85 };
            }
            finally { wound.bleedingStopTime = previousBleed; }
        }
        finally
        {
            if (player.isSleeping) player.Wakeup();
            state.SetFracture(leg, wasFractured, oldTimer);
            fixture.Unpatch(shelterCheck, HarmonyPatchType.Prefix, fixture.Id);
        }
    }

    private static bool UseTestShelter(HumanCharacterController m_character, ref bool __result)
    {
        if (!LocalPlayer.Is(m_character)) return true;
        __result = true;
        return false;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
