using System;
using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using LiteNetLib;
using UnityEngine;
using ZedZone.Net;
using AdvancedMedicine.Api;

namespace AdvancedMedicine.Items;

internal static class CoopTreatmentTransport
{
    // Distinguishes the mod envelope from the game's treat and revive messages.
    internal const int Kind = -0x414D;
    internal const int HostPlayerId = 0;
    // Both endpoints must honor durable escrow and receipt checkpoints.
    private const int Version = 3;
    private const int MaxBytes = 16 * 1024;
    private static string _hostWorldId;

    // A guest's GameData.id is a temporary local ID, recreated when joining.
    // BeginSession receives the authenticated host world ID from native sync.
    internal static string WorldId => NetworkManager.isClient ? _hostWorldId : GameController.instance?.gameData?.id;
    internal static void SetHostWorld(string id) => _hostWorldId = id;

    internal enum Message { Inspect, Snapshot, Treat, Receipt, Reconcile, NpcInspect, NpcSnapshot, NpcTreat, NpcReceipt }

    internal sealed record Packet(Message Type, int To, Guid Operation, int Version = Version)
    {
        public int From { get; init; }
        public string FromCharacter { get; init; }
        public string ToCharacter { get; init; }
        public bool InRange { get; init; }
        public long Sequence { get; init; }
        public string World { get; init; }
        public string OriginWorld { get; init; }
        public bool Legacy { get; init; }
        public int? Part { get; init; }
        public byte[] Item { get; init; }
        public CoopTreatmentSnapshot Snapshot { get; init; }
        public Core.CoopJournal.TreatmentReceipt Receipt { get; init; }
        public Core.CoopJournal.NpcIntent Npc { get; init; }
        public Guid NpcSession { get; init; }
        public GameCoopNpcTreatment.Observation[] Npcs { get; init; }
    }

    internal static bool TryGetId(HumanCharacterController player, out int id)
    {
        id = -1;
        if (!NetworkManager.worldMessagesAllowed || player == null || player.WasCollected || NetworkManager.instance == null)
            return false;
        if (LocalPlayer.Is(player))
        {
            id = NetworkManager.instance.localPlayerId;
            return id >= 0;
        }
        return player.isNetPuppet && NetPlayerSync.instance != null &&
            NetPlayerSync.instance.TryGetPlayerIdOf(player, out id) && id >= 0;
    }

    internal static HumanCharacterController Player(int id)
    {
        var net = NetworkManager.instance;
        if (net == null) return null;
        if (id == net.localPlayerId) return LocalPlayer.Alive();
        return NetPlayerSync.instance != null && NetPlayerSync.instance.TryGetRemoteController(id, out var c) ? c : null;
    }

    internal static int FindPlayer(string character)
    {
        var net = NetworkManager.instance;
        if (net?.members == null || string.IsNullOrEmpty(character)) return -1;
        foreach (var member in net.members)
            if (member.playerId != net.localPlayerId && Character(member.playerId) == character)
                return member.playerId;
        return -1;
    }

    private static string Character(int id) =>
        Player(id)?.characterData?.characterId;

    internal static bool Near(HumanCharacterController a, HumanCharacterController b)
    {
        if (!CompanionTreatment.CanAct(a) || !CompanionTreatment.CanAct(b) || a.Pointer == b.Pointer ||
            !TryGetId(a, out int aId) || !TryGetId(b, out int bId))
            return false;
        return OnSameLevel(a, aId, b, bId) &&
            ((Vector2)(a.transform.position - b.transform.position)).sqrMagnitude <=
                CompanionTreatment.Range * CompanionTreatment.Range;
    }

    private static bool OnSameLevel(HumanCharacterController a, int aId, HumanCharacterController b, int bId)
    {
        return Level(a, aId, out sbyte aLevel) && Level(b, bId, out sbyte bLevel) &&
            aLevel == bLevel && a.standVz == b.standVz;

        static bool Level(HumanCharacterController c, int id, out sbyte level)
        {
            if (c.isNetPuppet) return NetPlayerSync.instance.TryGetRemoteZLevel(id, out level);
            level = c.characterData.zLevel;
            return true;
        }
    }

    internal static void Send(Packet packet)
    {
        var net = NetworkManager.instance;
        if (net == null || !NetworkManager.worldMessagesAllowed) return;
        packet = packet with { World = WorldId };
        if (NetworkManager.isHost) Route(net.localPlayerId, packet);
        else if (NetworkManager.isClient)
        {
            var bytes = Encode(packet);
            if (bytes != null)
                net.SendToHost(new MsgAidRequest { kind = Kind, targetPlayerId = packet.To, itemBytes = bytes });
        }
    }

