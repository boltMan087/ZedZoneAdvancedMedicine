using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AdvancedMedicine.Api;
using AdvancedMedicine.Trauma;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using ZedZone.Net;
using static AdvancedMedicine.Items.CoopTreatmentTransport;
using Journal = AdvancedMedicine.Core.CoopJournal;
using Reservation = AdvancedMedicine.Core.CoopJournal.Reservation;
using TreatmentReceipt = AdvancedMedicine.Core.CoopJournal.TreatmentReceipt;

namespace AdvancedMedicine.Items;

internal static class CoopTreatment
{
    private const string JournalKey = "zzCoopTreatment";
    private const float ReplyTimeout = 2.5f;
    private const float SnapshotInterval = 1f;
    private const float RetryInterval = 2f;
    private static readonly MethodInfo OpenNative = AccessTools.Method(typeof(NetPlayerAid), "OpenTreatSelect");
    private static readonly MethodInfo ResolvePuppet = AccessTools.Method(typeof(NetPlayerAid), "ResolvePuppet");
    private static readonly Dictionary<int, Patient> Patients = new();
    private static Inspection _inspection;
    private static Journal _journal;
    private static IntPtr _journalOwner;
    private static float _nextRetry;
    private static float _nextCheckpoint;
    private static long _revision;
    private static long _writtenRevision;
    private static long _committedRevision;
    private static Checkpoint _checkpoint;
    private static bool _pendingNotice;
    private static bool _openingVanilla;
    private static SavedNpcTreatment _pendingNpcWitness;
    private static Task<bool> _npcSaveVerification;
    private static bool _blockedNpcHost;

    private sealed record Checkpoint(long Revision, float Deadline);
    private sealed record Inspection(Guid Operation, int PlayerId, IntPtr Puppet, float Deadline, Action OnReady, Action Fallback);
    private sealed record Patient(IntPtr Puppet, string Character, CharacterData Data, CharacterTrauma State)
    {
        public float Updated { get; set; }
        public MedLogic.TreatmentRules Rules { get; set; }
    }

    internal static void Reset()
    {
        Patients.Clear();
        _inspection = null;
        _journal = null;
        _journalOwner = IntPtr.Zero;
        _nextRetry = 0f;
        _nextCheckpoint = 0f;
        _revision = _writtenRevision = _committedRevision = 0;
        _checkpoint = null;
        _pendingNotice = false;
        _pendingNpcWitness = null;
        _npcSaveVerification = null;
        _blockedNpcHost = false;
    }

    internal static bool CanInspect(HumanCharacterController medic, HumanCharacterController patient) =>
        NetworkManager.isOnline && LocalPlayer.Is(medic) && patient?.isNetPuppet == true && Near(medic, patient) &&
        medic.liftingTerrainObject == null && !patient.netBeingAidedFlag;

    internal static (CharacterData Data, CharacterTrauma State, MedLogic.TreatmentRules Rules) ReadPatient(HumanCharacterController puppet) =>
        TryGetId(puppet, out int id) && Patients.TryGetValue(id, out var patient) && patient.Puppet == puppet.Pointer
            ? (patient.Data, patient.State, patient.Rules) : default;

    internal static bool Open(NetPlayerAid aid, Il2CppSystem.Object context)
    {
        if (_openingVanilla || ResolvePuppet == null || OpenNative == null) return false;
        var puppet = (HumanCharacterController)ResolvePuppet.Invoke(null, new object[] { context });
        var medic = LocalPlayer.Alive();
        if (!CanInspect(medic, puppet)) return false;
        return Inspect(puppet, () =>
        {
            if (!CompanionHealthPanel.TryOpen(medic, puppet, Vanilla)) Vanilla();
        }, Vanilla);

        void Vanilla()
        {
            _openingVanilla = true;
            try { OpenNative.Invoke(aid, new object[] { context }); }
            finally { _openingVanilla = false; }
        }
    }

    internal static void Refresh(HumanCharacterController puppet)
    {
        if (_inspection != null || !TryGetId(puppet, out int id) || !Patients.TryGetValue(id, out var patient) ||
            Time.unscaledTime < patient.Updated + SnapshotInterval) return;
        Inspect(puppet, null, null);
    }

