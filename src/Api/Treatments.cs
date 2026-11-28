using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Serialization;

namespace AdvancedMedicine.Api.V1;

// Offline treatment by the local player with an individually tracked medkit.
public readonly record struct ProcedureId(string Value);
public readonly record struct ItemRef(Guid Key, long Version)
{
    public Guid SaveGeneration { get; init; }
}
public readonly record struct ItemCost(int Units, int MedkitPoints);
public readonly record struct AvailableItem(ItemRef Reference, int ItemDefinitionId, ItemCost Available);
public readonly record struct TreatmentTarget(BodyPart? Part);
public readonly record struct TreatmentQuoteRequest(PatientId Patient, PatientId Doctor, ProcedureId Procedure,
    ItemRef Item, TreatmentTarget Target);
public readonly record struct TreatmentRequest(Guid OperationId, TreatmentQuoteRequest Intent, long ExpectedRevision)
{
    public Guid SaveGeneration { get; init; }
}
public readonly record struct TreatmentQuote(long PatientRevision, TreatmentTarget Target, ItemCost Cost,
    float FailureProbability, float HpGainOnSuccess, float BloodGainMillilitersOnSuccess)
{
    public Guid SaveGeneration { get; init; }
}

public enum TreatmentOutcome
{
    PendingReconciliation = 1,
    NoEffect = 2,
    Succeeded = 3,
    FailedWithConsumption = 4,
    Cancelled = 5,
}

public sealed record TreatmentReceipt(Guid OperationId, TreatmentOutcome Outcome, long? ResultRevision,
    ItemCost? ConfirmedConsumption, float? FailureRoll)
{
    public Guid SaveGeneration { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiStatus? Rejection { get; init; }
}

public interface ITreatments
{
    ApiResult<IReadOnlyList<ProcedureId>> List();
    ApiResult<IReadOnlyList<AvailableItem>> ListAvailable(PatientId doctor, ProcedureId procedure);
    ApiResult<TreatmentQuote> Quote(TreatmentQuoteRequest request);
    ValueTask<ApiResult<TreatmentReceipt>> ApplyAsync(TreatmentRequest request, CancellationToken cancellationToken = default);
    ApiResult<TreatmentReceipt> GetReceipt(Guid operationId);
}
