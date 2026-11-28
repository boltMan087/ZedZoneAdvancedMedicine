using System;

namespace AdvancedMedicine.Core;

public enum MedicalSource { OrdinaryZombie, MedicZombie, MilitaryZombie, Container, MilitaryContainer, Bandit, Survivor }

/// <summary>Shared medical budgets and conditional item distributions; independent of Unity.</summary>
public static class LootRules
{
    public const float ContainerReplacementChance = .20f;

    public static float Chance(MedicalSource source, float worldMedicalScale = 1f)
    {
        float chance = source switch
        {
            MedicalSource.Bandit => .35f,
            MedicalSource.Survivor => .25f,
            MedicalSource.MedicZombie => .12f,
            MedicalSource.MilitaryZombie => .08f,
            MedicalSource.OrdinaryZombie => .01f,
            _ => ContainerReplacementChance,
        };
        return Math.Clamp(chance * Math.Max(0f, worldMedicalScale), 0f, 1f);
    }

    private static readonly (int Id, int Weight)[] Simple = { (220, 55), (777006, 30), (777007, 15) };
    private static readonly (int Id, int Weight)[] Civilian =
        { (777001, 15), (777002, 20), (777003, 20), (777005, 5), (777008, 25), (777010, 15) };
    private static readonly (int Id, int Weight)[] Military =
        { (220, 38), (777001, 25), (777002, 15), (777003, 10), (777005, 10), (777004, 2) };
    private static readonly (int Id, int Weight)[] Bandit =
        { (220, 30), (221, 10), (777005, 3), (777001, 15), (777002, 10), (777003, 10),
          (777006, 5), (777007, 5), (777008, 10), (777010, 2) };
    private static readonly (int Id, int Weight)[] Survivor =
        { (220, 35), (222, 10), (221, 10), (777008, 20), (777006, 10), (777007, 10), (777010, 5) };

    public static int Pick(MedicalSource source, float roll)
    {
        var pool = source switch
        {
            MedicalSource.OrdinaryZombie => Simple,
            MedicalSource.MilitaryZombie or MedicalSource.MilitaryContainer => Military,
            MedicalSource.Bandit => Bandit,
            MedicalSource.Survivor => Survivor,
            _ => Civilian,
        };
        float target = Math.Clamp(roll, 0f, 1f) * 100f;
        int acc = 0;
        foreach (var entry in pool)
        {
            acc += entry.Weight;
            if (target < acc) return entry.Id;
        }
        return pool[^1].Id;
    }

    public static int FoundPoints(int capacity, float roll) => capacity <= 0 ? 0 :
        Math.Clamp((int)Math.Round(capacity * (.25f + .35f * Math.Clamp(roll, 0f, 1f))),
            Math.Max(1, (int)Math.Ceiling(capacity * .25f)), Math.Max(1, (int)Math.Floor(capacity * .60f)));

    public static MedicalSource ZombieSource(string name, string prefab)
    {
        // Only explicit role tokens; merely carrying medicine never implies a medical role.
        string[] tokens = ((name ?? "") + " " + (prefab ?? "")).ToLowerInvariant()
            .Split(new[] { ' ', '_', '-', '.', '(', ')', '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
            if (token is "army" or "military" or "soldier") return MedicalSource.MilitaryZombie;
        foreach (string token in tokens)
            if (token is "medic" or "medical" or "nurse" or "doctor") return MedicalSource.MedicZombie;
        return MedicalSource.OrdinaryZombie;
    }
}
