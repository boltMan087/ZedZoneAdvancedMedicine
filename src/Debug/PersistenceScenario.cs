using System;
using System.Linq;
using AdvancedMedicine.Core;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using ZedZone.Net;

namespace AdvancedMedicine.DebugTools;

internal static class PersistenceScenario
{
    internal static object Run()
    {
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("No persistence test player.");
        var data = player.characterData;
        var manager = CharacterDataManager.instance ?? throw new InvalidOperationException("No character save manager.");
        var state = TraumaState.For(player);
        string original = state.Serialize();
        string originalJournal = TraumaPersistence.Read(data, "zzCoopTreatment");
        var def = MedItems.Get(221);
        var item = ItemManager.instance.GetRandomDataByAttr(ItemManager.instance.GetItemAttrById(221), false);
        if (item == null) throw new InvalidOperationException("No persistence kit template.");
        MedItems.SetPoints(item, def, 37, data);
        if (!player.AddItemToCharacter(item)) throw new InvalidOperationException("No space for the persistence kit.");
        ItemData refund = null;
        try
        {
            item = MedLogic.FindAvailableItem(player, item, null) ?? throw new InvalidOperationException("The persistence kit was not carried.");
            string serial = MedItems.GetSerial(item);
            refund = item.CopyItemData();
            byte[] payload = NetSharedInventory.SerializeItem(refund);
            var journal = new CoopJournal();
            var pending = journal.Create(GameController.instance.gameData.id, "persistence-test-patient", 3, payload, 37);
            if (!MedLogic.ConsumeCarriedItem(player, item)) throw new InvalidOperationException("Could not escrow the test kit.");
            journal.Add(pending);
            state.SetFracture(TraumaState.RLeg, true, 123.5f);
            state.SetPainkiller(42.25f);
            if (!TraumaPersistence.Write(data, journal.Serialize(), "zzCoopTreatment"))
                throw new InvalidOperationException("Could not persist test escrow.");
            TraumaPersistence.FlushForSave(data);
            manager.SaveCharacterData(data);
            var loaded = manager.LoadCharacterData(data.characterId);
            if (loaded == null) throw new InvalidOperationException("Native character save did not load.");
            var restored = new CharacterTrauma();
            if (!restored.Deserialize(TraumaPersistence.Read(loaded)) ||
                Math.Abs(restored.Parts[TraumaState.RLeg].FractureHealLeft - 123.5f) > .01f ||
                Math.Abs(restored.PainkillerLeft - 42.25f) > .01f)
                throw new InvalidOperationException("Trauma timers did not survive native save/load.");
            var savedJournal = CoopJournal.Deserialize(TraumaPersistence.Read(loaded, "zzCoopTreatment"));
            var savedItem = NetSharedInventory.DeserializeItem(savedJournal.Find(pending.Operation).Item);
            MedItems.ClearPointCache();
            var carried = BasicCharacterController.GetAllCarriedItemListById(loaded, 221);
            if (savedItem == null || MedItems.GetSerial(savedItem) != serial || MedItems.GetPoints(savedItem, def) != 37 ||
                (carried != null && carried.ToArray().Any(candidate => MedItems.GetSerial(candidate) == serial)))
                throw new InvalidOperationException("Native save lost or duplicated the reserved medkit.");
            var result = new CoopJournal.TreatmentReceipt(pending.Operation, pending.Sequence, true, false, 17);
            if (!savedJournal.AcceptReceipt(pending.World, pending.Patient, pending.Operation, result))
                throw new InvalidOperationException("Saved escrow could not reconcile its result.");
            return new { passed = true, nativeSaveReload = true, reservedPoints = 37, acknowledgedPoints = 17,
                savedJournal.PendingOperations.Count, fractureTimer = 123.5f, painkillerTimer = 42.25f };
        }
        finally
        {
            state.Deserialize(original);
            TraumaPersistence.Write(data, originalJournal ?? "", "zzCoopTreatment");
            TraumaPersistence.FlushForSave(data);
            // Remove the fixture kit, including the original if escrow failed.
            var carried = MedLogic.FindAvailableItem(player, item, null);
            if (carried != null) MedLogic.ConsumeCarriedItem(player, carried);
            manager.SaveCharacterData(data);
        }
    }
}
