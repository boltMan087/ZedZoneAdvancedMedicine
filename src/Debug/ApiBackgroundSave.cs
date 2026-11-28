using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdvancedMedicine.Api;
using AdvancedMedicine.Api.V1;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using NativeMemoryStream = Il2CppSystem.IO.MemoryStream;
using NativeStream = Il2CppSystem.IO.Stream;
using UnityEngine;
using ZedZone.Net;

namespace AdvancedMedicine.DebugTools;

// Opt-in experiment for one autosave slot in a disposable single-player profile.
internal static class ApiBackgroundSave
{
    private sealed record Candidate(long Revision, long Generation, string Slot, string Mode)
    {
        internal string Temp;
        internal string Backup;
        internal bool DrainRequested;
        internal bool CloudFlagRequested;
        internal byte[] Payload;
        internal int BufferCapacityBytes;
        internal double BufferCopyMs;
    }

    private sealed record Commit(long Generation, string Outcome, double FlushMs, double SwapMs, string Error)
    {
        public double BufferedWriteMs { get; init; }
        public int PayloadBytes { get; init; }
        public int BufferCapacityBytes { get; init; }
        public double BufferCopyMs { get; init; }
        public bool? PayloadMatchesFile { get; init; }
    }
    private sealed class Publication(Task<Commit> commit, bool cloudFlagRequested)
    {
        internal readonly ApiWorldSaveProbe.Save WorldSave = ApiWorldSaveProbe.Current;
        internal readonly Task<Commit> Commit = commit;
        internal readonly bool CloudFlagRequested = cloudFlagRequested;
        internal InGameController.__c__DisplayClass51_0 Notification;
        internal NetCharacterSave CharacterWriter;
        internal string CharacterReason;
        internal Func<Il2CppSystem.Threading.Tasks.Task<bool>> StartBackup;
        internal Il2CppSystem.Threading.Tasks.TaskCompletionSource<bool> BackupResult;
        internal Il2CppSystem.Threading.Tasks.Task<bool> NativeBackup;
        internal bool Dispatched;
    }

    private static readonly object SlotGate = new();
    private static readonly List<Task<Commit>> Writes = new();
    private static readonly List<Publication> Publications = new();
    private static readonly ManualResetEventSlim ReleaseHeldWrite = new(false);
    private static string _slot;
    private static string _nextMode;
    private static long _revision;
    private static long _generation;
    private static bool _memoryStream;
    [ThreadStatic] private static Candidate _candidate;
    [ThreadStatic] private static Publication _stepWrite;
    private static int _completedBackups;
    internal static bool Enabled => _slot != null;

