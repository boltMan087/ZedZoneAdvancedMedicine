using System;
using System.Collections.Generic;
using System.Text.Json;
using AdvancedMedicine.Api.V1;

namespace AdvancedMedicine.Api;

internal sealed record SavedMedkit(string Serial, int DefinitionId, int Points, long Version);
internal sealed record SavedNpcTreatment(string NativeId, string CharacterId, string PropertyValue)
{
    internal const string PropertyKey = "zzApiNpcTreatmentV1";
}

internal sealed record SavedMedkitOperation(TreatmentRequest Request, TreatmentReceipt Receipt)
{
    public SavedNpcTreatment Npc { get; init; }
}

// Only the checkpoint present in the loaded native snapshot supplies recovered operations.
internal sealed record MedkitSaveSnapshot(int Schema, string WorldId, string CharacterId, Guid CheckpointId,
    Guid ParentCheckpointId, Guid SaveGeneration, long Revision, SavedMedkit[] Items, SavedMedkitOperation[] Operations)
{
    internal const int CurrentSchema = 2;
    internal const int OperationLimit = 128;

    internal static MedkitSaveSnapshot Read(string json, string worldId, string characterId)
    {
        if (string.IsNullOrEmpty(json)) return null;
        var snapshot = JsonSerializer.Deserialize<MedkitSaveSnapshot>(json);
        if (snapshot == null || snapshot.Schema is not (1 or CurrentSchema) || snapshot.WorldId != worldId ||
            snapshot.CharacterId != characterId || snapshot.CheckpointId == Guid.Empty ||
            snapshot.ParentCheckpointId == snapshot.CheckpointId || snapshot.SaveGeneration == Guid.Empty ||
            snapshot.Revision <= 0 || snapshot.Revision == long.MaxValue ||
            snapshot.Items == null || snapshot.Operations == null || snapshot.Operations.Length > OperationLimit)
            throw new InvalidOperationException("Invalid treatment checkpoint for the loaded world and character.");

        var serials = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kit in snapshot.Items)
            if (kit == null || string.IsNullOrEmpty(kit.Serial) || !serials.Add(kit.Serial) ||
                kit.DefinitionId <= 0 || kit.Points < 0 || kit.Version <= 0 || kit.Version == long.MaxValue)
                throw new InvalidOperationException("Invalid medkit version in the treatment checkpoint.");

        var operations = new HashSet<Guid>();
        foreach (var entry in snapshot.Operations)
        {
            if (entry?.Receipt == null) throw new InvalidOperationException("Missing checkpoint receipt.");
            var request = entry.Request;
            var receipt = entry.Receipt;
            if (request.OperationId == Guid.Empty || !operations.Add(request.OperationId) ||
                request.SaveGeneration == Guid.Empty || request.Intent.Item.SaveGeneration != request.SaveGeneration ||
                request.Intent.Item.Key == Guid.Empty || request.Intent.Item.Version <= 0 ||
                request.Intent.Procedure != MedkitPublication.Procedure || request.ExpectedRevision <= 0 ||
                request.Intent.Patient.Value == Guid.Empty || request.Intent.Doctor.Value == Guid.Empty ||
                (request.Intent.Doctor == request.Intent.Patient ? entry.Npc != null :
                    snapshot.Schema == 1 || entry.Npc == null || !Guid.TryParse(entry.Npc.NativeId, out _) ||
                    string.IsNullOrEmpty(entry.Npc.CharacterId) || entry.Npc.PropertyValue == null ||
                    !entry.Npc.PropertyValue.StartsWith(request.OperationId.ToString("N") + ":", StringComparison.Ordinal)) ||
                request.Intent.Target.Part is not BodyPart part || (uint)part > (uint)BodyPart.RightLeg ||
                receipt.OperationId != request.OperationId || receipt.SaveGeneration != request.SaveGeneration ||
                receipt.Outcome != TreatmentOutcome.Succeeded ||
                receipt.ResultRevision is not long revision || revision <= request.ExpectedRevision || revision > snapshot.Revision ||
                receipt.ConfirmedConsumption is not { Units: 0, MedkitPoints: > 0 } || receipt.FailureRoll.HasValue)
                throw new InvalidOperationException("Invalid operation in the treatment checkpoint.");
        }
        return snapshot;
    }
}
