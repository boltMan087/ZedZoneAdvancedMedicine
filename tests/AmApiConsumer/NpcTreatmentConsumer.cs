#if !STRICT
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;

namespace AmApiConsumer.Optional;

internal static class NpcTreatmentConsumer
{
    private static readonly ProcedureId Medkit = new("advancedmedicine:medkit");
    private const int InitialPoints = 31;

    internal static async Task Run(string directory)
    {
        try
        {
            var connection = MedicineApi.Connect();
            Require(connection.Capabilities.HasFlag(ApiCapabilities.OfflineNpcTreatment), "NPC treatment capability is missing.");
            var commands = Path.Combine(directory, "api-npc-treatment.request");
            var journal = Path.Combine(directory, "api-npc-treatment-command.json");
            var patient = new PatientId(Guid.Parse(File.ReadAllText(Path.Combine(directory, "api-npc-patient.txt"))));
            string previous = null;
            TreatmentRequest quoted = default;
            while (true)
            {
                string command = File.ReadAllText(commands).Trim();
                var world = connection.OpenCurrentWorld().Value;
                var treatments = world?.OpenTreatments().Value;
                if (command != previous && treatments != null)
                {
                    if (command is "quote" or "apply")
                    {
                        var npc = patient;
                        var health = world.Get(npc).Value;
                        if (health == null) { await Task.Delay(30); continue; }
                        var items = treatments.ListAvailable(world.LocalPatient, Medkit).Value;
                        var kit = items.Single(item => item.ItemDefinitionId == 221 && item.Available.MedkitPoints == InitialPoints);
                        var intent = new TreatmentQuoteRequest(npc, world.LocalPatient, Medkit, kit.Reference, new(BodyPart.LeftArm));
                        var quote = treatments.Quote(intent);
                        if (quote.Status == ApiStatus.PatientNotFound) { await Task.Delay(30); continue; }
                        Require(quote.IsSuccess && quote.Value.Cost == new ItemCost(0, 5) && quote.Value.HpGainOnSuccess > 0 &&
                            quote.Value.PatientRevision == health.Revision, $"Unexpected NPC quote {quote}.");
                        Require(treatments.Quote(intent with { Doctor = npc }).Status == ApiStatus.NotAuthorized,
                            "The NPC was allowed to act as doctor.");
                        quoted = new(Guid.NewGuid(), intent, quote.Value.PatientRevision) { SaveGeneration = quote.Value.SaveGeneration };
                        if (command == "quote")
                            ConsumerPlugin.Write("npc-quote", new { passed = true, id = npc, armHp = Arm(health).Hp, health.Hp, quote = quote.Value });
                        else
                        {
                            File.WriteAllText(journal, JsonSerializer.Serialize(quoted));
                            var applied = await treatments.ApplyAsync(quoted);
                            Require(applied.IsSuccess && applied.Value != null, $"NPC treatment was rejected: {applied.Status}.");
                            ConsumerPlugin.Write("npc-apply", new { passed = true, request = quoted, receipt = applied.Value,
                                outcome = applied.Value.Outcome.ToString(), armHp = Arm(world.Get(npc).Value).Hp,
                                expectedHp = health.Hp + quote.Value.HpGainOnSuccess });
                        }
                    }
                    else if (command is "unloaded" or "stale")
                    {
                        var result = await treatments.ApplyAsync(quoted with { OperationId = Guid.NewGuid() });
                        var expected = command == "unloaded" ? ApiStatus.PatientNotFound : ApiStatus.RevisionConflict;
                        Require(result.Status == expected && Points(world, treatments) == InitialPoints,
                            $"Invalid NPC command returned {result.Status} or consumed charge.");
                        ConsumerPlugin.Write($"npc-{command}", new { passed = true, status = result.Status.ToString() });
                    }
                    else if (command is "pending" or "confirm" or "recover")
                    {
                        var request = JsonSerializer.Deserialize<TreatmentRequest>(File.ReadAllText(journal));
                        var lookup = treatments.GetReceipt(request.OperationId);
                        var expected = command == "pending" ? TreatmentOutcome.PendingReconciliation : TreatmentOutcome.Succeeded;
                        if (lookup.Value?.Outcome != expected) { await Task.Delay(30); continue; }
                        var health = world.Get(request.Intent.Patient).Value;
                        if (health == null) { await Task.Delay(30); continue; }
                        var replay = await treatments.ApplyAsync(request);
                        var conflict = await treatments.ApplyAsync(request with { ExpectedRevision = request.ExpectedRevision + 1 });
                        int points = Points(world, treatments);
                        Require(replay.Value == lookup.Value && conflict.Status == ApiStatus.OperationConflict && points == InitialPoints - 5,
                            "Replay failed to preserve the receipt and remaining charge.");
                        var arm = Arm(health);
                        ConsumerPlugin.Write($"npc-{command}", new { passed = true, receipt = replay.Value, armHp = arm.Hp,
                            health.Hp, points, fracture = arm.Conditions.HasFlag(PartConditions.Fracture), world.SessionId });
                        if (command == "recover") return;
                    }
                    previous = command;
                }
                await Task.Delay(30);
            }
        }
        catch (Exception error)
        {
            ConsumerPlugin.Write("npc-error", new { passed = false, error = error.ToString() });
        }
    }

    private static int Points(MedicalWorld world, ITreatments treatments) =>
        treatments.ListAvailable(world.LocalPatient, Medkit).Value.Single(item =>
            item.ItemDefinitionId == 221 && item.Available.MedkitPoints is InitialPoints or InitialPoints - 5).Available.MedkitPoints;

    private static PartHealth Arm(HealthSnapshot snapshot) => snapshot.Parts[(int)BodyPart.LeftArm];

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
#endif
