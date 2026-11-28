using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AdvancedMedicine.Api;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using HarmonyLib;
using Il2CppInterop.Runtime;

namespace AdvancedMedicine.DebugTools;

internal static class ApiMedkitCheckpointScenario
{
    private const string FixtureFile = "api-medkit-checkpoint.json";
    internal const string RollbackSaveName = "api-medkit-rollback.game";
    private const int KitId = 221;
    private const int InitialPoints = 31;

    private sealed record Prepared(MedicalWorld World, GameMedkitCapture Capture, string WorldId,
        string CharacterId, string Serial, float ArmHp, ItemRef Item, Guid BaselineCheckpoint, int BaselineOperations);
    private static Prepared _prepared;
    private static bool _failAutosave;
    private static int _failedAttempts;
    internal static int FailedAttempts => _failedAttempts;

    public sealed record Checkpoint(string WorldId, string CharacterId, Guid SessionId, string Serial,
        float ArmHpBefore, float ArmHp, int Points, Guid BaselineCheckpoint, Guid TreatedCheckpoint,
        TreatmentRequest Request, ItemRef TreatedItem, TreatmentReceipt Receipt);
    internal sealed record ReloadClient(MedicalWorld World, ItemRef Item);
    private sealed record PublicResult(Guid SessionId, TreatmentRequest Request, TreatmentReceipt Receipt);

    internal static void Prepare(Action<object> complete)
    {
        _prepared = null;
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("No checkpoint player.");
        var data = player.characterData;
        GameHealthPublisher.Update(player);
        var world = MedicineApi.Connect().OpenCurrentWorld().Value;
        var capture = new GameMedkitCapture(world);
        var procedure = MedkitPublication.Procedure;
        var previous = capture.Capture().ListAvailable(world.LocalPatient, procedure).Value;
        var itemManager = ItemManager.instance;
        var kit = itemManager.GetRandomDataByAttr(itemManager.GetItemAttrById(KitId), false);
        if (kit == null) throw new InvalidOperationException("Could not create the checkpoint kit.");
        MedItems.SetPoints(kit, MedItems.Get(KitId), InitialPoints, data);
        string serial = MedItems.GetSerial(kit);
        if (!player.AddItemToCharacter(kit)) throw new InvalidOperationException("Could not carry the checkpoint kit.");

        var arm = data.bodypartsData.GetBodyPartDataByID(TraumaState.RArm);
        arm.hp = arm.maxHP - 5f;
        arm.bleedingStopTime = 0f;
        TraumaState.For(player).SetHeavyBleed(TraumaState.RArm, false);
        var initial = capture.Capture();
        var available = initial.ListAvailable(world.LocalPatient, procedure).Value.Single(candidate =>
            candidate.ItemDefinitionId == KitId && candidate.Available.MedkitPoints == InitialPoints &&
            previous.All(before => before.Reference.Key != candidate.Reference.Key));
        var checkpoint = capture.StageCheckpoint();
        var prepared = new Prepared(world, capture, GameController.instance.gameData.id, data.characterId,
            serial, arm.hp, available.Reference, checkpoint.CheckpointId, checkpoint.Operations.Length);
        var live = FindKits(data, serial).Single();
        bool shared = IsRoot(data, live.Inventory) && IsBackpack(data, live.Inventory);
        SaveWorld(prepared.WorldId, complete, save =>
        {
            var saved = save.playerData;
            var kits = FindKits(saved, serial);
            if (saved.characterId != prepared.CharacterId || RightArmHp(saved) != prepared.ArmHp)
                throw new InvalidOperationException("The baseline did not preserve the untreated state.");
            ValidateKits(saved, kits, InitialPoints, shared, live.Item.inventoryCoordinate);
            if (!capture.VerifyCheckpointAsync(checkpoint).GetAwaiter().GetResult() || !capture.ConfirmCheckpoint(checkpoint))
                throw new InvalidOperationException("The pre-treatment checkpoint was not committed.");
            _prepared = prepared;
            return new { passed = true, prepared.Serial, armHp = prepared.ArmHp, points = InitialPoints,
                checkpoint = checkpoint.CheckpointId, revision = checkpoint.Revision };
        });
    }

