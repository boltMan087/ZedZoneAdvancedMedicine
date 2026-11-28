using System;
using System.Threading;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;

internal static class TreatmentExample
{
    // The caller keeps operationId for this intent until a final receipt is recovered.
    internal static async ValueTask<ApiResult<TreatmentReceipt>> TreatAsync(
        MedicalWorld world, PatientId patient, ProcedureId selectedProcedure, int selectedItemDefinition, BodyPart part,
        Guid operationId, CancellationToken cancellationToken)
    {
        var opened = world.OpenTreatments();
        if (!opened.IsSuccess) return new(opened.Status, null);
        var treatments = opened.Value;
        var procedures = treatments.List();
        if (!procedures.IsSuccess) return new(procedures.Status, null);
        bool supported = false;
        foreach (var procedure in procedures.Value) supported |= procedure == selectedProcedure;
        if (!supported) return new(ApiStatus.Unsupported, null);

        var items = treatments.ListAvailable(world.LocalPatient, selectedProcedure);
        if (!items.IsSuccess) return new(items.Status, null);
        foreach (var item in items.Value)
        {
            if (item.ItemDefinitionId != selectedItemDefinition) continue;
            var intent = new TreatmentQuoteRequest(patient, world.LocalPatient, selectedProcedure, item.Reference, new(part));
            var quote = treatments.Quote(intent);
            if (!quote.IsSuccess) return new(quote.Status, null);
            return await treatments.ApplyAsync(new(operationId, intent with { Target = quote.Value.Target },
                quote.Value.PatientRevision) { SaveGeneration = quote.Value.SaveGeneration }, cancellationToken);
        }
        return new(ApiStatus.InvalidRequest, null);
    }

    internal static ApiResult<TreatmentReceipt> Recover(MedicalWorld world, Guid operationId)
    {
        var opened = world.OpenTreatments();
        return opened.IsSuccess ? opened.Value.GetReceipt(operationId) : new(opened.Status, null);
    }
}
