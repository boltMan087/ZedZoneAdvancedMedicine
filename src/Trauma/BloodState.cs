using UnityEngine;
using AdvancedMedicine.Core;
using AdvancedMedicine.Localization;

namespace AdvancedMedicine.Trauma;

/// <summary>
/// Стадии кровопотери. В ванили объём крови (5000 мл) влияет только на смерть при 1900 мл,
/// мод добавляет промежуточные стадии со штрафами:
///   ниже 80% — лёгкая: выносливость восстанавливается медленнее;
///   ниже 65% — средняя: скорость и прицел хуже, HP сам не восстанавливается;
///   ниже 50% — шок: скорость сильно ниже, бег запрещён, пока идёт кровотечение — HP тает быстрее.
/// Без кровотечений кровь медленно восстанавливается и без сна (если персонаж сыт и не хочет пить).
/// </summary>
internal static class BloodState
{
    public enum Stage { Normal = 0, Light = 1, Medium = 2, Shock = 3 }

    public static Stage Current => (Stage)TraumaState.Local.BloodStage;

    public static float MaxBlood => CharacterStatusData.maxBloodVolume > 0f ? CharacterStatusData.maxBloodVolume : 5000f;

    public static void Tick(HumanCharacterController c, CharacterTrauma state, float dt, bool downed)
    {
        var status = c?.characterData?.characterStatusData;
        if (status == null || state == null) return;

        var prev = (Stage)state.BloodStage;
        var stage = (Stage)PureLogic.ResolveBloodStage(
            status.bloodVolume,
            MaxBlood,
            TraumaConfig.BloodLightAt.Value,
            TraumaConfig.BloodMediumAt.Value,
            TraumaConfig.BloodShockAt.Value);

        if (stage != prev)
        {
            state.SetBloodStage((int)stage);
            OnStageChanged(prev, stage, LocalPlayer.Is(c));
        }

        if (downed) { state.BloodAccum = 0f; return; }

        state.BloodAccum += dt;
        if (state.BloodAccum < 1f) return;
        float secs = state.BloodAccum;
        state.BloodAccum = 0f;

        bool bleeding = AnyBleeding(c, state);

        // Шок + кровотечение: HP тает быстрее (без кровотечения — не тает)
        if (stage == Stage.Shock && bleeding)
        {
            float drain = TraumaSystem.MaxHp(c) * TraumaConfig.ShockHpDrainPctPerSec.Value / 100f * secs;
            float newHp = c.hp - drain;
            if (TestMode.On && newHp < 1f) newHp = 1f;
            if (newHp <= 0f) TraumaSystem.KillPublic(c, "hemorrhagic shock");
            else c.hp = newHp;
        }

        // Восстановление крови без сна: нет кровотечений, персонаж сыт и не хочет пить
        if (!bleeding && status.bloodVolume < MaxBlood && NotStarving(status))
        {
            float dayLen = GameConfigs.dayLength > 1f ? GameConfigs.dayLength : 1440f;
            float add = TraumaConfig.BloodRegenAwakeMlPerDay.Value / dayLen * secs;
            status.bloodVolume = Mathf.Min(MaxBlood, status.bloodVolume + add);
        }
    }

    private static bool NotStarving(CharacterStatusData s)
    {
        try
        {
            bool fed = s.maxHunger <= 0f || s.hunger / s.maxHunger > 0.25f;
            bool watered = s.maxThirst <= 0f || s.thirst / s.maxThirst > 0.25f;
            return fed && watered;
        }
        catch { return true; }
    }

    public static bool AnyBleeding(HumanCharacterController c, CharacterTrauma state)
    {
        if (state != null && state.HeavyBleedCount > 0) return true;
        var data = c?.characterData?.bodypartsData;
        if (data == null) return false;
        for (int i = 0; i < CharacterTrauma.Count; i++)
        {
            var d = data.GetBodyPartDataByID(i);
            if (d != null && d.isBleeding) return true;
        }
        return false;
    }

    private static void OnStageChanged(Stage from, Stage to, bool notify)
    {
        Plugin.Logger.LogInfo($"[Blood] stage {from} -> {to}");
        if (!notify) return;

        if (to > from)
        {
            switch (to)
            {
                case Stage.Light: TraumaUi.NotifyKey("notify.blood.light"); break;
                case Stage.Medium: TraumaUi.NotifyKey("notify.blood.medium"); break;
                case Stage.Shock: TraumaUi.NotifyKey("notify.blood.shock"); break;
            }
        }
        else if (to == Stage.Normal)
            TraumaUi.NotifyKey("notify.blood.restored");
        else
            TraumaUi.NotifyKey("notify.blood.improved", Label(to));
    }

    public static string Label(Stage s) => s switch
    {
        Stage.Light => Loc.Get("blood.stage.light"),
        Stage.Medium => Loc.Get("blood.stage.medium"),
        Stage.Shock => Loc.Get("blood.stage.shock"),
        _ => null,
    };

    public static string Label(Stage s, bool ru) => s switch
    {
        Stage.Light => Loc.Get("blood.stage.light", ru),
        Stage.Medium => Loc.Get("blood.stage.medium", ru),
        Stage.Shock => Loc.Get("blood.stage.shock", ru),
        _ => null,
    };

    public static string Color(Stage s) => s switch
    {
        Stage.Light => "#FFB000",
        Stage.Medium => "#FF6A00",
        _ => "#FF2A2A",
    };
}