    internal static void Save(string directory, Action<object> complete)
    {
        var prepared = _prepared ?? throw new InvalidOperationException("Save the pre-treatment checkpoint first.");
        _prepared = null;
        var data = LocalPlayer.Alive()?.characterData ?? throw new InvalidOperationException("No checkpoint player.");
        if (data.characterId != prepared.CharacterId || GameController.instance.gameData.id != prepared.WorldId)
            throw new InvalidOperationException("The prepared checkpoint belongs to a different world or character.");

        var world = prepared.World;
        var capture = prepared.Capture;
        var initial = capture.Capture() ?? throw new InvalidOperationException("The prepared API session has closed.");
        var request = new TreatmentRequest(Guid.NewGuid(),
            new(world.LocalPatient, world.LocalPatient, MedkitPublication.Procedure, prepared.Item, new(BodyPart.RightArm)),
            initial.Patient.Revision) { SaveGeneration = initial.SaveGeneration };
        var executor = new MedkitWorldExecutor(initial, 2, 4);
        var wait = executor.ApplyAsync(request);
        TreatmentReceipt receipt = null;
        executor.Advance(initial, (command, plan) =>
        {
            receipt = capture.SettleInMemory(command, plan, out _, out _);
            return null;
        });
        if (wait.Result.Value?.Outcome != TreatmentOutcome.PendingReconciliation ||
            receipt?.Outcome != TreatmentOutcome.Succeeded || receipt.ConfirmedConsumption != new ItemCost(0, 5))
            throw new InvalidOperationException("The test treatment did not apply once and wait for confirmation.");

        var after = capture.Capture();
        var treatedItem = after.ListAvailable(world.LocalPatient, MedkitPublication.Procedure).Value
            .Single(candidate => candidate.Reference.Key == prepared.Item.Key);
        if (treatedItem.Reference.Version <= prepared.Item.Version || treatedItem.Available.MedkitPoints != InitialPoints - 5)
            throw new InvalidOperationException("The treatment did not publish the charged item's new version.");
        var staged = capture.StageCheckpoint(new(request, receipt));
        var checkpoint = new Checkpoint(prepared.WorldId, data.characterId, world.SessionId,
            prepared.Serial, prepared.ArmHp, RightArmHp(data), InitialPoints - 5, prepared.BaselineCheckpoint,
            staged.CheckpointId, request, treatedItem.Reference, receipt);
        string json = JsonSerializer.Serialize(checkpoint);
        var liveKits = FindKits(data, checkpoint.Serial);
        Validate(data, checkpoint, liveKits, allowBackpackCopy: false);
        var originalKit = liveKits.Single();
        var originalCell = originalKit.Item.inventoryCoordinate;
        bool sharedContainer = IsRoot(data, originalKit.Inventory) && IsBackpack(data, originalKit.Inventory);

        var profile = CharacterDataManager.instance;
        profile.SaveCharacterData(data);
        var detached = profile.LoadCharacterData(data.characterId);
        var profileKits = FindKits(detached, checkpoint.Serial);
        Validate(detached, checkpoint, profileKits, sharedContainer, originalCell);
        Plugin.Logger.LogInfo($"[API checkpoint] Live root/backpack shared={sharedContainer}; " +
            $"detached profile has {profileKits.Length} matching objects " +
            $"(root={profileKits.Count(entry => IsRoot(detached, entry.Inventory))}, " +
            $"backpack={profileKits.Count(entry => IsBackpack(detached, entry.Inventory))}).");

        SaveWorld(checkpoint.WorldId, complete, save =>
        {
            var saved = save.playerData;
            var savedKits = FindKits(saved, checkpoint.Serial);
            var savedReceipt = Validate(saved, checkpoint, savedKits, sharedContainer, originalCell);
            if (executor.GetReceipt(request.OperationId).Value?.Outcome != TreatmentOutcome.PendingReconciliation ||
                !capture.VerifyCheckpointAsync(staged).GetAwaiter().GetResult() || !capture.ConfirmCheckpoint(staged) ||
                !executor.Confirm(world.SessionId, savedReceipt) || executor.GetReceipt(request.OperationId).Value != savedReceipt ||
                executor.ApplyAsync(request).Result.Value != savedReceipt)
                throw new InvalidOperationException("The saved receipt did not reconcile the pending operation.");

            File.WriteAllText(Path.Combine(directory, FixtureFile), json);
            File.WriteAllText(Path.Combine(directory, "restart-character.txt"), checkpoint.WorldId);
            return new { passed = true, checkpoint.Serial, sharedContainer, profileObjects = profileKits.Length,
                worldSnapshotObjects = savedKits.Length, armHp = checkpoint.ArmHp, checkpoint.Points, receipt = savedReceipt,
                checkpoint = staged.CheckpointId, parent = staged.ParentCheckpointId, revision = staged.Revision,
                generation = staged.SaveGeneration };
        });
    }

