using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;

namespace AdvancedMedicine.Api;

// Game-thread capture for one world. A replacement world requires a new capture instance.
internal sealed class GameMedkitCapture
{
    private readonly MedicalWorld _world;
    private readonly GameMedkitSave _save;
    private readonly Guid _generation = Guid.NewGuid();
    private readonly GameMedkitInventory _inventory;
    private MedkitSaveSnapshot _checkpoint;
    private HealthSnapshot _health;
    private HealthSnapshot _treatmentHealth;
    private MedkitPublication.Rules _rules;

    internal GameMedkitCapture(MedicalWorld world)
    {
        _world = world;
        _save = GameMedkitSave.Bind();
        _checkpoint = _save.Committed;
        _inventory = new(_generation, _checkpoint?.Items);
    }

    internal MedkitSaveSnapshot Checkpoint => _checkpoint;
    internal bool CanStage => _save.CanStage(_checkpoint);
    internal bool SaveScopeChanged => _save.ScopeChanged();

    internal MedkitSaveSnapshot StageCheckpoint(SavedMedkitOperation operation = null)
    {
        var snapshot = CreateCheckpoint(operation);
        WriteCheckpoint(snapshot);
        return snapshot;
    }

    internal MedkitSaveSnapshot CreateCheckpoint(SavedMedkitOperation operation)
    {
        if (_treatmentHealth == null || (_world.Get(_world.LocalPatient).Status != ApiStatus.Ok) ||
            (operation != null && (operation.Request.SaveGeneration != _generation ||
                operation.Receipt.ResultRevision != (operation.Npc == null ? _treatmentHealth.Revision :
                    _world.Get(operation.Request.Intent.Patient).Value?.Revision))))
            throw new InvalidOperationException("The checkpoint requires an observation from the originating treatment session.");
        var items = _inventory.SaveItems();
        var operations = _checkpoint?.Operations ?? Array.Empty<SavedMedkitOperation>();
        if (operation != null) operations = operations.Append(operation).ToArray();
        long revision = Math.Max(_treatmentHealth.Revision, operation?.Receipt.ResultRevision ?? 0);
        revision = Math.Max(revision, _checkpoint?.Revision ?? 0);
        int schema = operation?.Npc != null ? MedkitSaveSnapshot.CurrentSchema : _checkpoint?.Schema ?? 1;
        var snapshot = new MedkitSaveSnapshot(schema, _save.WorldId, _save.CharacterId,
            Guid.NewGuid(), _checkpoint?.CheckpointId ?? Guid.Empty, _generation, revision, items, operations);
        return snapshot;
    }

    internal void WriteCheckpoint(MedkitSaveSnapshot snapshot) => _save.Stage(_checkpoint, snapshot);

    internal Task<bool> VerifyCheckpointAsync(MedkitSaveSnapshot snapshot) => _save.VerifyAsync(snapshot);

    internal bool ConfirmCheckpoint(MedkitSaveSnapshot snapshot)
    {
        if (snapshot.SaveGeneration != _generation || !_save.Confirm(snapshot)) return false;
        _checkpoint = snapshot;
        return true;
    }

    // This is the in-memory outcome. The driver must checkpoint it before calling Confirm.
    internal ApiStatus Revalidate(TreatmentRequest request)
    {
        if (request.Intent.Patient == _world.LocalPatient) return ApiStatus.Ok;
        if (!TryGetNpc(request.Intent.Patient, out var entry, out var binding) ||
            !GameNpcPatients.TryResolve(binding.NativeId, out var actor, out var data, out var persisted))
            return ApiStatus.PatientNotFound;
        var trauma = TraumaState.ExistingForNpc(data);
        var current = GameNpcPatients.Treatment(binding.NativeId, actor, data, persisted, trauma);
        if (!current.Rules.CanTreat) return ApiStatus.NotAuthorized;
        Span<PartHealth> parts = stackalloc PartHealth[CharacterTrauma.Count];
        if (binding != current || entry.Snapshot.Revision != request.ExpectedRevision ||
            !GameHealthPublisher.TryCapture(actor, data, trauma, parts, out float hp, out float? blood) ||
            !GameHealthPublisher.Matches(entry.Snapshot, hp, blood, parts))
            return ApiStatus.RevisionConflict;
        return ApiStatus.Ok;
    }

    private bool TryGetNpc(PatientId id, out PatientEntry entry, out NpcTreatmentTarget binding)
    {
        entry = default;
        binding = default;
        var published = MedicineConnection.Instance.Current;
        if (published?.World != _world || !published.Patients.Others.TryGet(id, out entry) ||
            entry.Treatment is not NpcTreatmentTarget target) return false;
        binding = target;
        return true;
    }

