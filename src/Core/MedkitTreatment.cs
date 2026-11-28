using System;

namespace AdvancedMedicine.Core;

internal static class MedkitTreatment
{
    internal const int HeavyBleedCost = 50;
    internal const int LightBleedCost = 25;

    internal readonly record struct Wound(int Part, float Hp, float MaxHp, bool HeavyBleed, bool LightBleed, bool Critical);

    internal readonly record struct Step(int Part, int PointsLeft, bool CuredHeavy, bool CuredLight,
        int HealPoints, float ResultHp, bool WasCritical, bool RemainsCritical);

    internal static Step Assess(Wound wound, int availablePoints, float stabilizationPercent)
    {
        float missingHp = wound.Critical
            ? Math.Max(1f, CriticalRules.StabilizationHp(wound.MaxHp, stabilizationPercent) - wound.Hp)
            : wound.MaxHp - wound.Hp;
        var allocation = PureLogic.AllocateMedkitPoints(availablePoints, wound.HeavyBleed, wound.LightBleed,
            missingHp, HeavyBleedCost, LightBleedCost);
        float resultHp = Math.Min(wound.MaxHp, wound.Hp + allocation.HealedHp);
        return new Step(wound.Part, allocation.PointsLeft, allocation.CuredHeavy, allocation.CuredLight,
            allocation.HealedHp, resultHp, wound.Critical,
            wound.Critical && RemainsCritical(resultHp, wound.MaxHp, allocation.HealedHp, stabilizationPercent));
    }

    internal static bool RemainsCritical(float resultHp, float maxHp, int healPoints, float stabilizationPercent) =>
        CriticalRules.Update(true, resultHp, healPoints > 0, maxHp, stabilizationPercent);

    // The caller supplies distinct wounds in treatment order and owns both buffers.
    internal static (int PointsLeft, int StepCount) Plan(ReadOnlySpan<Wound> wounds, Span<Step> steps,
        int availablePoints, float stabilizationPercent)
    {
        int remaining = availablePoints;
        int count = 0;
        foreach (var wound in wounds)
        {
            if (remaining <= 0) break;
            var step = Assess(wound, remaining, stabilizationPercent);
            steps[count++] = step;
            remaining = step.PointsLeft;
        }
        return (remaining, count);
    }
}
