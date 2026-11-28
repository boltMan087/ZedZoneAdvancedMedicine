using System;
using System.Collections.Generic;
using System.Text;
using AdvancedMedicine.Api;

internal static class ApiMedkitSlotRecordChecks
{
    internal static void Verify()
    {
        const string key = "zzApiMedkitV1";
        const string record = "{\"checkpoint\":\"новый\"}";
        byte[] world = Bytes(1, "world"u8);
        byte[] character = Bytes(34, "patient"u8);
        byte[] property = Bytes(71, [.. Bytes(1, Encoding.UTF8.GetBytes(key)), .. Bytes(2, Encoding.UTF8.GetBytes(record))]);
        byte[] slot = [.. world, .. Bytes(2, [.. character, .. property]), .. Bytes(3, "other data"u8)];

        Check(true, slot);
        Check(false, slot[..^1]);
        Check(false, [.. slot, .. world]);
        Check(false, [.. world, .. Bytes(2, [.. character, .. property, .. property])]);
        Check(false, [.. world, .. Bytes(2, character), .. Bytes(3, [.. character, .. property])]);
        Check(false, slot, expected: "previous checkpoint");
        Check(false, slot, patient: "another patient");
        Check(false, slot, scope: "another world");

        var npc = new SavedNpcTreatment("npc-id", "npc-character", "treatment-marker");
        byte[] npcData = Bytes(280, [.. Bytes(34, "npc-character"u8),
            .. Bytes(71, [.. Bytes(1, Encoding.UTF8.GetBytes(SavedNpcTreatment.PropertyKey)), .. Bytes(2, "treatment-marker"u8)])]);
        byte[] npcId = Bytes(250, "npc-id"u8);
        byte[] npcRecord = Bytes(80, [.. npcId, .. npcData]);
        CheckNpc(true, [.. slot, .. npcRecord]);
        CheckNpc(false, slot);
        CheckNpc(false, [.. slot, .. Bytes(80, npcId)]);
        CheckNpc(false, [.. slot, .. npcRecord, .. npcRecord]);
        CheckNpc(false, [.. slot, .. Bytes(80, [.. Bytes(250, "other-npc"u8), .. npcData])]);

        void CheckNpc(bool match, byte[] data)
        {
            if (MedkitSlotRecord.Matches(data, "world", "patient", key, record, npc) != match)
                throw new InvalidOperationException("Unexpected verification result for the NPC treatment marker.");
        }

        void Check(bool match, byte[] data, string scope = "world", string patient = "patient", string expected = record)
        {
            if (MedkitSlotRecord.Matches(data, scope, patient, key, expected) != match)
                throw new InvalidOperationException("Unexpected verification result for the saved checkpoint record.");
        }
    }

    private static byte[] Bytes(uint field, ReadOnlySpan<byte> value) =>
        [.. Varint((field << 3) | 2), .. Varint((uint)value.Length), .. value];

    private static IEnumerable<byte> Varint(uint value)
    {
        while (value >= 128)
        {
            yield return (byte)((value & 0x7f) | 0x80);
            value >>= 7;
        }
        yield return (byte)value;
    }
}