    internal static object VerifyPublic(string directory)
    {
        var prepared = _prepared ?? throw new InvalidOperationException("The public treatment fixture was not saved.");
        _prepared = null;
        var result = JsonSerializer.Deserialize<PublicResult>(File.ReadAllText(
            Path.Combine(directory, "am-api-sample.optional.applied.json")));
        var game = GameDataManager.instance.LoadGameData(prepared.WorldId, GameDataManager.autoSaveSlotIndex);
        var saved = game?.playerData ?? throw new InvalidOperationException("The public treatment has no native save.");
        var snapshot = GameMedkitSave.Read(saved, prepared.WorldId);
        var operation = snapshot?.Operations.SingleOrDefault(entry => entry.Request.OperationId == result.Request.OperationId);
        if (game.id != prepared.WorldId || snapshot?.ParentCheckpointId != prepared.BaselineCheckpoint ||
            snapshot.Operations.Length != prepared.BaselineOperations + 1 ||
            operation?.Request != result.Request || operation.Receipt != result.Receipt)
            throw new InvalidOperationException("The public treatment receipt was not stored in the expected native checkpoint.");
        var item = snapshot.Items.Single(entry => entry.Serial == prepared.Serial);
        var treatedItem = result.Request.Intent.Item with { Version = item.Version };
        var fixture = new Checkpoint(prepared.WorldId, prepared.CharacterId, result.SessionId, prepared.Serial,
            prepared.ArmHp, RightArmHp(saved), item.Points, prepared.BaselineCheckpoint,
            snapshot.CheckpointId, result.Request, treatedItem, result.Receipt);
        var player = LocalPlayer.Alive()?.characterData ?? throw new InvalidOperationException("No live public treatment patient.");
        var live = FindKits(player, prepared.Serial).Single();
        Validate(player, fixture, new[] { live }, allowBackpackCopy: false);
        var savedKits = FindKits(saved, prepared.Serial);
        Validate(saved, fixture, savedKits, IsRoot(player, live.Inventory) && IsBackpack(player, live.Inventory),
            live.Item.inventoryCoordinate);
        File.WriteAllText(Path.Combine(directory, FixtureFile), JsonSerializer.Serialize(fixture));
        File.WriteAllText(Path.Combine(directory, "restart-character.txt"), fixture.WorldId);
        return new { passed = true, fixture.Serial, armHp = fixture.ArmHp, fixture.Points, receipt = fixture.Receipt,
            checkpoint = snapshot.CheckpointId, parent = snapshot.ParentCheckpointId, revision = snapshot.Revision,
            generation = snapshot.SaveGeneration };
    }

