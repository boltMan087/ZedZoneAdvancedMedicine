#if !STRICT
using System;
using System.Linq;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;

namespace AmApiConsumer.Optional;

internal static class PatientRegistryConsumer
{
    internal static async Task Run(PatientId expected)
    {
        try
        {
            var connection = MedicineApi.Connect();
            MedicalWorld world = null;
            PatientInfo npc = default;
            await WaitFor(() =>
            {
                world = connection.OpenCurrentWorld().Value;
                var page = world?.ListPatients(new(PatientKind.NonPlayerCharacter),
                    pageSize: MedicalWorld.MaxPatientPageSize).Value;
                npc = page?.Patients.FirstOrDefault(patient => patient.Id == expected) ?? default;
                return npc.Id == expected && !string.IsNullOrWhiteSpace(npc.DisplayName);
            }, "The public registry did not find the native NPC.");
            var query = new PatientQuery(PatientKind.NonPlayerCharacter, npc.DisplayName.ToUpperInvariant());
            Require(world.ListPatients(query).Value?.Patients.Any(patient => patient.Id == npc.Id) == true,
                "The case-insensitive filter did not return the observed NPC name.");
            await WaitFor(() => world.Get(npc.Id).Value?.Parts[(int)BodyPart.LeftArm] is PartHealth observedArm &&
                observedArm.Conditions.HasFlag(PartConditions.Fracture) && observedArm.Hp < observedArm.MaxHp,
                "The NPC wound did not reach a published registry snapshot.");

            var batch = world.GetMany(new[] { world.LocalPatient, npc.Id, npc.Id });
            Require(batch.IsSuccess && batch.Value.All(item => item.IsSuccess) &&
                ReferenceEquals(batch.Value[1].Value, batch.Value[2].Value), "The batch did not return both patients.");
            var before = batch.Value[1].Value;
            var arm = before.Parts[(int)BodyPart.LeftArm];
            Require(arm.Conditions.HasFlag(PartConditions.Fracture) && arm.Hp < arm.MaxHp, "NPC health differed from the native fixture.");

            var firstPage = world.ListPatients(pageSize: 1).Value;
            var cursor = firstPage.NextCursor;
            Require(cursor != null && world.ListPatients(query, cursor, 1).Status == ApiStatus.InvalidRequest,
                "The cursor accepted a different filter.");
            var ids = firstPage.Patients.Select(patient => patient.Id).ToList();
            do
            {
                var page = world.ListPatients(cursor: cursor, pageSize: 1).Value;
                ids.AddRange(page.Patients.Select(patient => patient.Id));
                cursor = page.NextCursor;
            } while (cursor != null);
            Require(ids.Contains(world.LocalPatient) && ids.Contains(npc.Id) &&
                ids.SequenceEqual(ids.Distinct().OrderBy(id => id.Value)), "Pages did not contain unique ordered patients.");
            ConsumerPlugin.Write("registry-visible", new
            {
                passed = true, world.SessionId, world.LocalPatient, npc.Id, arm.Hp, revision = before.Revision, pages = ids.Count
            });

            await WaitFor(() => world.Get(npc.Id).Status == ApiStatus.PatientNotFound &&
                world.ListPatients(query).Value?.Patients.All(patient => patient.Id != npc.Id) == true,
                "The unloaded NPC remained in the registry.");
            Require(world.Get(world.LocalPatient).IsSuccess && before.Parts[(int)BodyPart.LeftArm] == arm,
                "Unloading an NPC invalidated the session or a retained snapshot.");
            ConsumerPlugin.Write("registry-unloaded", new { passed = true, status = "PatientNotFound" });

            HealthSnapshot reloaded = null;
            await WaitFor(() =>
            {
                reloaded = world.Get(npc.Id).Value;
                return reloaded?.Revision > before.Revision;
            }, "Reloading the NPC did not restore its original patient ID.");
            Require(reloaded.Parts[(int)BodyPart.LeftArm].Conditions.HasFlag(PartConditions.Fracture),
                "Reloading the NPC did not retain its trauma state.");
            ConsumerPlugin.Write("registry-reloaded", new { passed = true, npc.Id, revision = reloaded.Revision });

            MedicalWorld next = null;
            await WaitFor(() =>
            {
                next = connection.OpenCurrentWorld().Value;
                return next != null && next.SessionId != world.SessionId;
            }, "The next native world did not publish a new session.", 100);
            Require(world.Get(npc.Id).Status == ApiStatus.WorldUnavailable &&
                world.ListPatients().Status == ApiStatus.WorldUnavailable &&
                next.Get(npc.Id).Status == ApiStatus.PatientNotFound &&
                next.ListPatients(cursor: firstPage.NextCursor).Status == ApiStatus.InvalidRequest &&
                next.Get(next.LocalPatient).IsSuccess, "The new world accepted an old patient key or cursor.");
            ConsumerPlugin.Write("registry-switched", new { passed = true, next.SessionId, next.LocalPatient });
        }
        catch (Exception error)
        {
            ConsumerPlugin.Write("registry-error", new { passed = false, error = error.ToString() });
        }
    }

    private static async Task WaitFor(Func<bool> condition, string error, int timeoutSeconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            Require(DateTime.UtcNow < deadline, error);
            await Task.Delay(30);
        }
    }

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
#endif