    internal static void FromGuest(MsgAidRequest msg, NetPeer peer)
    {
        var net = NetworkManager.instance;
        if (!NetworkManager.isHost || !NetworkManager.worldMessagesAllowed || net == null || peer == null) return;
        int sender = net.GetPeerPlayerId(peer);
        if (sender < 0 || sender == net.localPlayerId || !net.GetPeerModReady(peer) ||
            !net.AllowGuestRequest(peer, "advancedmedicine.aid", 12f, 6f)) return;
        var packet = Decode(msg.itemBytes);
        if (packet == null || packet.To != msg.targetPlayerId ||
            packet.Type is Message.NpcSnapshot or Message.NpcReceipt ||
            (packet.Type is Message.NpcInspect or Message.NpcTreat && packet.To != net.localPlayerId)) return;
        Route(sender, packet);
    }

    internal static void FromHost(MsgAidApply msg, NetPeer peer)
    {
        var net = NetworkManager.instance;
        if (!NetworkManager.isClient || !NetworkManager.worldMessagesAllowed || net?.m_hostPeer == null ||
            peer == null || net.m_hostPeer.Pointer != peer.Pointer) return;
        var packet = Decode(msg.itemBytes);
        if (packet == null || packet.To != net.localPlayerId || packet.From != msg.rescuerPlayerIdPlusOne - 1 ||
            packet.World != WorldId || packet.ToCharacter != LocalPlayer.Alive()?.characterData?.characterId ||
            packet.Type is Message.NpcInspect or Message.NpcTreat ||
            (packet.Type is Message.NpcSnapshot or Message.NpcReceipt && packet.From != HostPlayerId)) return;
        CoopTreatment.Receive(packet);
    }

    private static void Route(int sender, Packet packet)
    {
        var net = NetworkManager.instance;
        if (sender == packet.To || packet.Operation == Guid.Empty) return;
        if (string.IsNullOrEmpty(packet.World) || packet.World != WorldId)
        {
            if (Trauma.TraumaConfig.EnableTestTools.Value)
                Plugin.Logger.LogInfo($"[CoopAid] world rejected: type={packet.Type}, packet={packet.World}, host={WorldId}");
            return;
        }
        string source = Character(sender);
        string target = Character(packet.To);
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target) ||
            (packet.ToCharacter != null && packet.ToCharacter != target)) return;
        bool near = Near(Player(sender), Player(packet.To));
        if (!near && packet.Type is Message.Inspect or Message.Snapshot) return;
        var routed = packet with { From = sender, FromCharacter = source, ToCharacter = target, InRange = near };
        if (packet.To == net.localPlayerId)
        {
            CoopTreatment.Receive(routed);
            return;
        }
        var peer = net.GetPeerByPlayerId(packet.To);
        if (peer == null || !net.GetPeerModReady(peer)) return;
        var bytes = Encode(routed);
        if (bytes != null) net.SendTo(peer, new MsgAidApply { kind = Kind, rescuerPlayerIdPlusOne = sender + 1, itemBytes = bytes });
    }

    private static Il2CppStructArray<byte> Encode(Packet packet)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(packet);
        return bytes.Length <= MaxBytes ? bytes : null;
    }

    private static Packet Decode(Il2CppStructArray<byte> bytes)
    {
        if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes) return null;
        byte[] managed = bytes;
        var packet = JsonSerializer.Deserialize<Packet>(managed);
        return packet?.Version == Version ? packet : null;
    }
}

[HarmonyPatch(typeof(NetCharacterSave), nameof(NetCharacterSave.BeginSession))]
internal static class Patch_CoopTreatmentWorld
{
    static void Postfix(string __0)
    {
        if (NetworkManager.isClient) CoopTreatmentTransport.SetHostWorld(__0);
    }
}

[HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.Shutdown))]
internal static class Patch_CoopTreatmentWorldEnd
{
    static void Postfix() => CoopTreatmentTransport.SetHostWorld(null);
}

[HarmonyPatch(typeof(NetPlayerAid), "OnHostReceiveAidRequest")]
internal static class Patch_CoopTreatmentHost
{
    static bool Prefix(MsgAidRequest msg, NetPeer peer)
    {
        if (msg?.kind != CoopTreatmentTransport.Kind) return true;
        try { CoopTreatmentTransport.FromGuest(msg, peer); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[CoopAid] host: {e.Message}"); }
        return false;
    }
}

[HarmonyPatch(typeof(NetPlayerAid), "OnClientReceiveAidApply")]
internal static class Patch_CoopTreatmentClient
{
    static bool Prefix(MsgAidApply msg, NetPeer peer)
    {
        if (msg?.kind != CoopTreatmentTransport.Kind) return true;
        try { CoopTreatmentTransport.FromHost(msg, peer); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[CoopAid] client: {e.Message}"); }
        return false;
    }
}