    internal TreatmentReceipt SettleInMemory(TreatmentRequest request, MedkitPublication.Plan plan,
        out SavedNpcTreatment savedNpc, out MedkitPublication after)
    {
        savedNpc = null;
        after = null;
        if (request.SaveGeneration != _generation || !_save.CanStage(_checkpoint))
            return NoEffect(request.OperationId);
        var fresh = Capture()?.Prepare(request.Intent, request.ExpectedRevision);
        if (fresh?.IsSuccess != true || fresh.Value.Value != plan)
            return NoEffect(request.OperationId);

        var player = LocalPlayer.Alive();
        var patient = player;
        NpcTreatmentTarget npc = default;
        if (request.Intent.Patient != _world.LocalPatient &&
            (!TryGetNpc(request.Intent.Patient, out _, out npc) ||
                !GameNpcPatients.TryResolve(npc.NativeId, out patient, out _, out _)))
            return NoEffect(request.OperationId);
        foreach (var item in CompanionTreatment.CarriedTreatmentItems(player))
        {
            if (!_inventory.Matches(item, request.Intent.Item)) continue;

            var def = MedItems.Get(item.itemId);
            bool removed = false;
            var result = MedLogic.SettleUse(patient, item, def, plan.Step.Part,
                () => removed = MedLogic.ConsumeCarriedItem(player, item), player.characterData, notify: false);
            if (!result.Used)
            {
                if (removed) throw new InvalidOperationException("The medkit was removed before treatment completed.");
                return NoEffect(request.OperationId);
            }

            if (result.Consumed != (plan.Step.PointsLeft == 0) ||
                MedItems.GetPoints(item, def) != plan.Step.PointsLeft)
                throw new InvalidOperationException("The medkit charge differs from the accepted plan.");
            long? revision = null;
            if (npc.NativeId != null)
            {
                var data = patient.characterData;
                string value = request.OperationId.ToString("N") + ":" + TraumaState.For(patient).Serialize();
                if (!TraumaPersistence.Write(data, value, SavedNpcTreatment.PropertyKey))
                    throw new InvalidOperationException("Could not stage the treated NPC's trauma.");
                savedNpc = new(npc.NativeId, npc.CharacterId, value);
                revision = GameHealthPublisher.RefreshTreatedNpc(_world, request.Intent.Patient, npc.NativeId, patient, data).Revision;
            }
            after = Capture(); // Refresh the doctor's carried charges for the checkpoint.
            if (npc.NativeId == null) revision = after?.Patient.Revision;
            if (after == null || !revision.HasValue || revision <= request.ExpectedRevision)
                throw new InvalidOperationException("Treatment applied without a new observation in its originating session.");
            return new(request.OperationId, TreatmentOutcome.Succeeded, revision, plan.Quote.Cost, null)
                { SaveGeneration = _generation };
        }
        return NoEffect(request.OperationId);
    }

    internal MedkitPublication Capture(bool refreshHealth = true)
    {
        var player = LocalPlayer.Alive();
        if (refreshHealth) GameHealthPublisher.Update(player);
        var observed = _world.Get(_world.LocalPatient);
        if (!observed.IsSuccess) return null;

        var data = player.characterData;
        var currentRules = ReadRules(player, data, TraumaState.Local,
            CompanionTreatment.CanAct(player) && player.liftingTerrainObject == null);
        if (_health != observed.Value || _rules != currentRules)
        {
            _health = observed.Value;
            _rules = currentRules;
            var parts = new PartHealth[_health.Parts.Count];
            for (int i = 0; i < parts.Length; i++) parts[i] = _health.Parts[i];
            _treatmentHealth = new(_health.Patient, checked((_treatmentHealth?.Revision ?? _checkpoint?.Revision ?? 0) + 1),
                _health.ObservedGameMilliseconds, _health.Hp, _health.BloodMilliliters, parts);
        }

        var charged = _inventory.Capture(player);
        return new MedkitPublication(_world.SessionId, _treatmentHealth, _rules, charged,
            _generation, _checkpoint?.Operations, MedicineConnection.Instance.Current?.Patients.Others);
    }

    internal static MedkitPublication.Rules ReadRules(HumanCharacterController actor, CharacterData data,
        CharacterTrauma state, bool canTreat)
    {
        var rules = MedLogic.TreatmentRules.Current;
        int critical = 0;
        for (int i = 0; i < CharacterTrauma.Count; i++)
            if (VitalZeroCondition.IsCriticalPart(state, data.bodypartsData, i, rules.Preset))
                critical |= 1 << i;
        return new(TraumaSystem.MaxHp(actor), TraumaConfig.MedkitGlobalHpPerPoint.Value,
            rules.StabilizationPercent, critical, canTreat);
    }

    private TreatmentReceipt NoEffect(Guid id) => new(id, TreatmentOutcome.NoEffect, null, new ItemCost(), null)
        { SaveGeneration = _generation };
}
