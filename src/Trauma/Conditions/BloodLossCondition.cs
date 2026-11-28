using System.Text;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Localization;

namespace AdvancedMedicine.Trauma.Conditions;

internal sealed class BloodLossCondition : ICondition
{
    public string Id => "blood_loss";

    public void OnHitRoll(ConditionContext ctx, int partId, DamageKind kind, float damageRatio, float chanceScale, float thresholdScale, StringBuilder log) { }

    public void Tick(ConditionContext ctx, float dt) =>
        BloodState.Tick(ctx.Character, ctx.State, dt, ctx.IsDowned);

    public void ApplyModifiers(ConditionContext ctx, ref CharacterModifiers mods)
    {
        var stage = (BloodState.Stage)ctx.State.BloodStage;
        if (stage >= BloodState.Stage.Light)
            mods.StaminaRegenMult *= TraumaConfig.BloodLightStaminaRegen.Value;

        if (stage >= BloodState.Stage.Medium)
        {
            mods.AimSpreadMult *= TraumaConfig.BloodMediumAim.Value;
            mods.HpRegenMult = 0f;
        }

        if (stage == BloodState.Stage.Medium)
        {
            mods.MoveSpeedMult *= TraumaConfig.BloodMediumSpeed.Value;
        }
        else if (stage == BloodState.Stage.Shock)
        {
            mods.MoveSpeedMult *= TraumaConfig.BloodShockSpeed.Value;
            mods.CanRun = false;
            mods.BlockRunReasonKey = "notify.run_blocked.shock";
        }
    }

    public void AppendPanelStatus(ConditionContext ctx, int partId, StringBuilder sb) { }

    public void AppendTooltip(ConditionContext ctx, int partId, StringBuilder sb) { }
}
