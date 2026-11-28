using System;
using System.Collections.Generic;
using System.Linq;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using UnityEngine;
using ZedZone.Net;
using static AdvancedMedicine.Items.CoopTreatmentTransport;
using Journal = AdvancedMedicine.Core.CoopJournal;

namespace AdvancedMedicine.Api;

// Native objects and the guest's inventory are accessed only on the game thread.
internal static class GameCoopNpcTreatment
{
    private const int MaxPatients = 12;
    private const float RefreshSeconds = 1f;
    private static MedicalWorld _guestWorld;
    private static Guid _generation;
    private static Guid _inspection;
    private static Guid _hostSession;
    private static string _hostCharacter;
    private static float _nextInspection;
    private static float _nextCapture;
    private static float _expires;
    private static PatientDirectory _remote = PatientDirectory.Empty;
    private static GameMedkitInventory _inventory;
    private static MedkitWorldExecutor _executor;

    internal sealed record Observation(PatientId Id, string NativeId, string Name, long Revision,
        long ObservedGameMilliseconds, float Hp, float? Blood, PartHealth[] Parts, MedkitPublication.Rules Rules);

    internal static void Reset()
    {
        _guestWorld = null;
        _generation = _inspection = _hostSession = Guid.Empty;
        _hostCharacter = null;
        _nextInspection = _nextCapture = _expires = 0;
        _remote = PatientDirectory.Empty;
        _inventory = null;
        _executor = null;
    }

    internal static PatientDirectory GuestPatients(MedicalWorld world, float now)
    {
        if (world != _guestWorld)
        {
            Reset();
            _guestWorld = world;
            _generation = Guid.NewGuid();
            _inventory = new(_generation);
        }
        if (now >= _expires) _remote = PatientDirectory.Empty;
        return _remote;
    }

    internal static void Tick(HumanCharacterController player)
    {
        var current = MedicineConnection.Instance.Current;
        if (!NetworkManager.isClient || player == null || current?.World != _guestWorld || _guestWorld == null) return;
        float now = Time.unscaledTime;
        if (now >= _nextInspection)
        {
            _nextInspection = now + RefreshSeconds;
            _inspection = Guid.NewGuid();
            Send(new Packet(Message.NpcInspect, HostPlayerId, _inspection));
        }
        if (_hostSession == Guid.Empty || current.Patients.Local is not PatientEntry doctor) return;
        if (now < _nextCapture && _executor?.HasQueuedOperations != true) return;
        _nextCapture = now + .1f;
        var journal = CoopTreatment.NpcJournal(player);
        var items = _inventory.Capture(player);
        var doctorRules = new MedkitPublication.Rules(0f, 0f, 0f, 0,
            CompanionTreatment.CanAct(player) && player.liftingTerrainObject == null);
        long committed = CoopTreatment.CommittedNpcJournalRevision;
        if (_executor == null)
        {
            if (committed < 0) return;
            var recovered = journal.CompletedNpcs.Values.Where(entry => entry.World == WorldId)
                .Select(entry => new SavedMedkitOperation(entry.Request, entry.Receipt)).ToArray();
            var pending = journal.PendingOperations.Find(entry => entry.World == WorldId && entry.Npc != null)?.Npc;
            _executor = new(new MedkitPublication(_guestWorld.SessionId, doctor.Snapshot,
                doctorRules, items, _generation, recovered, current.Patients.Others, allowSelf: false),
                8, MedkitSaveSnapshot.OperationLimit, pending == null ? null : (pending.Request, new ItemCost(0, pending.Cost)));
            _guestWorld.PublishTreatments(_executor);
        }
        if (committed >= 0 && _executor.SettlingOperation is Guid operation &&
            journal.CompletedNpcs.TryGetValue(operation, out var completed) && completed.World == WorldId)
            _executor.Confirm(_guestWorld.SessionId, completed.Receipt);
        var publication = new MedkitPublication(_guestWorld.SessionId, doctor.Snapshot,
            doctorRules, items, _generation, others: current.Patients.Others, allowSelf: false);
        _executor.Advance(publication, (request, plan) =>
        {
            if (!current.Patients.Others.TryGet(request.Intent.Patient, out var target) ||
                target.Treatment is not NpcTreatmentTarget npc) return MedkitWorldExecutor.NoEffect(request);
            foreach (var item in CompanionTreatment.CarriedTreatmentItems(player))
                if (_inventory.Matches(item, request.Intent.Item) &&
                    CoopTreatment.ReserveNpc(player, _hostCharacter,
                        new(npc.NativeId, _hostSession, request, plan.Quote.Cost.MedkitPoints), item)) return null;
            return MedkitWorldExecutor.NoEffect(request);
        }, CoopTreatment.CanReserveNpc(player));
    }

