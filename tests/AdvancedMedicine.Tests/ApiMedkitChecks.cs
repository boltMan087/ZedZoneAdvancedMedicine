using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdvancedMedicine.Api;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Core;

internal static class ApiMedkitChecks
{
    internal static void Verify()
    {
        VerifyQuoteAndCompetition();
        VerifyUncertainSettlement();
        VerifyWorldReplacement();
        VerifySavedBranch();
        VerifyNpcEscrowReceipt();
    }

    private static void VerifyNpcEscrowReceipt()
    {
        var game = new TestWorld();
        var generation = Guid.NewGuid();
        var request = game.Request();
        request = request with
        {
            SaveGeneration = generation,
            Intent = request.Intent with
            {
                Patient = new(Guid.NewGuid()), Item = request.Intent.Item with { SaveGeneration = generation },
            },
        };
        var intent = new CoopJournal.NpcIntent(Guid.NewGuid().ToString(), Guid.NewGuid(), request, 5);
        var journal = new CoopJournal();
        var pending = journal.CreateNpc("world", "host", intent, new byte[] { 1 }, 37);
        journal.Add(pending);
        journal = CoopJournal.Deserialize(journal.Serialize());
        var witness = new SavedNpcTreatment(intent.NativeId, "npc", request.OperationId.ToString("N") + ":trauma");
        var receipt = new CoopJournal.TreatmentReceipt(pending.Operation, pending.Sequence, true, false, 32)
            { Npc = new(intent, ApiStatus.Ok, request.ExpectedRevision + 1, witness) };
        Require(!journal.AcceptReceipt("other-world", "host", pending.Operation, receipt) &&
            !journal.AcceptReceipt("world", "other-peer", pending.Operation, receipt) &&
            !journal.AcceptReceipt("world", "host", pending.Operation, receipt with { Points = 31 }) &&
            !journal.AcceptReceipt("world", "host", pending.Operation, receipt with { Npc = null }) &&
            journal.AcceptReceipt("world", "host", pending.Operation, receipt),
            "only the original host and exact NPC spend can settle guest escrow");

        var host = new CoopJournal();
        host.RecordReceipt("world", "guest", receipt);
        host = CoopJournal.Deserialize(host.Serialize());
        Require(host.UnverifiedNpc == witness && host.IsUnverifiedNpc("world", "guest", receipt.Operation) &&
            host.TryGetReceipt("world", "guest", receipt.Operation, out var persisted) && persisted == receipt,
            "host reload restores the receipt together with its NPC witness");
    }