    private static bool Inspect(HumanCharacterController puppet, Action onReady, Action fallback)
    {
        if (!TryGetId(puppet, out int id)) return false;
        var operation = Guid.NewGuid();
        _inspection = new Inspection(operation, id, puppet.Pointer, Time.unscaledTime + ReplyTimeout, onReady, fallback);
        Send(new Packet(Message.Inspect, id, operation));
        return true;
    }

    internal static bool CanStart(HumanCharacterController medic, HumanCharacterController patient)
    {
        if (!CanCheckpoint()) return false;
        string character = ReadPatient(patient).Data?.characterId;
        if (string.IsNullOrEmpty(character)) return false;
        if (!GetJournal(medic.characterData).HasPending(WorldId, character)) return true;
        TraumaUi.NotifyKey("ally.aid_pending");
        return false;
    }

    internal static bool HasReservation(HumanCharacterController medic) =>
        GetJournal(medic.characterData).HasPending(WorldId);

    internal static bool CheckpointComplete(HumanCharacterController player)
    {
        GetJournal(player.characterData);
        return _revision == _committedRevision;
    }

    internal static object CheckpointStatus() => new
    {
        revision = _revision, written = _writtenRevision, committed = _committedRevision,
        saving = _checkpoint != null, profile = NetCharacterSave.instance != null,
        canSave = CanCheckpoint(), escrow = NetworkManager.hasPendingClientEscrow,
        worldSaving = InGameController.instance?.isSaveInProgress,
        downed = CharacterAidManager.instance?.downedCount, starterKitPending = NetCharacterSave.starterKitPending,
    };

    internal static bool Reserve(HumanCharacterController medic, HumanCharacterController patient, ItemData item, int? part)
    {
        if (!CanInspect(medic, patient) || !TryGetId(patient, out int id) ||
            !Patients.TryGetValue(id, out var read) || read.Puppet != patient.Pointer) return false;
        string world = WorldId;
        if (string.IsNullOrEmpty(world) || string.IsNullOrEmpty(read.Character) || !CanStart(medic, patient)) return false;
        var journal = GetJournal(medic.characterData);
        var def = MedItems.Get(item.itemId);
        int? points = null;
        if (def?.Kind == MedItems.Kind.Medkit)
        {
            points = MedItems.GetPoints(item, def);
            MedItems.SetPoints(item, def, points.Value, medic.characterData);
        }
        var copy = item.CopyItemData();
        if (copy == null) return false;
        copy.itemNumberFloat = 1f;
        var payload = NetSharedInventory.SerializeItem(copy);
        if (payload == null || payload.Length == 0 || payload.Length > 4096) return false;
        byte[] bytes = payload;
        var pending = journal.Create(world, read.Character, part, bytes, points);
        if (!MedLogic.ConsumeCarriedItem(medic, item)) return false;
        journal.Add(pending);
        JournalChanged(medic.characterData);
        _pendingNotice = false;
        _nextRetry = 0f;
        return true;
    }

    internal static Journal NpcJournal(HumanCharacterController player) => GetJournal(player.characterData);
    internal static long CommittedNpcJournalRevision => _revision == _committedRevision ? _committedRevision : -1;

    internal static bool CanReserveNpc(HumanCharacterController player)
    {
        if (!NetworkManager.isClient || !NetworkManager.worldMessagesAllowed || !CanCheckpoint() ||
            CommittedNpcJournalRevision < 0 || string.IsNullOrEmpty(WorldId)) return false;
        var journal = GetJournal(player.characterData);
        return !journal.PendingOperations.Any(pending => pending.Npc != null && pending.World == WorldId);
    }

    internal static bool ReserveNpc(HumanCharacterController medic, string host, Journal.NpcIntent intent, ItemData item)
    {
        if (!CanReserveNpc(medic) || string.IsNullOrEmpty(host)) return false;
        var journal = GetJournal(medic.characterData);
        if (journal.HasPending(WorldId, host) || journal.Find(intent.Request.OperationId) != null ||
            journal.CompletedNpcs.ContainsKey(intent.Request.OperationId)) return false;
        var def = MedItems.Get(item.itemId);
        if (def?.Kind != MedItems.Kind.Medkit || item.itemNumberFloat != 1f) return false;
        int points = MedItems.GetPoints(item, def);
        if (points < intent.Cost) return false;
        MedItems.SetPoints(item, def, points, medic.characterData);
        var copy = item.CopyItemData();
        if (copy == null) return false;
        var payload = NetSharedInventory.SerializeItem(copy);
        if (payload is not { Length: > 0 and <= 4096 }) return false;
        byte[] bytes = payload;
        var pending = journal.CreateNpc(WorldId, host, intent, bytes, points);
        if (!MedLogic.ConsumeCarriedItem(medic, item)) return false;
        journal.Add(pending);
        JournalChanged(medic.characterData);
        _nextRetry = 0f;
        return true;
    }