    internal static void SendObservations(Packet packet, HumanCharacterController medic)
    {
        var current = MedicineConnection.Instance.Current;
        if (!NetworkManager.isHost || current == null || !CompanionTreatment.CanAct(medic)) return;
        var directory = current.Patients.Others;
        var rows = new List<Observation>(MaxPatients);
        for (int i = 0; i < directory.Count && rows.Count < MaxPatients; i++)
        {
            var id = directory.At(i).Id;
            if (!directory.TryGet(id, out var entry) || entry.Treatment is not NpcTreatmentTarget npc ||
                !npc.Rules.CanTreat || !GameNpcPatients.TryResolve(npc.NativeId, out var actor, out _, out _) ||
                !NearNpc(medic, packet.From, actor)) continue;
            var health = entry.Snapshot;
            rows.Add(new(id, npc.NativeId, entry.Info.DisplayName, health.Revision, health.ObservedGameMilliseconds,
                health.Hp, health.BloodMilliliters, health.Parts.ToArray(), npc.Rules));
        }
        Send(new Packet(Message.NpcSnapshot, packet.From, packet.Operation)
        {
            ToCharacter = packet.FromCharacter, NpcSession = current.World.SessionId, Npcs = rows.ToArray(),
        });
    }

    internal static void AcceptObservations(Packet packet)
    {
        if (!NetworkManager.isClient || _guestWorld == null || packet.Operation != _inspection ||
            packet.NpcSession == Guid.Empty || packet.Npcs is not { Length: <= MaxPatients }) return;
        var entries = new List<PatientEntry>(packet.Npcs.Length);
        var unique = new HashSet<PatientId>();
        foreach (var row in packet.Npcs)
        {
            if (row == null || row.Id.Value == Guid.Empty || !unique.Add(row.Id) || !Guid.TryParse(row.NativeId, out _) ||
                row.Revision <= 0 || row.ObservedGameMilliseconds < 0 || row.Parts?.Length != CharacterTrauma.Count ||
                !float.IsFinite(row.Hp) || !float.IsFinite(row.Rules.MaxHp) ||
                !float.IsFinite(row.Rules.HpPerPoint) || !float.IsFinite(row.Rules.StabilizationPercent) ||
                row.Parts.Where((part, i) => (int)part.Part != i || !float.IsFinite(part.Hp) ||
                    !float.IsFinite(part.MaxHp) || part.MaxHp <= 0).Any()) return;
            entries.Add(new(new(row.Id, PatientKind.NonPlayerCharacter, row.Name ?? string.Empty),
                new(row.Id, row.Revision, row.ObservedGameMilliseconds, row.Hp, row.Blood, row.Parts),
                new NpcTreatmentTarget(row.NativeId, null, IntPtr.Zero, IntPtr.Zero, row.Rules)));
        }
        if (_hostSession != Guid.Empty && _hostSession != packet.NpcSession)
        {
            _guestWorld.CloseTreatments();
            _executor = null;
            _generation = Guid.NewGuid();
            _inventory = new(_generation);
        }
        _hostSession = packet.NpcSession;
        _hostCharacter = packet.FromCharacter;
        _expires = Time.unscaledTime + 3 * RefreshSeconds;
        _remote = new(entries);
    }

