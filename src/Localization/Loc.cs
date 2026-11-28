using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using UnityEngine;

namespace AdvancedMedicine.Localization;

/// <summary>
/// Локализация мода (ru, en, zh, ja) из встроенных ресурсов data/lang/*.json
/// с возможностью переопределения файлами рядом с плагином (data/lang/*.json).
/// </summary>
internal static class Loc
{
    public static readonly string[] SupportedLangs = { "ru", "en", "zh", "ja" };

    public static string Lang { get; private set; } = "en";
    public static bool Russian => Lang == "ru";

    private static bool _langKnown;
    private static bool _loaded;
    private static float _nextLanguageCheck;

    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new(StringComparer.Ordinal);

    private static string PluginDir => Path.GetDirectoryName(typeof(Loc).Assembly.Location) ?? "";

    public static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        foreach (string code in SupportedLangs)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            Tables[code] = dict;
            LoadLang(code, dict);
        }
    }

    private static void LoadLang(string code, Dictionary<string, string> target)
    {
        string suffix = $"data.lang.{code}.json";
        try
        {
            var asm = typeof(Loc).Assembly;
            foreach (string resName in asm.GetManifestResourceNames())
            {
                if (!resName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream != null)
                {
                    using var sr = new StreamReader(stream);
                    MergeJson(sr.ReadToEnd(), target);
                }
                break;
            }
        }
        catch (Exception e) { Plugin.Logger?.LogWarning($"[Loc] embedded {code}: {e.Message}"); }

        try
        {
            string diskPath = Path.Combine(PluginDir, "data", "lang", $"{code}.json");
            if (File.Exists(diskPath))
                MergeJson(File.ReadAllText(diskPath), target);
        }
        catch (Exception e) { Plugin.Logger?.LogWarning($"[Loc] disk {code}: {e.Message}"); }
    }

    private static void MergeJson(string json, Dictionary<string, string> target)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (map == null) return;
        foreach (var kv in map)
            if (kv.Key != null && kv.Value != null)
                target[kv.Key] = kv.Value;
    }

    public static string ReadDataOverrideText(string relPath)
    {
        try
        {
            string diskPath = Path.Combine(PluginDir, "data", relPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(diskPath)) return File.ReadAllText(diskPath);
        }
        catch (Exception e) { Plugin.Logger?.LogWarning($"[Data] disk read {relPath}: {e.Message}"); }
        return null;
    }

    public static string ReadEmbeddedDataText(string relPath)
    {
        string suffix = "data." + relPath.Replace('/', '.').Replace('\\', '.');
        try
        {
            var asm = typeof(Loc).Assembly;
            foreach (string resName in asm.GetManifestResourceNames())
            {
                if (!resName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream == null) continue;
                using var sr = new StreamReader(stream);
                return sr.ReadToEnd();
            }
        }
        catch (Exception e) { Plugin.Logger?.LogWarning($"[Data] embedded read {relPath}: {e.Message}"); }
        return null;
    }

    public static string DetectLanguageFromSample(string sample)
    {
        if (string.IsNullOrEmpty(sample)) return "en";
        if (Regex.IsMatch(sample, "[\u0400-\u04FF]")) return "ru";
        if (Regex.IsMatch(sample, "[\u3040-\u30FF]") || sample.Contains('頭') || sample.Contains('帯')) return "ja";
        if (Regex.IsMatch(sample, "[\u4E00-\u9FFF]")) return "zh";
        return "en";
    }

    public static void SetLanguage(string code)
    {
        if (string.IsNullOrEmpty(code)) code = "en";
        if (!Tables.ContainsKey(code) && _loaded) code = "en";
        bool changed = Lang != code;
        Lang = code;
        _langKnown = true;
        if (changed) Items.MedItems.RefreshLocalization();
    }

    public static void SetRussianHint(bool ru) => SetLanguage(ru ? "ru" : "en");

    public static void PollGameLanguage()
    {
        if (Time.unscaledTime < _nextLanguageCheck) return;
        _nextLanguageCheck = Time.unscaledTime + 1f;
        SyncGameLanguage();
    }

    public static bool SyncGameLanguage()
    {
        try
        {
            var settings = GameController.instance?.gameSettings;
            if (settings != null)
            {
                string code = LanguageRegistry.ResolveActiveCode(settings);
                if (!string.IsNullOrEmpty(code))
                {
                    int separator = code.IndexOf('-');
                    string language = (separator >= 0 ? code[..separator] : code).ToLowerInvariant();
                    SetLanguage(Array.IndexOf(SupportedLangs, language) >= 0 ? language : "en");
                    return true;
                }
            }

            if (_langKnown) return true;
            var tm = TextManager.instance;
            if (tm == null) return false;
            string head = tm.GetText(80);
            string band = tm.GetText(AidTreatUtil.textBandage);
            string sample = $"{head} {band}".Trim();
            if (string.IsNullOrEmpty(sample)) return false;
            SetLanguage(DetectLanguageFromSample(sample));
            return true;
        }
        catch { return false; }
    }

    public static void EnsureLanguage(HumanCharacterController c)
    {
        if (_langKnown) return;
        if (SyncGameLanguage()) return;
        try
        {
            var d = c?.characterData?.bodypartsData?.GetBodyPartDataByID(0);
            string name = d != null ? Trauma.TraumaUi.PartName(d) : null;
            if (string.IsNullOrEmpty(name)) return;
            SetLanguage(DetectLanguageFromSample(name));
        }
        catch { }
    }

    public static string Get(string key) => Get(key, Lang);

    public static string Get(string key, bool ru) => Get(key, ru ? "ru" : "en");

    public static string Get(string key, string lang)
    {
        EnsureLoaded();
        if (!string.IsNullOrEmpty(lang) && Tables.TryGetValue(lang, out var t) && t.TryGetValue(key, out var v))
            return v;
        if (Tables.TryGetValue("en", out var en) && en.TryGetValue(key, out var ev))
            return ev;
        if (Tables.TryGetValue("ru", out var ru) && ru.TryGetValue(key, out var rv))
            return rv;
        return key;
    }

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);

    public static string Part(int partId)
    {
        if (partId < 0 || partId >= 6) return "?";
        return Get($"part.{partId}");
    }
}