    internal static void Tick(HumanCharacterController player)
    {
        float now = Time.unscaledTime;
        if (_inspection != null && now >= _inspection.Deadline)
        {
            var expired = _inspection;
            _inspection = null;
            if (CanInspect(player, Player(expired.PlayerId))) expired.Fallback?.Invoke();
        }
        var data = player?.characterData;
        if (data == null) return;
        if (_journal != null && _journalOwner == data.Pointer) TryCheckpoint(data, now);
        if (now < _nextRetry) return;
        _nextRetry = now + RetryInterval;
        var journal = GetJournal(data);
        foreach (var pending in journal.PendingOperations.ToArray())
        {
            // Acknowledged refunds are safe in any world. Other items remain in
            // escrow until the original patient can reconcile the operation.
            if (pending.Receipt != null)
            {
                if (CanCheckpoint()) FinishReservation(player, pending);
                continue;
            }
            if (_revision != _committedRevision || !NetworkManager.worldMessagesAllowed) continue;
            if (pending.Npc != null)
            {
                if (NetworkManager.isClient && pending.World == WorldId &&
                    Player(HostPlayerId)?.characterData?.characterId == pending.Patient)
                    SendReservation(pending, HostPlayerId);
                continue;
            }
            int id = FindPlayer(pending.Patient);
            if (id >= 0)
            {
                if (pending.World == WorldId) SendReservation(pending, id);
                else Send(new Packet(Message.Reconcile, id, pending.Operation)
                {
                    ToCharacter = pending.Patient,
                    OriginWorld = pending.World,
                    Sequence = pending.Sequence,
                });
            }
            if (!_pendingNotice)
            {
                _pendingNotice = true;
                TraumaUi.NotifyKey("ally.aid_pending");
            }
        }
    }

    private static void SendReservation(Reservation pending, int id)
    {
        _nextRetry = Time.unscaledTime + RetryInterval;
        Send(new Packet(pending.Npc == null ? Message.Treat : Message.NpcTreat, id, pending.Operation)
        {
            ToCharacter = pending.Patient,
            Sequence = pending.Sequence,
            Part = pending.Part,
            Item = pending.Item,
            Legacy = pending.Legacy,
            Npc = pending.Npc,
        });
    }

    internal static void Receive(Packet packet)
    {
        var local = LocalPlayer.Alive();
        if (local == null || packet.ToCharacter != local.characterData.characterId ||
            packet.World != WorldId) return;
        var remote = Player(packet.From);
        switch (packet.Type)
        {
            case Message.NpcInspect:
                GameCoopNpcTreatment.SendObservations(packet, remote);
                break;
            case Message.NpcSnapshot:
                GameCoopNpcTreatment.AcceptObservations(packet);
                break;
            case Message.NpcTreat:
                ApplyNpcOnce(local, remote, packet);
                break;
            case Message.NpcReceipt:
                if (NetworkManager.isClient && packet.From == HostPlayerId && packet.Receipt?.Npc != null)
                    AcceptReceipt(local, packet);
                break;
            case Message.Inspect:
                if (packet.InRange && Near(local, remote))
                    Send(new Packet(Message.Snapshot, packet.From, packet.Operation)
                    {
                        ToCharacter = packet.FromCharacter,
                        Snapshot = CoopTreatmentSnapshot.Capture(local),
                    });
                break;
            case Message.Snapshot:
                AcceptSnapshot(packet, remote);
                break;
            case Message.Treat:
                ApplyOnce(local, remote, packet);
                break;
            case Message.Receipt:
                if (packet.Receipt?.Npc == null) AcceptReceipt(local, packet);
                break;
            case Message.Reconcile:
                // This is a receipt lookup only, including legacy client-local
                // world IDs. Never apply a treatment or refund on mere absence.
                if (!string.IsNullOrEmpty(packet.OriginWorld) &&
                    GetJournal(local.characterData).TryGetReceipt(packet.OriginWorld, packet.FromCharacter,
                        packet.Operation, out var previous) && previous.Sequence == packet.Sequence && previous.Npc == null &&
                    _revision == _committedRevision)
                    SendReceipt(packet, previous);
                break;
        }
    }

