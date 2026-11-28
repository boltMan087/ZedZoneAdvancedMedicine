using System.Text;
using UnityEngine;
using AdvancedMedicine.Core;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Localization;

namespace AdvancedMedicine.Trauma.Conditions;

internal sealed class FractureCondition : ICondition
{
    private const string FractureColor = "#FFB000";

    public string Id => "fracture";

    public void OnHitRoll(ConditionContext ctx, int partId, DamageKind kind, float damageRatio, float chanceScale, float thresholdScale, StringBuilder log)
    {
        if (!CharacterTrauma.IsLimb(partId) || ctx.State.Parts[partId].Fracture) return;
        if (!TraumaConfig.Rules.TryGetValue(kind, out var r)) return;

        float ch = PureLogic.ComputeFractureChance(
            true,
            damageRatio,
            TraumaConfig.FractureMinPartDamage.Value,
            thresholdScale,
            r.FractureBase.Value,
            r.FracturePerDamage.Value,
            chanceScale,
            Balance.LimbDamageReduce,
            Balance.FractureTraitMult(partId));

        if (ch <= 0f || UnityEngine.Random.value >= ch) return;

        float healLeft = PureLogic.ComputeNaturalHealSeconds(TraumaConfig.FractureNaturalHealMinutes.Value, Balance.LimbRecovery);
        ctx.State.SetFracture(partId, true, healLeft);
        log?.Append($" +FRACTURE:{LocalPlayer.PartName(partId)}({ch:P0})");
        if (ctx.IsLocal)
        {
            bool leg = partId == CharacterTrauma.LLeg || partId == CharacterTrauma.RLeg;
            TraumaUi.NotifyKey(leg ? "notify.fracture.inflicted.leg" : "notify.fracture.inflicted.arm", Loc.Part(partId));
        }
    }

    public void Tick(ConditionContext ctx, float dt)
    {
        if (ctx.IsDowned) return;
        if (ctx.State.BrokenArms + ctx.State.BrokenLegs > 0 && ShelterRecovery.CanRecover(ctx.Character, ctx.State))
            dt *= ShelterRecovery.Multiplier;
        for (int i = 0; i < CharacterTrauma.Count; i++)
        {
            var p = ctx.State.Parts[i];
            if (!p.Fracture || p.FractureHealLeft <= 0f) continue;
            p.FractureHealLeft -= dt;
            if (p.FractureHealLeft <= 0f)
            {
                ctx.State.SetFracture(i, false);
                Plugin.Logger.LogInfo($"[Trauma] fracture healed naturally: {LocalPlayer.PartName(i)}");
                if (ctx.IsLocal) TraumaUi.NotifyKey("notify.fracture.healed", Loc.Part(i));
            }
        }
    }

    public void ApplyModifiers(ConditionContext ctx, ref CharacterModifiers mods)
    {
        int legs = ctx.State.BrokenLegs;
        int arms = ctx.State.BrokenArms;
        if (legs == 0 && arms == 0) return;

        bool suppressed = TraumaSystem.PenaltiesSuppressed(ctx.Character, ctx.State);
        float strength = Balance.PenaltyStrength();

        if (legs > 0)
        {
            mods.MoveSpeedMult *= PureLogic.ComputeFractureSpeedMult(
                legs,
                TraumaConfig.FractureSpeedOneLeg.Value,
                TraumaConfig.FractureSpeedBothLegs.Value,
                strength,
                suppressed);

            if (TraumaConfig.FractureBlocksRun.Value && !suppressed)
            {
                mods.CanRun = false;
                mods.BlockRunReasonKey ??= "notify.run_blocked.leg";
            }
        }

        if (arms > 0)
        {
            float add = PureLogic.ComputeFractureAimAdd(arms, TraumaConfig.FractureAimSpreadPerArm.Value, strength, suppressed);
            mods.AimSpreadMult *= 1f + add;
        }
    }

    public void AppendPanelStatus(ConditionContext ctx, int partId, StringBuilder sb)
    {
        if (ctx.State.Parts[partId].Fracture)
            sb.Append($" <color={FractureColor}>{Loc.Get("status.fracture")}</color>");
    }

    public void AppendTooltip(ConditionContext ctx, int partId, StringBuilder sb)
    {
        if (ctx.State.Parts[partId].Fracture)
            sb.Append($"\n<color={FractureColor}>{Loc.Get("status.fracture")}</color>\n<color=#FFD24A>{Loc.Get("status.fracture.hint")}</color>");
    }
}
