using AdvancedMedicine.Trauma.Conditions;
using AdvancedMedicine.Core;

namespace AdvancedMedicine.Trauma;

/// <summary>Сводные модификаторы характеристик персонажа, собранные единым конвейером условий.</summary>
internal struct CharacterModifiers
{
    public float MoveSpeedMult;
    public float AimSpreadMult;
    public float StaminaRegenMult;
    public float HpRegenMult;
    public bool CanRun;
    public bool CanRoll;
    public string BlockRollReasonKey;
    public string BlockRunReasonKey;

    public static CharacterModifiers Default => new()
    {
        MoveSpeedMult = 1f,
        AimSpreadMult = 1f,
        StaminaRegenMult = 1f,
        HpRegenMult = 1f,
        CanRun = true,
        CanRoll = true,
        BlockRunReasonKey = null,
    };
}

internal static class ModifierPipeline
{
    public static CharacterModifiers Compute(HumanCharacterController c, CharacterTrauma state = null)
    {
        var mods = CharacterModifiers.Default;
        state ??= TraumaState.For(c);
        if (state == null) return mods;

        var ctx = new ConditionContext(
            c,
            c?.characterData,
            c?.characterData?.bodypartsData,
            state,
            c != null && TraumaSystem.IsDowned(c));

        foreach (var cond in ConditionRegistry.All)
            cond.ApplyModifiers(ctx, ref mods);

        var data = ctx.BodyParts;
        bool destroyedLeg = data != null &&
            (data.GetBodyPartDataByID(CharacterTrauma.LLeg)?.hp < TraumaSystem.DeadHp ||
             data.GetBodyPartDataByID(CharacterTrauma.RLeg)?.hp < TraumaSystem.DeadHp);
        var rollBlock = RollRules.BlockedBy(ctx.IsDowned, VitalZeroCondition.IsCritical(ctx),
            (BloodState.Stage)state.BloodStage == BloodState.Stage.Shock, destroyedLeg,
            state.BrokenLegs > 0 && TraumaConfig.FractureBlocksRun.Value,
            TraumaSystem.PenaltiesSuppressed(c, state));
        mods.CanRoll = rollBlock == RollBlockReason.None;
        mods.BlockRollReasonKey = rollBlock switch
        {
            RollBlockReason.Downed => "notify.roll_blocked.downed",
            RollBlockReason.Critical => "notify.roll_blocked.critical",
            RollBlockReason.Shock => "notify.roll_blocked.shock",
            RollBlockReason.DestroyedLeg => "notify.roll_blocked.destroyed_leg",
            RollBlockReason.Fracture => "notify.roll_blocked.fracture",
            _ => null,
        };

        return mods;
    }
}
