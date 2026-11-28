namespace AdvancedMedicine.Core;

public enum RollBlockReason { None, Downed, Critical, Shock, DestroyedLeg, Fracture }

public static class RollRules
{
    public static RollBlockReason BlockedBy(bool downed, bool critical, bool shock,
        bool destroyedLeg, bool fractureBlocksMovement, bool painSuppressed)
    {
        if (downed) return RollBlockReason.Downed;
        if (critical) return RollBlockReason.Critical;
        if (shock) return RollBlockReason.Shock;
        if (destroyedLeg) return RollBlockReason.DestroyedLeg;
        if (fractureBlocksMovement && !painSuppressed) return RollBlockReason.Fracture;
        return RollBlockReason.None;
    }
}
