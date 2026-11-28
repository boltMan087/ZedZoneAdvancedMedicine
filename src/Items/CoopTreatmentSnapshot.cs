using AdvancedMedicine.Trauma;

namespace AdvancedMedicine.Items;

internal sealed record CoopTreatmentSnapshot(CoopTreatmentSnapshot.Wound[] Wounds, string Trauma, float? Blood,
    MedLogic.TreatmentRules Rules)
{
    internal sealed record Wound(float Hp, float MaxHp, float BleedingUntil, int Bandage);

    internal static CoopTreatmentSnapshot Capture(HumanCharacterController patient)
    {
        var data = patient.characterData;
        var wounds = new Wound[TraumaState.Count];
        for (int part = 0; part < wounds.Length; part++)
        {
            var wound = data.bodypartsData?.GetBodyPartDataByID(part);
            if (wound == null) return null;
            wounds[part] = new Wound(wound.hp, wound.maxHP,
                wound.isBleeding ? wound.bleedingStopTime : 0f, wound.bandageData?.itemId ?? 0);
        }
        return new CoopTreatmentSnapshot(wounds, TraumaState.For(patient).Serialize(),
            data.characterStatusData?.bloodVolume, MedLogic.TreatmentRules.Current);
    }

    internal bool CopyTo(CharacterData data, CharacterTrauma state)
    {
        if (Wounds?.Length != TraumaState.Count || !System.Enum.IsDefined(Rules.Preset) ||
            !float.IsFinite(Rules.StabilizationPercent) ||
            System.Array.Exists(Wounds, wound => wound == null || !float.IsFinite(wound.Hp) ||
                !float.IsFinite(wound.MaxHp) || wound.MaxHp <= 0f || !float.IsFinite(wound.BleedingUntil)) ||
            !state.Deserialize(Trauma)) return false;
        for (int i = 0; i < Wounds.Length; i++)
        {
            var src = Wounds[i];
            var dst = data.bodypartsData.GetBodyPartDataByID(i);
            dst.hp = UnityEngine.Mathf.Clamp(src.Hp, 0f, src.MaxHp);
            dst.maxHP = src.MaxHp;
            dst.defaultHP = src.MaxHp;
            dst.bleedingStopTime = src.BleedingUntil;
            dst.bandageData = src.Bandage > 0 && AidTreatUtil.IsBandageItem(src.Bandage)
                ? new ItemData { itemId = src.Bandage, itemNumberFloat = 1f } : null;
        }
        if (Blood is float blood && float.IsFinite(blood))
        {
            data.characterStatusData ??= new CharacterStatusData();
            data.characterStatusData.bloodVolume = UnityEngine.Mathf.Clamp(blood, 0f, BloodState.MaxBlood);
        }
        else data.characterStatusData = null;
        return true;
    }
}
