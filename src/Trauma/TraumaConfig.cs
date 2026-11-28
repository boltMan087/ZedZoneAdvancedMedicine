using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using AdvancedMedicine.Damage;

namespace AdvancedMedicine.Trauma;

/// <summary>Все настройки баланса лежат в BepInEx/config/advancedmedicine.cfg.</summary>
internal static class TraumaConfig
{
    public static ConfigEntry<TraumaPreset> Preset;
    public static ConfigEntry<float> HeavyBleedMinPartDamage;
    public static ConfigEntry<float> FractureMinPartDamage;
    public static ConfigEntry<float> VitalZeroExtraDamage;
    public static ConfigEntry<float> CriticalHpDrain, StabilizationPercent;
    public static ConfigEntry<float> ContusionAimMultiplier;
    public static ConfigEntry<bool> LethalHeadTorso;
    public static ConfigEntry<bool> LethalSkipsDowned;
    public static ConfigEntry<float> ReviveVitalPercent;
    public static ConfigEntry<float> VitalMaxDamagePerHitPercent;
    public static ConfigEntry<bool> OverflowEnabled;
    public static ConfigEntry<float> OverflowMultiplier;

    public static ConfigEntry<float> HeavyBleedDrainPctPerSec;
    public static ConfigEntry<float> HeavyBleedPartDrainPerSec;

    public static ConfigEntry<float> FractureSpeedOneLeg;
    public static ConfigEntry<float> FractureSpeedBothLegs;
    public static ConfigEntry<float> FractureNaturalHealMinutes;
    public static ConfigEntry<bool> FractureBlocksRun;
    public static ConfigEntry<float> FractureAimSpreadPerArm;
    public static ConfigEntry<bool> BandageSplintsFracture;
    public static ConfigEntry<float> MedkitGlobalHpPerPoint;
    public static ConfigEntry<float> PainkillerMinutes;
    public static ConfigEntry<float> HeavyBleedBloodMlPerSec;
    public static ConfigEntry<float> BloodLightAt, BloodMediumAt, BloodShockAt;
    public static ConfigEntry<float> BloodLightStaminaRegen, BloodMediumSpeed, BloodMediumAim, BloodShockSpeed;
    public static ConfigEntry<float> ShockHpDrainPctPerSec, BloodRegenAwakeMlPerDay;
    public static ConfigEntry<bool> Notifications;
    public static ConfigEntry<string> PainkillerIdsRaw;
    public static readonly HashSet<int> PainkillerIds = new();
    public static ConfigEntry<bool> EnableTestTools;
    public static ConfigEntry<bool> AutoDump;


    public static ConfigEntry<float> ExplosionSpreadMultiplier;
    public static ConfigEntry<float> ExplosionPerPartChanceScale;

    public sealed class KindRules
    {
        public ConfigEntry<float> HeavyBleedBase, HeavyBleedPerDamage, FractureBase, FracturePerDamage;
    }

    public static readonly Dictionary<DamageKind, KindRules> Rules = new();

