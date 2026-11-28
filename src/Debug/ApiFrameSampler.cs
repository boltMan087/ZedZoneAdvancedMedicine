using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Stage = AdvancedMedicine.DebugTools.ApiSaveWriteProbe.Stage;

namespace AdvancedMedicine.DebugTools;

internal static class ApiFrameSampler
{
    [Flags]
    internal enum Work { None = 0, Observation = 1, Settlement = 2, SaveRequest = 4, SaveRead = 8, SaveReadStart = 16 }

    private sealed record Run(string Name, int FrameLimit, long Started)
    {
        internal readonly List<Frame> Frames = new(8192);
        internal readonly Dictionary<int, (long Total, long OutsideDriver)> NativeSaves = new();
        internal readonly Dictionary<int, long> NativeWrites = new();
        internal readonly List<NativeWrite> Writes = new();
    }

    private readonly record struct Frame(int Index, Work Work, long Health, long Driver, long Interval);
    private sealed record NativeWrite(int Frame, long Total, ApiSaveWriteProbe.Write Timing, bool Success)
    {
        internal long? StageTicks(Stage stage) => Timing.Calls[(int)stage] == 0 ? null : Timing.Ticks[(int)stage];
        internal long? Screenshot => StageTicks(Stage.CameraRender) + StageTicks(Stage.ReadPixels) + StageTicks(Stage.EncodePng);
        internal long? FileSwap => StageTicks(Stage.Replace) ?? StageTicks(Stage.Move);
        internal long Other => Total - Timing.Ticks.Sum();
    }

    private static Run _run;
    private static Work _work;
    private static long _previous;
    internal static bool Active => _run != null && _run.Frames.Count < _run.FrameLimit;
    internal static bool MeasureHostSaves => _run?.Name == "api_perf_coop";

    internal static object Start(string name)
    {
        if (_run != null || !GameTestBridge.Enabled)
            throw new InvalidOperationException("Frame timing requires an idle isolated test bridge.");
        ApiSaveWriteProbe.Install();
        _previous = 0;
        // Fix the sampling cadence inside the disposable benchmark process.
        Application.targetFrameRate = 60;
        _run = new(name, 8192, Stopwatch.GetTimestamp());
        return new { passed = true };
    }

    internal static void BeginFrame() => _work = Work.None;

    internal static void Mark(Work work)
    {
        if (Active) _work |= work;
    }

    internal static void Record(long health, long driver, long now)
    {
        if (!Active) return;
        _run.Frames.Add(new(Time.frameCount, _work, health, driver, _previous == 0 ? 0 : now - _previous));
        _previous = now;
    }

    internal static void RecordNativeSave(long ticks, bool insideDriver)
    {
        if (!Active) return;
        int index = Time.frameCount;
        var previous = _run.NativeSaves.GetValueOrDefault(index);
        _run.NativeSaves[index] = (previous.Total + ticks, previous.OutsideDriver + (insideDriver ? 0 : ticks));
    }

    internal static void RecordNativeWrite(long ticks, ApiSaveWriteProbe.Write timing, bool success)
    {
        if (!Active) return;
        int index = Time.frameCount;
        _run.NativeWrites[index] = _run.NativeWrites.GetValueOrDefault(index) + ticks;
        _run.Writes.Add(new(index, ticks, timing, success));
    }

    internal static object Stop()
    {
        var run = _run ?? throw new InvalidOperationException("No frame timing run is active.");
        _run = null;
        var frames = run.Frames;
        return new
        {
            passed = frames.Count > 0 && frames.Count < run.FrameLimit,
            run.Name, frameCount = frames.Count, stopwatchHz = Stopwatch.Frequency,
            runtime = Environment.Version.ToString(), unity = Application.unityVersion,
            cpu = SystemInfo.processorType, targetFrameRate = Application.targetFrameRate,
            elapsedSeconds = (Stopwatch.GetTimestamp() - run.Started) / (double)Stopwatch.Frequency,
            interval = Stats(frames.Where(frame => frame.Interval > 0).Select(frame => frame.Interval)),
            nativeWriteInterval = Stats(frames.Where(frame => frame.Interval > 0 &&
                run.NativeWrites.ContainsKey(frame.Index - 1)).Select(frame => frame.Interval)),
            health = Stats(frames.Select(frame => frame.Health)),
            driver = Stats(frames.Select(frame => frame.Driver)),
            total = Total(frames),
            background = Total(frames.Where(frame => frame.Work == Work.None && !run.NativeSaves.ContainsKey(frame.Index))),
            observation = Total(frames.Where(frame => frame.Work == Work.Observation && !run.NativeSaves.ContainsKey(frame.Index))),
            settlement = Group(Work.Settlement),
            saveRequest = Group(Work.SaveRequest),
            saveRead = Group(Work.SaveRead),
            saveReadStart = Group(Work.SaveReadStart),
            nativeSave = Stats(run.NativeSaves.Values.Select(timing => timing.Total)),
            nativeWrite = Stats(run.NativeWrites.Values),
            nativeWriteStages = ReportWrites(run.Writes),
        };