    internal static object Enable(string profile, bool memoryStream)
    {
        var game = GameController.instance?.gameData;
        if (Enabled || !GameTestBridge.Enabled || !Application.isBatchMode || NetworkManager.isOnline ||
            NetCharacterSave.detachedWriteSession || game == null || game.isStoryMode || string.IsNullOrEmpty(game.id))
            throw new InvalidOperationException("The background save experiment requires a disposable offline sandbox.");
        string slot = SlotPath(game.id, GameDataManager.autoSaveSlotIndex);
        if (!slot.StartsWith(Path.GetFullPath(profile) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(slot))
            throw new InvalidOperationException("The autosave is outside the prepared test profile.");

        var harmony = new Harmony(Plugin.Guid + ".api-background-save-test");
        try
        {
            Patch(typeof(GameDataManager), nameof(GameDataManager.SaveGameData), nameof(BeginWrite), nameof(EndWrite),
                typeof(GameData), typeof(int), typeof(bool), typeof(long));
            Patch(typeof(Il2CppSystem.IO.FileStream), nameof(Il2CppSystem.IO.FileStream.Flush), nameof(DrainBuffers), null,
                typeof(bool));
            Patch(typeof(Il2CppSystem.IO.File), nameof(Il2CppSystem.IO.File.Replace), nameof(StageReplace), null,
                typeof(string), typeof(string), typeof(string), typeof(bool));
            Patch(typeof(Il2CppSystem.IO.File), nameof(Il2CppSystem.IO.File.Move), nameof(StageMove), null,
                typeof(string), typeof(string));
            Patch(typeof(ChunkDataManager), nameof(ChunkDataManager.BackupMapDataAsync), nameof(DelayMapBackup), null,
                typeof(string), typeof(string), typeof(int), typeof(long));
            Patch(typeof(ChunkDataManager), nameof(ChunkDataManager.BackupSandboxMaps), nameof(DelaySandboxBackup), null,
                typeof(GameData), typeof(string), typeof(int), typeof(long));
            Patch(typeof(InGameController.__c__DisplayClass51_0), "_SaveCurrentGameDataCoroutine_b__0",
                nameof(DelayNotification), null, typeof(bool));
            Patch(typeof(NetCharacterSave), nameof(NetCharacterSave.WriteBack), nameof(DelayCharacterWrite), null,
                typeof(string));
            Patch(typeof(SteamCloudManager), "WriteUploadPendingFlag", nameof(DelayCloudFlag), null);
            if (memoryStream)
                Patch(typeof(ZZProtoModel), nameof(ZZProtoModel.Serialize), nameof(RedirectSerialization),
                    nameof(FinishSerialization), typeof(NativeStream), typeof(Il2CppSystem.Object));
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
        _generation = game.saveGeneration;
        _memoryStream = memoryStream;
        _slot = slot;
        return new { passed = true, slot };

        void Patch(Type type, string method, string prefix, string finalizer, params Type[] parameters)
        {
            harmony.Patch(AccessTools.DeclaredMethod(type, method, parameters) ?? throw new MissingMethodException(type.FullName, method),
                prefix: new HarmonyMethod(typeof(ApiBackgroundSave), prefix) { priority = Priority.Last },
                finalizer: finalizer == null ? null : new HarmonyMethod(typeof(ApiBackgroundSave), finalizer));
        }
    }

    private static string SlotPath(string id, int index) => Path.GetFullPath(Path.Combine(GameConfigs.gameDataSavingPath,
        FormattableString.Invariant($"{id}{GameDataManager.slotIndexStr}{index}.game")));

    private static bool BeginWrite(GameData __0, int __1, long __3, ref bool __result, out Candidate __state)
    {
        __state = null;
        if (!Enabled || __0 == null || __1 != GameDataManager.autoSaveSlotIndex ||
            !string.Equals(_slot, SlotPath(__0.id, __1), StringComparison.OrdinalIgnoreCase)) return true;
        lock (SlotGate)
        {
            if (__3 > 0 && __3 < _generation)
            {
                __result = false;
                return false;
            }
            _generation = Math.Max(_generation, __3);
            ++_revision;
            if (GameMedkitAutosaveTiming.OwnedStep && __3 > 0)
            {
                __state = _candidate = new(_revision, __3, _slot, _nextMode);
                _nextMode = null;
            }
        }
        return true;
    }

    private static void DrainBuffers(Il2CppSystem.IO.FileStream __instance, ref bool __0)
    {
        var candidate = _candidate;
        if (candidate == null || !__0 || !IsNativeTemp(candidate, __instance.Name)) return;
        __0 = false;
        candidate.DrainRequested = true;
    }

    private static void RedirectSerialization(ref NativeStream __0, Il2CppSystem.Object __1,
        out NativeMemoryStream __state)
    {
        __state = null;
        var candidate = _candidate;
        if (candidate == null || !IsNativeTemp(candidate, __0?.TryCast<Il2CppSystem.IO.FileStream>()?.Name)) return;
        if (candidate.Mode == "compare")
        {
            var reference = new NativeMemoryStream();
            try
            {
                // Both streams see the same live snapshot during this unmeasured check.
                ZZProtoModel.Serialize(reference, __1);
                CapturePayload(candidate, reference);
            }
            finally { reference.Close(); }
            return;
        }
        __state = new NativeMemoryStream();
        __0 = __state;
    }

    private static void FinishSerialization(NativeMemoryStream __state, Exception __exception)
    {
        if (__state == null) return;
        try
        {
            if (__exception == null) CapturePayload(_candidate, __state);
        }
        finally { __state.Close(); }
    }

    private static void CapturePayload(Candidate candidate, NativeMemoryStream stream)
    {
        long start = Stopwatch.GetTimestamp();
        candidate.BufferCapacityBytes = stream.Capacity;
        candidate.Payload = stream.GetBuffer().AsSpan()[..checked((int)stream.Length)].ToArray();
        candidate.BufferCopyMs = Elapsed(start);
        if (candidate.Payload.Length == 0) throw new IOException("The game serializer produced an empty snapshot.");
    }

    private static bool StageReplace(string __0, string __1, string __2) => StageSwap(__0, __1, __2);
    private static bool StageMove(string __0, string __1) => StageSwap(__0, __1, null);

    private static bool StageSwap(string source, string destination, string backup)
    {
        var candidate = _candidate;
        if (candidate?.DrainRequested != true ||
            !string.Equals(candidate.Slot, Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)) return true;
        if (!IsNativeTemp(candidate, source))
            throw new IOException("Unexpected source path for staged autosave.");
        if (_memoryStream && candidate.Payload == null)
            throw new IOException("No captured memory buffer for staged autosave.");
        var stagedPath = candidate.Slot + $".{Guid.NewGuid():N}.am-pending";
        File.Move(source, stagedPath);
        candidate.Temp = stagedPath;
        candidate.Backup = backup;
        return false;
    }

    private static bool IsNativeTemp(Candidate candidate, string path) =>
        !string.IsNullOrEmpty(path) &&
        string.Equals(candidate.Slot + ".tmp", Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

    private static bool DelayCloudFlag()
    {
        if (_candidate?.Temp == null) return true;
        _candidate.CloudFlagRequested = true;
        return false;
    }

    private static void EndWrite(Candidate __state, ref bool __result, Exception __exception)
    {
        if (__state == null) return;
        _candidate = null;
        if (!__result || __exception != null || __state.Temp == null)
        {
            if (__state.Temp != null) File.Delete(__state.Temp);
            if (__state.DrainRequested) __result = false;
            return;
        }
        var task = Task.Run(() => Publish(__state));
        _stepWrite = new(task, __state.CloudFlagRequested);
        Publications.Add(_stepWrite);
        Writes.Add(task);
        GameMedkitDriver.TrackExperimentalWrite(task);
    }

    private static Commit Publish(Candidate candidate)
    {
        double flush = 0;
        double swap = 0;
        double bufferedWrite = 0;
        bool? payloadMatchesFile = null;
        try
        {
            if (candidate.Mode == "compare")
            {
                payloadMatchesFile = File.ReadAllBytes(candidate.Temp).AsSpan().SequenceEqual(candidate.Payload);
                if (payloadMatchesFile != true) throw new IOException("The file and memory serializers produced different bytes.");
            }
            using (var stream = new FileStream(candidate.Temp, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                long start = Stopwatch.GetTimestamp();
                if (candidate.Payload != null && candidate.Mode != "compare")
                {
                    if (stream.Length != 0) throw new IOException("The memory serializer also wrote to the staging file.");
                    stream.Write(candidate.Payload);
                    bufferedWrite = Elapsed(start);
                    start = Stopwatch.GetTimestamp();
                }
                stream.Flush(flushToDisk: true);
                flush = Elapsed(start);
            }
            if ((candidate.Mode == "hold" || candidate.Mode == "fail") && !ReleaseHeldWrite.Wait(TimeSpan.FromSeconds(20)))
                throw new IOException("Timed out waiting for competing write.");
            if (candidate.Mode == "fail") throw new IOException("Injected failure before slot replacement.");
            lock (SlotGate)
            {
                if (candidate.Revision != _revision || candidate.Generation != _generation)
                    return Result("superseded");
                long start = Stopwatch.GetTimestamp();
                if (candidate.Backup == null) File.Move(candidate.Temp, candidate.Slot);
                else File.Replace(candidate.Temp, candidate.Slot, candidate.Backup, ignoreMetadataErrors: true);
                swap = Elapsed(start);
            }
            return Result("published");
        }
        catch (IOException error) { return Result("failed", error.Message); }
        catch (UnauthorizedAccessException error) { return Result("failed", error.Message); }
        finally
        {
            try { File.Delete(candidate.Temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        Commit Result(string outcome, string error = null) =>
            new(candidate.Generation, outcome, flush, swap, error)
            {
                BufferedWriteMs = bufferedWrite,
                PayloadBytes = candidate.Payload?.Length ?? 0,
                BufferCapacityBytes = candidate.BufferCapacityBytes,
                BufferCopyMs = candidate.BufferCopyMs,
                PayloadMatchesFile = payloadMatchesFile,
            };
    }

    internal static void EndStep() => _stepWrite = null;

    private static bool DelayNotification(InGameController.__c__DisplayClass51_0 __instance)
    {
        if (_stepWrite == null) return true;
        _stepWrite.Notification = __instance;
        return false;
    }

    private static bool DelayCharacterWrite(NetCharacterSave __instance, string __0)
    {
        if (_stepWrite == null) return true;
        _stepWrite.CharacterWriter = __instance;
        _stepWrite.CharacterReason = __0;
        return false;
    }

    private static bool DelayMapBackup(ChunkDataManager __instance, string __0, string __1, int __2, long __3,
        ref Il2CppSystem.Threading.Tasks.Task<bool> __result) =>
        DelayBackup(__3, () => __instance.BackupMapDataAsync(__0, __1, __2, __3), ref __result);

    private static bool DelaySandboxBackup(ChunkDataManager __instance, GameData __0, string __1, int __2, long __3,
        ref Il2CppSystem.Threading.Tasks.Task<bool> __result) =>
        DelayBackup(__3, () => __instance.BackupSandboxMaps(__0, __1, __2, __3), ref __result);

    private static bool DelayBackup(long generation, Func<Il2CppSystem.Threading.Tasks.Task<bool>> start,
        ref Il2CppSystem.Threading.Tasks.Task<bool> result)
    {
        var write = _stepWrite;
        if (write == null || generation != _generation) return true;
        write.StartBackup = start;
        write.BackupResult = new();
        result = write.BackupResult.Task;
        return false;
    }

    internal static void PollPublications()
    {
        for (int index = Publications.Count - 1; index >= 0; index--)
        {
            var publication = Publications[index];
            if (!publication.Commit.IsCompleted) continue;
            long start = Stopwatch.GetTimestamp();
            var previousProbe = ApiWorldSaveProbe.SetCurrent(publication.WorldSave);
            try
            {
                if (!publication.Dispatched)
                {
                    publication.Dispatched = true;
                    bool published = publication.Commit.IsCompletedSuccessfully && publication.Commit.Result.Outcome == "published" &&
                        publication.Commit.Result.Generation == _generation;
                    if (published && publication.CloudFlagRequested) SteamCloudManager.WriteUploadPendingFlag();
                    publication.Notification?._SaveCurrentGameDataCoroutine_b__0(published);
                    if (published)
                    {
                        publication.CharacterWriter?.WriteBack(publication.CharacterReason);
                        publication.NativeBackup = publication.StartBackup?.Invoke();
                    }
                }
                if (publication.NativeBackup?.IsCompleted == false) continue;
                bool backedUp = publication.NativeBackup?.IsCompletedSuccessfully == true && publication.NativeBackup.Result;
                if (backedUp) _completedBackups++;
                publication.BackupResult?.TrySetResult(backedUp);
            }
            catch (Exception error)
            {
                Plugin.Logger.LogError($"[Background save test] Follow-up failed: {error.Message}");
                publication.BackupResult?.TrySetResult(false);
            }
            finally
            {
                ApiWorldSaveProbe.Leave(previousProbe, start, deferred: true);
                ApiFrameSampler.RecordNativeSave(Stopwatch.GetTimestamp() - start, insideDriver: false);
            }
            Publications.RemoveAt(index);
        }
    }

    private static double Elapsed(long start) => (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;

    internal static object Report()
    {
        using var process = Process.GetCurrentProcess();
        return new
        {
            passed = Enabled,
            queued = Writes.Count,
            pending = Writes.Count(write => !write.IsCompleted),
            faulted = Writes.Count(write => write.IsFaulted),
            completedBackups = _completedBackups,
            peakWorkingSetBytes = process.PeakWorkingSet64,
            completed = Writes.Where(write => write.IsCompletedSuccessfully).Select(write => write.Result).ToArray(),
        };
    }

    internal static object Arm(string mode)
    {
        if (!Enabled || (mode == "compare" && !_memoryStream) ||
            _nextMode != null || Writes.Any(write => !write.IsCompleted))
            throw new InvalidOperationException("The isolated writer is busy.");
        ReleaseHeldWrite.Reset();
        _nextMode = mode;
        return new { passed = true };
    }

    internal static object WriteCompetingGeneration()
    {
        if (!Enabled || Writes.LastOrDefault()?.IsCompleted != false || _nextMode != null)
            throw new InvalidOperationException("No held test write to supersede.");
        try
        {
            var data = GameController.instance.gameData;
            long generation = GameDataManager.MintSaveGeneration(data);
            bool saved = GameDataManager.instance.SaveGameData(data, GameDataManager.autoSaveSlotIndex, false, generation);
            return new { passed = saved, generation };
        }
        finally { ReleaseHeldWrite.Set(); }
    }

    internal static object Release()
    {
        ReleaseHeldWrite.Set();
        return new { passed = Enabled };
    }

    internal static object ReadReceipts()
    {
        var data = LocalPlayer.Alive()?.characterData;
        var world = MedicineApi.Connect().OpenCurrentWorld().Value;
        var treatments = world?.OpenTreatments().Value;
        if (data == null || treatments == null) return new { passed = false };
        var game = GameController.instance.gameData;
        var snapshot = GameMedkitSave.Read(data, game.id);
        var operations = snapshot?.Operations.Select(operation =>
        {
            var receipt = treatments.GetReceipt(operation.Request.OperationId).Value;
            return new
            {
                id = operation.Request.OperationId,
                outcome = receipt?.Outcome.ToString(),
                matches = receipt == operation.Receipt,
            };
        }).ToArray();
        return new { passed = operations != null, game.saveGeneration, operations };
    }
}
