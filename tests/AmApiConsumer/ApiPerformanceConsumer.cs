#if !STRICT
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;

namespace AmApiConsumer.Optional;

internal static class ApiPerformanceConsumer
{
    private static readonly ProcedureId Procedure = new("advancedmedicine:medkit");

    internal static async Task Run(string directory)
    {
        string command = Path.Combine(directory, "api-performance.command");
        try
        {
            while (true)
            {
                if (!File.Exists(command))
                {
                    await Task.Delay(15);
                    continue;
                }

                string request;
                try
                {
                    request = File.ReadAllText(command);
                    File.Delete(command);
                }
                catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33)
                {
                    await Task.Delay(15);
                    continue;
                }
                string[] fields = request.Split(' ');
                if (fields[0] == "stop") return;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var result = fields[0] switch
                {
                    "reads" => await Reads(timeout.Token),
                    "registry" => await Registry(new PatientId(Guid.Parse(fields[2])), timeout.Token),
                    "treatment" => await Treatment(timeout.Token),
                    _ => throw new InvalidOperationException("Unknown performance command.")
                };
                ConsumerPlugin.Write("perf-" + fields[1], result);
            }
        }
        catch (Exception e) { ConsumerPlugin.Write("treatment-error", new { error = e.ToString() }); }
    }

    private static async Task<object> Registry(PatientId id, CancellationToken token)
    {
        MedicalWorld world;
        PatientInfo patient;
        var byKind = new PatientQuery(PatientKind.NonPlayerCharacter);
        while (true)
        {
            world = MedicineApi.Connect().OpenCurrentWorld().Value;
            var page = world?.ListPatients(byKind, pageSize: MedicalWorld.MaxPatientPageSize).Value;
            patient = page?.Patients.FirstOrDefault(row => row.Id == id) ?? default;
            if (patient.Id == id) break;
            if (token.IsCancellationRequested)
                throw new InvalidOperationException($"NPC {id} is absent. World {world?.SessionId}, Get {world?.Get(id).Status}, " +
                    $"first page: {string.Join(", ", page?.Patients.Select(row => $"{row.Id}: {row.DisplayName}") ?? Array.Empty<string>())}.");
            await Task.Delay(30);
        }

        var query = byKind with { NameContains = patient.DisplayName };

        var ids = Enumerable.Repeat(patient.Id, MedicalWorld.MaxBatchSize).ToArray();
        ids[0] = world.LocalPatient;
        const int workers = 4;
        const int calls = 10000;
        var batches = await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Task.Run(() =>
        {
            var listTicks = new long[calls];
            var batchTicks = new long[calls];
            for (int i = 0; i < calls; i++)
            {
                token.ThrowIfCancellationRequested();
                long started = Stopwatch.GetTimestamp();
                var page = world.ListPatients(query, pageSize: MedicalWorld.MaxPatientPageSize);
                listTicks[i] = Stopwatch.GetTimestamp() - started;
                Require(page.IsSuccess && page.Value.Patients.Any(row => row.Id == id));
                started = Stopwatch.GetTimestamp();
                var batch = world.GetMany(ids);
                batchTicks[i] = Stopwatch.GetTimestamp() - started;
                Require(batch.IsSuccess && batch.Value.Count == ids.Length && batch.Value[0].IsSuccess &&
                    batch.Value[1].Value?.Patient == patient.Id && ReferenceEquals(batch.Value[1].Value, batch.Value[^1].Value));
            }
            return (listTicks, batchTicks);
        }, token)));
        return new { passed = true, workers, callsPerWorkerPerRoute = calls, batchSize = ids.Length,
            list = Stats(batches.SelectMany(row => row.listTicks).ToArray()),
            batch = Stats(batches.SelectMany(row => row.batchTicks).ToArray()) };
    }

    private static async Task<object> Reads(CancellationToken token)
    {
        var (world, treatments, request) = await Fixture(token);
        var patient = world.LocalPatient;
        var batch = Enumerable.Repeat(patient, 32).ToArray();
        batch[^1] = default;
        var routes = new (string Name, Func<bool> Call)[]
        {
            ("Get", () => world.Get(patient).IsSuccess),
            ("GetMany32", () => world.GetMany(batch).IsSuccess),
            ("ListAvailable", () => treatments.ListAvailable(patient, Procedure).IsSuccess),
            ("Quote", () => treatments.Quote(request.Intent).IsSuccess),
            ("GetReceiptMiss", () => treatments.GetReceipt(request.OperationId).Status == ApiStatus.ReceiptNotFound),
        };
        const int warmup = 20000;
        const int samples = 50000;
        var single = routes.Select(route =>
        {
            for (int i = 0; i < warmup; i++) Require(route.Call());
            var ticks = new long[samples];
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < ticks.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                bool ok = route.Call();
                ticks[i] = Stopwatch.GetTimestamp() - start;
                Require(ok);
            }
            double bytesPerCall = (GC.GetAllocatedBytesForCurrentThread() - bytes) / (double)samples;
            return new { route.Name, bytesPerCall, timing = Stats(ticks) };
        }).ToArray();

        const int workers = 4;
        const int bursts = 125;
        const int callsPerBurst = 16;
        const int burstPeriodMs = 64;
        long mixedStarted = Stopwatch.GetTimestamp();
        var mixed = await Task.WhenAll(Enumerable.Range(0, workers).Select(worker => Task.Run(async () =>
        {
            var ticks = new long[bursts * callsPerBurst];
            int cursor = 0;
            for (int i = 0; i < bursts; i++)
            {
                double remaining = i * burstPeriodMs - Ms(Stopwatch.GetTimestamp() - mixedStarted);
                if (remaining > 0) await Task.Delay((int)Math.Ceiling(remaining), token);
                for (int j = 0; j < callsPerBurst; j++)
                {
                    int route = (cursor + worker) % routes.Length;
                    long started = Stopwatch.GetTimestamp();
                    bool ok = routes[route].Call();
                    ticks[cursor++] = Stopwatch.GetTimestamp() - started;
                    Require(ok);
                }
            }
            return ticks;
        }, token)));
        double elapsedSeconds = Ms(Stopwatch.GetTimestamp() - mixedStarted) / 1000;
        return new { passed = true, stopwatchHz = Stopwatch.Frequency, warmup, single, mixed = new
        {
            workers, calls = mixed.Sum(row => row.Length), elapsedSeconds,
            callsPerSecond = mixed.Sum(row => row.Length) / elapsedSeconds,
            timing = Stats(mixed.SelectMany(ticks => ticks).ToArray()),
        } };
    }

    private static async Task<object> Treatment(CancellationToken token)
    {
        long fixtureSince = Stopwatch.GetTimestamp();
        for (int rejected = 0; ; rejected++)
        {
            var (_, treatments, request) = await Fixture(token);
            long started = Stopwatch.GetTimestamp();
            var task = treatments.ApplyAsync(request, token);
            long submitted = Stopwatch.GetTimestamp();
            var accepted = await task;
            long first = Stopwatch.GetTimestamp();
            if (accepted.Status is ApiStatus.RevisionConflict or ApiStatus.WorldUnavailable or ApiStatus.Busy ||
                accepted.Value?.Outcome == TreatmentOutcome.Cancelled)
            {
                await Task.Delay(25, token);
                continue;
            }
            Require(accepted.IsSuccess && accepted.Value?.Outcome == TreatmentOutcome.PendingReconciliation);
            var result = accepted;
            while (result.Value?.Outcome == TreatmentOutcome.PendingReconciliation)
            {
                await Task.Delay(10, token);
                result = treatments.GetReceipt(request.OperationId);
            }
            long confirmed = Stopwatch.GetTimestamp();
            Require(result.IsSuccess && result.Value.Outcome == TreatmentOutcome.Succeeded &&
                result.Value.ConfirmedConsumption == new ItemCost(0, 5));
            return new { passed = true, request.OperationId, rejected, fixtureWaitMs = Ms(started - fixtureSince),
                submissionUs = Ms(submitted - started) * 1000, firstReceiptMs = Ms(first - started),
                confirmationMs = Ms(confirmed - first), totalMs = Ms(confirmed - started) };
        }
    }

    private static async Task<(MedicalWorld, ITreatments, TreatmentRequest)> Fixture(CancellationToken token)
    {
        while (true)
        {
            var world = MedicineApi.Connect().OpenCurrentWorld().Value;
            var treatments = world?.OpenTreatments().Value;
            if (treatments != null && HealthReader.FindTreatment(world, treatments) is TreatmentRequest request)
                return (world, treatments, request);
            await Task.Delay(15, token);
        }
    }

    private static object Stats(long[] ticks)
    {
        Array.Sort(ticks);
        return new { count = ticks.Length, p50Us = Quantile(.5), p95Us = Quantile(.95), p99Us = Quantile(.99),
            maxUs = Ms(ticks[^1]) * 1000 };
        double Quantile(double p) => Ms(ticks[(int)Math.Ceiling(p * ticks.Length) - 1]) * 1000;
    }

    private static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("The benchmark did not exercise an available API route.");
    }
}
#endif
