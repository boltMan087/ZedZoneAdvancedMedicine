using System.Text;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Core;
using UnityEngine;

namespace AdvancedMedicine.Trauma.Conditions;

/// <summary>Standard: голова на нуле — контузия, торс на нуле — проникающее ранение.</summary>
internal sealed class VitalZeroCondition : ICondition
{
    public string Id => "vital_zero";

    public static void EnterVitalState(CharacterTrauma state, int partId, CharacterBodyPartData part, StringBuilder log, bool notify)
    {
        state.SetCritical(partId, true);
        if (partId == CharacterTrauma.Head)
        {
            log?.Append(" CONTUSION");
            if (notify) TraumaUi.NotifyKey("notify.concussion");
        }
        else if (partId == CharacterTrauma.Torso)
        {
            log?.Append(" PENETRATING");
            if (!state.Parts[CharacterTrauma.Torso].HeavyBleed)
            {
                HeavyBleedCondition.SetActive(state, partId, part, true);
                log?.Append(" +HEAVY_BLEED:Torso(forced)");
            }
            if (notify) TraumaUi.NotifyKey("notify.penetrating");
        }
    }

    public void OnHitRoll(ConditionContext ctx, int partId, DamageKind kind, float damageRatio, float chanceScale, float thresholdScale, StringBuilder log) { }

    public static bool IsCriticalPart(CharacterTrauma state, CharacterBodyPartsData data, int id, TraumaPreset? preset = null) =>
        (preset ?? Balance.Preset) == TraumaPreset.Standard && CharacterTrauma.IsVital(id) &&
        (state?.Parts[id].Critical == true || data?.GetBodyPartDataByID(id)?.hp < TraumaSystem.DeadHp);

    public static bool IsCritical(ConditionContext ctx) =>
        IsCriticalPart(ctx.State, ctx.BodyParts, CharacterTrauma.Head) ||
        IsCriticalPart(ctx.State, ctx.BodyParts, CharacterTrauma.Torso);

    public void Tick(ConditionContext ctx, float dt)
    {
        if (Balance.Preset != TraumaPreset.Standard || ctx.IsDowned || !ctx.IsLocal ||
            ctx.Character == null || ctx.BodyParts == null) return;
        bool wasCritical = ctx.State.Critical;
        System.Span<float> hp = stackalloc float[CharacterTrauma.Count];
        for (int i = 0; i < hp.Length; i++)
        {
            var part = ctx.BodyParts.GetBodyPartDataByID(i);
            hp[i] = part?.hp ?? float.NaN;
            if (CharacterTrauma.IsVital(i) && part != null)
                ctx.State.SetCritical(i, CriticalRules.Update(ctx.State.Parts[i].Critical,
                    part.hp, false, part.maxHP, TraumaConfig.StabilizationPercent.Value));
        }
        if (!wasCritical && ctx.State.Critical)
            TraumaUi.NotifyKey("status.critical.hint", TraumaConfig.CriticalHpDrain.Value,
                TraumaConfig.StabilizationPercent.Value);

        if (CriticalRules.AllDestroyed(hp) && !TestMode.On)
        {
            Collapse(ctx);
            return;
        }
        float drain = CriticalRules.Drain(TraumaSystem.MaxHp(ctx.Character),
            TraumaConfig.CriticalHpDrain.Value, dt, ctx.State.Critical);
        if (drain <= 0f) return;
        float next = ctx.Character.hp - drain;
        if (next <= 0f && !TestMode.On) { Collapse(ctx); return; }
        ctx.Character.hp = TestMode.On ? Mathf.Max(1f, next) : next;
    }

    private static void Collapse(ConditionContext ctx)
    {
        // Use the native rescue path without the Hardcore instant-death option.
        if (CharacterAidManager.TryBeginDowned(ctx.Character) || TraumaSystem.IsDowned(ctx.Character))
        {
            ctx.State.WasDowned = true;
            Plugin.Logger.LogInfo("[Trauma] critical collapse: entered downed state");
        }
        else TraumaSystem.Kill(ctx.Character, allowForceDeath: false);
    }

    public void ApplyModifiers(ConditionContext ctx, ref CharacterModifiers mods)
    {
        if (Balance.Preset != TraumaPreset.Standard || ctx.BodyParts == null) return;
        if (IsCritical(ctx)) mods.HpRegenMult = 0f;
        var head = ctx.BodyParts.GetBodyPartDataByID(CharacterTrauma.Head);
        if (head != null && head.hp < TraumaSystem.DeadHp)
            mods.AimSpreadMult *= TraumaConfig.ContusionAimMultiplier.Value;
    }

    public void AppendPanelStatus(ConditionContext ctx, int partId, StringBuilder sb)
    {
        if (IsCriticalPart(ctx.State, ctx.BodyParts, partId))
            sb.Append($" <color=#FF2A2A>{Loc.Get("status.critical")}</color>");
    }

    public void AppendTooltip(ConditionContext ctx, int partId, StringBuilder sb)
    {
        if (Balance.Preset != TraumaPreset.Standard || !CharacterTrauma.IsVital(partId)) return;
        if (IsCriticalPart(ctx.State, ctx.BodyParts, partId))
            sb.Append($"\n<color=#FF2A2A>{Loc.Format("status.critical.hint", TraumaConfig.CriticalHpDrain.Value, TraumaConfig.StabilizationPercent.Value)}</color>");
        var d = ctx.BodyParts?.GetBodyPartDataByID(partId);
        if (d == null || d.hp >= TraumaSystem.DeadHp) return;

        if (partId == CharacterTrauma.Head)
            sb.Append($"\n<color=#FF2A2A>{Loc.Get("status.concussion")}</color>\n<color=#FFD24A>{Loc.Get("status.concussion.hint")}</color>");
        else
            sb.Append($"\n<color=#FF2A2A>{Loc.Get("status.penetrating")}</color>\n<color=#FFD24A>{Loc.Get("status.penetrating.hint")}</color>");
    }
}
