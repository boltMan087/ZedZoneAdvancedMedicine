using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using ZedZone.Net;

namespace AdvancedMedicine.DebugTools;

internal static class ApiWorldSaveProbe
{
    private enum Stage { WorldPreparation, ChunkCollection, ChunkWrite, ChunkWait, GameFile, CharacterProfile, BackupLaunch }

    internal sealed class Save(IntPtr routine, long started)
    {
        internal readonly IntPtr Routine = routine;
        internal readonly long Started = started;
        internal long Finished;
        internal long ChunkStarted;
        internal long ChunkFinished;
        internal long BackupWaitStarted;
        internal long BackupWaitFinished;
        internal IntPtr BackupWaiter;
        internal bool Failed;
        internal bool InsideStage;
        internal readonly Dictionary<int, long[]> Frames = new();
    }

    private static readonly Stage[] Stages = Enum.GetValues<Stage>();
    private static readonly Dictionary<MethodBase, Stage> Methods = new();
    private static readonly Dictionary<IntPtr, Save> Saves = new();
    private static readonly List<Save> Samples = new();
    [ThreadStatic] private static Save _current;
    internal static Save Current => _current;

    internal static object Install()
    {
        if (!GameTestBridge.Enabled || Methods.Count != 0)
            throw new InvalidOperationException("World-save timing requires a fresh isolated test run.");
        var harmony = new Harmony(Plugin.Guid + ".world-save-probe");
        try
        {
            Patch(Stage.WorldPreparation, typeof(CorpseLootDropQueue), nameof(CorpseLootDropQueue.FlushAll));
            Patch(Stage.WorldPreparation, typeof(CataclysmManager), nameof(CataclysmManager.WriteBackForSave));
            Patch(Stage.WorldPreparation, typeof(VisitorStateService), nameof(VisitorStateService.CaptureFromLive));
            Patch(Stage.ChunkCollection, typeof(InGameController), "CollectPlayerReachChunks");
            Patch(Stage.ChunkCollection, typeof(ChunkDataManager), "CollectPendingSaveChunks");
            Patch(Stage.ChunkWrite, typeof(ChunkData), nameof(ChunkData.SaveChunk));
            Patch(Stage.ChunkWrite, typeof(ChunkDataManager), "FlushPendingSaves");
            Patch(Stage.ChunkWrite, typeof(ChunkDataManager), "FinishPendingSaveFlush");
            Patch(Stage.ChunkWait, typeof(ChunkDataManager), "WaitAllPendingChunkSaves");
            Patch(Stage.GameFile, typeof(GameDataManager), nameof(GameDataManager.SaveGameData));
            Patch(Stage.CharacterProfile, typeof(NetCharacterSave), nameof(NetCharacterSave.WriteBack));
            Patch(Stage.BackupLaunch, typeof(ChunkDataManager), nameof(ChunkDataManager.BackupMapDataAsync));
            Patch(Stage.BackupLaunch, typeof(ChunkDataManager), nameof(ChunkDataManager.BackupSandboxMaps));
            Patch(Stage.BackupLaunch, typeof(ChunkDataManager), nameof(ChunkDataManager.BackupStoryModeMaps));
            var wait = AccessTools.DeclaredMethod(typeof(ChunkDataManager), nameof(ChunkDataManager.WaitForBackup));
            harmony.Patch(wait ?? throw new MissingMethodException(nameof(ChunkDataManager.WaitForBackup)),
                postfix: new HarmonyMethod(typeof(ApiWorldSaveProbe), nameof(BeginBackupWait)));
        }
        catch
        {
            harmony.UnpatchSelf();
            Methods.Clear();
            throw;
        }
        return new { passed = true };

        void Patch(Stage stage, Type type, string name)
        {
            var method = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.FullName, name);
            Methods.Add(method, stage);
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ApiWorldSaveProbe), nameof(BeginStage)),
                finalizer: new HarmonyMethod(typeof(ApiWorldSaveProbe), nameof(EndStage)));
        }
    }

    internal static Save Enter(InGameController._SaveWorldThenGameCoroutine_d__60 routine, long started)
    {
        if (Methods.Count == 0 || started == 0) return SetCurrent(null);
        if (!Saves.TryGetValue(routine.Pointer, out var save))
        {
            Saves[routine.Pointer] = save = new(routine.Pointer, started);
            Samples.Add(save);
        }
        if (save.BackupWaiter != IntPtr.Zero && routine.__2__current?.Pointer == save.BackupWaiter)
        {
            save.BackupWaitFinished = started;
            save.BackupWaiter = IntPtr.Zero;
        }
        return SetCurrent(save);
    }

    internal static Save SetCurrent(Save save)
    {
        var previous = _current;
        _current = save;
        return previous;
    }

    internal static void Leave(Save previous, long started, bool deferred, bool complete = false, bool failed = false)
    {
        var save = _current;
        _current = previous;
        if (save == null || started == 0) return;
        long end = Stopwatch.GetTimestamp();
        Frame(save)[Stages.Length + (deferred ? 1 : 0)] += end - started;
        if (complete || failed)
        {
            save.Finished = end;
            Saves.Remove(save.Routine);
        }
        if (failed) save.Failed = true;
    }

    private static long[] Frame(Save save)
    {
        int index = Time.frameCount;
        if (!save.Frames.TryGetValue(index, out var ticks)) save.Frames[index] = ticks = new long[Stages.Length + 2];
        return ticks;
    }

    private static void BeginStage(out long __state)
    {
        __state = 0;
        if (_current == null || _current.InsideStage) return;
        _current.InsideStage = true;
        __state = Stopwatch.GetTimestamp();
    }

    private static void EndStage(MethodBase __originalMethod, long __state)
    {
        if (__state == 0) return;
        long end = Stopwatch.GetTimestamp();
        Stage stage = Methods[__originalMethod];
        Frame(_current)[(int)stage] += end - __state;
        if (stage is Stage.ChunkCollection or Stage.ChunkWrite or Stage.ChunkWait)
        {
            if (_current.ChunkStarted == 0) _current.ChunkStarted = __state;
            _current.ChunkFinished = end;
        }
        _current.InsideStage = false;
    }

    private static void BeginBackupWait(Il2CppSystem.Collections.IEnumerator __result)
    {
        if (_current == null || __result == null) return;
        _current.BackupWaitStarted = Stopwatch.GetTimestamp();
        _current.BackupWaiter = __result.Pointer;
    }

    internal static object Report()
    {
        var saves = Samples.Select(save => new
        {
            complete = save.Finished != 0,
            save.Failed,
            elapsedMs = Duration(save.Started, save.Finished),
            chunkWindowMs = Duration(save.ChunkStarted, save.ChunkFinished),
            backupWaitMs = Duration(save.BackupWaitStarted, save.BackupWaitFinished),
            frames = save.Frames.OrderBy(pair => pair.Key).Select(pair => new
            {
                frame = pair.Key,
                coroutineMs = Ms(pair.Value[Stages.Length]),
                deferredMs = Ms(pair.Value[Stages.Length + 1]),
                stagesMs = Stages.ToDictionary(stage => stage.ToString(), stage => Ms(pair.Value[(int)stage])),
            }).ToArray(),
        }).ToArray();
        return new { passed = saves.Length > 0 && saves.All(save => save.complete && !save.Failed), saves };
    }

    private static double? Duration(long start, long end) => start != 0 && end >= start ? Ms(end - start) : null;
    private static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;
}