    internal static object ResetPerformanceFixture()
    {
        var prepared = _prepared ?? throw new InvalidOperationException("No isolated treatment fixture.");
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("No living performance-test player.");
        var data = player.characterData;
        var kit = FindKits(data, prepared.Serial).Single().Item;
        var arm = data.bodypartsData.GetBodyPartDataByID(TraumaState.RArm);
        arm.hp = prepared.ArmHp;
        arm.bleedingStopTime = 0f;
        TraumaState.For(player).SetHeavyBleed(TraumaState.RArm, false);
        MedItems.SetPoints(kit, MedItems.Get(KitId), InitialPoints, data);
        return new { passed = true };
    }

    internal static object CheckPerformanceSave()
    {
        var prepared = _prepared ?? throw new InvalidOperationException("No isolated treatment fixture.");
        var save = GameDataManager.instance.LoadGameData(prepared.WorldId, GameDataManager.autoSaveSlotIndex);
        var data = save?.playerData ?? throw new InvalidOperationException("No saved treatment fixture.");
        var snapshot = GameMedkitSave.Read(data, prepared.WorldId);
        var live = LocalPlayer.Alive()?.characterData ?? throw new InvalidOperationException("No test patient.");
        var kit = FindKits(live, prepared.Serial).Single();
        ValidateKits(data, FindKits(data, prepared.Serial), InitialPoints - 5,
            IsRoot(live, kit.Inventory) && IsBackpack(live, kit.Inventory), kit.Item.inventoryCoordinate);
        return new { passed = save.id == prepared.WorldId && RightArmHp(data) == prepared.ArmHp + 5,
            save.saveGeneration,
            operations = snapshot.Operations.Skip(prepared.BaselineOperations).Select(entry => entry.Request.OperationId).ToArray() };
    }

    internal static object ArmSaveFailure()
    {
        if (!GameTestBridge.Enabled || _prepared == null || _failAutosave || _failedAttempts != 0)
            throw new InvalidOperationException("Save failure injection requires a prepared isolated checkpoint.");
        var method = AccessTools.Method(typeof(InGameController), nameof(InGameController.SaveCurrentGameData),
            new[] { typeof(int), typeof(bool), typeof(Il2CppSystem.Action<bool>) });
        if (method == null) throw new MissingMethodException(nameof(InGameController.SaveCurrentGameData));
        new Harmony(Plugin.Guid + ".api-save-fault-test").Patch(method,
            prefix: new HarmonyMethod(typeof(ApiMedkitCheckpointScenario), nameof(FailAutosave)));
        _failAutosave = true;
        return new { passed = true };
    }

    private static bool FailAutosave(int __0, Il2CppSystem.Action<bool> __2)
    {
        if (!_failAutosave || !GameTestBridge.Enabled || __0 != GameDataManager.autoSaveSlotIndex) return true;
        if (__2 != null)
        {
            _failedAttempts++;
            __2.Invoke(false);
        }
        return false;
    }

    internal static object ProbeSaveFailure(bool release)
    {
        var prepared = _prepared ?? throw new InvalidOperationException("No isolated checkpoint for the save failure test.");
        if (!_failAutosave) throw new InvalidOperationException("The isolated save failure is not armed.");
        var saved = GameDataManager.instance.LoadGameData(prepared.WorldId, GameDataManager.autoSaveSlotIndex)?.playerData;
        var player = LocalPlayer.Alive()?.characterData ?? throw new InvalidOperationException("No test patient.");
        var liveKit = FindKits(player, prepared.Serial).Single();
        var disk = saved == null ? null : GameMedkitSave.Read(saved, prepared.WorldId);
        var memory = GameMedkitSave.Read(player, prepared.WorldId);
        if (disk?.CheckpointId != prepared.BaselineCheckpoint || RightArmHp(saved) != prepared.ArmHp ||
            disk.Operations.Length != prepared.BaselineOperations || memory?.ParentCheckpointId != prepared.BaselineCheckpoint ||
            memory.Operations.Length != prepared.BaselineOperations + 1 || RightArmHp(player) != prepared.ArmHp + 5)
            throw new InvalidOperationException("The failed save did not leave the baseline on disk and one settlement in memory.");
        var diskKits = FindKits(saved, prepared.Serial);
        ValidateKits(saved, diskKits, InitialPoints, IsRoot(player, liveKit.Inventory) && IsBackpack(player, liveKit.Inventory),
            liveKit.Item.inventoryCoordinate);
        ValidateKits(player, new[] { liveKit }, InitialPoints - 5, allowBackpackCopy: false);
        if (release)
        {
            ReleaseSaveFailure();
        }
        return new { passed = true, failedAttempts = _failedAttempts, released = release,
            operationId = memory.Operations[^1].Request.OperationId, livePoints = InitialPoints - 5, savedPoints = InitialPoints,
            liveHp = RightArmHp(player), savedHp = RightArmHp(saved) };
    }

