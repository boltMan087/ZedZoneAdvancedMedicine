using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace AdvancedMedicine.DebugTools;

internal static class ApiSaveWriteProbe
{
    internal enum Stage { CameraRender, ReadPixels, EncodePng, PlayerQuickbar, Serialize, FlushToDisk, Replace, Move }

    private static readonly int StageCount = Enum.GetValues<Stage>().Length;

    internal sealed class Write
    {
        internal readonly Write Previous = _current;
        internal readonly long Started = Stopwatch.GetTimestamp();
        internal readonly long[] Ticks = new long[StageCount];
        internal readonly int[] Calls = new int[StageCount];
        internal bool InsideStage;
        internal bool FileSwapObserved;
        internal IntPtr SerializationFile;
        internal long? SerializationCpuTime;
        internal ulong? SerializationCycles;
        internal long SerializationFileTicks;
        internal long SerializationLongestFileWrite;
        internal int SerializationFileWrites;
        internal long SerializationFileBytes;
    }

    private readonly record struct SerializationSample(long Started, long? CpuTime, ulong? Cycles);
    private static readonly Dictionary<MethodBase, Stage> Stages = new();
    [ThreadStatic] private static Write _current;

    internal static void Install()
    {
        if (Stages.Count != 0) return;
        var harmony = new Harmony(Plugin.Guid + ".api-save-write-probe");
        var prefix = new HarmonyMethod(typeof(ApiSaveWriteProbe), nameof(BeginStage));
        var finalizer = new HarmonyMethod(typeof(ApiSaveWriteProbe), nameof(EndStage));
        try
        {
            Patch(Stage.CameraRender, typeof(Camera), nameof(Camera.Render));
            Patch(Stage.ReadPixels, typeof(Texture2D), nameof(Texture2D.ReadPixels),
                typeof(Rect), typeof(int), typeof(int));
            Patch(Stage.EncodePng, typeof(ImageConversion), nameof(ImageConversion.EncodeToPNG), typeof(Texture2D));
            Patch(Stage.PlayerQuickbar, typeof(ShortcutPanel), nameof(ShortcutPanel.CollectInto), typeof(CharacterData));
            PatchSerialization();
            Patch(Stage.FlushToDisk, typeof(Il2CppSystem.IO.FileStream), nameof(Il2CppSystem.IO.FileStream.Flush), typeof(bool));
            Patch(Stage.Replace, typeof(Il2CppSystem.IO.File), nameof(Il2CppSystem.IO.File.Replace),
                typeof(string), typeof(string), typeof(string), typeof(bool));
            Patch(Stage.Move, typeof(Il2CppSystem.IO.File), nameof(Il2CppSystem.IO.File.Move), typeof(string), typeof(string));
        }
        catch
        {
            harmony.UnpatchSelf();
            Stages.Clear();
            throw;
        }

        void Patch(Stage stage, Type type, string name, params Type[] parameters)
        {
            var method = AccessTools.DeclaredMethod(type, name, parameters)
                ?? throw new MissingMethodException(type.FullName, name);
            Stages.Add(method, stage);
            var stagePrefix = stage == Stage.FlushToDisk
                ? new HarmonyMethod(typeof(ApiSaveWriteProbe), nameof(BeginFlush))
                : prefix;
            harmony.Patch(method, prefix: stagePrefix, finalizer: finalizer);
        }

        void PatchSerialization()
        {
            var serialize = AccessTools.DeclaredMethod(typeof(ZZProtoModel), nameof(ZZProtoModel.Serialize),
                new[] { typeof(Il2CppSystem.IO.Stream), typeof(Il2CppSystem.Object) })
                ?? throw new MissingMethodException(nameof(ZZProtoModel.Serialize));
            harmony.Patch(serialize,
                prefix: new HarmonyMethod(typeof(ApiSaveWriteProbe), nameof(BeginSerialization)),
                finalizer: new HarmonyMethod(typeof(ApiSaveWriteProbe), nameof(EndSerialization)));

            var write = AccessTools.DeclaredMethod(typeof(Il2CppSystem.IO.MonoIO), nameof(Il2CppSystem.IO.MonoIO.Write),
                new[] { typeof(Il2CppSystem.Runtime.InteropServices.SafeHandle), typeof(Il2CppStructArray<byte>),
                    typeof(int), typeof(int), typeof(Il2CppSystem.IO.MonoIOError).MakeByRefType() })
                ?? throw new MissingMethodException(nameof(Il2CppSystem.IO.MonoIO.Write));
            harmony.Patch(write,
                prefix: new HarmonyMethod(typeof(ApiSaveWriteProbe), nameof(BeginSerializationFileWrite)),
                finalizer: new HarmonyMethod(typeof(ApiSaveWriteProbe), nameof(EndSerializationFileWrite)));
        }
    }

