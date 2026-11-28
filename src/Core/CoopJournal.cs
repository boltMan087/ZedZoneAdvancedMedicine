using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using AdvancedMedicine.Api.V1;

namespace AdvancedMedicine.Core;

/// <summary>Persisted escrow and replay receipts, independent of Unity and native object lifetimes.</summary>
internal sealed class CoopJournal
{
    public sealed record NpcIntent(string NativeId, Guid HostSession, TreatmentRequest Request, int Cost);
    public sealed record NpcResult(NpcIntent Intent, ApiStatus Status, long? Revision, Api.SavedNpcTreatment Witness = null);
    public sealed record CompletedNpc(string World, TreatmentRequest Request, Api.V1.TreatmentReceipt Receipt);
    public sealed record TreatmentReceipt(Guid Operation, long Sequence, bool Used, bool Consumed, int? Points)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public NpcResult Npc { get; init; }
    }
    public sealed record Reservation(Guid Operation, long Sequence, string World, string Patient,
        int? Part, byte[] Item, int? Points, TreatmentReceipt Receipt = null, bool Legacy = false)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public NpcIntent Npc { get; init; }
    }

    public int Version { get; set; } = 2;
    public long Sequence { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Reservation Pending { get; set; } // Legacy 0.10.2 schema.
    public List<Reservation> PendingOperations { get; set; } = new();
    public Dictionary<string, TreatmentReceipt> Received { get; set; } = new();
    public Dictionary<string, TreatmentReceipt> Receipts { get; set; } = new();
    public Dictionary<Guid, CompletedNpc> CompletedNpcs { get; set; } = new();
    public string LatestNpcReceipt { get; set; }
    public string VerifiedNpcReceipt { get; set; }

    public static CoopJournal Deserialize(string saved)
    {
        var journal = string.IsNullOrEmpty(saved) ? new CoopJournal() :
            JsonSerializer.Deserialize<CoopJournal>(saved) ?? throw new JsonException("Empty co-op journal.");
        if (journal.Version != 2 || journal.Sequence < 0 || journal.PendingOperations == null ||
            journal.Received == null || journal.Receipts == null || journal.CompletedNpcs == null)
            throw new JsonException("Unsupported or invalid co-op journal. Original save is preserved.");
        if (journal.Pending != null)
        {
            if (journal.PendingOperations.Any(p => p?.Operation == journal.Pending.Operation))
                throw new JsonException("Duplicate legacy reservation.");
            journal.PendingOperations.Add(journal.Pending with { Legacy = true });
            journal.Pending = null;
        }
        var operations = new HashSet<Guid>();
        var targets = new HashSet<(string, string)>();
        foreach (var pending in journal.PendingOperations)
        {
            if (pending == null || pending.Operation == Guid.Empty || pending.Sequence <= 0 ||
                string.IsNullOrEmpty(pending.World) || string.IsNullOrEmpty(pending.Patient) ||
                pending.Item is not { Length: > 0 and <= 4096 } || pending.Part is < 0 or >= 6 || pending.Points is < 0 ||
                !operations.Add(pending.Operation) || !targets.Add((pending.World, pending.Patient)) ||
                (pending.Npc != null && (!ValidNpcIntent(pending.Npc, pending.Operation, pending.Part) ||
                    pending.Points < pending.Npc.Cost || !pending.Points.HasValue || pending.Legacy)) ||
                (pending.Receipt != null && !ValidReceipt(pending, pending.Receipt)))
                throw new JsonException("Invalid co-op reservation. Original save is preserved.");
            journal.Sequence = Math.Max(journal.Sequence, pending.Sequence);
        }
        if (journal.Received.Values.Concat(journal.Receipts.Values).Any(receipt => receipt == null ||
            receipt.Operation == Guid.Empty || receipt.Sequence <= 0 ||
            (!receipt.Used && (receipt.Consumed || receipt.Points.HasValue)) || receipt.Points is < 0 ||
            !ValidNpcResult(receipt)))
            throw new JsonException("Invalid co-op receipt. Original save is preserved.");
        foreach (var completed in journal.CompletedNpcs)
            if (completed.Value?.Receipt == null || string.IsNullOrEmpty(completed.Value.World) ||
                completed.Key == Guid.Empty || completed.Key != completed.Value.Receipt.OperationId ||
                completed.Key != completed.Value.Request.OperationId || operations.Contains(completed.Key) ||
                completed.Value.Receipt.SaveGeneration != completed.Value.Request.SaveGeneration ||
                completed.Value.Receipt.Outcome is not (TreatmentOutcome.Succeeded or TreatmentOutcome.NoEffect))
                throw new JsonException("Invalid completed NPC treatment.");
        if ((journal.LatestNpcReceipt != null && (!journal.Receipts.TryGetValue(journal.LatestNpcReceipt, out var latest) ||
            latest.Npc?.Witness == null)) ||
            (journal.VerifiedNpcReceipt != null && (!journal.Receipts.TryGetValue(journal.VerifiedNpcReceipt, out var verified) ||
            verified.Npc?.Witness == null))) throw new JsonException("Invalid NPC checkpoint witness.");
        return journal;
    }

    public string Serialize() => JsonSerializer.Serialize(this);
    public bool HasPending(string world, string patient = null) =>
        PendingOperations.Any(p => p.World == world && (patient == null || p.Patient == patient));
    public Reservation Find(Guid operation) => PendingOperations.Find(p => p.Operation == operation);

    public Reservation Create(string world, string patient, int? part, byte[] item, int? points)
    {
        if (HasPending(world, patient)) throw new InvalidOperationException("This patient already has a pending treatment.");
        return new Reservation(Guid.NewGuid(), checked(++Sequence), world, patient, part, item, points);
    }

    public Reservation CreateNpc(string world, string host, NpcIntent intent, byte[] item, int points) =>
        new(intent.Request.OperationId, checked(++Sequence), world, host,
            (int?)intent.Request.Intent.Target.Part, item, points) { Npc = intent };

    public void Add(Reservation reservation) => PendingOperations.Add(reservation);
    public void Remove(Guid operation) => PendingOperations.RemoveAll(p => p.Operation == operation);

    public bool AcceptReceipt(string world, string patient, Guid operation, TreatmentReceipt receipt)
    {
        int index = PendingOperations.FindIndex(p => p.Operation == operation && p.World == world && p.Patient == patient);
        if (index < 0 || !ValidReceipt(PendingOperations[index], receipt)) return false;
        var pending = PendingOperations[index];
        if (pending.Receipt != null) return pending.Receipt == receipt;
        PendingOperations[index] = pending with { Receipt = receipt };
        return true;
    }

    private static bool ValidReceipt(Reservation pending, TreatmentReceipt receipt)
    {
        if (receipt == null || receipt.Operation != pending.Operation || receipt.Sequence != pending.Sequence ||
            (!receipt.Used && (receipt.Consumed || receipt.Points.HasValue)) ||
            receipt.Npc?.Intent != pending.Npc || !ValidNpcResult(receipt)) return false;
        if (receipt.Used && pending.Npc != null && pending.Points - receipt.Points != pending.Npc.Cost) return false;
        if (!receipt.Used) return true;
        return pending.Points.HasValue
            ? receipt.Points.HasValue && receipt.Points.Value >= 0 && receipt.Points.Value < pending.Points.Value &&
                receipt.Consumed == (receipt.Points.Value == 0)
            : !receipt.Points.HasValue && receipt.Consumed;
    }

    internal static bool ValidNpcIntent(NpcIntent npc, Guid operation, int? part) =>
        npc != null && Guid.TryParse(npc.NativeId, out _) && operation != Guid.Empty && npc.Request.OperationId == operation &&
        npc.HostSession != Guid.Empty && npc.Cost > 0 && npc.Request.ExpectedRevision > 0 &&
        npc.Request.SaveGeneration != Guid.Empty && npc.Request.Intent.Item.SaveGeneration == npc.Request.SaveGeneration &&
        npc.Request.Intent.Item.Key != Guid.Empty && npc.Request.Intent.Item.Version > 0 &&
        npc.Request.Intent.Procedure == Api.MedkitPublication.Procedure &&
        npc.Request.Intent.Patient.Value != Guid.Empty && npc.Request.Intent.Doctor.Value != Guid.Empty &&
        npc.Request.Intent.Patient != npc.Request.Intent.Doctor &&
        npc.Request.Intent.Target.Part is BodyPart target && (uint)target <= (uint)BodyPart.RightLeg && (int)target == part;

    private static bool ValidNpcResult(TreatmentReceipt receipt)
    {
        var npc = receipt.Npc;
        if (npc == null) return true;
        return ValidNpcIntent(npc.Intent, receipt.Operation, (int?)npc.Intent?.Request.Intent.Target.Part) &&
            (receipt.Used ? npc.Status == ApiStatus.Ok && npc.Revision > npc.Intent.Request.ExpectedRevision &&
                npc.Witness?.NativeId == npc.Intent.NativeId && !string.IsNullOrEmpty(npc.Witness.CharacterId) &&
                npc.Witness.PropertyValue?.StartsWith(receipt.Operation.ToString("N") + ":", StringComparison.Ordinal) == true :
                npc.Status is ApiStatus.PatientNotFound or ApiStatus.NotAuthorized or ApiStatus.RevisionConflict or ApiStatus.NotApplicable &&
                !npc.Revision.HasValue && npc.Witness == null);
    }

    private static string Key(string world, string medic, Guid operation) =>
        JsonSerializer.Serialize(new[] { world, medic, operation.ToString("N") });

    public bool TryGetReceipt(string world, string medic, Guid operation, out TreatmentReceipt receipt)
    {
        if (Receipts.TryGetValue(Key(world, medic, operation), out receipt)) return true;
        if (Received.TryGetValue(medic, out var legacy) && legacy.Operation == operation)
        {
            receipt = legacy;
            return true;
        }
        return false;
    }

    public bool UnresolvedLegacyReplay(string medic, long sequence, bool legacy) =>
        legacy && Received.TryGetValue(medic, out var previous) && previous.Sequence >= sequence;

    public void RecordReceipt(string world, string medic, TreatmentReceipt receipt)
    {
        string key = Key(world, medic, receipt.Operation);
        Receipts.Add(key, receipt);
        if (receipt.Npc?.Witness != null) LatestNpcReceipt = key;
    }

    internal Api.SavedNpcTreatment UnverifiedNpc => LatestNpcReceipt != null && LatestNpcReceipt != VerifiedNpcReceipt
        ? Receipts[LatestNpcReceipt].Npc.Witness : null;

    internal bool IsUnverifiedNpc(string world, string medic, Guid operation) =>
        UnverifiedNpc != null && LatestNpcReceipt == Key(world, medic, operation);
}
