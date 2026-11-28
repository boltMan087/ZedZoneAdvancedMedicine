using System;
using System.Collections.Generic;
using System.Linq;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Items;

namespace AdvancedMedicine.Api;

internal sealed class GameMedkitInventory(Guid generation, SavedMedkit[] savedItems = null)
{
    private readonly Dictionary<string, SavedMedkit> _savedItems =
        (savedItems ?? Array.Empty<SavedMedkit>()).ToDictionary(item => item.Serial, StringComparer.Ordinal);
    private Dictionary<string, (IntPtr Pointer, AvailableItem Item)> _previous = new(StringComparer.Ordinal);

    internal SavedMedkit[] SaveItems() => _previous.Select(entry => new SavedMedkit(entry.Key,
        entry.Value.Item.ItemDefinitionId, entry.Value.Item.Available.MedkitPoints, entry.Value.Item.Reference.Version)).ToArray();

    internal bool Matches(ItemData item, ItemRef reference)
    {
        string serial = MedItems.GetSerial(item);
        return serial != null && _previous.TryGetValue(serial, out var entry) &&
            entry.Pointer == item.Pointer && entry.Item.Reference == reference;
    }

    internal List<AvailableItem> Capture(HumanCharacterController player)
    {
        var current = new Dictionary<string, (IntPtr Pointer, AvailableItem Item)>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in CompanionTreatment.CarriedTreatmentItems(player))
        {
            var def = MedItems.Get(item.itemId);
            if (def?.Kind != MedItems.Kind.Medkit || item.itemNumberFloat != 1f) continue;
            string serial = MedItems.GetSerial(item);
            if (string.IsNullOrEmpty(serial) || duplicates.Contains(serial)) continue;
            if (current.ContainsKey(serial))
            {
                current.Remove(serial);
                duplicates.Add(serial);
                continue;
            }
            var available = new ItemCost(1, MedItems.GetPoints(item, def));
            ItemRef reference;
            if (_previous.TryGetValue(serial, out var old) && old.Pointer == item.Pointer &&
                old.Item.ItemDefinitionId == def.Id)
                reference = old.Item.Available == available ? old.Item.Reference :
                    old.Item.Reference with { Version = checked(old.Item.Reference.Version + 1) };
            else
            {
                long version = 1;
                if (!_previous.ContainsKey(serial) && _savedItems.TryGetValue(serial, out var saved) && saved.DefinitionId == def.Id)
                    version = saved.Points == available.MedkitPoints ? saved.Version : checked(saved.Version + 1);
                reference = new(Guid.NewGuid(), version) { SaveGeneration = generation };
            }
            current.Add(serial, (item.Pointer, new(reference, def.Id, available)));
        }

        var charged = new List<AvailableItem>(current.Count);
        foreach (var entry in current.Values)
            if (entry.Item.Available.MedkitPoints > 0) charged.Add(entry.Item);
        _previous = current;
        // A serialized baseline can seed a version once. Reacquiring a removed kit always gets a new key.
        _savedItems.Clear();
        return charged;
    }
}
