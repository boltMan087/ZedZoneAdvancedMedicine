using System;

namespace AdvancedMedicine.Core;

/// <summary>Standard critical injury rules, independent of Unity.</summary>
public static class CriticalRules
{
    public static bool Update(bool critical, float hp, bool medkitTreatment, float maxHp, float thresholdPercent) =>
        medkitTreatment && hp >= StabilizationHp(maxHp, thresholdPercent)
            ? false : critical || hp < 1f;

    public static float StabilizationHp(float maxHp, float thresholdPercent) =>
        Math.Max(1f, maxHp * Math.Clamp(thresholdPercent, 1f, 100f) / 100f);

    public static float Drain(float maxHp, float percentPerSecond, float seconds, bool critical) =>
        critical ? Math.Max(0f, maxHp) * Math.Max(0f, percentPerSecond) / 100f * Math.Max(0f, seconds) : 0f;

    public static bool AllDestroyed(ReadOnlySpan<float> hp)
    {
        if (hp.Length != 6) return false;
        foreach (float value in hp) if (!float.IsFinite(value) || value >= 1f) return false;
        return true;
    }
}
