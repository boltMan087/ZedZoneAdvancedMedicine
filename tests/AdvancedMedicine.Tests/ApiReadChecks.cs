using System;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using AdvancedMedicine.Api.V1;

internal static class ApiReadChecks
{
    internal static void Verify()
    {
        var connection = MedicineApi.Connect();
        var id = new PatientId(Guid.NewGuid());
        var world = new MedicalWorld(id);
        var parts = new[] { new PartHealth(BodyPart.Head, 5, 10, PartConditions.Fracture) };
        var first = new HealthSnapshot(id, 1, 0, 5, null, parts);
        parts[0] = parts[0] with { Hp = 10 };
        connection.Publish(new Publication(world, new PatientIndex(first)));
        Require(connection.OpenCurrentWorld().Value == world, "open current world");
        Require(first.Parts[0].Hp == 5, "snapshot copies mutable inputs");
        var batch = world.GetMany(new[] { id, default, id });
        Require(batch.Value[1].Status == ApiStatus.PatientNotFound &&
            ReferenceEquals(batch.Value[0].Value, batch.Value[2].Value), "batch order and duplicate views");
        Require(world.GetMany(ReadOnlySpan<PatientId>.Empty).Value.Count == 0, "empty batch");
        Require(world.GetMany(new PatientId[MedicalWorld.MaxBatchSize + 1]).Status == ApiStatus.InvalidRequest, "batch bound");
        Require(world.OpenTreatments().Status == ApiStatus.Unsupported, "treatments unavailable");
        var second = new HealthSnapshot(id, 2, 16, 10, null, parts);
        connection.Publish(new Publication(world, new PatientIndex(second)));
        Require(world.Get(id).Value == second && batch.Value[0].Value == first, "updates preserve previous publication");
        connection.Publish(null);
        Require(connection.OpenCurrentWorld().Status == ApiStatus.WorldUnavailable, "closed world");
        var replacement = new MedicalWorld(id);
        connection.Publish(new Publication(replacement, new PatientIndex(second)));
        Require(world.Get(id).Status == ApiStatus.WorldUnavailable &&
            world.GetMany(new[] { id }).Status == ApiStatus.WorldUnavailable &&
            world.OpenTreatments().Status == ApiStatus.WorldUnavailable &&
            replacement.SessionId != world.SessionId, "old handle is stale after replacement");
        VerifyPatientPages(connection, replacement, second);
        connection.Publish(null);
    }

    private static void VerifyPatientPages(MedicineConnection connection, MedicalWorld world, HealthSnapshot local)
    {
        PatientEntry Npc(int ordinal, string name)
        {
            var id = new PatientId(new Guid(ordinal, 0, 0, new byte[8]));
            return new(new(id, PatientKind.NonPlayerCharacter, name), new(id, ordinal, 0, 1, null, Array.Empty<PartHealth>()));
        }

        var first = Npc(1, "Camp Medic");
        var second = Npc(2, "Field Medic");
        var third = Npc(3, "Scout");
        var player = new PatientEntry(new(local.Patient, PatientKind.LocalPlayer, "Player"), local);
        connection.Publish(new(world, new PatientIndex(player, new(new[] { third, second, first }))));
        var query = new PatientQuery(PatientKind.NonPlayerCharacter, " medic ");
        var page = world.ListPatients(query, pageSize: 1).Value;
        Require(page.Patients.Single() == first.Info && page.NextCursor != null, "registry filters and sorts before paging");
        Require(world.ListPatients(new PatientQuery(PatientKind.LocalPlayer)).Value.Patients.Single() == player.Info &&
            world.ListPatients(pageSize: 0).Status == ApiStatus.InvalidRequest, "local filter and page bound");
        Require(world.ListPatients(new PatientQuery(NameContains: "scout"), page.NextCursor).Status == ApiStatus.InvalidRequest,
            "registry cursor rejects a different filter");

        connection.Publish(new(world, new PatientIndex(player, new(new[] { third, second }))));
        var next = world.ListPatients(new(PatientKind.NonPlayerCharacter, "MEDIC"), page.NextCursor, 1).Value;
        Require(next.Patients.Single() == second.Info && next.NextCursor == null &&
            world.Get(first.Info.Id).Status == ApiStatus.PatientNotFound && page.Patients.Single() == first.Info,
            "registry continues past removed patients while old pages stay immutable");
        var replacement = new MedicalWorld(local.Patient);
        connection.Publish(new(replacement, new PatientIndex(player, PatientDirectory.Empty)));
        Require(replacement.ListPatients(query, page.NextCursor).Status == ApiStatus.InvalidRequest &&
            world.ListPatients(query).Status == ApiStatus.WorldUnavailable, "registry cursor is scoped to a world session");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Measure()
    {
        const int iterations = 100_000;
        const int warmup = 20_000;
        const int batchSize = 32;
        Console.WriteLine(JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), iterations, warmup, batchSize }));
        foreach (int count in new[] { 100, 1_000, 10_000 })
        {
            var keys = Enumerable.Range(0, count).Select(_ => new PatientId(Guid.NewGuid())).ToArray();
            var snapshots = keys.Select(key => new HealthSnapshot(key, 1, 0, 100, 5000, new PartHealth[6])).ToArray();
            var world = new MedicalWorld(keys[0]);
            MedicineConnection.Instance.Publish(new Publication(world, new PatientIndex(snapshots)));
            var rng = new Random(1001);
            var singles = Enumerable.Range(0, 256).Select(_ => keys[rng.Next(count)]).ToArray();
            var batches = Enumerable.Range(0, 256)
                .Select(_ => Enumerable.Range(0, batchSize).Select(_ => keys[rng.Next(count)]).ToArray()).ToArray();
            MeasureRoute(count, "Get", iterations, warmup, i => world.Get(singles[i % singles.Length]).IsSuccess);
            MeasureRoute(count, "GetMany", iterations, warmup, i => world.GetMany(batches[i % batches.Length]).IsSuccess);
        }
        MedicineConnection.Instance.Publish(null);
    }

    private static void MeasureRoute(int patients, string route, int iterations, int warmup, Func<int, bool> read)
    {
        for (int i = 0; i < warmup; i++) Require(read(i), route);
        var timings = new long[iterations];
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            long start = Stopwatch.GetTimestamp();
            bool ok = read(i);
            timings[i] = Stopwatch.GetTimestamp() - start;
            Require(ok, route);
        }
        double bytesPerCall = (GC.GetAllocatedBytesForCurrentThread() - allocated) / (double)iterations;
        Array.Sort(timings);
        double Micros(double p) => timings[(int)Math.Ceiling(p * timings.Length) - 1] * (1_000_000d / Stopwatch.Frequency);
        Console.WriteLine(JsonSerializer.Serialize(new { patients, route, p50us = Micros(0.50),
            p95us = Micros(0.95), p99us = Micros(0.99), bytesPerCall }));
    }
}