        object Group(Work work) => Total(frames.Where(frame => (frame.Work & work) != 0));
        object Total(IEnumerable<Frame> selection) => Stats(selection.Select(frame =>
            frame.Health + frame.Driver + run.NativeSaves.GetValueOrDefault(frame.Index).OutsideDriver));
    }

    private static object ReportWrites(List<NativeWrite> writes)
    {
        var successful = writes.Where(write => write.Success).ToArray();
        var slowest = writes.MaxBy(write => write.Total);
        var slowestSerialization = writes.Where(write => write.StageTicks(Stage.Serialize).HasValue)
            .MaxBy(write => write.StageTicks(Stage.Serialize));
        return new
        {
            successful = successful.Length,
            failed = writes.Count - successful.Length,
            screenshot = StageStats(write => write.Screenshot),
            cameraRender = StageStats(write => write.StageTicks(Stage.CameraRender)),
            readPixels = StageStats(write => write.StageTicks(Stage.ReadPixels)),
            encodePng = StageStats(write => write.StageTicks(Stage.EncodePng)),
            playerQuickbar = StageStats(write => write.StageTicks(Stage.PlayerQuickbar)),
            serialize = StageStats(write => write.StageTicks(Stage.Serialize)),
            serializeFileWrite = StageStats(write => write.Timing.SerializationFileTicks),
            flushToDisk = StageStats(write => write.StageTicks(Stage.FlushToDisk)),
            fileSwap = StageStats(write => write.FileSwap),
            other = StageStats(write => write.Other),
            slowest = slowest == null ? null : Sample(slowest),
            slowestSerialization = slowestSerialization == null ? null : Sample(slowestSerialization),
            samples = writes.Select(Sample).ToArray(),
        };

        object StageStats(Func<NativeWrite, long?> select) =>
            Stats(successful.Select(select).OfType<long>());

        static object Sample(NativeWrite write) => new
        {
            frame = write.Frame,
            success = write.Success,
            totalMs = Milliseconds(write.Total),
            screenshotMs = Ms(write.Screenshot),
            cameraRenderMs = Ms(write.StageTicks(Stage.CameraRender)),
            readPixelsMs = Ms(write.StageTicks(Stage.ReadPixels)),
            encodePngMs = Ms(write.StageTicks(Stage.EncodePng)),
            playerQuickbarMs = Ms(write.StageTicks(Stage.PlayerQuickbar)),
            serializeMs = Ms(write.StageTicks(Stage.Serialize)),
            serializeCpuMs = write.Timing.SerializationCpuTime * .0001,
            serializeThreadCycles = write.Timing.SerializationCycles,
            serializeFileWriteMs = Milliseconds(write.Timing.SerializationFileTicks),
            serializeLongestFileWriteMs = Milliseconds(write.Timing.SerializationLongestFileWrite),
            serializeFileWriteCalls = write.Timing.SerializationFileWrites,
            serializeFileWriteBytes = write.Timing.SerializationFileBytes,
            flushToDiskMs = Ms(write.StageTicks(Stage.FlushToDisk)),
            fileSwapMs = Ms(write.FileSwap),
            fileSwapMethod = write.StageTicks(Stage.Replace).HasValue ? "Replace" :
                write.StageTicks(Stage.Move).HasValue ? "Move" : null,
            otherMs = Milliseconds(write.Other),
        };

        static double? Ms(long? ticks) => ticks.HasValue ? Milliseconds(ticks.Value) : null;
    }

    private static object Stats(IEnumerable<long> values)
    {
        var sorted = values.OrderBy(ticks => ticks).ToArray();
        if (sorted.Length == 0) return new { count = 0 };
        return new
        {
            count = sorted.Length, p50Ms = Percentile(.5), p95Ms = Percentile(.95), p99Ms = Percentile(.99),
            meanMs = Milliseconds(sorted.Average()), maxMs = Milliseconds(sorted[^1]),
            over2Ms = sorted.Count(ticks => Milliseconds(ticks) > 2),
        };

        double Percentile(double p) => Milliseconds(sorted[(int)Math.Ceiling(sorted.Length * p) - 1]);
    }

    private static double Milliseconds(double ticks) => ticks * 1000d / Stopwatch.Frequency;
}