    private static void VerifyQuoteAndCompetition()
    {
        var game = new TestWorld();
        var published = game.Capture();
        var world = new MedkitWorldExecutor(published, queueCapacity: 2, operationCapacity: 3);
        var request = game.Request();
        Require(world.List().Value[0] == request.Intent.Procedure, "medkit procedure");
        Require(world.ListAvailable(game.Patient, request.Intent.Procedure).Value[0] == game.Item, "owned item version");

        var quote = Task.Run(() => world.Quote(request.Intent)).GetAwaiter().GetResult();
        Require(quote.IsSuccess && quote.Value.PatientRevision == 1 && quote.Value.Target == request.Intent.Target &&
            quote.Value.Cost == new ItemCost(0, 59) && quote.Value.HpGainOnSuccess == 3 &&
            quote.Value.FailureProbability == 0 && quote.Value.BloodGainMillilitersOnSuccess == 0,
            "heavy bleed takes priority over light bleed; fractional wound and capped global HP");
        Require(game.Calls == 0 && game.Item.Available.MedkitPoints == 100, "quote is read-only");
        Require(world.Quote(request.Intent with { Item = request.Intent.Item with { Version = 2 } }).Status ==
            ApiStatus.RevisionConflict, "exact item version");
        Require(world.Quote(request.Intent with { Doctor = new(Guid.NewGuid()) }).Status ==
            ApiStatus.NotAuthorized, "doctor ownership");
        Require(world.Quote(request.Intent with { Target = new(null) }).Status == ApiStatus.InvalidRequest, "explicit part");

        var first = world.ApplyAsync(request).AsTask();
        var duplicates = new Task<ApiResult<TreatmentReceipt>>[8];
        Parallel.For(0, duplicates.Length, i => duplicates[i] = world.ApplyAsync(request).AsTask());
        var competing = world.ApplyAsync(game.Request()).AsTask();
        var overflow = game.Request();
        Require(Done(world.ApplyAsync(overflow)).Status == ApiStatus.Busy &&
            world.GetReceipt(overflow.OperationId).Status == ApiStatus.ReceiptNotFound, "queue rejects before acceptance");
        Require(Done(world.ApplyAsync(request with { ExpectedRevision = 2 })).Status == ApiStatus.OperationConflict,
            "changed request cannot reuse a queued ID");
        Require(world.Advance(published, game.Settle), "drain first operation");
        var receipt = Done(first).Value;
        foreach (var duplicate in duplicates)
            Require(Done(duplicate).Value == receipt, "concurrent duplicates share the receipt");
        Require(Done(world.ApplyAsync(request)).Value == receipt &&
            world.GetReceipt(request.OperationId).Value == receipt && receipt.ConfirmedConsumption == quote.Value.Cost &&
            game.Item.Available.MedkitPoints == 41 && game.Calls == 1, "same intent settles once");
        Require(!world.Advance(published, game.Settle), "wait for a capture that includes confirmed changes");
        Require(world.Advance(game.Capture(), game.Settle) && Done(competing).Status == ApiStatus.RevisionConflict &&
            game.Calls == 1, "same item cannot be spent twice");
        Require(!world.Advance(game.Capture(), game.Settle) &&
            world.Quote(game.Request().Intent).Status == ApiStatus.NotApplicable, "fully treated wound");

        // Revoke inventory access after enqueue and before the driver executes.
        var rejected = game.Request();
        var waiting = world.ApplyAsync(rejected).AsTask();
        Require(world.Advance(game.Capture(canTreat: false), game.Settle) && Done(waiting).Status == ApiStatus.NotAuthorized &&
            world.GetReceipt(rejected.OperationId).Value.Outcome == TreatmentOutcome.NoEffect &&
            game.Calls == 1, "authority checked again at execution");
        Require(Done(world.ApplyAsync(game.Request())).Status == ApiStatus.Busy &&
            Done(world.ApplyAsync(request)).Value == receipt, "receipt capacity preserves existing IDs");
    }

    private static void VerifyUncertainSettlement()
    {
        var game = new TestWorld();
        var world = new MedkitWorldExecutor(game.Capture(), queueCapacity: 2, operationCapacity: 8);
        var request = game.Request();
        using var cancel = new CancellationTokenSource();
        var abandoned = world.ApplyAsync(request, cancel.Token).AsTask();
        var duplicate = world.ApplyAsync(request).AsTask();
        cancel.Cancel();
        try { Done(abandoned); }
        catch (OperationCanceledException) { }
        Require(abandoned.IsCanceled, "cancel the wait only");

        TreatmentReceipt proven = null;
        try
        {
            world.Advance(game.Capture(), (command, plan) =>
            {
                proven = game.Settle(command, plan);
                throw new TimeoutException("confirmation lost after effect");
            });
            throw new InvalidOperationException("expected adapter timeout");
        }
        catch (TimeoutException) { }
        var pending = Done(duplicate).Value;
        Require(pending.Outcome == TreatmentOutcome.PendingReconciliation && pending.ConfirmedConsumption == null &&
            world.GetReceipt(request.OperationId).Value == pending && Done(world.ApplyAsync(request)).Value == pending,
            "unknown confirmation keeps the original operation pending");
        Require(!world.Advance(game.Capture(), game.Settle) &&
            Done(world.ApplyAsync(game.Request())).Status == ApiStatus.Busy && game.Calls == 1,
            "pending settlement blocks further treatment in this single-patient world");
        Require(!world.Confirm(Guid.NewGuid(), proven) &&
            !world.Confirm(game.Session, proven with { ConfirmedConsumption = new ItemCost(0, 58) }),
            "confirmation must match the session and exact spend");
        Require(world.Confirm(game.Session, proven) && world.Confirm(game.Session, proven) &&
            Done(world.ApplyAsync(request)).Value == proven && world.GetReceipt(request.OperationId).Value == proven &&
            !world.Confirm(game.Session, proven with { ResultRevision = 3 }) && game.Calls == 1,
            "confirmation finalizes original receipt without settlement");
    }

