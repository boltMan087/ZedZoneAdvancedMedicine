using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using AdvancedMedicine.Trauma.Conditions;

namespace AdvancedMedicine.Trauma;

/// <summary>
/// Травмы живут в сейве персонажа: CharacterData.propertyPairs["zzTrauma"]. Игра сама пишет эти пары
/// в файл сохранения, поэтому загрузка старого сейва возвращает и старые травмы, а другой персонаж — свои.
/// Мы только синхронизируем статическое TraumaState с парой: читаем при смене персонажа, пишем при изменениях.
/// </summary>
internal static class TraumaPersistence
{
    private const string Key = "zzTrauma";
    private static IntPtr _bound = IntPtr.Zero;
    private static CharacterData _boundData;
    private static string _lastWritten;
    private static float _nextWrite;

    /// <summary>Зовётся каждый кадр до логики травм.</summary>
    public static void Tick(HumanCharacterController c)
    {
        var cd = c?.characterData;
        if (cd == null) return;
        EnsureBound(cd);

        if (Time.unscaledTime < _nextWrite) return;
        _nextWrite = Time.unscaledTime + 1f;
        FlushForSave(cd);
    }

    public static void ResetSession()
    {
        Api.GameHealthPublisher.Close();
        Api.GameMedkitDriver.Reset();
        Api.GameMedkitSave.Reset();
        _bound = IntPtr.Zero;
        _boundData = null;
        _lastWritten = null;
        _nextWrite = 0f;
        LocalPlayer.Current = null;
        TraumaState.ResetSession();
        Items.MedItems.ClearPointCache();
    }

    public static void EnsureBound(CharacterData cd)
    {
        if (cd == null || cd.WasCollected || cd.Pointer == IntPtr.Zero) return;
        // Новый персонаж или заново загруженный сейв: подтягиваем его травмы
        if (cd.Pointer != _bound)
        {
            _bound = cd.Pointer;
            _boundData = cd;
            Items.MedItems.ClearPointCache();
            string saved = Read(cd);
            bool ok = TraumaState.Deserialize(saved);
            if (ok) HeavyBleedCondition.RemoveOverlappingBleeds(TraumaState.Local, cd.bodypartsData);
            _lastWritten = saved;
            _nextWrite = 0f;
            Plugin.Logger.LogInfo($"[Save] bound to character '{cd.characterName}' ({cd.characterId}): " +
                                  (ok ? $"restored {saved}" : "no saved trauma"));
        }
    }

    public static bool FlushForSave(CharacterData cd)
    {
        if (cd == null || _boundData == null || _boundData.WasCollected || _bound == IntPtr.Zero) return false;
        bool sameInstance = cd.Pointer == _bound;
        // Сохранение может содержать копию данных текущего персонажа.
        if (!sameInstance && (string.IsNullOrEmpty(cd.characterId) || cd.characterId != _boundData.characterId)) return false;
        string now = TraumaState.Serialize();
        if (sameInstance && now == _lastWritten) return true;
        if (!Write(cd, now)) return false;
        if (sameInstance) _lastWritten = now;
        return true;
    }

    internal static string Read(CharacterData cd, string key = Key)
    {
        var list = cd.propertyPairs;
        if (list == null) return null;
        for (int i = 0; i < list.Count; i++)
        {
            var kv = list[i];
            if (kv != null && kv.key == key) return kv.value;
        }
        return null;
    }

    internal static bool Write(CharacterData cd, string value, string key = Key)
    {
        try
        {
            cd.propertyPairs ??= new Il2CppSystem.Collections.Generic.List<KeyValueDataPair>();
            var list = cd.propertyPairs;
            for (int i = 0; i < list.Count; i++)
            {
                var kv = list[i];
                if (kv != null && kv.key == key) { kv.value = value; return true; }
            }
            list.Add(new KeyValueDataPair { key = key, value = value });
            return true;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Save] write failed: {e.Message}"); }
        return false;
    }
}

[HarmonyPatch(typeof(InGameController), "Init")]
internal static class Patch_TraumaSessionStart
{
    static void Prefix()
    {
        TraumaPersistence.ResetSession();
        Items.CompanionSelfCare.Reset();
        Items.CoopTreatment.Reset();
    }
}

[HarmonyPatch]
internal static class Patch_SaveGameTrauma
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(GameDataManager), nameof(GameDataManager.SaveGameData));
        yield return AccessTools.Method(typeof(GameDataManager), nameof(GameDataManager.SaveGameDataAsync));
    }

    static void Prefix(GameData gameData)
    {
        try { TraumaPersistence.FlushForSave(gameData?.playerData); }
        catch (Exception e) { Plugin.Logger.LogError($"[Save] flush game trauma: {e}"); }
    }
}

[HarmonyPatch(typeof(CharacterDataManager), nameof(CharacterDataManager.SaveCharacterData))]
internal static class Patch_SaveCharacterTrauma
{
    static void Prefix(CharacterData characterData)
    {
        try { TraumaPersistence.FlushForSave(characterData); }
        catch (Exception e) { Plugin.Logger.LogError($"[Save] flush character trauma: {e}"); }
    }
}