    private static void AcceptSnapshot(Packet packet, HumanCharacterController remote)
    {
        var pending = _inspection;
        if (pending == null || pending.Operation != packet.Operation || pending.PlayerId != packet.From ||
            remote == null || remote.Pointer != pending.Puppet || packet.Snapshot == null) return;
        if (!Patients.TryGetValue(packet.From, out var patient) || patient.Puppet != remote.Pointer ||
            patient.Character != packet.FromCharacter)
        {
            var data = new CharacterData
            {
                characterName = remote.characterData.characterName,
                characterId = packet.FromCharacter,
                bodypartsData = CharacterBodyPartsData.EnsureHumanBodyParts(null),
            };
            patient = new Patient(remote.Pointer, packet.FromCharacter, data, TraumaState.For(data));
        }
        if (!packet.Snapshot.CopyTo(patient.Data, patient.State)) return;
        patient.Rules = packet.Snapshot.Rules;
        patient.Updated = Time.unscaledTime;
        Patients[packet.From] = patient;
        _inspection = null;
        pending.OnReady?.Invoke();
    }

    private static void ApplyOnce(HumanCharacterController local, HumanCharacterController remote, Packet packet)
    {
        if (packet.Operation == Guid.Empty || packet.Sequence <= 0 || string.IsNullOrEmpty(packet.FromCharacter) ||
            remote == null || remote.characterData?.characterId != packet.FromCharacter) return;
        var journal = GetJournal(local.characterData);
        if (journal.TryGetReceipt(packet.World, packet.FromCharacter, packet.Operation, out var previous))
        {
            if (previous.Sequence == packet.Sequence && previous.Operation == packet.Operation &&
                _revision == _committedRevision)
                SendReceipt(packet, previous);
            return;
        }
        if (journal.UnresolvedLegacyReplay(packet.FromCharacter, packet.Sequence, packet.Legacy)) return;
        if (!CanCheckpoint()) return;
        var result = default(MedLogic.Result);
        int? points = null;
        ItemData item = null;
        if (packet.InRange && Near(local, remote) && !local.netBeingAidedFlag && packet.Item is { Length: > 0 and <= 4096 })
        {
            item = NetSharedInventory.DeserializeItem(packet.Item);
            if (item != null && item.itemNumberFloat == 1f)
            {
                var def = MedItems.Get(item.itemId);
                bool medkit = def?.Kind == MedItems.Kind.Medkit;
                if (!medkit || MedItems.UseSerializedPoints(item, def))
                {
                    result = CompanionTreatment.ApplyReserved(local, item, def, packet.Part, () => true, local.characterData);
                    if (result.Used && medkit) points = MedItems.GetPoints(item, def);
                }
            }
        }
        var receipt = new TreatmentReceipt(packet.Operation, packet.Sequence, result.Used, result.Consumed, points);
        journal.RecordReceipt(packet.World, packet.FromCharacter, receipt);
        JournalChanged(local.characterData);
        // The medic retries until the patient's treatment and receipt are on disk together.
        if (result.Used)
        {
            MedLogic.PlaySound(local, item);
            MedLogic.AfterChange();
        }
    }

    private static void SendReceipt(Packet request, TreatmentReceipt result) =>
        Send(new Packet(result.Npc == null ? Message.Receipt : Message.NpcReceipt, request.From, request.Operation)
        {
            ToCharacter = request.FromCharacter,
            Receipt = result,
            OriginWorld = request.OriginWorld,
        });