    private static void VerifyWorldReplacement()
    {
        var game = new TestWorld();
        var world = new MedkitWorldExecutor(game.Capture(), queueCapacity: 2, operationCapacity: 8);
        var pending = game.Request();
        var applying = world.ApplyAsync(pending).AsTask();
        Require(world.Advance(game.Capture(), (_, _) => null) &&
            Done(applying).Value.Outcome == TreatmentOutcome.PendingReconciliation, "missing confirmation");
        game = new TestWorld();
        Require(!world.Advance(game.Capture(), game.Settle) && game.Calls == 0 &&
            world.GetReceipt(pending.OperationId).Value.Outcome == TreatmentOutcome.PendingReconciliation &&
            Done(world.ApplyAsync(game.Request())).Status == ApiStatus.WorldUnavailable, "world replacement fences pending operation");
        var replacement = new MedkitWorldExecutor(game.Capture(), queueCapacity: 2, operationCapacity: 8);
        Require(replacement.GetReceipt(pending.OperationId).Status == ApiStatus.ReceiptNotFound,
            "replacement cannot infer the outcome of the old operation");
        var queued = game.Request();
        var waiting = replacement.ApplyAsync(queued).AsTask();
        game.Revision++;
        Require(replacement.Advance(game.Capture(), game.Settle) && Done(waiting).Status == ApiStatus.RevisionConflict,
            "patient revision checked independently of item version");
        queued = game.Request();
        waiting = replacement.ApplyAsync(queued).AsTask();
        game.Revision--;
        Require(!replacement.Advance(game.Capture(), game.Settle) && game.Calls == 0 &&
            Done(waiting).Value.Outcome == TreatmentOutcome.Cancelled &&
            replacement.GetReceipt(queued.OperationId).Value.ConfirmedConsumption == new ItemCost(),
            "rollback cancels only unstarted operations");
    }

