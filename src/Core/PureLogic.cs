using System;

namespace AdvancedMedicine.Core;

/// <summary>
/// Чистая математика и правила мода без зависимостей от Unity и IL2CPP.
/// Используется как рантаймом, так и модульными тестами.
/// </summary>
public static class PureLogic
{
    public const uint DamageMarker = 0xA0;

    public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

    public static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);

    public static float ComputeHeavyBleedChance(
        float damageRatio, float minPartDamage, float thresholdScale,
        float baseChance, float perDamage, float chanceScale, float bleedResist)
    {
        if (damageRatio < minPartDamage * thresholdScale) return 0f;
        return Clamp01((baseChance + perDamage * damageRatio) * chanceScale * (1f - Clamp01(bleedResist)));
    }

    public static float ComputeFractureChance(
        bool isLimb, float damageRatio, float minPartDamage, float thresholdScale,
        float baseChance, float perDamage, float chanceScale,
        float limbDamageReduce, float fractureTraitMult)
    {
        if (!isLimb || damageRatio < minPartDamage * thresholdScale) return 0f;
        return Clamp01((baseChance + perDamage * damageRatio) * chanceScale
                       * (1f - Clamp01(limbDamageReduce)) * fractureTraitMult);
    }

    public static float ComputeNaturalHealSeconds(float healMinutes, float limbRecovery) =>
        healMinutes > 0f ? healMinutes * 60f / (1f + Math.Max(0f, limbRecovery)) : 0f;

    public static bool CapVitalHp(
        float hpBefore, float hpAfter, float maxHp, float maxDropPercent,
        out float cappedHp, float deadHp = 1f)
    {
        cappedHp = hpAfter;
        if (maxDropPercent >= 100f || hpBefore < deadHp) return false;
        float floor = hpBefore - maxHp * Math.Max(0f, maxDropPercent) / 100f;
        if (hpAfter >= floor) return false;
        cappedHp = Math.Max(0f, floor);
        return true;
    }

    public static float ComputeOverflowShare(
        float globalDrop, float overflowMult, float limbDamageReduce, int aliveOtherParts)
    {
        if (globalDrop <= 0f || aliveOtherParts <= 0) return 0f;
        float pool = globalDrop * overflowMult * (1f - Clamp01(limbDamageReduce));
        return pool > 0f ? pool / aliveOtherParts : 0f;
    }

    public static float ComputeBleedMultiplier(float bleedResist, float bloodLossTraitMult) =>
        (1f - 0.5f * Clamp01(bleedResist)) * bloodLossTraitMult;

    /// <summary>0 = Normal, 1 = Light, 2 = Medium, 3 = Shock.</summary>
    public static int ResolveBloodStage(
        float bloodVolume, float maxBlood, float lightBelow, float mediumBelow, float shockBelow)
    {
        if (maxBlood <= 0f) return 0;
        float r = bloodVolume / maxBlood;
        if (r < shockBelow) return 3;
        if (r < mediumBelow) return 2;
        if (r < lightBelow) return 1;
        return 0;
    }

    public static float ComputePenaltyStrength(float debuffResist, bool hasPanicTrait)
    {
        float s = 1f - Clamp01(debuffResist);
        if (hasPanicTrait) s *= 1.3f;
        return s;
    }

    public static float ComputeFractureSpeedMult(
        int brokenLegs, float speedOneLeg, float speedBothLegs, float penaltyStrength, bool suppressed)
    {
        if (suppressed || brokenLegs <= 0) return 1f;
        float baseMult = brokenLegs == 1 ? speedOneLeg : speedBothLegs;
        return Clamp(1f - (1f - baseMult) * penaltyStrength, 0.2f, 1f);
    }

    public static float ComputeFractureAimAdd(
        int brokenArms, float aimPerArm, float penaltyStrength, bool suppressed)
    {
        if (brokenArms <= 0) return 0f;
        float k = aimPerArm * brokenArms * penaltyStrength;
        if (suppressed) k *= 0.3f;
        return k;
    }

    public static float ComputePainkillerSeconds(float baseMinutes, float debuffResist) =>
        Math.Max(0f, baseMinutes) * (1f + Clamp01(debuffResist)) * 60f;

    public static (int PointsLeft, bool CuredHeavy, bool CuredLight, int HealedHp) AllocateMedkitPoints(
        int availablePoints, bool hasHeavyBleed, bool hasLightBleed, float missingHp,
        int heavyCost = 50, int lightCost = 25)
    {
        int points = Math.Max(0, availablePoints);
        bool curedHeavy = false;
        bool curedLight = false;
        int healedHp = 0;

        if (hasHeavyBleed && points >= heavyCost)
        {
            points -= heavyCost;
            curedHeavy = true;
        }
        if (!hasHeavyBleed && hasLightBleed && points >= lightCost)
        {
            points -= lightCost;
            curedLight = true;
        }
        if (missingHp >= 1f && points > 0)
        {
            healedHp = Math.Min(points, (int)Math.Ceiling(missingHp));
            points -= healedHp;
        }

        return (points, curedHeavy, curedLight, healedHp);
    }

    public static float PartPriorityScore(
        bool hasHeavyBleed, bool hasLightBleed, float hp, float maxHp, bool isVital)
    {
        float s = 0f;
        if (hasHeavyBleed) s -= 1000f;
        else if (hasLightBleed) s -= 500f;
        if (maxHp > 0f) s += hp / maxHp * 100f;
        if (isVital) s -= 1f;
        return s;
    }

    public static float EncodeDamageKind(float damage, int kind, int maxKind)
    {
        if (float.IsNaN(damage) || float.IsInfinity(damage) || damage == 0f)
            return damage;
        // Tag Unknown too: an untouched float may already contain a valid tag.
        if (kind < 0 || kind > maxKind) kind = 0;
        uint bits = (uint)BitConverter.SingleToInt32Bits(damage);
        bits = (bits & ~0xFFu) | DamageMarker | ((uint)kind & 0x0Fu);
        return BitConverter.Int32BitsToSingle((int)bits);
    }

    public static bool TryDecodeDamageKind(float damage, int maxKind, out int kind)
    {
        kind = 0;
        if (float.IsNaN(damage) || float.IsInfinity(damage)) return false;
        uint bits = (uint)BitConverter.SingleToInt32Bits(damage);
        if ((bits & 0xF0u) != DamageMarker) return false;
        uint k = bits & 0x0Fu;
        if (k == 0 || k > (uint)maxKind) return false;
        kind = (int)k;
        return true;
    }
}