    private static void ApplyNpcOnce(HumanCharacterController host, HumanCharacterController remote, Packet packet)
    {
        if (!NetworkManager.isHost || remote?.characterData?.characterId != packet.FromCharacter ||
            string.IsNullOrEmpty(packet.FromCharacter) || packet.Sequence <= 0 || packet.Legacy ||
            !Journal.ValidNpcIntent(packet.Npc, packet.Operation, packet.Part) ||
            packet.Item is not { Length: > 0 and <= 4096 }) return;
        var journal = GetJournal(host.characterData);
        if (journal.TryGetReceipt(packet.World, packet.FromCharacter, packet.Operation, out var previous))
        {
            if (previous.Sequence == packet.Sequence && previous.Npc?.Intent == packet.Npc &&
                _revision == _committedRevision && !journal.IsUnverifiedNpc(packet.World, packet.FromCharacter, packet.Operation))
                SendReceipt(packet, previous);
            return;
        }
        if (_blockedNpcHost || !CanCheckpoint() || _revision != _committedRevision ||
            InGameController.instance?.isSaveInProgress != false) return;
        try
        {
            var receipt = GameCoopNpcTreatment.ApplyHost(packet, remote, out var witness);
            if (receipt == null) return;
            _pendingNpcWitness = witness;
            journal.RecordReceipt(packet.World, packet.FromCharacter, receipt);
            JournalChanged(host.characterData);
        }
        catch
        {
            // The effect may already have reached the native NPC. Fence execution until reload.
            _blockedNpcHost = true;
            throw;
        }
    }

    private static void AcceptReceipt(HumanCharacterController medic, Packet packet)
    {
        var journal = GetJournal(medic.characterData);
        var receipt = packet.Receipt;
        var previous = journal.Find(packet.Operation)?.Receipt;
        if (!journal.AcceptReceipt(packet.OriginWorld ?? packet.World, packet.FromCharacter, packet.Operation, receipt)) return;
        if (CanCheckpoint() && FinishReservation(medic, journal.Find(packet.Operation))) return;
        if (previous == null) JournalChanged(medic.characterData);
    }

    private static bool FinishReservation(HumanCharacterController medic, Reservation pending)
    {
        var receipt = pending.Receipt;
        ItemData refund = null;
        if (!receipt.Consumed)
        {
            refund = NetSharedInventory.DeserializeItem(pending.Item);
            if (refund == null) return false;
            if (receipt.Points is int points)
            {
                var def = MedItems.Get(refund.itemId);
                if (def?.Kind != MedItems.Kind.Medkit) return false;
                MedItems.SetPoints(refund, def, points, medic.characterData);
            }
        }
        var journal = GetJournal(medic.characterData);
        journal.Remove(pending.Operation);
        try
        {
            if (refund != null && !medic.AddItemToCharacter(refund))
            {
                journal.Add(pending);
                return false;
            }
        }
        catch
        {
            journal.Add(pending);
            throw;
        }
        if (pending.Npc != null)
        {
            var request = pending.Npc.Request;
            var result = receipt.Used
                ? new Api.V1.TreatmentReceipt(request.OperationId, Api.V1.TreatmentOutcome.Succeeded,
                    receipt.Npc.Revision, new(0, pending.Npc.Cost), null) { SaveGeneration = request.SaveGeneration }
                : MedkitWorldExecutor.NoEffect(request) with { Rejection = receipt.Npc.Status };
            journal.CompletedNpcs.Add(pending.Operation, new(pending.World, request, result));
        }
        JournalChanged(medic.characterData);
        if (!receipt.Used) CompanionTreatment.NotifyFailed();
        GameController.instance?.RefreshInventoryPanels();
        ShortcutPanel.RefreshAllItemShortcutsIfExists();
        MedLogic.AfterChange();
        return true;
    }

    private static Journal GetJournal(CharacterData data)
    {
        if (_journalOwner == data.Pointer && _journal != null) return _journal;
        string saved = TraumaPersistence.Read(data, JournalKey);
        _journal = Journal.Deserialize(saved);
        _journalOwner = data.Pointer;
        _nextCheckpoint = 0f;
        _revision = _writtenRevision = _committedRevision = 0;
        _checkpoint = null;
        _pendingNpcWitness = null;
        _npcSaveVerification = null;
        if (!NetworkManager.isClient && _journal.UnverifiedNpc is { } observed)
        {
            if (GameMedkitSave.ContainsNpc(GameController.instance?.gameData, observed)) MarkNpcVerified(data);
            else _blockedNpcHost = true;
        }
        return _journal;
    }

    private static void MarkNpcVerified(CharacterData data)
    {
        _journal.VerifiedNpcReceipt = _journal.LatestNpcReceipt;
        TraumaPersistence.Write(data, _journal.Serialize(), JournalKey);
    }

