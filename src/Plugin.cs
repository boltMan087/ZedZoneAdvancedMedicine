using System;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using AdvancedMedicine.Trauma;

namespace AdvancedMedicine;

[BepInPlugin(Guid, Name, Version)]
public class Plugin : BasePlugin
{
    public const string Guid = "advancedmedicine";
    public const string Name = "Advanced Medicine";
    public const string Version = "0.10.4";

    internal static ManualLogSource Logger;
    internal static ConfigEntry<bool> DebugLog;

    public override void Load()
    {
        Logger = Log;
        DebugLog = Config.Bind("Debug", "LogHealthEvents", false,
            "Писать в LogOutput.log попадания, травмы и лечение локального игрока.");
        TraumaConfig.Bind(Config);

        DebugTools.GameTestBridge.Initialize();
        PatchAllSafe(new Harmony(Guid));
        AddComponent<TraumaBehaviour>();
        Logger.LogInfo($"{Name} {Version} loaded");
    }

    /// <summary>Патчим каждый класс отдельно: если игра обновится и метод пропадёт, сломается только он.</summary>
    private static void PatchAllSafe(Harmony harmony)
    {
        var types = typeof(Plugin).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), false).Any());
        int ok = 0, fail = 0;
        foreach (var t in types)
        {
            try
            {
                var patched = harmony.CreateClassProcessor(t).Patch();
                if (patched == null || patched.Count == 0) throw new InvalidOperationException("No target was patched.");
                ok++;
            }
            catch (Exception e)
            {
                fail++;
                Logger.LogWarning($"Patch {t.Name} failed: {e.GetBaseException().Message}");
            }
        }
        Logger.LogInfo($"Patches: {ok} ok, {fail} failed");
    }
}
