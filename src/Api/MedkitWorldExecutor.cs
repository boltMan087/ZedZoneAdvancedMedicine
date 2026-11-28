using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;

namespace AdvancedMedicine.Api;

// Managed, session-local executor. The world driver calls Advance and Close on its game thread.
internal sealed class MedkitWorldExecutor : ITreatments
{
    private sealed class Operation(TreatmentRequest request)
    {
        internal TreatmentRequest Request { get; } = request;
        internal TaskCompletionSource<ApiResult<TreatmentReceipt>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TreatmentReceipt Receipt { get; set; }
        internal ItemCost Cost { get; set; }
        internal ApiStatus Rejection { get; set; }
    }

    private static readonly IReadOnlyList<ProcedureId> Procedures = Array.AsReadOnly(new[] { MedkitPublication.Procedure });
    private readonly object _gate = new();
    private readonly Guid _sessionId;
    private readonly Guid _saveGeneration;
    private readonly PatientId _patient;
    private readonly int _queueCapacity;
    private readonly int _operationCapacity;
    private readonly Queue<Operation> _queue = new();
    private readonly Dictionary<Guid, Operation> _operations = new();
    private MedkitPublication _current;
    private Operation _settling;
    private long _confirmedRevision;

    internal MedkitWorldExecutor(MedkitPublication initial, int queueCapacity, int operationCapacity,
        (TreatmentRequest Request, ItemCost Cost)? pending = null)
    {
        if (queueCapacity <= 0 || operationCapacity < queueCapacity)
            throw new ArgumentOutOfRangeException(nameof(queueCapacity));
        _current = initial;
        _sessionId = initial.SessionId;
        _saveGeneration = initial.SaveGeneration;
        _patient = initial.Patient.Patient;
        _queueCapacity = queueCapacity;
        _operationCapacity = Math.Min(operationCapacity, MedkitSaveSnapshot.OperationLimit);
        foreach (var recovered in initial.Recovered)
            _operations.Add(recovered.Request.OperationId, new(recovered.Request) { Receipt = recovered.Receipt });
        if (pending is { } escrow)
        {
            _settling = new(escrow.Request) { Cost = escrow.Cost, Receipt = Pending(escrow.Request) };
            _operations.Add(escrow.Request.OperationId, _settling);
        }
    }

    public ApiResult<IReadOnlyList<ProcedureId>> List()
    {
        var current = Volatile.Read(ref _current);
        return current == null ? new(ApiStatus.WorldUnavailable, null) : new(ApiStatus.Ok, Procedures);
    }

    public ApiResult<IReadOnlyList<AvailableItem>> ListAvailable(PatientId doctor, ProcedureId procedure) =>
        Volatile.Read(ref _current)?.ListAvailable(doctor, procedure) ?? new(ApiStatus.WorldUnavailable, null);

    public ApiResult<TreatmentQuote> Quote(TreatmentQuoteRequest request)
    {
        var plan = Volatile.Read(ref _current)?.Prepare(request);
        return plan.HasValue ? new(plan.Value.Status, plan.Value.Value.Quote) : new(ApiStatus.WorldUnavailable, default);
    }

    public ValueTask<ApiResult<TreatmentReceipt>> ApplyAsync(TreatmentRequest request, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<ApiResult<TreatmentReceipt>>(cancellationToken);
        lock (_gate)
        {
            if (_operations.TryGetValue(request.OperationId, out var previous))
            {
                if (previous.Request != request) return Result(ApiStatus.OperationConflict);
                if (previous.Rejection != ApiStatus.Unknown) return Result(previous.Rejection);
                if (previous.Receipt != null)
                    return ValueTask.FromResult(new ApiResult<TreatmentReceipt>(ApiStatus.Ok, previous.Receipt));
                return new(previous.Completion.Task.WaitAsync(cancellationToken));
            }
            if (_current == null) return Result(ApiStatus.WorldUnavailable);
            if (request.OperationId == Guid.Empty || request.ExpectedRevision <= 0) return Result(ApiStatus.InvalidRequest);
            if (request.SaveGeneration != _saveGeneration) return Result(ApiStatus.RevisionConflict);
            if (_settling != null || _queue.Count >= _queueCapacity || _operations.Count >= _operationCapacity)
                return Result(ApiStatus.Busy);

            var operation = new Operation(request);
            _operations.Add(request.OperationId, operation);
            _queue.Enqueue(operation);
            return new(operation.Completion.Task.WaitAsync(cancellationToken));
        }
    }

    public ApiResult<TreatmentReceipt> GetReceipt(Guid operationId)
    {
        lock (_gate)
            return _operations.TryGetValue(operationId, out var operation) && operation.Receipt != null
                ? new(ApiStatus.Ok, operation.Receipt) : new(ApiStatus.ReceiptNotFound, null);
    }

    internal bool HasQueuedOperations
    {
        get { lock (_gate) return _queue.Count != 0; }
    }

