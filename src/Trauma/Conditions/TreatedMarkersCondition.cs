using System.Text;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Localization;

namespace AdvancedMedicine.Trauma.Conditions;

internal sealed class TreatedMarkersCondition : ICondition
{
    private const string TreatedColor = "#7FD3FF";

    public string Id => "treated_markers";

    public void OnHitRoll(ConditionContext ctx, int partId, DamageKind kind, float damageRatio, float chanceScale, float thresholdScale, StringBuilder log) { }

    public void Tick(ConditionContext ctx, float dt)
    {
        if (ctx.IsDowned || ctx.BodyParts == null) return;
        for (int i = 0; i < CharacterTrauma.Count; i++)
        {
            var p = ctx.State.Parts[i];
            if (!p.Tourniquet && !p.Splinted) continue;
            var d = ctx.BodyParts.GetBodyPartDataByID(i);
            if (d != null && d.maxHP > 0f && d.hp >= d.maxHP - 0.5f)
            {
                ctx.State.SetTourniquet(i, false);
                ctx.State.SetSplinted(i, false);
            }
        }
    }

    public void ApplyModifiers(ConditionContext ctx, ref CharacterModifiers mods) { }

    public void AppendPanelStatus(ConditionContext ctx, int partId, StringBuilder sb)
    {
        var p = ctx.State.Parts[partId];
        if (p.Tourniquet) sb.Append($" <color={TreatedColor}>{Loc.Get("status.tourniquet")}</color>");
        if (p.Splinted) sb.Append($" <color={TreatedColor}>{Loc.Get("status.splinted")}</color>");
    }

    public void AppendTooltip(ConditionContext ctx, int partId, StringBuilder sb)
    {
        var p = ctx.State.Parts[partId];
        if (p.Tourniquet) sb.Append($"\n<color={TreatedColor}>{Loc.Get("status.tourniquet")}</color>");
        if (p.Splinted) sb.Append($"\n<color={TreatedColor}>{Loc.Get("status.splinted")}</color>");
    }
}