    internal static object ReleaseSaveFailure()
    {
        if (!_failAutosave || _failedAttempts < 2)
            throw new InvalidOperationException("The driver did not retry a failed save.");
        _failAutosave = false;
        return new { passed = true, failedAttempts = _failedAttempts };
    }

    private static void SaveWorld(string worldId, Action<object> complete, Func<GameData, object> verify)
    {
        var controller = InGameController.instance;
        if (!GameTestBridge.Enabled || controller == null || controller.isSaveInProgress)
            throw new InvalidOperationException("The isolated world cannot save a test checkpoint.");
        controller.SaveCurrentGameData(GameDataManager.autoSaveSlotIndex, true,
            DelegateSupport.ConvertDelegate<Il2CppSystem.Action<bool>>(new Action<bool>(success =>
            {
                try
                {
                    if (!success) throw new InvalidOperationException("Native world save failed.");
                    var saved = GameDataManager.instance.LoadGameData(worldId, GameDataManager.autoSaveSlotIndex);
                    if (saved?.id != worldId || saved.playerData == null)
                        throw new InvalidOperationException("Could not reread the saved world.");
                    complete(verify(saved));
                }
                catch (Exception e)
                {
                    Plugin.Logger.LogError($"[GameTest] {e}");
                    complete(new { passed = false, error = e.Message });
                }
            })));
    }

    internal static ReloadClient HoldForReload(string directory)
    {
        var expected = ReadFixture(directory);
        var data = LocalPlayer.Alive()?.characterData;
        if (data == null || GameController.instance.gameData.id != expected.WorldId)
            throw new InvalidOperationException("The treated character must be active in the checkpoint world before reload.");
        Validate(data, expected, FindKits(data, expected.Serial), allowBackpackCopy: false);
        var world = MedicineApi.Connect().OpenCurrentWorld().Value ??
            throw new InvalidOperationException("The treated API world must be published before reload.");
        var current = world.OpenTreatments();
        var items = current.IsSuccess
            ? current.Value.ListAvailable(world.LocalPatient, MedkitPublication.Procedure)
            : new GameMedkitCapture(world).Capture().ListAvailable(world.LocalPatient, MedkitPublication.Procedure);
        var item = items.Value.Single(candidate =>
            candidate.ItemDefinitionId == KitId && candidate.Available.MedkitPoints == expected.Points);
        return new(world, item.Reference);
    }

