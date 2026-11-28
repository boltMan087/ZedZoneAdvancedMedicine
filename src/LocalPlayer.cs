using System;

namespace AdvancedMedicine;

internal static class LocalPlayer
{
    /// <summary>
    /// Персонаж, которым управляет этот клиент. В коопе здоровье игрока считается
    /// на его собственной машине (хост шлёт ему MsgDamageEvent), поэтому вся логика
    /// мода применяется только к нему, а не к сетевым "куклам" других игроков.
    /// </summary>
    public static bool Is(BasicCharacterController c) =>
        c != null && c.isPlayer && !c.isNetPuppet;

    /// <summary>Последний замеченный локальный игрок (обновляется из геттера скорости и OnHit).</summary>
    public static HumanCharacterController Current;

    public static HumanCharacterController Alive()
    {
        var c = Current;
        if (c == null) return null;
        try
        {
            if (c.WasCollected || c.Pointer == IntPtr.Zero || !c.isPlayer || c.isNetPuppet) { Current = null; return null; }
            if (c.hp <= 0f) return null;
            return c;
        }
        catch { Current = null; return null; }
    }

    public static readonly string[] PartNames = { "Head", "Torso", "LArm", "RArm", "LLeg", "RLeg" };

    public static string PartName(int id) =>
        id >= 0 && id < PartNames.Length ? PartNames[id] : $"Part{id}";
}
