using System;
using System.Collections.Generic;
using UnityEngine;
using AdvancedMedicine.Core;

namespace AdvancedMedicine.Trauma;

public enum TraumaPreset
{
    Soft,      // травмы дают только штрафы, без смертей от частей тела
    Standard,  // смерть решает общий HP; ноль на голове/торсе — тяжёлые состояния
    Hardcore,  // как в Tarkov: ноль на голове/торсе — сразу «ранен»/смерть
}

/// <summary>
/// Связь мода с ванильной прокачкой: навыки дерева (Обработка ран, Восстановление конечностей, Крепкое тело)
/// и черты персонажа. Значения читаются из CharacterData и кэшируются на секунду.
/// </summary>
internal static class Balance
{
    // ID черт персонажа (из выгрузки CharacterPerkAttrManager)
    public const int TraitHardened = 6103;     // Закалённый
    public const int TraitAdrenaline = 6106;   // Адреналин
    public const int TraitSturdy = 6125;       // Крепыш
    public const int TraitBrittleBones = 6203; // Хрупкие кости
    public const int TraitPanic = 6206;        // Паника
    public const int TraitFrail = 6225;        // Хрупкий
    public const int TraitLimp = 6226;         // Хромота

    private static float _nextRefresh;
    private static readonly HashSet<int> _traits = new();
    private static float _bleedResist, _limbDmgReduce, _limbRecovery, _debuffResist;

    public static TraumaPreset Preset => TraumaConfig.Preset.Value;

    private static void Refresh()
    {
        if (Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + 1f;
        var c = LocalPlayer.Alive();
        var cd = c?.characterData;
        if (cd == null) return;
        try
        {
            _bleedResist = Mathf.Clamp01(cd.skillProperty_BleedResistFloat);
            _limbDmgReduce = Mathf.Clamp01(cd.skillProperty_LimbDamageReduceFloat);
            _limbRecovery = Mathf.Max(0f, cd.skillProperty_LimbRecoveryFloat);
            _debuffResist = Mathf.Clamp01(cd.skillProperty_DebuffResistFloat);
            _traits.Clear();
            if (cd.perkList != null) foreach (int id in cd.perkList) _traits.Add(id);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Balance] refresh: {e.Message}"); }
    }

    /// <summary>Обработка ран: шанс и сила сильного кровотечения.</summary>
    public static float BleedResist { get { Refresh(); return _bleedResist; } }
    /// <summary>Обработка ран: шанс перелома и урон с уничтоженной конечности.</summary>
    public static float LimbDamageReduce { get { Refresh(); return _limbDmgReduce; } }
    /// <summary>Восстановление конечностей: скорость срастания перелома.</summary>
    public static float LimbRecovery { get { Refresh(); return _limbRecovery; } }
    /// <summary>Крепкое тело: сила штрафов от переломов, длительность обезболивающего.</summary>
    public static float DebuffResist { get { Refresh(); return _debuffResist; } }

    public static bool Has(int traitId) { Refresh(); return _traits.Contains(traitId); }

    /// <summary>Множитель шанса перелома от черт.</summary>
    public static float FractureTraitMult(int partId)
    {
        float m = 1f;
        if (Has(TraitHardened)) m *= 0.75f;
        if (Has(TraitBrittleBones)) m *= 1.5f;
        if (Has(TraitLimp) && (partId == TraumaState.LLeg || partId == TraumaState.RLeg)) m *= 1.3f;
        return m;
    }

    /// <summary>Множитель кровопотери от черт.</summary>
    public static float BloodLossTraitMult()
    {
        float m = 1f;
        if (Has(TraitSturdy)) m *= 0.85f;
        if (Has(TraitFrail)) m *= 1.2f;
        return m;
    }

    /// <summary>Сила штрафов от переломов (0..∞): Крепкое тело ослабляет, Паника усиливает.</summary>
    public static float PenaltyStrength() =>
        PureLogic.ComputePenaltyStrength(DebuffResist, Has(TraitPanic));

    /// <summary>Адреналин: при HP ниже 30% штрафы от переломов не действуют.</summary>
    public static bool AdrenalineActive(HumanCharacterController c)
    {
        if (c == null || !Has(TraitAdrenaline)) return false;
        float max = TraumaSystem.MaxHp(c);
        return max > 0f && c.hp / max < 0.3f;
    }

    public static string Describe() =>
        $"preset={Preset} bleedRes={BleedResist:0.##} limbDmgRed={LimbDamageReduce:0.##} limbRec={LimbRecovery:0.##} debuffRes={DebuffResist:0.##} " +
        $"traits=[{string.Join(",", _traits)}]";
}