    internal static object Recover(string directory, ReloadClient client = null)
    {
        var expected = ReadFixture(directory);
        var data = LocalPlayer.Alive()?.characterData ?? throw new InvalidOperationException("No checkpoint character.");
        string worldId = GameController.instance.gameData.id;
        if (client != null)
        {
            var previousWorld = client.World;
            if (previousWorld.Get(previousWorld.LocalPatient).Status != ApiStatus.WorldUnavailable ||
                previousWorld.GetMany(new[] { previousWorld.LocalPatient }).Status != ApiStatus.WorldUnavailable ||
                previousWorld.OpenTreatments().Status != ApiStatus.WorldUnavailable)
                throw new InvalidOperationException("The original API world is still available after reload.");
            if (worldId != expected.WorldId || data.characterId != expected.CharacterId)
                throw new InvalidOperationException("Reload did not enter the pre-treatment branch of the same world.");
        }
        if (worldId != expected.WorldId || data.characterId != expected.CharacterId)
            return new { passed = true, worldId, status = "DifferentWorldOrCharacter" };
        var kits = FindKits(data, expected.Serial);
        var world = MedicineApi.Connect().OpenCurrentWorld().Value;
        if (world == null || world.SessionId == expected.SessionId || world.SessionId == client?.World.SessionId)
            throw new InvalidOperationException("Recovery must use a new API session.");
        if (client != null && (world.LocalPatient == client.World.LocalPatient ||
            world.Get(client.World.LocalPatient).Status != ApiStatus.PatientNotFound))
            throw new InvalidOperationException("The new session accepted the previous session's patient key.");
        var capture = new GameMedkitCapture(world);
        var initial = capture.Capture();
        var executor = new MedkitWorldExecutor(initial, 2, MedkitSaveSnapshot.OperationLimit);
        var recovered = executor.GetReceipt(expected.Receipt.OperationId);
        if (recovered.Status == ApiStatus.ReceiptNotFound)
            return VerifyRollback(world, data, expected, kits, client, capture, initial, executor);
        if (client != null)
            throw new InvalidOperationException("Reload did not enter the pre-treatment branch of the same world.");
        var receipt = Validate(data, expected, kits, allowBackpackCopy: false);
        if (recovered.Value != receipt || executor.ApplyAsync(expected.Request).Result.Value != receipt ||
            executor.ApplyAsync(expected.Request with { ExpectedRevision = expected.Request.ExpectedRevision + 1 }).Result.Status != ApiStatus.OperationConflict ||
            initial.Patient.Revision <= receipt.ResultRevision ||
            initial.SaveGeneration == receipt.SaveGeneration)
            throw new InvalidOperationException("The loaded checkpoint did not restore a replay-safe receipt and revision.");
        var current = executor.ListAvailable(world.LocalPatient, MedkitPublication.Procedure).Value.Single(item =>
            item.ItemDefinitionId == KitId && item.Available.MedkitPoints == expected.Points);
        if (current.Reference.Version != expected.TreatedItem.Version || current.Reference.Key == expected.TreatedItem.Key ||
            current.Reference.SaveGeneration != initial.SaveGeneration)
            throw new InvalidOperationException("The loaded checkpoint did not restore the medkit version in a fresh generation.");
        return new { passed = true, worldId, status = "Recovered", carriedObjects = kits.Length,
            sharedContainer = IsRoot(data, kits[0].Inventory) && IsBackpack(data, kits[0].Inventory),
            expected.Serial, armHp = RightArmHp(data), expected.Points, receipt, checkpoint = capture.Checkpoint.CheckpointId,
            revision = initial.Patient.Revision, itemVersion = current.Reference.Version, generation = initial.SaveGeneration };
    }

    private static Checkpoint ReadFixture(string directory) =>
        JsonSerializer.Deserialize<Checkpoint>(File.ReadAllText(Path.Combine(directory, FixtureFile)));

    internal static object SeedLegacyTrauma()
    {
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("No test player.");
        TraumaPersistence.EnsureBound(player.characterData);
        TraumaState.For(player).SetFracture(TraumaState.RLeg, true);
        return new { passed = TraumaPersistence.FlushForSave(player.characterData) };
    }

