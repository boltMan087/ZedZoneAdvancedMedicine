using System;
using System.IO;
using System.Text;

namespace AdvancedMedicine.Api;

// Reads only the native protobuf fields that identify the staged record. Skipped fields are
// still checked for valid wire boundaries so a truncated slot cannot confirm a receipt.
internal static class MedkitSlotRecord
{
    internal static bool Matches(ReadOnlySpan<byte> slot, string worldId, string characterId, string key, string value,
        SavedNpcTreatment npc = null)
    {
        try
        {
            var world = new Fields(slot);
            if (!world.FindUniqueBytes(1, out var savedWorld) || !EqualsUtf8(savedWorld, worldId) ||
                !world.FindUniqueBytes(2, out var player)) return false;

            if (!MatchesCharacter(player, characterId, key, value)) return false;
            if (npc == null) return true;

            // GameData.npcList and GOAPNPCData's native identity and CharacterData fields.
            bool found = false;
            while (world.Next(out int field, out int wire, out var bytes))
            {
                if (field != 80) continue;
                if (wire != 2) return false;
                var record = new Fields(bytes);
                if (!record.FindUniqueBytes(250, out var id) || !EqualsUtf8(id, npc.NativeId)) continue;
                if (found || !record.FindUniqueBytes(280, out var data) ||
                    !MatchesCharacter(data, npc.CharacterId, SavedNpcTreatment.PropertyKey, npc.PropertyValue)) return false;
                found = true;
            }
            return found;
        }
        catch (InvalidDataException) { return false; }
    }

    private static bool MatchesCharacter(ReadOnlySpan<byte> data, string characterId, string key, string value)
    {
        var character = new Fields(data);
        if (!character.FindUniqueBytes(34, out var savedCharacter) || !EqualsUtf8(savedCharacter, characterId))
            return false;
        bool found = false;
        while (character.Next(out int field, out int wire, out var bytes))
        {
            if (field != 71) continue;
            if (wire != 2) return false;
            var property = new Fields(bytes);
            if (!property.FindUniqueBytes(1, out var name) || !EqualsUtf8(name, key)) continue;
            if (found || !property.FindUniqueBytes(2, out var savedValue) || !EqualsUtf8(savedValue, value))
                return false;
            found = true;
        }
        return found;
    }

    private static bool EqualsUtf8(ReadOnlySpan<byte> bytes, string expected) => bytes.SequenceEqual(Encoding.UTF8.GetBytes(expected));

    private ref struct Fields
    {
        private ReadOnlySpan<byte> _data;

        internal Fields(ReadOnlySpan<byte> data) => _data = data;

        internal bool FindUniqueBytes(int number, out ReadOnlySpan<byte> result)
        {
            var scan = this;
            bool found = false;
            result = default;
            while (scan.Next(out int field, out int wire, out var bytes))
            {
                if (field != number) continue;
                if (found || wire != 2) throw new InvalidDataException();
                result = bytes;
                found = true;
            }
            return found;
        }

        internal bool Next(out int field, out int wire, out ReadOnlySpan<byte> bytes)
        {
            field = wire = 0;
            bytes = default;
            if (_data.IsEmpty) return false;
            ulong tag = Varint();
            if (tag < 8 || tag > uint.MaxValue) throw new InvalidDataException();
            field = (int)(tag >> 3);
            wire = (int)(tag & 7);
            switch (wire)
            {
                case 0: Varint(); break;
                case 1: Take(8); break;
                case 2: bytes = Take(Varint()); break;
                case 5: Take(4); break;
                default: throw new InvalidDataException();
            }
            return true;
        }

        private ReadOnlySpan<byte> Take(ulong length)
        {
            if (length > (ulong)_data.Length) throw new InvalidDataException();
            var bytes = _data[..(int)length];
            _data = _data[(int)length..];
            return bytes;
        }

        private ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift <= 63 && !_data.IsEmpty; shift += 7)
            {
                byte next = _data[0];
                _data = _data[1..];
                if (shift == 63 && next > 1) break;
                value |= (ulong)(next & 0x7f) << shift;
                if (next < 0x80) return value;
            }
            throw new InvalidDataException();
        }
    }
}