    internal static Write BeginWrite() => _current = new Write();

    internal static void EndWrite(Write write, bool success)
    {
        long total = Stopwatch.GetTimestamp() - write.Started;
        _current = write.Previous;
        ApiFrameSampler.RecordNativeWrite(total, write, success);
    }

    private static void BeginFlush(bool __0, out long __state)
    {
        __state = 0;
        if (__0) BeginStage(out __state);
    }

    private static void BeginStage(out long __state)
    {
        __state = 0;
        if (_current == null || _current.InsideStage || _current.FileSwapObserved) return;
        _current.InsideStage = true;
        __state = Stopwatch.GetTimestamp();
    }

    private static void EndStage(MethodBase __originalMethod, long __state)
    {
        if (__state == 0) return;
        RecordStage(Stages[__originalMethod], __state);
    }

    private static void RecordStage(Stage stage, long started)
    {
        long elapsed = Stopwatch.GetTimestamp() - started;
        _current.Ticks[(int)stage] += elapsed;
        _current.Calls[(int)stage]++;
        // Subsequent file operations can belong to Steam Cloud bookkeeping.
        _current.FileSwapObserved = stage is Stage.Replace or Stage.Move;
        _current.InsideStage = false;
    }

    private static void BeginSerialization(Il2CppSystem.IO.Stream __0, out SerializationSample __state)
    {
        BeginStage(out long started);
        __state = default;
        if (started == 0) return;
        // The interop field addresses the existing handle. The SafeFileHandle getter can flush.
        _current.SerializationFile = __0?.TryCast<Il2CppSystem.IO.FileStream>()?.safeHandle?.Pointer ?? IntPtr.Zero;
        __state = new(started, ReadThreadCpuTime(), ReadThreadCycles());
    }

    private static void EndSerialization(SerializationSample __state)
    {
        if (__state.Started == 0) return;
        _current.SerializationFile = IntPtr.Zero;
        _current.SerializationCycles = ReadThreadCycles() - __state.Cycles;
        _current.SerializationCpuTime = ReadThreadCpuTime() - __state.CpuTime;
        RecordStage(Stage.Serialize, __state.Started);
    }

    private static void BeginSerializationFileWrite(Il2CppSystem.Runtime.InteropServices.SafeHandle __0, out long __state)
    {
        __state = _current != null && _current.SerializationFile != IntPtr.Zero &&
            __0 != null && __0.Pointer == _current.SerializationFile ? Stopwatch.GetTimestamp() : 0;
    }

    private static void EndSerializationFileWrite(long __state, int __result)
    {
        if (__state == 0) return;
        long elapsed = Stopwatch.GetTimestamp() - __state;
        _current.SerializationFileTicks += elapsed;
        _current.SerializationLongestFileWrite = Math.Max(_current.SerializationLongestFileWrite, elapsed);
        _current.SerializationFileWrites++;
        _current.SerializationFileBytes += Math.Max(0, __result);
    }

    private static long? ReadThreadCpuTime() => OperatingSystem.IsWindows() &&
        GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user) ? kernel + user : null;

    private static ulong? ReadThreadCycles() => OperatingSystem.IsWindows() &&
        QueryThreadCycleTime(GetCurrentThread(), out ulong cycles) ? cycles : null;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
}
