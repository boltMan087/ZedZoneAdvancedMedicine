using System;
using System.Collections.Generic;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Core;

namespace AdvancedMedicine.Api;

internal readonly record struct NpcTreatmentTarget(string NativeId, string CharacterId, IntPtr Actor, IntPtr Data,
    MedkitPublication.Rules Rules);

// The driver publishes health, effective rules and the doctor's owned medkits together.
internal sealed class MedkitPublication
{
    internal static readonly ProcedureId Procedure = new("advancedmedicine:medkit");
    private readonly Dictionary<Guid, AvailableItem> _items = new();
    private readonly IReadOnlyList<AvailableItem> _available;
    private readonly Rules _rules;
    private readonly PatientDirectory _others;
    private readonly bool _allowSelf;

    internal readonly record struct Rules(float MaxHp, float HpPerPoint, float StabilizationPercent,
        int CriticalParts, bool CanTreat);

    internal readonly record struct Plan(TreatmentQuote Quote, MedkitTreatment.Step Step);

    internal MedkitPublication(Guid sessionId, HealthSnapshot patient, Rules rules, IEnumerable<AvailableItem> items,
        Guid saveGeneration = default, IReadOnlyList<SavedMedkitOperation> recovered = null, PatientDirectory others = null,
        bool allowSelf = true)
    {
        SessionId = sessionId;
        SaveGeneration = saveGeneration;
        Recovered = recovered ?? Array.Empty<SavedMedkitOperation>();
        Patient = patient;
        _rules = rules;
        _others = others ?? PatientDirectory.Empty;
        _allowSelf = allowSelf;
        var available = new List<AvailableItem>();
        foreach (var item in items)
        {
            if (item.Reference.Key == Guid.Empty || item.Reference.Version <= 0 || item.Reference.SaveGeneration != SaveGeneration ||
                item.Available.Units != 1 || item.Available.MedkitPoints <= 0)
                throw new ArgumentException("Expected a versioned, charged individual medkit.", nameof(items));
            _items.Add(item.Reference.Key, item);
            available.Add(item);
        }
        _available = available.AsReadOnly();
    }

    internal Guid SessionId { get; }
    internal Guid SaveGeneration { get; }
    internal HealthSnapshot Patient { get; }
    internal IReadOnlyList<SavedMedkitOperation> Recovered { get; }

    internal ApiResult<IReadOnlyList<AvailableItem>> ListAvailable(PatientId doctor, ProcedureId procedure)
    {
        if (procedure != Procedure) return new(ApiStatus.Unsupported, null);
        if (doctor != Patient.Patient || !_rules.CanTreat) return new(ApiStatus.NotAuthorized, null);
        return new(ApiStatus.Ok, _available);
    }

    internal ApiResult<Plan> Prepare(TreatmentQuoteRequest intent, long? expectedRevision = null)
    {
        if (intent.Procedure != Procedure) return new(ApiStatus.Unsupported, default);
        var patient = Patient;
        var rules = _rules;
        if (intent.Patient == Patient.Patient && !_allowSelf) return new(ApiStatus.Unsupported, default);
        if (intent.Patient != Patient.Patient)
        {
            if (!_others.TryGet(intent.Patient, out var npc)) return new(ApiStatus.PatientNotFound, default);
            if (npc.Treatment is not NpcTreatmentTarget targetInfo) return new(ApiStatus.NotAuthorized, default);
            patient = npc.Snapshot;
            rules = targetInfo.Rules;
        }
        if (intent.Doctor != Patient.Patient || !_rules.CanTreat || !rules.CanTreat) return new(ApiStatus.NotAuthorized, default);
        if (intent.Target.Part is not BodyPart target || (uint)target > (uint)BodyPart.RightLeg ||
            intent.Item.Key == Guid.Empty || intent.Item.Version <= 0)
            return new(ApiStatus.InvalidRequest, default);
        if (!_items.TryGetValue(intent.Item.Key, out var item)) return new(ApiStatus.NotAuthorized, default);
        if (item.Reference != intent.Item || (expectedRevision.HasValue && expectedRevision != patient.Revision))
            return new(ApiStatus.RevisionConflict, default);

        return Assess(patient, rules, target, item.Available.MedkitPoints, SaveGeneration);
    }

    internal static ApiResult<Plan> Assess(HealthSnapshot patient, Rules rules, BodyPart target, int points, Guid generation)
    {
        foreach (var part in patient.Parts)
        {
            if (part.Part != target) continue;
            var wound = new MedkitTreatment.Wound((int)target, part.Hp, part.MaxHp,
                (part.Conditions & PartConditions.HeavyBleeding) != 0,
                (part.Conditions & PartConditions.Bleeding) != 0,
                (rules.CriticalParts & (1 << (int)target)) != 0);
            var step = MedkitTreatment.Assess(wound, points, rules.StabilizationPercent);
            if (step.PointsLeft == points) break;
            float hpGain = step.HealPoints > 0
                ? Math.Min(rules.MaxHp, patient.Hp + step.HealPoints * rules.HpPerPoint) - patient.Hp : 0f;
            var quote = new TreatmentQuote(patient.Revision, new(target), new(0, points - step.PointsLeft),
                0f, hpGain, 0f) { SaveGeneration = generation };
            return new(ApiStatus.Ok, new(quote, step));
        }
        return new(ApiStatus.NotApplicable, default);
    }
}