    // Horde profiles deliberately restore a pre-run baseline on native write-back.
    private static bool CanCheckpoint() => NetCharacterSave.s_hordeBaselineBytes == null && !NetCharacterSave.starterKitPending &&
        (NetworkManager.isClient ? NetCharacterSave.sessionActive : NetSim.allowLocalWorldSave);

    private static void JournalChanged(CharacterData data)
    {
        _revision++;
        StageJournal(data);
    }

    private static bool StageJournal(CharacterData data)
    {
        if (_writtenRevision == _revision) return true;
        if (!TraumaPersistence.Write(data, _journal.Serialize(), JournalKey)) return false;
        _writtenRevision = _revision;
        return true;
    }

    private static void TryCheckpoint(CharacterData data, float now)
    {
        if (_npcSaveVerification != null)
        {
            if (!_npcSaveVerification.IsCompleted) return;
            if (_npcSaveVerification.IsCompletedSuccessfully && _npcSaveVerification.Result)
            {
                _committedRevision = _checkpoint.Revision;
                MarkNpcVerified(data);
                _pendingNpcWitness = null;
                _nextRetry = 0f;
            }
            _npcSaveVerification = null;
            _checkpoint = null;
        }
        if (_revision == _committedRevision || now < _nextCheckpoint || !CanCheckpoint()) return;
        if (_checkpoint != null && now < _checkpoint.Deadline) return;

        bool useProfile = NetworkManager.isClient || NetCharacterSave.detachedWriteSession;
        var world = InGameController.instance;
        // Native world saving resolves downed actors and waits for vanilla container escrow.
        if (NetworkManager.hasPendingClientEscrow ||
            (!useProfile && (world == null || world.isSaveInProgress || CharacterAidManager.instance?.downedCount > 0))) return;

        _nextCheckpoint = now + RetryInterval;
        if (!StageJournal(data) || !TraumaPersistence.FlushForSave(data)) return;

        var checkpoint = new Checkpoint(_revision, now + 15f);
        _checkpoint = checkpoint;
        var witness = _pendingNpcWitness;
        string worldId = WorldId;
        string characterId = data.characterId;
        string expected = witness == null ? null : TraumaPersistence.Read(data, JournalKey);
        try
        {
            if (useProfile)
                Complete(NetCharacterSave.instance?.WriteBack("Advanced Medicine treatment") == true);
            else
                world.SaveCurrentGameData(GameDataManager.autoSaveSlotIndex, true,
                    DelegateSupport.ConvertDelegate<Il2CppSystem.Action<bool>>(new Action<bool>(Complete)));
        }
        catch (Exception e)
        {
            Complete(false);
            Plugin.Logger.LogWarning($"[CoopAid] save checkpoint: {e.Message}");
        }

        void Complete(bool success)
        {
            if (!ReferenceEquals(_checkpoint, checkpoint)) return;
            if (success && witness != null && !useProfile)
            {
                string file = FormattableString.Invariant($"{worldId}{GameDataManager.slotIndexStr}{GameDataManager.autoSaveSlotIndex}.game");
                string path = Path.Combine(GameConfigs.gameDataSavingPath, file);
                _npcSaveVerification = Task.Run(() => MedkitSlotRecord.Matches(File.ReadAllBytes(path),
                    worldId, characterId, JournalKey, expected, witness));
                return;
            }
            _checkpoint = null;
            if (!success) return;
            _committedRevision = checkpoint.Revision;
            _nextRetry = 0f;
        }
    }
}

[HarmonyPatch(typeof(NetPlayerAid), "ComputeInteractKind")]
internal static class Patch_CoopTreatmentInteraction
{
    static void Postfix(HumanCharacterController puppet, ref int __result)
    {
        if (__result != PlayerAidInteract.kindNone) return;
        try
        {
            if (CoopTreatment.CanInspect(LocalPlayer.Alive(), puppet)) __result = PlayerAidInteract.kindTreat;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[CoopAid] interaction: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(NetPlayerAid), "OpenTreatSelect")]
internal static class Patch_CoopTreatmentMenu
{
    static bool Prefix(NetPlayerAid __instance, Il2CppSystem.Object obj)
    {
        try { return !CoopTreatment.Open(__instance, obj); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[CoopAid] panel: {e.Message}"); return true; }
    }
}
