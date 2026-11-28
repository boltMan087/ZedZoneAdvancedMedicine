using System;
using System.Threading;
using System.Threading.Tasks;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.DebugTools;
using Il2CppInterop.Runtime;
using UnityEngine;
using ZedZone.Net;

namespace AdvancedMedicine.Api;

// The game thread owns capture, settlement and the native checkpoint. The public executor owns its queue.
internal static class GameMedkitDriver
{
    private const float ObservationInterval = 0.1f;
    private const float SaveRetryInterval = 2f;
    private const float SaveTimeout = 15f;

    private sealed class SaveAttempt(float deadline)
    {
        internal float Deadline { get; } = deadline;
        internal int Completed;
        internal Il2CppSystem.Action<bool> Callback;
        internal Task ExperimentalWrite;
    }

    private sealed class PendingSave(MedkitSaveSnapshot checkpoint, TreatmentReceipt receipt)
    {
        internal MedkitSaveSnapshot Checkpoint { get; } = checkpoint;
        internal TreatmentReceipt Receipt { get; } = receipt;
        internal SaveAttempt Attempt;
        internal Task<bool> Verification;
        internal bool VerifyAttempt;
        internal float RetryAt;
        internal bool Staged;
    }

    private static MedicalWorld _world;
    private static GameMedkitCapture _capture;
    private static MedkitWorldExecutor _executor;
    private static PendingSave _pending;
    private static float _observeAt;
    private static bool _blocked;
    internal static bool RequestingSave { get; private set; }

    internal static bool OwnsSaveCallback(Il2CppSystem.Action<bool> callback)
    {
        var expected = _pending?.Attempt?.Callback;
        if (expected == null || callback == null) return false;
        // The manual-save coroutine forwards the original callback through its display class.
        return callback.Target?.TryCast<InGameController.__c__DisplayClass51_0>()
            ?.onGameFileWritten?.Pointer == expected.Pointer;
    }

    internal static void TrackExperimentalWrite(Task write) => _pending.Attempt.ExperimentalWrite = write;

    internal static void Reset()
    {
        Close();
        _pending = null;
        _blocked = false;
    }

    private static void Close()
    {
        _world?.CloseTreatments();
        _world = null;
        _capture = null;
        _executor = null;
        _observeAt = 0f;
    }

    internal static void Tick()
    {
        float now = Time.realtimeSinceStartup;
        var controller = InGameController.instance;
        bool supported = controller != null && !NetworkManager.isOnline && !NetCharacterSave.detachedWriteSession &&
            NetCharacterSave.s_hordeBaselineBytes == null && !NetCharacterSave.starterKitPending && NetSim.allowLocalWorldSave;
        bool canSave = supported && !controller.isSaveInProgress && !NetworkManager.hasPendingClientEscrow &&
            !(CharacterAidManager.instance?.downedCount > 0);
        if (_pending != null)
        {
            if (_capture.SaveScopeChanged) Reset();
            else PollCheckpoint(now, controller, canSave);
            return;
        }
        if (_blocked) return;

        var active = MedicineConnection.Instance.Current?.World;
        if (active != _world || !supported) Close();
        if (active == null || !supported || (now < _observeAt && _executor?.HasQueuedOperations != true)) return;
        _observeAt = now + ObservationInterval;

        try
        {
            if (_capture?.CanStage == false)
            {
                Close();
                _observeAt = now + ObservationInterval;
            }
            _world = active;
            _capture ??= new(active);
            if (!_capture.CanStage) return;
            ApiFrameSampler.Mark(ApiFrameSampler.Work.Observation);
            var publication = _capture.Capture(refreshHealth: false);
            if (publication == null) return;
            if (_executor == null)
            {
                _executor = new(publication, 8, MedkitSaveSnapshot.OperationLimit);
                active.PublishTreatments(_executor);
            }
            else
                _executor.Advance(publication, Settle, canSave, _capture.Revalidate);
        }
        catch (Exception e)
        {
            // An exception after native settlement is uncertain. Keep any receipt pending and
            // fence this world until the next native load instead of allowing another mutation.
            _blocked = true;
            Close();
            Plugin.Logger.LogError($"[API treatment] {e}");
        }
    }

    private static TreatmentReceipt Settle(TreatmentRequest request, MedkitPublication.Plan plan)
    {
        ApiFrameSampler.Mark(ApiFrameSampler.Work.Settlement);
        var receipt = _capture.SettleInMemory(request, plan, out var npc, out var after);
        if (receipt.Outcome != TreatmentOutcome.Succeeded) return receipt;
        var pending = new PendingSave(_capture.CreateCheckpoint(new(request, receipt) { Npc = npc }), receipt);
        _pending = pending;
        _executor.Advance(after, Settle, maySettle: false);
        try { Stage(pending); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[API treatment] Checkpoint staging will be retried: {e.Message}"); }
        return null;
    }

    private static void PollCheckpoint(float now, InGameController controller, bool canSave)
    {
        var pending = _pending;
        try
        {
            if (pending.Verification != null)
            {
                if (!pending.Verification.IsCompleted) return;
                ApiFrameSampler.Mark(ApiFrameSampler.Work.SaveRead);
                var verification = pending.Verification;
                pending.Verification = null;
                if (verification.GetAwaiter().GetResult() && _capture.ConfirmCheckpoint(pending.Checkpoint))
                {
                    _pending = null;
                    if (!_executor.Confirm(_world.SessionId, pending.Receipt))
                    {
                        _blocked = true;
                        Close();
                        Plugin.Logger.LogError("[API treatment] The persisted treatment did not match its pending operation.");
                    }
                    return;
                }
                return;
            }
            if (pending.VerifyAttempt)
            {
                var attemptInFlight = pending.Attempt;
                if (controller == null || controller.isSaveInProgress || attemptInFlight.ExperimentalWrite?.IsCompleted == false ||
                    (Volatile.Read(ref attemptInFlight.Completed) == 0 && now < attemptInFlight.Deadline)) return;
                // The callback (including a failure) only prompts a read of the actual slot.
                pending.VerifyAttempt = false;
                ApiFrameSampler.Mark(ApiFrameSampler.Work.SaveReadStart);
                pending.Verification = _capture.VerifyCheckpointAsync(pending.Checkpoint);
                return;
            }
            if (!canSave || now < pending.RetryAt) return;
            pending.RetryAt = now + SaveRetryInterval;
            if (!pending.Staged) Stage(pending);
            var attempt = new SaveAttempt(now + SaveTimeout);
            attempt.Callback = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<bool>>(new Action<bool>(_ =>
                Volatile.Write(ref attempt.Completed, 1)));
            pending.Attempt = attempt;
            pending.VerifyAttempt = true;
            ApiFrameSampler.Mark(ApiFrameSampler.Work.SaveRequest);
            RequestingSave = true;
            try { controller.SaveCurrentGameData(GameDataManager.autoSaveSlotIndex, true, attempt.Callback); }
            finally { RequestingSave = false; }
        }
        catch (Exception e)
        {
            if (pending.Attempt != null) Volatile.Write(ref pending.Attempt.Completed, 1);
            pending.RetryAt = now + SaveRetryInterval;
            Plugin.Logger.LogWarning($"[API treatment] Checkpoint will be retried: {e.Message}");
        }
    }

    private static void Stage(PendingSave pending)
    {
        _capture.WriteCheckpoint(pending.Checkpoint);
        pending.Staged = true;
    }
}