    internal static object InspectLegacySave(string directory, bool treated)
    {
        if (InGameController.instance?.isSaveInProgress != false) return new { passed = false, busy = true };
        var expected = treated ? ReadFixture(directory) : null;
        string worldId = expected?.WorldId ?? _prepared?.WorldId ??
            throw new InvalidOperationException("The isolated legacy fixture was not prepared.");
        string serial = expected?.Serial ?? _prepared.Serial;
        int slotIndex = GameDataManager.autoSaveSlotIndex;
        var save = GameDataManager.instance.LoadGameData(worldId, slotIndex);
        var data = save?.playerData ?? throw new InvalidOperationException("No native legacy fixture.");
        string trauma = TraumaPersistence.Read(data);
        var state = new CharacterTrauma();
        var kit = FindKits(data, serial).First().Item;
        var snapshot = GameMedkitSave.Read(data, worldId);
        var receipt = expected == null ? null : snapshot?.Operations
            .Single(operation => operation.Request.OperationId == expected.Request.OperationId).Receipt;
        string charge = kit.GetProperty("zzMedPts");
        return new
        {
            passed = save.id == worldId && state.Deserialize(trauma) && state.Parts[TraumaState.RLeg].Fracture &&
                int.TryParse(charge, out int points) && points == (expected?.Points ?? InitialPoints) &&
                snapshot != null && receipt == expected?.Receipt,
            worldId,
            mapId = save.mapConfigData.mapId,
            data.characterId,
            slotIndex,
            save.saveGeneration,
            legacyKeys = new { zzTrauma = trauma, zzMedId = serial, zzMedPts = charge },
            rightLegFracture = state.Parts[TraumaState.RLeg].Fracture,
            armHp = RightArmHp(data),
            checkpointId = snapshot?.CheckpointId,
            receipt,
        };
    }

    internal static object InspectLiveLegacyTrauma()
    {
        var player = LocalPlayer.Alive();
        var state = new CharacterTrauma();
        return new
        {
            passed = player != null && state.Deserialize(TraumaPersistence.Read(player.characterData)) &&
                state.Parts[TraumaState.RLeg].Fracture,
        };
    }

    private static object VerifyRollback(MedicalWorld world, CharacterData data, Checkpoint expected,
        (InventoryData Inventory, ItemData Item)[] kits, ReloadClient client, GameMedkitCapture capture,
        MedkitPublication initial, MedkitWorldExecutor executor)
    {
        ValidateRollbackState();
        var loaded = capture.Checkpoint;
        if (loaded?.CheckpointId != expected.BaselineCheckpoint || initial.Patient.Revision <= loaded.Revision ||
            initial.SaveGeneration == expected.Receipt.SaveGeneration)
            throw new InvalidOperationException("Rollback did not load the expected branch and start a fresh generation.");

        var procedure = MedkitPublication.Procedure;
        var current = executor.ListAvailable(world.LocalPatient, procedure).Value.Single(item =>
            item.ItemDefinitionId == KitId && item.Available.MedkitPoints == InitialPoints);
        var intent = new TreatmentQuoteRequest(world.LocalPatient, world.LocalPatient, procedure, current.Reference,
            new(BodyPart.RightArm));
        var quote = executor.Quote(intent);
        var staleItem = client?.Item ?? expected.TreatedItem;
        var savedVersion = loaded.Items.Single(item => item.Serial == expected.Serial).Version;
        if (current.Reference.Key == staleItem.Key || current.Reference.Version != savedVersion ||
            !quote.IsSuccess || quote.Value.Cost != new ItemCost(0, 5) || quote.Value.SaveGeneration != initial.SaveGeneration)
            throw new InvalidOperationException("The rolled-back kit did not receive a usable new reference.");

        var staleRevision = new TreatmentRequest(expected.Request.OperationId, intent, initial.Patient.Revision)
            { SaveGeneration = expected.Request.SaveGeneration };
        if (executor.ApplyAsync(staleRevision).Result.Status != ApiStatus.RevisionConflict ||
            executor.GetReceipt(staleRevision.OperationId).Status != ApiStatus.ReceiptNotFound)
            throw new InvalidOperationException("A revision from the discarded generation was accepted.");

        // Use the current patient, doctor and revision so only the stale item can cause rejection.
        var request = new TreatmentRequest(Guid.NewGuid(), intent with { Item = staleItem }, initial.Patient.Revision)
            { SaveGeneration = initial.SaveGeneration };
        var wait = executor.ApplyAsync(request);
        if (!executor.Advance(initial, (_, _) => throw new InvalidOperationException("The stale item reached settlement.")) ||
            wait.Result.Status != ApiStatus.NotAuthorized ||
            executor.GetReceipt(request.OperationId).Value?.Outcome != TreatmentOutcome.NoEffect)
            throw new InvalidOperationException("The obsolete item reference was not rejected.");
        ValidateRollbackState();
        return new { passed = true, worldId = expected.WorldId, status = ApiStatus.ReceiptNotFound.ToString(), expected.Serial,
            carriedObjects = kits.Length, armHp = RightArmHp(data), points = InitialPoints,
            staleItem = wait.Result.Status.ToString(), staleVersion = staleItem.Version,
            freshVersion = current.Reference.Version, previousWorldClosed = client != null,
            staleRevision = ApiStatus.RevisionConflict.ToString(), revision = initial.Patient.Revision,
            checkpoint = loaded.CheckpointId, generation = initial.SaveGeneration };

        void ValidateRollbackState()
        {
            ValidateKits(data, kits, InitialPoints, allowBackpackCopy: false);
            if (RightArmHp(data) != expected.ArmHpBefore)
                throw new InvalidOperationException("The rollback did not preserve the untreated HP.");
        }
    }