    private static void VerifySavedBranch()
    {
        var game = new TestWorld();
        Guid savedGeneration = Guid.NewGuid();
        var request = game.Request();
        request = request with
        {
            SaveGeneration = savedGeneration,
            Intent = request.Intent with { Item = request.Intent.Item with { SaveGeneration = savedGeneration } }
        };
        var receipt = new TreatmentReceipt(request.OperationId, TreatmentOutcome.Succeeded, 2, new(0, 59), null)
            { SaveGeneration = savedGeneration };
        var baseline = new MedkitSaveSnapshot(MedkitSaveSnapshot.CurrentSchema, "world", "character", Guid.NewGuid(),
            Guid.Empty, savedGeneration, 1, new[] { new SavedMedkit("kit", 777001, 100, 1) },
            Array.Empty<SavedMedkitOperation>());
        var treated = baseline with
        {
            CheckpointId = Guid.NewGuid(), ParentCheckpointId = baseline.CheckpointId, Revision = 2,
            Items = new[] { baseline.Items[0] with { Points = 41, Version = 2 } },
            Operations = new[] { new SavedMedkitOperation(request, receipt) }
        };
        var loaded = MedkitSaveSnapshot.Read(JsonSerializer.Serialize(treated), baseline.WorldId, baseline.CharacterId);
        Require(loaded.ParentCheckpointId == baseline.CheckpointId && loaded.Items[0].Version == 2 &&
            loaded.Operations[0].Receipt == receipt, "exact saved versions and receipts round trip");

        var restored = new MedkitWorldExecutor(Fork(loaded), queueCapacity: 2, operationCapacity: 4);
        Require(restored.GetReceipt(request.OperationId).Value == receipt &&
            Done(restored.ApplyAsync(request)).Value == receipt &&
            Done(restored.ApplyAsync(request with { ExpectedRevision = 2 })).Status == ApiStatus.OperationConflict,
            "replaying a saved operation cannot spend a second time");
        var remotePatient = new PatientId(Guid.NewGuid());
        var escrowRequest = request with { Intent = request.Intent with { Patient = remotePatient } };
        var escrowWorld = Fork(baseline);
        var escrow = new MedkitWorldExecutor(escrowWorld, 2, 4, (escrowRequest, new ItemCost(0, 59)));
        Require(Done(escrow.ApplyAsync(escrowRequest)).Value.Outcome == TreatmentOutcome.PendingReconciliation &&
            escrow.Confirm(escrowWorld.SessionId, receipt) &&
            Done(escrow.ApplyAsync(escrowRequest)).Value == receipt, "a recovered escrow accepts its original generation receipt");
        var denied = new MedkitWorldExecutor(escrowWorld, 2, 4, (escrowRequest, new ItemCost(0, 59)));
        var denial = MedkitWorldExecutor.NoEffect(escrowRequest) with { Rejection = ApiStatus.PatientNotFound };
        Require(denied.Confirm(escrowWorld.SessionId, denial) && Done(denied.ApplyAsync(escrowRequest)).Value == denial,
            "a rejected NPC reservation preserves the reason in its receipt");
        var earlier = Fork(baseline);
        var rolledBack = new MedkitWorldExecutor(earlier, queueCapacity: 2, operationCapacity: 4);
        var stale = request with
        {
            ExpectedRevision = earlier.Patient.Revision,
            Intent = request.Intent with { Item = earlier.ListAvailable(game.Patient, MedkitPublication.Procedure).Value[0].Reference }
        };
        Require(rolledBack.GetReceipt(request.OperationId).Status == ApiStatus.ReceiptNotFound &&
            Done(rolledBack.ApplyAsync(stale)).Status == ApiStatus.RevisionConflict &&
            rolledBack.GetReceipt(request.OperationId).Status == ApiStatus.ReceiptNotFound,
            "rollback rejects a stale generation even with the correct revision number and a fresh item");
        Reject(treated with { Schema = MedkitSaveSnapshot.CurrentSchema + 1 });
        var legacy = MedkitSaveSnapshot.Read(JsonSerializer.Serialize(treated with { Schema = 1 }),
            baseline.WorldId, baseline.CharacterId);
        Require(legacy.Operations[0].Receipt == receipt, "previous self-treatment checkpoints still recover");
        Reject(treated with { WorldId = "other-world" });
        Reject(treated with { CharacterId = "other-character" });
        Reject(treated with { Operations = new[] { treated.Operations[0], treated.Operations[0] } });
        Reject(treated with { Revision = 1 });

        MedkitPublication Fork(MedkitSaveSnapshot snapshot)
        {
            var generation = Guid.NewGuid();
            var item = snapshot.Items[0];
            var reference = new ItemRef(Guid.NewGuid(), item.Version) { SaveGeneration = generation };
            return new(Guid.NewGuid(), new HealthSnapshot(game.Patient, snapshot.Revision + 1, 0, 47, 5000,
                    Array.Empty<PartHealth>()), new(50, 5, 20, 0, true),
                new[] { new AvailableItem(reference, item.DefinitionId, new(1, item.Points)) }, generation, snapshot.Operations);
        }

        void Reject(MedkitSaveSnapshot snapshot)
        {
            try { MedkitSaveSnapshot.Read(JsonSerializer.Serialize(snapshot), baseline.WorldId, baseline.CharacterId); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Accepted an invalid or foreign checkpoint.");
        }
    }

    private sealed class TestWorld
    {
        internal Guid Session { get; } = Guid.NewGuid();
        internal PatientId Patient { get; } = new(Guid.NewGuid());
        internal AvailableItem Item { get; private set; } = new(new(Guid.NewGuid(), 1), 777001, new(1, 100));
        internal long Revision { get; set; } = 1;
        internal int Calls { get; private set; }

        private PartHealth _wound = new(BodyPart.RightArm, 1.75f, 10f, PartConditions.HeavyBleeding | PartConditions.Bleeding);
        private float _hp = 47;

        internal MedkitPublication Capture(bool canTreat = true) =>
            new(Session, new HealthSnapshot(Patient, Revision, 0, _hp, 5000, new[] { _wound }),
                new(50, 5, 20, 0, canTreat), new[] { Item });

        internal TreatmentRequest Request() => new(Guid.NewGuid(),
            new(Patient, Patient, MedkitPublication.Procedure, Item.Reference, new(_wound.Part)), Revision);

        internal TreatmentReceipt Settle(TreatmentRequest request, MedkitPublication.Plan plan)
        {
            Calls++;
            Item = Item with
            {
                Reference = Item.Reference with { Version = Item.Reference.Version + 1 },
                Available = new(1, plan.Step.PointsLeft),
            };
            _wound = _wound with { Hp = plan.Step.ResultHp, Conditions = PartConditions.None };
            _hp += plan.Quote.HpGainOnSuccess;
            return new(request.OperationId, TreatmentOutcome.Succeeded, ++Revision, plan.Quote.Cost, null);
        }
    }

    private static T Done<T>(ValueTask<T> result) => Done(result.AsTask());

    private static T Done<T>(Task<T> result) => result.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
