using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

#if STRICT
namespace AmApiConsumer.Strict;
#else
namespace AmApiConsumer.Optional;
#endif

[BepInPlugin(Guid, Name, "1.0.0")]
#if STRICT
[BepInDependency(ProviderGuid, BepInDependency.DependencyFlags.HardDependency)]
#else
[BepInDependency(ProviderGuid, BepInDependency.DependencyFlags.SoftDependency)]
#endif
public sealed class ConsumerPlugin : BasePlugin
{
#if STRICT
    public const string Guid = "am-api-sample.strict";
    public const string Name = "AM API strict sample";
#else
    public const string Guid = "am-api-sample.optional";
    public const string Name = "AM API optional sample";
#endif
    private const string ProviderGuid = "advancedmedicine";

    public override void Load()
    {
        // This entry point has no typed AdvancedMedicine locals or method signatures.
        var plugins = IL2CPPChainloader.Instance.Plugins;
        var provider = plugins.TryGetValue(ProviderGuid, out var info) ? info.Instance : null;
        var status = provider == null ? "Missing" : "Incompatible";
        if (provider != null && provider.GetType().Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(attribute => attribute.Key == "AdvancedMedicine.Api.V1" && attribute.Value == "preview.1"))
        {
            status = "Compatible";
            AttachReader();
        }

        Log.LogInfo($"AM API discovery: {status}");
        Write("discovery", new { status, version = info?.Metadata.Version.ToString() });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AttachReader() => AddComponent<HealthReader>();

    internal static void Write(string name, object data)
    {
        var directory = Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_TEST_DIR");
        if (!string.IsNullOrEmpty(directory))
        {
            var path = Path.Combine(directory, $"{Guid}.{name}.json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(data));
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }
}

public sealed class HealthReader : MonoBehaviour
{
    public HealthReader(IntPtr pointer) : base(pointer) { }

    private readonly MedicineConnection _connection = MedicineApi.Connect();
    private bool _wroteClosed;
    private bool _wroteHealth;
#if !STRICT
    private bool _treatmentStarted;
    private bool _registryStarted;
    private bool _npcTreatmentStarted;
    private bool _coopNpcTreatmentStarted;
#endif

    private void Update()
    {
#if !STRICT
        var directory = Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_TEST_DIR");
        if (!_coopNpcTreatmentStarted && !string.IsNullOrEmpty(directory) &&
            File.Exists(Path.Combine(directory, "api-coop-npc.request")))
        {
            _coopNpcTreatmentStarted = true;
            _ = Task.Run(() => CoopNpcTreatmentConsumer.Run(directory));
        }
        if (!_npcTreatmentStarted && !string.IsNullOrEmpty(directory) &&
            File.Exists(Path.Combine(directory, "api-npc-treatment.request")))
        {
            _npcTreatmentStarted = true;
            _ = Task.Run(() => NpcTreatmentConsumer.Run(directory));
        }
        var registryMarker = string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, "api-patient-registry.request");
        if (!_registryStarted && (_connection.Capabilities & ApiCapabilities.PatientRegistry) != 0 &&
            File.Exists(registryMarker) && Guid.TryParse(File.ReadAllText(registryMarker), out var expectedPatient) &&
            expectedPatient != Guid.Empty)
        {
            _registryStarted = true;
            StartRegistryCheck(new(expectedPatient));
        }
        var marker = string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, "api-public-treatment.request");
        if (!_treatmentStarted && File.Exists(marker))
        {
            string mode = File.ReadAllText(marker).Trim();
            if (mode == "performance")
            {
                _treatmentStarted = true;
                _ = Task.Run(() => ApiPerformanceConsumer.Run(directory));
            }
            else if (mode == "race")
            {
                var raceWorld = _connection.OpenCurrentWorld().Value;
                var treatments = raceWorld?.OpenTreatments().Value;
                var proposed = treatments == null ? null : FindTreatment(raceWorld, treatments);
                if (proposed.HasValue)
                {
                    _treatmentStarted = true;
                    _ = ExerciseRace(directory, raceWorld, treatments, proposed.Value);
                }
            }
            else
            {
                _treatmentStarted = true;
                _ = Task.Run(() => ExerciseTreatments(directory));
            }
        }
#endif
        if (_wroteHealth) return;
        var opened = _connection.OpenCurrentWorld();
        if (!opened.IsSuccess)
        {
            if (_wroteClosed) return;
            ConsumerPlugin.Write("closed", new { status = opened.Status.ToString() });
            _wroteClosed = true;
            return;
        }

        var world = opened.Value;
        var read = world.Get(world.LocalPatient);
        if (!read.IsSuccess || ((_connection.Capabilities & ApiCapabilities.Treatments) != 0 &&
            !world.OpenTreatments().IsSuccess)) return;
        _wroteHealth = true;
        var snapshot = read.Value;
        _ = Task.Run(() => Report(world, snapshot));
    }

#if !STRICT
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StartRegistryCheck(PatientId patient) => _ = Task.Run(() => PatientRegistryConsumer.Run(patient));

    private sealed record PublicResult(Guid SessionId, TreatmentRequest Request, TreatmentReceipt Receipt);

    internal static TreatmentRequest? FindTreatment(MedicalWorld world, ITreatments treatments)
    {
        var procedure = new ProcedureId("advancedmedicine:medkit");
        var kits = treatments.ListAvailable(world.LocalPatient, procedure);
        var candidates = kits.Value?.Where(item => item.ItemDefinitionId == 221 && item.Available.MedkitPoints == 31).ToArray();
        if (candidates?.Length != 1) return null;
        var intent = new TreatmentQuoteRequest(world.LocalPatient, world.LocalPatient, procedure,
            candidates[0].Reference, new(BodyPart.RightArm));
        var quote = treatments.Quote(intent);
        return quote.IsSuccess
            ? new TreatmentRequest(System.Guid.NewGuid(), intent, quote.Value.PatientRevision)
                { SaveGeneration = quote.Value.SaveGeneration }
            : null;
    }

    private static async Task ExerciseRace(string directory, MedicalWorld world, ITreatments treatments, TreatmentRequest request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var cancelDuplicate = new CancellationTokenSource();
        try
        {
            // Queue during one Unity frame. Only submission runs here; every waiter yields before settlement.
            var first = treatments.ApplyAsync(request, deadline.Token).AsTask();
            var abandoned = treatments.ApplyAsync(request, cancelDuplicate.Token).AsTask();
            cancelDuplicate.Cancel();
            var competitors = new TreatmentRequest[12];
            var competing = new Task<ApiResult<TreatmentReceipt>>[competitors.Length];
            var duplicates = new Task<ApiResult<TreatmentReceipt>>[6];
            Parallel.For(0, competitors.Length + duplicates.Length, index =>
            {
                if (index < competitors.Length)
                {
                    competitors[index] = request with { OperationId = System.Guid.NewGuid() };
                    competing[index] = treatments.ApplyAsync(competitors[index], deadline.Token).AsTask();
                }
                else
                    duplicates[index - competitors.Length] = treatments.ApplyAsync(request, deadline.Token).AsTask();
            });
            int busy = competing.Count(call => call.IsCompletedSuccessfully && call.Result.Status == ApiStatus.Busy);
            var conflict = await treatments.ApplyAsync(request with { ExpectedRevision = request.ExpectedRevision + 1 }, deadline.Token);
            if (busy != 5 || conflict.Status != ApiStatus.OperationConflict || !abandoned.IsCanceled)
                throw new InvalidOperationException("Concurrent submissions did not exercise the queue limit, operation conflict and cancelled waiter.");

            var pending = await first;
            var repeated = await Task.WhenAll(duplicates);
            var late = request with { OperationId = System.Guid.NewGuid() };
            var lateResult = await treatments.ApplyAsync(late, deadline.Token);
            if (!pending.IsSuccess || pending.Value?.Outcome != TreatmentOutcome.PendingReconciliation ||
                pending.Value.ConfirmedConsumption != null || repeated.Any(response => response != pending) ||
                !competing.Any(call => !call.IsCompleted) ||
                lateResult.Status != ApiStatus.Busy || treatments.GetReceipt(late.OperationId).Status != ApiStatus.ReceiptNotFound)
                throw new InvalidOperationException("Concurrent calls did not observe one pending settlement during save failure.");
            ConsumerPlugin.Write("pending", new
            {
                request.OperationId, duplicates = repeated.Length, competitors = competitors.Length,
                queueBusy = busy, lateStatus = lateResult.Status.ToString(), conflict = conflict.Status.ToString(),
                cancelledWaiter = abandoned.IsCanceled, outcome = pending.Value.Outcome.ToString()
            });

            var final = pending;
            string probe = Path.Combine(directory, "api-public-treatment.probe");
            bool probed = false;
            while (final.Value.Outcome == TreatmentOutcome.PendingReconciliation)
            {
                await Task.Delay(100, deadline.Token);
                final = treatments.GetReceipt(request.OperationId);
                if (!probed && File.Exists(probe))
                {
                    probed = true;
                    ConsumerPlugin.Write("retry-state", new { request.OperationId, outcome = final.Value?.Outcome.ToString(),
                        consumption = final.Value?.ConfirmedConsumption });
                }
            }
            var results = await Task.WhenAll(competing);
            if (!final.IsSuccess || final.Value.Outcome != TreatmentOutcome.Succeeded ||
                final.Value.ConfirmedConsumption != new ItemCost(0, 5) ||
                (await treatments.ApplyAsync(request, deadline.Token)).Value != final.Value ||
                results.Any(result => result.IsSuccess ? result.Value.Outcome != TreatmentOutcome.Cancelled :
                    result.Status is not (ApiStatus.Busy or ApiStatus.RevisionConflict or ApiStatus.NotAuthorized)))
                throw new InvalidOperationException("Competing operations did not leave exactly one successful debit.");
            for (int i = 0; i < competitors.Length; i++)
            {
                var outcome = treatments.GetReceipt(competitors[i].OperationId).Value?.Outcome;
                var expected = results[i].Status == ApiStatus.Busy ? (TreatmentOutcome?)null :
                    results[i].IsSuccess ? TreatmentOutcome.Cancelled : TreatmentOutcome.NoEffect;
                if (outcome != expected)
                    throw new InvalidOperationException("A competing operation has an unexpected receipt.");
            }
            ConsumerPlugin.Write("race", new
            {
                passed = true, request.OperationId,
                results = results.GroupBy(result => result.IsSuccess ? result.Value.Outcome.ToString() : result.Status.ToString())
                    .ToDictionary(group => group.Key, group => group.Count())
            });
            ConsumerPlugin.Write("applied", new PublicResult(world.SessionId, request, final.Value));
        }
        catch (Exception e) { ConsumerPlugin.Write("treatment-error", new { error = e.ToString() }); }
    }

    private static async Task ExerciseTreatments(string directory)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        try
        {
            var input = File.ReadAllText(Path.Combine(directory, "api-public-treatment.request")).Trim();
            var previous = input == "recover" ? JsonSerializer.Deserialize<PublicResult>(File.ReadAllText(
                Path.Combine(directory, $"{ConsumerPlugin.Guid}.applied.json"))) : null;
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var opened = MedicineApi.Connect().OpenCurrentWorld();
                var treatments = opened.Value?.OpenTreatments().Value;
                if (treatments != null)
                {
                    var world = opened.Value;
                    if (previous != null)
                    {
                        var recovered = treatments.GetReceipt(previous.Request.OperationId);
                        if (world.SessionId == previous.SessionId || recovered.Value != previous.Receipt ||
                            (await treatments.ApplyAsync(previous.Request, deadline.Token)).Value != recovered.Value ||
                            (await treatments.ApplyAsync(previous.Request with
                            { ExpectedRevision = previous.Request.ExpectedRevision + 1 }, deadline.Token)).Status != ApiStatus.OperationConflict)
                            throw new InvalidOperationException("Public recovery did not return the original durable receipt.");
                        ConsumerPlugin.Write("recovered", new { passed = true, world.SessionId, receipt = recovered.Value });
                        return;
                    }
                    if (FindTreatment(world, treatments) is TreatmentRequest request)
                    {
                        var response = await treatments.ApplyAsync(request, deadline.Token);
                        if (response.Status is ApiStatus.RevisionConflict or ApiStatus.WorldUnavailable or ApiStatus.Busy)
                        {
                            await Task.Delay(100, deadline.Token);
                            continue;
                        }
                        if (!response.IsSuccess || response.Value.Outcome is not (TreatmentOutcome.PendingReconciliation or TreatmentOutcome.Succeeded))
                            throw new InvalidOperationException($"Public treatment was rejected: {response.Status} {response.Value?.Outcome}.");
                        while (response.Value.Outcome == TreatmentOutcome.PendingReconciliation)
                        {
                            await Task.Delay(100, deadline.Token);
                            response = treatments.GetReceipt(request.OperationId);
                        }
                        if (response.Value.Outcome != TreatmentOutcome.Succeeded ||
                            response.Value.ConfirmedConsumption != new ItemCost(0, 5) ||
                            (await treatments.ApplyAsync(request, deadline.Token)).Value != response.Value)
                            throw new InvalidOperationException("Public treatment did not produce one committed use.");
                        ConsumerPlugin.Write("applied", new PublicResult(world.SessionId, request, response.Value));
                        return;
                    }
                }
                await Task.Delay(100, deadline.Token);
            }
        }
        catch (Exception e) { ConsumerPlugin.Write("treatment-error", new { error = e.ToString() }); }
    }
#endif

    private static void Report(MedicalWorld world, HealthSnapshot snapshot)
    {
        var batch = world.GetMany(new[] { world.LocalPatient, default, world.LocalPatient });
        var overLimit = world.GetMany(new PatientId[MedicalWorld.MaxBatchSize + 1]);
        var treatment = world.OpenTreatments();
        ConsumerPlugin.Write("health", new
        {
            world.SessionId,
            snapshot.Patient,
            snapshot.Revision,
            snapshot.ObservedGameMilliseconds,
            snapshot.Hp,
            snapshot.BloodMilliliters,
            snapshot.Parts,
            capability = MedicineApi.Connect().Capabilities.ToString(),
            treatment = treatment.Status.ToString(),
            batch = batch.IsSuccess ? batch.Value.Select(row => row.Status.ToString()).ToArray() : null,
            sameBatchSnapshot = batch.IsSuccess && ReferenceEquals(batch.Value[0].Value, batch.Value[2].Value),
            readOnlyParts = snapshot.Parts is System.Collections.Generic.IList<PartHealth> parts && parts.IsReadOnly,
            overLimit = overLimit.Status.ToString(),
        });
    }
}