    internal Guid? SettlingOperation
    {
        get { lock (_gate) return _settling?.Request.OperationId; }
    }

    // Pass a fresh capture of native authority, item versions and patient revision each time.
    // The driver settles this exact plan and reports a receipt only when it can prove the outcome.
    internal bool Advance(MedkitPublication latest, Func<TreatmentRequest, MedkitPublication.Plan, TreatmentReceipt> settle,
        bool maySettle = true, Func<TreatmentRequest, ApiStatus> revalidate = null)
    {
        ArgumentNullException.ThrowIfNull(settle);
        Operation operation;
        ApiResult<MedkitPublication.Plan> plan;
        lock (_gate)
        {
            if (_current == null) return false;
            if (latest == null || latest.SessionId != _sessionId || latest.SaveGeneration != _saveGeneration ||
                latest.Patient.Patient != _patient ||
                latest.Patient.Revision < _current.Patient.Revision)
            {
                Close();
                return false;
            }
            if (latest.Patient.Revision < _confirmedRevision) return false;
            Volatile.Write(ref _current, latest);
            if (!maySettle || _settling != null || !_queue.TryDequeue(out operation)) return false;

            var request = operation.Request;
            plan = latest.Prepare(request.Intent, request.ExpectedRevision);
            if (!plan.IsSuccess)
            {
                Reject(operation, plan.Status);
                return true;
            }
            operation.Cost = plan.Value.Quote.Cost;
            _settling = operation;
        }

        try
        {
            var status = revalidate?.Invoke(operation.Request) ?? ApiStatus.Ok;
            lock (_gate)
            {
                if (status != ApiStatus.Ok)
                {
                    _settling = null;
                    Reject(operation, status);
                    return true;
                }
                operation.Receipt = Pending(operation.Request);
            }
            var receipt = settle(operation.Request, plan.Value);
            if (receipt != null) Confirm(latest.SessionId, receipt);
        }
        finally
        {
            // Includes lost confirmation after an effect. The driver can log the exception and
            // later confirm this operation without invoking the settlement callback again.
            lock (_gate)
                operation.Completion.TrySetResult(operation.Receipt != null
                    ? new(ApiStatus.Ok, operation.Receipt) : new(ApiStatus.WorldUnavailable, null));
        }
        return true;
    }

    internal bool Confirm(Guid sessionId, TreatmentReceipt receipt)
    {
        lock (_gate)
        {
            if (sessionId != _sessionId || receipt == null ||
                !_operations.TryGetValue(receipt.OperationId, out var operation) ||
                receipt.SaveGeneration != operation.Request.SaveGeneration) return false;
            if (operation.Receipt?.Outcome != TreatmentOutcome.PendingReconciliation) return operation.Receipt == receipt;
            if (receipt.FailureRoll.HasValue || (receipt.Outcome switch
            {
                TreatmentOutcome.Succeeded => receipt.Rejection.HasValue || receipt.ConfirmedConsumption != operation.Cost ||
                    receipt.ResultRevision is not long revision || revision <= operation.Request.ExpectedRevision,
                TreatmentOutcome.NoEffect => (receipt with { Rejection = null }) != NoEffect(operation.Request) ||
                    receipt.Rejection is not (null or ApiStatus.PatientNotFound or ApiStatus.NotAuthorized or
                        ApiStatus.RevisionConflict or ApiStatus.NotApplicable),
                _ => true,
            })) return false;

            operation.Receipt = receipt;
            if (operation.Request.Intent.Patient == _patient && receipt.ResultRevision is long confirmedRevision)
                _confirmedRevision = confirmedRevision;
            _settling = null;
            operation.Completion.TrySetResult(new(ApiStatus.Ok, receipt));
            return true;
        }
    }

    internal void Close()
    {
        lock (_gate)
        {
            Volatile.Write(ref _current, null);
            while (_queue.TryDequeue(out var operation))
            {
                operation.Receipt = new(operation.Request.OperationId, TreatmentOutcome.Cancelled, null, new ItemCost(), null)
                    { SaveGeneration = _saveGeneration };
                operation.Completion.SetResult(new(ApiStatus.Ok, operation.Receipt));
            }
        }
    }

    private static TreatmentReceipt Pending(TreatmentRequest request) =>
        new(request.OperationId, TreatmentOutcome.PendingReconciliation, null, null, null)
        { SaveGeneration = request.SaveGeneration };

    internal static TreatmentReceipt NoEffect(TreatmentRequest request) =>
        new(request.OperationId, TreatmentOutcome.NoEffect, null, new ItemCost(), null)
        { SaveGeneration = request.SaveGeneration };

    private void Reject(Operation operation, ApiStatus status)
    {
        operation.Receipt = NoEffect(operation.Request);
        operation.Rejection = status;
        operation.Completion.SetResult(new(status, null));
    }

    private static ValueTask<ApiResult<TreatmentReceipt>> Result(ApiStatus status) =>
        ValueTask.FromResult(new ApiResult<TreatmentReceipt>(status, null));
}