    internal static Journal.TreatmentReceipt ApplyHost(Packet packet, HumanCharacterController medic,
        out SavedNpcTreatment saved)
    {
        saved = null;
        var current = MedicineConnection.Instance.Current;
        var intent = packet.Npc;
        if (current == null || current.World.SessionId != intent.HostSession) return null;
        var request = intent.Request;
        var patient = request.Intent.Patient;
        if (!current.Patients.Others.TryGet(patient, out var entry) ||
            entry.Treatment is not NpcTreatmentTarget binding || binding.NativeId != intent.NativeId ||
            !GameNpcPatients.TryResolve(binding.NativeId, out var actor, out var data, out var persisted))
            return Reject(ApiStatus.PatientNotFound);
        var trauma = TraumaState.ExistingForNpc(data);
        var fresh = GameNpcPatients.Treatment(binding.NativeId, actor, data, persisted, trauma);
        if (!fresh.Rules.CanTreat || !NearNpc(medic, packet.From, actor)) return Reject(ApiStatus.NotAuthorized);
        Span<PartHealth> parts = stackalloc PartHealth[CharacterTrauma.Count];
        if (entry.Snapshot.Revision != request.ExpectedRevision || binding != fresh ||
            !GameHealthPublisher.TryCapture(actor, data, trauma, parts, out float hp, out float? blood) ||
            !GameHealthPublisher.Matches(entry.Snapshot, hp, blood, parts)) return Reject(ApiStatus.RevisionConflict);

        var item = NetSharedInventory.DeserializeItem(packet.Item);
        var def = item == null ? null : MedItems.Get(item.itemId);
        if (def?.Kind != MedItems.Kind.Medkit || item.itemNumberFloat != 1f || !MedItems.UseSerializedPoints(item, def))
            return Reject(ApiStatus.NotAuthorized);
        var plan = MedkitPublication.Assess(entry.Snapshot, fresh.Rules, request.Intent.Target.Part.Value,
            MedItems.GetPoints(item, def), request.SaveGeneration);
        if (!plan.IsSuccess || plan.Value.Quote.Cost.MedkitPoints != intent.Cost) return Reject(ApiStatus.NotApplicable);
        var result = MedLogic.SettleUse(actor, item, def, packet.Part.Value, () => true, notify: false);
        if (!result.Used) return Reject(ApiStatus.NotApplicable);

        int points = MedItems.GetPoints(item, def);
        if (points != plan.Value.Step.PointsLeft || result.Consumed != (points == 0))
            throw new InvalidOperationException("NPC treatment charge differs from the accepted plan.");
        string value = request.OperationId.ToString("N") + ":" + TraumaState.For(actor).Serialize();
        if (!TraumaPersistence.Write(data, value, SavedNpcTreatment.PropertyKey))
            throw new InvalidOperationException("Could not stage the treated NPC's trauma.");
        saved = new(binding.NativeId, binding.CharacterId, value);
        long revision = GameHealthPublisher.RefreshTreatedNpc(current.World, patient, binding.NativeId, actor, data).Revision;
        if (revision <= request.ExpectedRevision) throw new InvalidOperationException("The treated NPC did not publish a new revision.");
        return new(packet.Operation, packet.Sequence, true, result.Consumed, points)
            { Npc = new(intent, ApiStatus.Ok, revision, saved) };

        Journal.TreatmentReceipt Reject(ApiStatus status) =>
            new(packet.Operation, packet.Sequence, false, false, null) { Npc = new(intent, status, null) };
    }

    private static bool NearNpc(HumanCharacterController medic, int id, HumanCharacterController npc) =>
        CompanionTreatment.CanAct(medic) && medic.liftingTerrainObject == null &&
        NetPlayerSync.instance != null && NetPlayerSync.instance.TryGetRemoteZLevel(id, out var level) &&
        level == npc.characterData.zLevel && medic.standVz == npc.standVz &&
        ((Vector2)(medic.transform.position - npc.transform.position)).sqrMagnitude <=
            CompanionTreatment.Range * CompanionTreatment.Range;
}
