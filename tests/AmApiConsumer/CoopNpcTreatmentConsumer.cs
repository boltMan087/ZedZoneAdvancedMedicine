#if !STRICT
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;

namespace AmApiConsumer.Optional;

internal static class CoopNpcTreatmentConsumer
{
    internal static async Task Run(string directory)
    {
        try
        {
            var connection = MedicineApi.Connect();
            if (!connection.Capabilities.HasFlag(ApiCapabilities.CoopNpcTreatment))
                throw new InvalidOperationException("The provider does not advertise co-op NPC treatment.");
            string commandFile = Path.Combine(directory, "api-coop-npc.request");
            string replayFile = Path.Combine(directory, "api-coop-npc-replay.json");
            var procedure = new ProcedureId("advancedmedicine:medkit");
            string previous = null;
            int revisionRetries = 0;
            while (true)
            {
                var command = File.ReadAllText(commandFile).Trim();
                var world = connection.OpenCurrentWorld().Value;
                var treatments = world?.OpenTreatments().Value;
                if (treatments == null || command == previous) { await Task.Delay(30); continue; }
                bool load = command.StartsWith("load-", StringComparison.Ordinal);
                long submitted = 0;
                double? pendingMs = null;
                TreatmentRequest request;
                if (command == "resume")
                    request = JsonSerializer.Deserialize<TreatmentRequest>(File.ReadAllText(replayFile));
                else
                {
                    var patient = new PatientId(Guid.Parse(File.ReadAllText(Path.Combine(directory, "api-coop-npc-patient.txt"))));
                    int balance = command == "success" || (load && int.Parse(command[5..]) % 2 == 0) ? 137 : 87;
                    var snapshot = world.Get(patient);
                    var kit = treatments.ListAvailable(world.LocalPatient, procedure).Value?
                        .FirstOrDefault(item => item.ItemDefinitionId == 221 && item.Available.MedkitPoints == balance);
                    if (!snapshot.IsSuccess || kit == null || kit.Value.Reference.Key == Guid.Empty)
                    { await Task.Delay(30); continue; }
                    var intent = new TreatmentQuoteRequest(patient, world.LocalPatient, procedure, kit.Value.Reference, new(BodyPart.LeftArm));
                    var quote = treatments.Quote(intent);
                    if (quote.Status is ApiStatus.PatientNotFound or ApiStatus.NotApplicable)
                    { await Task.Delay(30); continue; }
                    if (!quote.IsSuccess || quote.Value.Cost != new ItemCost(0, 50) ||
                        treatments.Quote(intent with { Doctor = patient }).Status != ApiStatus.NotAuthorized)
                        throw new InvalidOperationException($"Unexpected host quote or doctor authority: {quote}.");
                    request = new(Guid.NewGuid(), intent, quote.Value.PatientRevision) { SaveGeneration = quote.Value.SaveGeneration };
                    if (command == "restart") File.WriteAllText(replayFile, JsonSerializer.Serialize(request));
                    submitted = Stopwatch.GetTimestamp();
                    var applied = await treatments.ApplyAsync(request).AsTask().WaitAsync(TimeSpan.FromSeconds(15));
                    pendingMs = ElapsedMilliseconds(submitted);
                    if (!applied.IsSuccess || applied.Value?.Outcome != TreatmentOutcome.PendingReconciliation)
                        throw new InvalidOperationException($"The co-op escrow was not accepted: {applied}.");
                    ConsumerPlugin.Write($"coop-npc-{command}-pending", new { request, receipt = applied.Value, quote = quote.Value });
                    if (command == "restart") { previous = command; continue; }
                }
                TreatmentReceipt receipt = null;
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (receipt == null || receipt.Outcome == TreatmentOutcome.PendingReconciliation)
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException($"No final co-op NPC receipt for {command}.");
                    await Task.Delay(100);
                    var active = connection.OpenCurrentWorld().Value;
                    var activeTreatments = active?.OpenTreatments().Value;
                    if (activeTreatments == null) continue;
                    world = active;
                    treatments = activeTreatments;
                    receipt = activeTreatments.GetReceipt(request.OperationId).Value;
                }
                double? confirmationMs = submitted == 0 ? null : ElapsedMilliseconds(submitted);
                var repeated = await treatments.ApplyAsync(request);
                var conflict = await treatments.ApplyAsync(request with { ExpectedRevision = request.ExpectedRevision + 1 });
                if ((command == "success" || load) && receipt.Rejection == ApiStatus.RevisionConflict)
                {
                    revisionRetries++;
                    continue;
                }
                var expected = command == "reject" ? TreatmentOutcome.NoEffect : TreatmentOutcome.Succeeded;
                if (receipt.Outcome != expected || (command == "reject" && receipt.Rejection != ApiStatus.PatientNotFound) ||
                    repeated.Value != receipt || conflict.Status != ApiStatus.OperationConflict)
                    throw new InvalidOperationException($"Unexpected outcome or replay after {command}: {receipt}.");
                var health = world.Get(request.Intent.Patient).Value;
                ConsumerPlugin.Write($"coop-npc-{command}", new { passed = true, request, receipt,
                    heavy = health?.Parts[(int)BodyPart.LeftArm].Conditions.HasFlag(PartConditions.HeavyBleeding),
                    world.SessionId, pendingMs, confirmationMs, revisionRetries });
                revisionRetries = 0;
                previous = command;
                if (command == "resume") return;
            }
        }
        catch (Exception error)
        {
            ConsumerPlugin.Write("coop-npc-error", new { passed = false, error = error.ToString() });
        }
    }

    private static double ElapsedMilliseconds(long started) =>
        (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
}
#endif
