using System;
using System.Diagnostics;
using AdvancedMedicine.Api;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Trauma;

namespace AdvancedMedicine.DebugTools;

internal static class ApiHealthScenario
{
    internal static object Run()
    {
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("A living local player is required.");
        GameHealthPublisher.Update(player);
        var world = MedicineApi.Connect().OpenCurrentWorld().Value;
        var before = world.Get(world.LocalPatient).Value;
        var data = player.characterData;
        var part = data.bodypartsData.GetBodyPartDataByID((int)BodyPart.LeftArm);
        float originalHp = part.hp;
        bool matchesNative = before.Hp == player.hp && before.BloodMilliliters == data.characterStatusData?.bloodVolume;
        Span<PartHealth> nativeOnly = stackalloc PartHealth[CharacterTrauma.Count];
        bool withoutTrauma = GameHealthPublisher.TryCapture(player, data, null, nativeOnly, out float nativeHp, out _) &&
            nativeHp == player.hp;
        for (int i = 0; i < before.Parts.Count; i++)
        {
            var native = data.bodypartsData.GetBodyPartDataByID(i);
            matchesNative &= before.Parts[i].Hp == native.hp && before.Parts[i].MaxHp == native.maxHP &&
                before.Parts[i].Conditions.HasFlag(PartConditions.Bleeding) == native.isBleeding;
            withoutTrauma &= nativeOnly[i].Conditions == (native.isBleeding ? PartConditions.Bleeding : PartConditions.None);
        }

        float changedHp = originalHp > 1f ? originalHp - 1f : part.maxHP;
        bool revised;
        try
        {
            part.hp = changedHp;
            GameHealthPublisher.Update(player);
            var after = world.Get(world.LocalPatient).Value;
            revised = before.Parts[(int)BodyPart.LeftArm].Hp == originalHp &&
                after.Parts[(int)BodyPart.LeftArm].Hp == changedHp && after.Revision > before.Revision;
        }
        finally
        {
            part.hp = originalHp;
            GameHealthPublisher.Update(player);
        }

        // A tight sample of the real unchanged native path on the Unity thread, not frame timing.
        var stable = world.Get(world.LocalPatient).Value;
        for (int i = 0; i < 64; i++) GameHealthPublisher.Update(player);
        var samples = new long[1024];
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            GameHealthPublisher.Update(player);
            samples[i] = Stopwatch.GetTimestamp() - start;
        }
        double bytes = (GC.GetAllocatedBytesForCurrentThread() - allocated) / (double)samples.Length;
        Array.Sort(samples);
        double Micros(long ticks) => ticks * (1_000_000d / Stopwatch.Frequency);
        bool retained = ReferenceEquals(stable, world.Get(world.LocalPatient).Value);
        return new { passed = matchesNative && withoutTrauma && revised && retained, matchesNative, withoutTrauma, revised, retained,
            samples = samples.Length, p50Us = Micros(samples[511]), p95Us = Micros(samples[972]),
            p99Us = Micros(samples[1013]), maxUs = Micros(samples[^1]), bytesPerSample = bytes };
    }
}
