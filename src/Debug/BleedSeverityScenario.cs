using System;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;

namespace AdvancedMedicine.DebugTools;

internal static class BleedSeverityScenario
{
    internal static object Run()
    {
        const int arm = TraumaState.RArm;
        const int missingHp = 20;
        const int kitPoints = 100;
        var player = LocalPlayer.Alive();
        var body = player.characterData.bodypartsData;
        var part = body.GetBodyPartDataByID(arm);
        var other = body.GetBodyPartDataByID(TraumaState.LArm);
        var state = TraumaState.For(player);
        var trauma = state.Parts[arm];
        var bandage = TestItem(220);
        var tourniquet = TestItem(777001);
        var medkit = TestItem(221);
        var kitDef = MedItems.Get(medkit.itemId);
        var tourniquetDef = MedItems.Get(tourniquet.itemId);
        float bleedUntil = GameController.instance.gameData.inGameTime + 300f;
        float oldHp = part.hp, oldPlayerHp = player.hp;
        float oldBleed = part.bleedingStopTime, oldOtherBleed = other.bleedingStopTime;
        float oldBandageUntil = part.bandageExpireTime;
        var oldBandage = part.bandageData;
        bool oldHeavy = trauma.HeavyBleed, oldTourniquet = trauma.Tourniquet;
        bool oldFracture = trauma.Fracture;
        float oldFractureTime = trauma.FractureHealLeft;
        try
        {
            part.bandageData = null;
            part.hp = part.maxHP - missingHp;
            state.SetHeavyBleed(arm, false);
            state.SetTourniquet(arm, false);
            part.bleedingStopTime = other.bleedingStopTime = bleedUntil;
            Require(part.isBleeding && other.isBleeding, "Both arms must start with ordinary bleeding.");
            Require(!MedLogic.CanApplyToPart(player, tourniquet, tourniquetDef, arm, out _, out _),
                "A tourniquet was offered for ordinary bleeding.");

            HeavyBleedCondition.SetActive(state, arm, part, true);
            Require(trauma.HeavyBleed && !part.isBleeding && other.isBleeding,
                "Escalation must replace ordinary bleeding on the selected arm only.");
            player.UseBandage(part, bandage);
            Require(trauma.HeavyBleed, "A bandage stopped heavy bleeding.");

            // In an older save the native timer can coexist with the heavy flag.
            part.bleedingStopTime = bleedUntil;
            int heavyCost = UseKit();
            Require(!trauma.HeavyBleed && !part.isBleeding, "The medkit left ordinary bleeding after treating heavy bleeding.");

            HeavyBleedCondition.SetActive(state, arm, part, true);
            var applied = MedLogic.SettleUse(player, tourniquet, tourniquetDef, arm, () => true);
            Require(applied.Used && trauma.Tourniquet && !trauma.HeavyBleed && !part.isBleeding,
                "The tourniquet did not stop heavy bleeding.");
            int afterTourniquet = UseKit();

            part.bleedingStopTime = bleedUntil;
            int newBleedCost = UseKit();

            part.bandageData = null;
            part.hp = part.maxHP - missingHp;
            part.bleedingStopTime = bleedUntil;
            player.UseBandage(part, bandage);
            Require(!part.isBleeding, "The native bandage did not stop ordinary bleeding.");
            int afterBandage = UseKit();
            Require(other.isBleeding, "Treating the selected arm changed bleeding on the other arm.");

            bool passed = heavyCost == missingHp + MedLogic.HeavyBleedCost &&
                afterTourniquet == missingHp && newBleedCost == missingHp + MedLogic.LightBleedCost && afterBandage == missingHp;
            return new { passed, heavyCost, afterTourniquet, newBleedCost, afterBandage };
        }
        finally
        {
            player.hp = oldPlayerHp;
            part.hp = oldHp;
            part.bleedingStopTime = oldBleed;
            other.bleedingStopTime = oldOtherBleed;
            part.bandageExpireTime = oldBandageUntil;
            part.bandageData = oldBandage;
            state.SetHeavyBleed(arm, oldHeavy);
            state.SetTourniquet(arm, oldTourniquet);
            state.SetFracture(arm, oldFracture, oldFractureTime);
        }

        int UseKit()
        {
            part.hp = part.maxHP - missingHp;
            MedItems.SetPoints(medkit, kitDef, kitPoints, player.characterData);
            var result = MedLogic.SettleUse(player, medkit, kitDef, arm, () => false);
            Require(result.Used && part.hp == part.maxHP, "The medkit did not restore the test arm.");
            return kitPoints - MedItems.GetPoints(medkit, kitDef);
        }
    }

    private static ItemData TestItem(int id)
    {
        var manager = ItemManager.instance;
        return manager.GetRandomDataByAttr(manager.GetItemAttrById(id), false)
            ?? throw new InvalidOperationException($"Test item {id} is unavailable.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