    public static void Bind(ConfigFile cfg)
    {
        Preset = cfg.Bind("General", "Preset", TraumaPreset.Standard,
            "Soft — травмы дают только штрафы. Standard — смерть решает общий HP, ноль на голове/торсе даёт контузию/проникающее " +
            "ранение и двойной урон по ним. Hardcore — как в Tarkov: ноль на голове/торсе сразу роняет.");
        HeavyBleedMinPartDamage = cfg.Bind("Thresholds", "HeavyBleedMinPartDamage", 0.35f,
            "Сильное кровотечение возможно только если удар снял не меньше этой доли HP части тела.");
        FractureMinPartDamage = cfg.Bind("Thresholds", "FractureMinPartDamage", 0.5f,
            "Перелом возможен только если удар снял не меньше этой доли HP конечности.");
        VitalZeroExtraDamage = cfg.Bind("Standard", "VitalZeroExtraDamage", 1f,
            "Standard: удар по голове/торсу на нуле дополнительно снимает столько же общего HP, умноженного на это число (1 = двойной урон).");
        CriticalHpDrain = cfg.Bind("Standard", "CriticalHpDrainPercentPerSecond", 0.25f,
            new ConfigDescription("Критическая травма головы/торса: потеря % максимального общего HP в секунду, суммарно за обе части.",
            new AcceptableValueRange<float>(0f, 10f)));
        StabilizationPercent = cfg.Bind("Standard", "StabilizationPartHpPercent", 10f,
            new ConfigDescription("Для стабилизации критической головы/торса нужно лечение аптечкой до этого % HP части тела.",
            new AcceptableValueRange<float>(1f, 100f)));
        ContusionAimMultiplier = cfg.Bind("Standard", "ContusionAimMultiplier", 1.6f,
            "Standard: голова на нуле (контузия) — во сколько раз шире разброс прицела.");
        LethalHeadTorso = cfg.Bind("Lethal", "HeadTorsoZeroKills", true,
            "Только для Preset=Hardcore: если голова или торс уходят в 0, персонаж падает/умирает.");
        LethalSkipsDowned = cfg.Bind("Lethal", "InstantDeathSkipsDowned", false,
            "false: при нуле головы или торса персонаж падает в ванильное состояние «ранен» (союзник может поднять). " +
            "true: сразу настоящая смерть.");
        ReviveVitalPercent = cfg.Bind("Lethal", "ReviveVitalPercent", 15f,
            "После того как подняли из «ранен», голова и торс восстанавливаются хотя бы до этого % от максимума.");
        VitalMaxDamagePerHitPercent = cfg.Bind("Lethal", "VitalMaxDamagePerHitPercent", 100f,
            "Одно попадание снимает с головы или торса не больше этого % от их максимума. " +
            "45 = с полного здоровья умираешь с 3-го попадания, с подбитого — со 2-го. 100 = без ограничения (один выстрел).");
        OverflowEnabled = cfg.Bind("Overflow", "Enabled", true,
            "Урон по уничтоженной (0 HP) конечности распределяется по остальным частям тела.");
        OverflowMultiplier = cfg.Bind("Overflow", "Multiplier", 0.7f,
            "Какая доля урона переходит на остальные части тела.");

        BloodLightAt = cfg.Bind("Blood", "LightBelow", 0.8f, "Лёгкая кровопотеря: объём крови ниже этой доли от максимума.");
        BloodMediumAt = cfg.Bind("Blood", "MediumBelow", 0.65f, "Средняя кровопотеря: ниже этой доли.");
        BloodShockAt = cfg.Bind("Blood", "ShockBelow", 0.5f, "Геморрагический шок: ниже этой доли. Смерть — ванильная, при 1900 мл.");
        BloodLightStaminaRegen = cfg.Bind("Blood", "LightStaminaRegenMult", 0.75f, "Лёгкая и хуже: множитель восстановления выносливости.");
        BloodMediumSpeed = cfg.Bind("Blood", "MediumSpeedMult", 0.9f, "Средняя: множитель скорости.");
        BloodMediumAim = cfg.Bind("Blood", "MediumAimSpreadMult", 1.25f, "Средняя и хуже: множитель разброса прицела.");
        BloodShockSpeed = cfg.Bind("Blood", "ShockSpeedMult", 0.75f, "Шок: множитель скорости (бег запрещён).");
        ShockHpDrainPctPerSec = cfg.Bind("Blood", "ShockHpDrainPercentPerSecond", 0.1f,
            "Шок: дополнительная потеря общего HP (% от максимума в секунду), только пока идёт кровотечение.");
        BloodRegenAwakeMlPerDay = cfg.Bind("Blood", "AwakeRegenMlPerDay", 200f,
            "Восстановление крови без сна (мл за игровые сутки), если нет кровотечений и персонаж сыт и не хочет пить. Во сне — ванильные 800.");
        HeavyBleedDrainPctPerSec = cfg.Bind("HeavyBleed", "DrainPercentOfMaxHpPerSecond", 0.35f,
            "Сколько % от максимального общего HP в секунду отнимает одно сильное кровотечение.");
        HeavyBleedPartDrainPerSec = cfg.Bind("HeavyBleed", "PartHpDrainPerSecond", 0.6f,
            "Сколько HP в секунду теряет сама кровоточащая часть тела.");

        FractureSpeedOneLeg = cfg.Bind("Fracture", "SpeedMultiplierOneLeg", 0.75f, "Скорость с одной сломанной ногой.");
        FractureSpeedBothLegs = cfg.Bind("Fracture", "SpeedMultiplierBothLegs", 0.55f, "Скорость с двумя сломанными ногами.");
        FractureNaturalHealMinutes = cfg.Bind("Fracture", "NaturalHealMinutes", 20f,
            "Через сколько реальных минут перелом срастается сам. 0 = никогда (только лечением).");
        FractureBlocksRun = cfg.Bind("Fracture", "BrokenLegBlocksRunning", true,
            "Со сломанной ногой нельзя бежать (пока не действует обезболивающее).");
        FractureAimSpreadPerArm = cfg.Bind("Fracture", "AimSpreadPerBrokenArm", 0.75f,
            "Насколько шире разброс прицела за каждую сломанную руку (0.75 = +75%).");
        BandageSplintsFracture = cfg.Bind("Fracture", "BandageActsAsSplint", false,
            "Бинт или ткань на сломанную конечность работает как шина и снимает перелом (если нет настоящей шины).");
        MedkitGlobalHpPerPoint = cfg.Bind("Medkit", "GlobalHpPerPoint", 5f,
            "Сколько общего HP персонажа восстанавливает каждое очко аптечки, потраченное на HP части тела.");
        PainkillerMinutes = cfg.Bind("Painkiller", "DurationMinutes", 5f,
            "Сколько реальных минут обезболивающее убирает штрафы от переломов.");
        HeavyBleedBloodMlPerSec = cfg.Bind("HeavyBleed", "BloodLossMlPerSecond", 20f,
            "Сколько мл крови в секунду уносит одно сильное кровотечение (видно в панели: ОБЪЁМ КРОВИ).");
        Notifications = cfg.Bind("UI", "Notifications", true,
            "Ванильные уведомления о травмах и лечении.");
        PainkillerIdsRaw = cfg.Bind("Painkiller", "VanillaPainkillerItemIds", "222",
            "ID ванильных предметов, которые работают как обезболивающее (через запятую). 222 — «обезболивающее».");
        PainkillerIds.Clear();
        foreach (var s in PainkillerIdsRaw.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(s, out int id)) PainkillerIds.Add(id);
        EnableTestTools = cfg.Bind("Debug", "EnableTestTools", false,
            "Тестовые инструменты (только через игровую консоль `): zz god | zz heal | zz med | zz ally [self] | zz dump | zz status.");
        AutoDump = cfg.Bind("Debug", "AutoDumpGameData", false,
            "Выгружать при каждом запуске перки, навыки и предметы игры в BepInEx/advmed_dump_*.txt (для разработки).");


        ExplosionSpreadMultiplier = cfg.Bind("Explosion", "SpreadMultiplier", 0.6f,
            "Взрыв приходит без части тела. Эта доля снятого общего HP делится поровну между всеми частями тела.");
        ExplosionPerPartChanceScale = cfg.Bind("Explosion", "PerPartChanceScale", 0.35f,
            "Множитель шансов Chance.Explosion для каждой из 6 частей тела (бросок идёт на каждую).");

        // Шанс = Base + PerDamage * (урон по части / макс. HP части), обрезается до [0..1].
        Add(cfg, DamageKind.Gunshot,   0.15f, 0.60f, 0.10f, 0.60f);
        Add(cfg, DamageKind.Explosion, 0.25f, 0.40f, 0.30f, 0.50f);
        Add(cfg, DamageKind.Bite,      0.05f, 0.25f, 0.00f, 0.00f);
        Add(cfg, DamageKind.Melee,     0.02f, 0.15f, 0.10f, 0.50f);
        Add(cfg, DamageKind.Fall,      0.00f, 0.00f, 0.20f, 0.80f);
        Add(cfg, DamageKind.Unknown,   0.00f, 0.00f, 0.00f, 0.00f);
    }

    private static void Add(ConfigFile cfg, DamageKind kind, float hb, float hbd, float fb, float fbd)
    {
        string s = "Chance." + kind;
        Rules[kind] = new KindRules
        {
            HeavyBleedBase = cfg.Bind(s, "HeavyBleedBase", hb, "Базовый шанс сильного кровотечения."),
            HeavyBleedPerDamage = cfg.Bind(s, "HeavyBleedPerDamage", hbd, "Прибавка к шансу за долю снятого HP части."),
            FractureBase = cfg.Bind(s, "FractureBase", fb, "Базовый шанс перелома (только руки и ноги)."),
            FracturePerDamage = cfg.Bind(s, "FracturePerDamage", fbd, "Прибавка к шансу перелома за долю снятого HP части."),
        };
    }
}