    private static TreatmentReceipt Validate(CharacterData data, Checkpoint expected,
        (InventoryData Inventory, ItemData Item)[] kits, bool allowBackpackCopy, UnityEngine.Vector2Int originalCell = default)
    {
        var saved = GameMedkitSave.Read(data, expected.WorldId);
        var operation = saved?.Operations.SingleOrDefault(entry => entry.Request.OperationId == expected.Request.OperationId);
        if (data.characterId != expected.CharacterId || saved?.CheckpointId != expected.TreatedCheckpoint ||
            saved.ParentCheckpointId != expected.BaselineCheckpoint || operation?.Request != expected.Request ||
            operation.Receipt != expected.Receipt ||
            RightArmHp(data) != expected.ArmHp)
            throw new InvalidOperationException("The snapshot did not preserve the receipt and treated HP together.");
        ValidateKits(data, kits, expected.Points, allowBackpackCopy, originalCell);
        return operation.Receipt;
    }

    private static void ValidateKits(CharacterData data, (InventoryData Inventory, ItemData Item)[] kits,
        int expectedPoints, bool allowBackpackCopy, UnityEngine.Vector2Int originalCell = default)
    {
        // A detached snapshot can deserialize the same live container twice. Require evidence of the
        // pre-save alias and both exact saved positions before accepting this fixture shape.
        bool splitBackpack = allowBackpackCopy && kits.Length == 2 &&
            kits.Count(entry => IsRoot(data, entry.Inventory)) == 1 &&
            kits.Count(entry => IsBackpack(data, entry.Inventory)) == 1 &&
            kits.All(entry => entry.Item.inventoryCoordinate == originalCell);
        if ((kits.Length != 1 && !splitBackpack) || kits.Any(entry => entry.Item.itemNumberFloat != 1f ||
            !int.TryParse(entry.Item.GetProperty("zzMedPts"), out int points) || points != expectedPoints))
            throw new InvalidOperationException($"The snapshot has {kits.Length} matching objects with an unexpected placement or charge.");
    }

    private static float RightArmHp(CharacterData data) => data.bodypartsData.GetBodyPartDataByID(TraumaState.RArm).hp;

    private static bool IsRoot(CharacterData data, InventoryData inventory) => data.inventoryData?.Pointer == inventory.Pointer;

    private static bool IsBackpack(CharacterData data, InventoryData inventory) =>
        data.characterEquipmentData?.backpackItemData?.inventoryData?.Pointer == inventory.Pointer;

    private static (InventoryData Inventory, ItemData Item)[] FindKits(CharacterData data, string serial)
    {
        if (data == null) throw new InvalidOperationException("Native save did not load a character.");
        var matches = new List<(InventoryData, ItemData)>();
        var seen = new HashSet<IntPtr>();
        foreach (var inventory in data.GetCarriedInventoryList())
            foreach (var item in inventory.itemList)
                if (item?.itemId == KitId && MedItems.GetSerial(item) == serial && seen.Add(item.Pointer))
                    matches.Add((inventory, item));
        return matches.ToArray();
    }
}
