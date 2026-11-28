using System.Text;
using UnityEngine;
using AdvancedMedicine.Core;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Localization;

namespace AdvancedMedicine.Trauma.Conditions;

internal sealed class HeavyBleedCondition : ICondition
{
    private const string BleedColor = "#FF2A2A";

    public string Id => "heavy_bleed";

    public static void SetActive(CharacterTrauma state, int partId, CharacterBodyPartData part, bool active)
    {
        // Сильное кровотечение заменяет ванильное; при остановке старый таймер не должен вернуться.
        if (part != null && part.bleedingStopTime != 0f) part.bleedingStopTime = 0f;
        state.SetHeavyBleed(partId, active);
    }

    public static void RemoveOverlappingBleeds(CharacterTrauma state, CharacterBodyPartsData data)
    {
        if (data == null) return;
        for (int i = 0; i < CharacterTrauma.Count; i++)
            if (state.Parts[i].HeavyBleed)
                SetActive(state, i, data.GetBodyPartDataByID(i), true);
    }

    public void OnHitRoll(ConditionContext ctx, int partId, DamageKind kind, float damageRatio, float chanceScale, float thresholdScale, StringBuilder log)
    {
        if (ctx.State.Parts[partId].HeavyBleed) return;
        if (!TraumaConfig.Rules.TryGetValue(kind, out var r)) return;

        float ch = PureLogic.ComputeHeavyBleedChance(
            damageRatio,
            TraumaConfig.HeavyBleedMinPartDamage.Value,
            thresholdScale,
            r.HeavyBleedBase.Value,
            r.HeavyBleedPerDamage.Value,
            chanceScale,
            Balance.BleedResist);

        if (ch <= 0f || UnityEngine.Random.value >= ch) return;

        SetActive(ctx.State, partId, ctx.BodyParts?.GetBodyPartDataByID(partId), true);
        log?.Append($" +HEAVY_BLEED:{LocalPlayer.PartName(partId)}({ch:P0})");
        if (ctx.IsLocal)
            TraumaUi.NotifyKey("notify.heavy_bleed.inflicted", Loc.Part(partId));
    }

    public void Tick(ConditionContext ctx, float dt)
    {
        if (ctx.IsDowned) { ctx.State.BleedAccum = 0f; return; }

        int bleeds = ctx.State.HeavyBleedCount;
        if (bleeds == 0) { ctx.State.BleedAccum = 0f; return; }

        ctx.State.BleedAccum += dt;
        if (ctx.State.BleedAccum < 1f) return;
        float secs = ctx.State.BleedAccum;
        ctx.State.BleedAccum = 0f;

        var c = ctx.Character;
        var data = ctx.BodyParts;
        if (c == null || data == null) return;

        float bleedMult = PureLogic.ComputeBleedMultiplier(Balance.BleedResist, Balance.BloodLossTraitMult());
        float drain = TraumaSystem.MaxHp(c) * TraumaConfig.HeavyBleedDrainPctPerSec.Value / 100f * bleeds * secs * bleedMult;
        float partDrain = TraumaConfig.HeavyBleedPartDrainPerSec.Value * secs * bleedMult;

        bool vitalZero = false;
        for (int i = 0; i < CharacterTrauma.Count; i++)
        {
            if (!ctx.State.Parts[i].HeavyBleed) continue;
            var d = data.GetBodyPartDataByID(i);
            if (d == null) continue;
            bool wasAlive = d.hp >= TraumaSystem.DeadHp;
            d.hp = Mathf.Max(0f, d.hp - partDrain);
            if (CharacterTrauma.IsVital(i) && wasAlive && d.hp < TraumaSystem.DeadHp) vitalZero = true;
        }

        bool bloodDead = false;
        var status = ctx.Data?.characterStatusData;
        if (status != null)
        {
            status.bloodVolume = Mathf.Max(0f, status.bloodVolume - TraumaConfig.HeavyBleedBloodMlPerSec.Value * bleeds * secs * bleedMult);
            float dead = CharacterStatusData.deadBloodVolume;
            if (dead > 0f && status.bloodVolume <= dead)
            {
                if (TestMode.On) status.bloodVolume = dead + 1f;
                else bloodDead = true;
            }
        }

        bool hardcoreVital = vitalZero && Balance.Preset == TraumaPreset.Hardcore && TraumaConfig.LethalHeadTorso.Value;
        if (vitalZero && Balance.Preset == TraumaPreset.Standard)
        {
            for (int i = CharacterTrauma.Head; i <= CharacterTrauma.Torso; i++)
                if (ctx.State.Parts[i].HeavyBleed && data.GetBodyPartDataByID(i)?.hp < TraumaSystem.DeadHp)
                    VitalZeroCondition.EnterVitalState(ctx.State, i, data.GetBodyPartDataByID(i), null, ctx.IsLocal);
        }

        float newHp = c.hp - drain;
        if (TestMode.On && newHp < 1f) newHp = 1f;
        if (newHp <= 0f || bloodDead || hardcoreVital)
        {
            Plugin.Logger.LogInfo($"[Trauma] bled out (hp={c.hp:0.0}, vitalZero={vitalZero}, blood={(status != null ? status.bloodVolume : -1f):0})");
            TraumaSystem.Kill(c);
            if (!TestMode.On) return;
        }
        c.hp = newHp;
    }

    public void ApplyModifiers(ConditionContext ctx, ref CharacterModifiers mods) { }

    public void AppendPanelStatus(ConditionContext ctx, int partId, StringBuilder sb)
    {
        if (ctx.State.Parts[partId].HeavyBleed)
            sb.Append($" <color={BleedColor}>{Loc.Get("status.heavy_bleed")}</color>");
    }

    public void AppendTooltip(ConditionContext ctx, int partId, StringBuilder sb)
    {
        if (ctx.State.Parts[partId].HeavyBleed)
            sb.Append($"\n<color={BleedColor}>{Loc.Get("status.heavy_bleed")}</color>\n<color=#FFD24A>{Loc.Get("status.heavy_bleed.hint")}</color>");
    }
}
