using System;
using System.Diagnostics;
using AdvancedMedicine.DebugTools;
using HarmonyLib;

namespace AdvancedMedicine.Api;

[HarmonyPatch(typeof(InGameController._SaveWorldThenGameCoroutine_d__60), "MoveNext")]
internal static class GameMedkitAutosaveTiming
{
    [field: ThreadStatic] internal static bool OwnedStep { get; private set; }
    [field: ThreadStatic] internal static bool MeasuringStep { get; private set; }

    private static void Prefix(InGameController._SaveWorldThenGameCoroutine_d__60 __instance,
        out (bool PreviousOwner, bool PreviousMeasurement, long Started, ApiWorldSaveProbe.Save PreviousProbe) __state)
    {
        bool previous = OwnedStep;
        bool previousMeasurement = MeasuringStep;
        OwnedStep = (ApiFrameSampler.Active || ApiBackgroundSave.Enabled) &&
            GameMedkitDriver.OwnsSaveCallback(__instance.onGameFileWritten);
        MeasuringStep = ApiFrameSampler.Active && (OwnedStep || ApiFrameSampler.MeasureHostSaves);
        long started = MeasuringStep ? Stopwatch.GetTimestamp() : 0;
        __state = (previous, previousMeasurement, started, ApiWorldSaveProbe.Enter(__instance, started));
    }

    private static void Finalizer((bool PreviousOwner, bool PreviousMeasurement, long Started, ApiWorldSaveProbe.Save PreviousProbe) __state,
        bool __result, Exception __exception)
    {
        ApiWorldSaveProbe.Leave(__state.PreviousProbe, __state.Started, deferred: false,
            complete: !__result, failed: __exception != null);
        if (OwnedStep && ApiBackgroundSave.Enabled) ApiBackgroundSave.EndStep();
        OwnedStep = __state.PreviousOwner;
        MeasuringStep = __state.PreviousMeasurement;
        if (__state.Started != 0)
            ApiFrameSampler.RecordNativeSave(Stopwatch.GetTimestamp() - __state.Started, GameMedkitDriver.RequestingSave);
    }
}

[HarmonyPatch(typeof(GameDataManager), nameof(GameDataManager.SaveGameData))]
internal static class GameMedkitAutosaveWriteTiming
{
    private static void Prefix(out ApiSaveWriteProbe.Write __state) =>
        __state = GameMedkitAutosaveTiming.MeasuringStep ? ApiSaveWriteProbe.BeginWrite() : null;

    private static void Finalizer(ApiSaveWriteProbe.Write __state, bool __result, Exception __exception)
    {
        if (__state != null) ApiSaveWriteProbe.EndWrite(__state, __result && __exception == null);
    }
}
