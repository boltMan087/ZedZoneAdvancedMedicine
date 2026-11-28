using System;
using System.Linq;
using AdvancedMedicine.Items;
using AdvancedMedicine.Core;
using AdvancedMedicine.Trauma;
using HarmonyLib;
using Il2CppInterop.Runtime;
using LiteNetLib;
using UnityEngine;
using UnityEngine.UI;
using ZedZone.Net;

namespace AdvancedMedicine.DebugTools;

internal sealed class CoopTestSession
{
    private readonly int _port;
    private static readonly System.Reflection.MethodInfo StartTreat =
        AccessTools.Method(typeof(NetPlayerAid), "StartTreat");
    private static bool _skipApply;
    private static int _receivedApplications;
    private static MsgAidResult _completion;
    private static bool _dropReceipt;
    private static bool _dropAllReceipts;
    private static int _droppedReceipts;
    private static int _appliedTreatments;
    private static bool _closeWoundBeforeApply;
    private int _itemId;
    private float _itemCount;
    private float _deadline;
    private bool _disconnectWhenAided;
    private TargetedAid _targeted;
    private string _testMedkitSerial;
    private Guid _foreignOperation;
    private string _foreignSerial;
    private static CoopTreatmentTransport.Packet _lastReconcile;
    private const string PreviousWorld = "verification-previous-world";
    internal bool IsGuest { get; }
    internal bool Treating { get; private set; }

    private CoopTestSession(bool guest, int port)
    {
        IsGuest = guest;
        _port = port;
    }

    internal static CoopTestSession Create(Harmony harmony)
    {
        string role = Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_COOP_ROLE");
        if (string.IsNullOrEmpty(role)) return null;
        if (role is not ("host" or "guest") ||
            !int.TryParse(Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_COOP_PORT"), out int port) ||
            port is < 1024 or > 65535)
            throw new InvalidOperationException("Invalid test co-op role or port.");

        var start = AccessTools.Method(typeof(NetManager), nameof(NetManager.Start), new[] { typeof(int) });
        harmony.Patch(start, prefix: new HarmonyMethod(typeof(CoopTestSession), nameof(BindLoopback)));
        harmony.Patch(AccessTools.Method(typeof(NetPlayerAid), "OnLocalAidResult"),
            prefix: new HarmonyMethod(typeof(CoopTestSession), nameof(ObserveResult)));
        harmony.Patch(AccessTools.Method(typeof(NetPlayerAid), "OnClientReceiveAidApply"),
            prefix: new HarmonyMethod(typeof(CoopTestSession), nameof(ObserveApplication)));
        harmony.Patch(AccessTools.Method(typeof(CoopTreatmentTransport), nameof(CoopTreatmentTransport.Send)),
            prefix: new HarmonyMethod(typeof(CoopTestSession), nameof(DropReceipt)));
        harmony.Patch(AccessTools.Method(typeof(CompanionTreatment), nameof(CompanionTreatment.ApplyReserved)),
            postfix: new HarmonyMethod(typeof(CoopTestSession), nameof(ObserveTreatment)));
        harmony.Patch(AccessTools.Method(typeof(CoopTreatment), nameof(CoopTreatment.Receive)),
            prefix: new HarmonyMethod(typeof(CoopTestSession), nameof(CloseTestWound)));
        return new CoopTestSession(role == "guest", port);
    }

    private static bool BindLoopback(NetManager __instance, int __0, ref bool __result)
    {
        __result = __instance.Start("127.0.0.1", "::1", __0);
        return false;
    }

    internal void Listen()
    {
        var coordinator = NetCoordClient.instance;
        if (coordinator == null)
            throw new InvalidOperationException("The game has no LAN coordinator.");
        coordinator.localOnlyHostSession = true;
        if (!NetworkManager.EnsureInstance().StartHost(_port))
            throw new InvalidOperationException($"The game could not host the loopback port {_port}.");
    }

    internal object Command(string command)
    {
        var player = LocalPlayer.Alive();
        if (command == "coop_readiness") return new { passed = TryGetPlayers(out _, out _), state = Readiness() };
        if (command == "target_foreign_reservation" && player != null) return PrepareForeignReservation(player);
        if (command == "target_foreign_status" && player != null) return ForeignStatus(player, refunded: false);
        if (command == "target_foreign_refunded" && player != null) return ForeignStatus(player, refunded: true);
        if (command == "target_foreign_ack" && player != null) return AcknowledgeForeign(player);
        if (command.StartsWith("target_resume_observe ", StringComparison.Ordinal) && player != null)
            return ObserveResumedMedic(player, command.Split(' '));
        if (command == "target_observe" && player != null) return ObserveTarget(player);
        if (command.StartsWith("target_prepare_", StringComparison.Ordinal) && player != null)
        {
            TryGetPlayers(out _, out int peerId);
            return PrepareTarget(player, CoopTreatmentTransport.Player(peerId), command);
        }
        if (command == "coop_observe" && player != null) return ObservePatient();
        if (!TryGetPlayers(out _, out int remoteId) ||
            !NetPlayerSync.instance.TryGetRemoteController(remoteId, out var remote))
            throw new InvalidOperationException($"The remote player is unavailable. {Readiness()}");

        switch (command)
        {
            case "coop_prepare":
            case "coop_prepare_drop":
            case "coop_prepare_disconnect":
                if (!IsGuest) throw new InvalidOperationException("The guest is the test patient.");
                _skipApply = command == "coop_prepare_drop";
                _disconnectWhenAided = command == "coop_prepare_disconnect";
                _receivedApplications = 0;
                MoveIntoTreatmentRange(player, remote);
                Arm(player).bleedingStopTime = GameController.instance.gameData.inGameTime + 180f;
                return ObservePatient();
            case "coop_heal":
                if (IsGuest) throw new InvalidOperationException("The host is the test medic.");
                BeginTreatment(player, remote);
                return null;
            case "target_dressing":
            case "target_medkit":
            case "target_reuse_medkit":
            case "target_restart_medkit":
            case "target_cancel":
            case "target_closed":
            case "target_blood":
            case "target_splint":
            case "target_bandage":
                _targeted = new TargetedAid(player, remoteId, command, _testMedkitSerial);
                if (command == "target_medkit") _testMedkitSerial = _targeted.Serial;
                Treating = true;
                return null;
            default:
                throw new ArgumentException("Unknown co-op test command.");
        }
    }

    private static object ObservePatient()
    {
        var arm = Arm(LocalPlayer.Alive());
        return new { passed = true, bleeding = arm.isBleeding, applications = _receivedApplications, suppressed = _skipApply };
    }

    private static CharacterBodyPartData Arm(HumanCharacterController player) =>
        player.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.RArm);

    private void BeginTreatment(HumanCharacterController medic, HumanCharacterController target)
    {
        var manager = ItemManager.instance;
        var networkAid = NetPlayerAid.instance;
        if (manager == null || networkAid == null || StartTreat == null)
            throw new InvalidOperationException("Native co-op treatment is unavailable.");
        var item = CreateTreatmentItem(manager, target.characterData);
        if (item == null || !medic.AddItemToCharacter(item))
            throw new InvalidOperationException("The medic could not carry a native bleeding treatment.");

        _itemId = item.itemId;
        _itemCount = medic.GetTotalItemNumberByID(_itemId);
        var carried = BasicCharacterController.GetAllCarriedItemListById(medic.characterData, _itemId);
        if (carried == null || carried.Count == 0)
            throw new InvalidOperationException("Native treatment is missing from the medic's inventory.");

        _completion = null;
        Treating = true;
        _deadline = Time.realtimeSinceStartup + 14f;
        GameController.instance.SetTimeScale(1f);
        StartTreat.Invoke(networkAid, new object[] { target, carried[carried.Count - 1] });
    }

    private static ItemData CreateTreatmentItem(ItemManager manager, CharacterData target)
    {
        foreach (var entry in manager.itemAttrDic)
        {
            if (MedItems.IsOurs(entry.Key) || entry.Value?.TryCast<ItemAttr_Food>()?.stopBleeding != true)
                continue;
            var item = manager.GetRandomDataByAttr(entry.Value, false);
            if (item != null && AidTreatUtil.IsEdibleTreatItem(item, target)) return item;
        }
        return null;
    }

    internal object PollTreatment()
    {
        if (!Treating) return null;
        if (_targeted != null)
        {
            try { return _targeted.Tick(); }
            finally
            {
                if (_targeted.Finished)
                {
                    _targeted = null;
                    Treating = false;
                }
            }
        }
        bool escrowReleased = !NetPlayerAid.hasPendingAidEscrow && CharacterActionManager.instance?.HasPlayerAction() != true;
        if (!escrowReleased && Time.realtimeSinceStartup < _deadline) return null;
        Treating = false;
        var medic = LocalPlayer.Alive();
        float after = medic != null ? medic.GetTotalItemNumberByID(_itemId) : -1f;
        var result = _completion;
        return new
        {
            passed = result?.granted == true && _itemCount - after == 1f,
            itemId = _itemId,
            before = _itemCount,
            after,
            requestId = result?.requestId,
            granted = result?.granted,
            denyReason = result?.denyReason,
            escrowReleased,
            peers = NetworkManager.instance?.members?.Count - 1,
        };
    }

    private static object PrepareTarget(HumanCharacterController patient, HumanCharacterController remote, string command)
    {
        _droppedReceipts = _appliedTreatments = 0;
        _dropReceipt = command == "target_prepare_medkit";
        _dropAllReceipts = command == "target_prepare_restart_medkit";
        _closeWoundBeforeApply = command == "target_prepare_closed";
        if (remote != null) MoveIntoTreatmentRange(patient, remote);
        var right = Arm(patient);
        var left = patient.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.LArm);
        var state = TraumaState.For(patient);
        float bleed = GameController.instance.gameData.inGameTime + GameConfigs.dayLength;
        right.hp = right.maxHP - 20f;
        right.bandageData = null;
        left.bleedingStopTime = _dropAllReceipts ? 0f : bleed;
        Trauma.Conditions.HeavyBleedCondition.SetActive(state, TraumaState.RArm, right,
            command is "target_prepare_dressing" or "target_prepare_cancel" or "target_prepare_closed");
        if (command == "target_prepare_bandage") right.bleedingStopTime = bleed;
        state.SetFracture(TraumaState.RArm, command == "target_prepare_splint");
        if (command == "target_prepare_blood") patient.characterData.characterStatusData.bloodVolume = BloodState.MaxBlood * 0.75f;
        return ObserveTarget(patient);
    }

    private static void MoveIntoTreatmentRange(HumanCharacterController player, HumanCharacterController remote)
    {
        Vector2 offset = player.transform.position - remote.transform.position;
        float preferredRange = CompanionTreatment.Range * 0.75f;
        if (offset.sqrMagnitude > preferredRange * preferredRange)
            player.TeleportTo((Vector2)remote.transform.position + offset.normalized * (CompanionTreatment.Range / 3f));
    }

    private static object ObserveTarget(HumanCharacterController patient)
    {
        var right = Arm(patient);
        var left = patient.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.LArm);
        var trauma = TraumaState.For(patient).Parts[TraumaState.RArm];
        return new
        {
            passed = true, character = patient.characterData.characterId,
            heavy = trauma.HeavyBleed, fracture = trauma.Fracture, bandage = right.bandageData?.itemId,
            hp = right.hp, maxHp = right.maxHP, leftBleeding = left.isBleeding,
            blood = patient.characterData.characterStatusData.bloodVolume,
            treatments = _appliedTreatments, droppedReceipts = _droppedReceipts,
        };
    }

    private static bool DropReceipt(CoopTreatmentTransport.Packet packet)
    {
        if ((!_dropReceipt && !_dropAllReceipts) || packet.Type != CoopTreatmentTransport.Message.Receipt) return true;
        _dropReceipt = false;
        _droppedReceipts++;
        if (_dropAllReceipts) GameTestBridge.MarkRestartCheckpoint();
        CoopTreatment.Reset();
        return false;
    }

    private static object ObserveResumedMedic(HumanCharacterController player, string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("Expected both medkit serials.");
        var carried = BasicCharacterController.GetAllCarriedItemListById(player.characterData, 221);
        var items = carried == null ? Array.Empty<ItemData>() : carried.ToArray();
        var chosen = items.Where(item => MedItems.GetSerial(item) == args[1]).ToArray();
        var other = items.Where(item => MedItems.GetSerial(item) == args[2]).ToArray();
        bool pending = CoopTreatment.HasReservation(player);
        int? points = chosen.Length == 1 ? MedItems.GetPoints(chosen[0], MedItems.Get(221)) : null;
        int? otherPoints = other.Length == 1 ? MedItems.GetPoints(other[0], MedItems.Get(221)) : null;
        return new { passed = !pending && chosen.Length == 1 && other.Length == 1 && points == 105 && otherPoints == 150,
            character = player.characterData.characterId, pending, chosenCopies = chosen.Length, points, otherPoints };
    }

    private static void ObserveTreatment(HumanCharacterController patient, MedLogic.Result __result)
    {
        if (LocalPlayer.Is(patient) && __result.Used) _appliedTreatments++;
    }

    private static void CloseTestWound(CoopTreatmentTransport.Packet packet)
    {
        if (packet.Type == CoopTreatmentTransport.Message.Reconcile && packet.OriginWorld == PreviousWorld)
            _lastReconcile = packet;
        if (!_closeWoundBeforeApply || packet.Type != CoopTreatmentTransport.Message.Treat ||
            LocalPlayer.Alive() is not { } patient) return;
        _closeWoundBeforeApply = false;
        Trauma.Conditions.HeavyBleedCondition.SetActive(TraumaState.For(patient), TraumaState.RArm, Arm(patient), false);
    }

    private object PrepareForeignReservation(HumanCharacterController player)
    {
        TryGetPlayers(out _, out int remoteId);
        string patient = CoopTreatmentTransport.Player(remoteId)?.characterData?.characterId;
        if (string.IsNullOrEmpty(patient)) throw new InvalidOperationException("No remote patient for escrow fixture.");
        var def = MedItems.Get(221);
        var item = ItemManager.instance.GetRandomDataByAttr(ItemManager.instance.GetItemAttrById(221), false);
        MedItems.SetPoints(item, def, 37, player.characterData);
        if (!player.AddItemToCharacter(item)) throw new InvalidOperationException("No space for foreign-world fixture kit.");
        item = MedLogic.FindAvailableItem(player, item, null) ?? throw new InvalidOperationException("Fixture kit was not carried.");
        _foreignSerial = MedItems.GetSerial(item);
        byte[] payload = NetSharedInventory.SerializeItem(item.CopyItemData());
        var journal = CoopJournal.Deserialize(TraumaPersistence.Read(player.characterData, "zzCoopTreatment"));
        var pending = journal.Create(PreviousWorld, patient, TraumaState.RArm, payload, 37);
        if (!MedLogic.ConsumeCarriedItem(player, item)) throw new InvalidOperationException("Could not reserve fixture kit.");
        journal.Add(pending);
        _foreignOperation = pending.Operation;
        if (!TraumaPersistence.Write(player.characterData, journal.Serialize(), "zzCoopTreatment"))
            throw new InvalidOperationException("Could not persist foreign-world fixture.");
        CoopTreatment.Reset();
        return ForeignStatus(player, refunded: false);
    }

    private object ForeignStatus(HumanCharacterController player, bool refunded)
    {
        // Exercise native disk persistence, not only the managed cache.
        CharacterDataManager.instance.SaveCharacterData(player.characterData);
        var saved = CharacterDataManager.instance.LoadCharacterData(player.characterData.characterId);
        var journal = CoopJournal.Deserialize(TraumaPersistence.Read(saved, "zzCoopTreatment"));
        var pending = journal.Find(_foreignOperation);
        var all = BasicCharacterController.GetAllCarriedItemListById(player.characterData, 221);
        var copies = all == null ? Array.Empty<ItemData>() : all.ToArray().Where(item => MedItems.GetSerial(item) == _foreignSerial).ToArray();
        bool retained = pending?.World == PreviousWorld && pending.Points == 37 && pending.Receipt == null;
        bool validRefund = pending == null && copies.Length == 1 && MedItems.GetPoints(copies[0], MedItems.Get(221)) == 37;
        return new { passed = refunded ? validRefund : retained && copies.Length == 0 && !CoopTreatment.HasReservation(player),
            reserved = pending != null, inventoryCopies = copies.Length, points = copies.Length == 1 ? MedItems.GetPoints(copies[0], MedItems.Get(221)) : 37,
            blocksCurrentWorld = CoopTreatment.HasReservation(player) };
    }

    private static object AcknowledgeForeign(HumanCharacterController player)
    {
        var request = _lastReconcile ?? throw new InvalidOperationException("No receipt lookup arrived for the previous-world fixture.");
        var journal = CoopJournal.Deserialize(TraumaPersistence.Read(player.characterData, "zzCoopTreatment"));
        if (!journal.TryGetReceipt(request.OriginWorld, request.FromCharacter, request.Operation, out _))
            journal.RecordReceipt(request.OriginWorld, request.FromCharacter,
                new CoopJournal.TreatmentReceipt(request.Operation, request.Sequence, false, false, null));
        if (!TraumaPersistence.Write(player.characterData, journal.Serialize(), "zzCoopTreatment"))
            throw new InvalidOperationException("Could not persist the negative fixture receipt.");
        CoopTreatment.Reset();
        return new { passed = true, used = false, request.Operation };
    }

    private sealed class TargetedAid
    {
        private readonly HumanCharacterController _medic;
        private readonly ItemData _item;
        private readonly MedItems.Def _def;
        private readonly string _mode;
        private readonly string _serial;
        private readonly string _otherSerial;
        private readonly int? _beforePoints;
        private readonly float _beforeCount;
        private readonly float _until;
        private readonly int _targetId;
        private int _stage = -1;
        internal bool Finished { get; private set; }
        internal string Serial => _serial;

        internal TargetedAid(HumanCharacterController medic, int targetId, string mode, string previousSerial)
        {
            _medic = medic;
            _targetId = targetId;
            _mode = mode;
            _until = Time.realtimeSinceStartup + (mode == "target_restart_medkit" ? 25f : 13f);
            _def = mode switch
            {
                "target_medkit" or "target_reuse_medkit" or "target_restart_medkit" =>
                    MedItems.Available.First(d => d.Kind == MedItems.Kind.Medkit && d.LimbTarget),
                "target_splint" => MedItems.Available.First(d => d.Kind == MedItems.Kind.Splint && d.LimbTarget && d.FailChance == 0f),
                "target_dressing" or "target_cancel" or "target_closed" =>
                    MedItems.Available.First(d => d.Kind == MedItems.Kind.Hemostatic && d.LimbTarget),
                _ => null,
            };
            int id = _def?.Id ?? (mode == "target_blood" ? AidTreatUtil.itemIdBloodBag : AidTreatUtil.itemIdBandage);
            if (mode == "target_reuse_medkit")
            {
                var carried = BasicCharacterController.GetAllCarriedItemListById(medic.characterData, id);
                _item = carried?.ToArray().SingleOrDefault(item => MedItems.GetSerial(item) == previousSerial)
                    ?? throw new InvalidOperationException("The previously used medkit was not returned.");
                // Model the same kit being used locally between two remote treatments.
                _beforePoints = MedItems.GetPoints(_item, _def) - 35;
                if (_beforePoints <= 20) throw new InvalidOperationException("The reused kit cannot cover the wound.");
                MedItems.SetPoints(_item, _def, _beforePoints.Value, medic.characterData);
            }
            else
            {
                _otherSerial = mode is "target_medkit" or "target_restart_medkit" ? MedItems.GetSerial(Add(id, _def.Capacity)) : null;
                _beforePoints = mode is "target_medkit" or "target_restart_medkit" ? _def.Capacity - MedLogic.LightBleedCost : null;
                _item = Add(id, _beforePoints);
            }
            _serial = MedItems.GetSerial(_item);
            _beforeCount = medic.GetTotalItemNumberByID(id);
        }

        internal object Tick()
        {
            try
            {
                if (Time.realtimeSinceStartup >= _until)
                {
                    var target = CoopTreatmentTransport.Player(_targetId);
                    float distance = target != null ? Vector2.Distance(_medic.transform.position, target.transform.position) : -1f;
                    throw new InvalidOperationException($"Targeted treatment timed out in stage {_stage}, distance {distance:0.##}, " +
                        $"scale {Time.timeScale}, action {CharacterActionManager.instance.HasPlayerAction()}, " +
                        $"pending {CoopTreatment.HasReservation(_medic)}, checkpoint {CoopTreatment.CheckpointStatus()}.");
                }

                if (_stage == -1)
                {
                    var target = CoopTreatmentTransport.Player(_targetId);
                    if (!CoopTreatment.CanInspect(_medic, target)) return null;
                    var aid = NetPlayerAid.instance;
                    var kind = AccessTools.Method(typeof(NetPlayerAid), "ComputeInteractKind");
                    if ((int)kind.Invoke(aid, new object[] { target, _targetId }) != PlayerAidInteract.kindTreat)
                        throw new InvalidOperationException("The native Treat interaction is unavailable in range.");
                    AccessTools.Method(typeof(NetPlayerAid), "OpenTreatSelect").Invoke(aid, new object[] { target });
                    _stage = 0;
                    return null;
                }
                if (_stage == 0)
                {
                    if (CompanionHealthPanel.Anatomy == null) return null;
                    if (_mode is "target_dressing" or "target_blood") GameTestBridge.CaptureUi(_mode);
                    if (_mode == "target_blood")
                    {
                        CompanionHealthPanel.Root.Find("Card/Blood").GetComponent<Button>().onClick.Invoke();
                        _stage = 2;
                    }
                    else
                    {
                        CompanionHealthPanel.SelectPart(TraumaState.RArm);
                        _stage = 1;
                    }
                    return null;
                }
                if (_stage == 1)
                {
                    var tools = ToolSelectPanel.instance?.toolSelectData?.toolDataList_topside;
                    if (tools == null) throw new InvalidOperationException("The limb menu did not open.");
                    foreach (var option in tools)
                        if (option?.itemData?.Pointer == _item.Pointer)
                        {
                            option.onSelectToolAction.Invoke(option);
                            _stage = 2;
                            return null;
                        }
                    throw new InvalidOperationException("The selected medicine is missing from the limb menu.");
                }
                if (_stage == 2)
                {
                    if (!CharacterActionManager.instance.HasPlayerAction())
                        throw new InvalidOperationException("The selected medicine did not start the native animation.");
                    GameController.instance.SetTimeScale(1f);
                    if (_mode == "target_cancel") CharacterActionManager.instance.CancelPlayerAction();
                    _stage = 3;
                    return null;
                }
                if (CharacterActionManager.instance.HasPlayerAction()) return null;
                if (_mode == "target_restart_medkit" && CoopTreatment.HasReservation(_medic))
                {
                    if (!CoopTreatment.CheckpointComplete(_medic)) return null;
                    GameTestBridge.MarkRestartCheckpoint();
                    Finished = true;
                    return new { passed = true, pending = true, serial = _serial, otherSerial = _otherSerial,
                        character = _medic.characterData.characterId };
                }
                if (CoopTreatment.HasReservation(_medic)) return null;
                int? remaining = ReadCharges(_serial);
                int? other = ReadCharges(_otherSerial);
                float count = _medic.GetTotalItemNumberByID(_item.itemId);
                Finished = true;
                return new { passed = true, beforeCount = _beforeCount, count, beforePoints = _beforePoints, remaining, other,
                    otherBefore = _otherSerial != null ? _def.Capacity : (int?)null };
            }
            catch
            {
                Finished = true;
                throw;
            }
        }

        private ItemData Add(int id, int? points)
        {
            var manager = ItemManager.instance;
            var item = manager.GetRandomDataByAttr(manager.GetItemAttrById(id), false);
            if (points.HasValue) MedItems.SetPoints(item, _def, points.Value, _medic.characterData);
            if (!_medic.AddItemToCharacter(item)) throw new InvalidOperationException("The medic's inventory is full.");
            return MedLogic.FindAvailableItem(_medic, item, null) ??
                BasicCharacterController.GetAllCarriedItemListById(_medic.characterData, id)[0];
        }

        private int? ReadCharges(string serial)
        {
            if (string.IsNullOrEmpty(serial) || _def?.Kind != MedItems.Kind.Medkit) return null;
            var items = BasicCharacterController.GetAllCarriedItemListById(_medic.characterData, _def.Id);
            foreach (var item in items)
                if (MedItems.GetSerial(item) == serial) return MedItems.GetPoints(item, _def);
            return null;
        }
    }

    internal bool DisconnectIfAided()
    {
        var network = NetworkManager.instance;
        if (!_disconnectWhenAided || network == null ||
            !NetPlayerAid.TryGetAidOnTarget(network.localPlayerId, out _, out int kind, out _) ||
            kind != NetPlayerAid.kindTreat)
            return false;
        _disconnectWhenAided = false;
        network.Shutdown();
        return true;
    }

    private static void ObserveResult(MsgAidResult msg)
    {
        if (msg?.phase == NetPlayerAid.phaseComplete) _completion = msg;
    }

    private static bool ObserveApplication(MsgAidApply msg)
    {
        if (msg?.kind != NetPlayerAid.kindTreat) return true;
        _receivedApplications++;
        return !_skipApply;
    }

    internal void Join()
    {
        string restartProfile = GameTestBridge.RestartProfile;
        NetCharacterSave.selectedProfile = restartProfile ?? "Advanced Medicine Co-op Guest";
        NetCharacterSave.pendingSeedCharacter = restartProfile == null ? NetCharacterSave.CreateNewMpCharacterSeed() : null;
        if (!NetworkManager.EnsureInstance().StartClient("127.0.0.1", _port))
            throw new InvalidOperationException($"The game could not connect to the loopback port {_port}.");
    }

    internal void CompleteStarterKit()
    {
        if (!NetCharacterSave.starterKitPending || !NetworkManager.worldMessagesAllowed ||
            GameInitPanel._instance?.isIniting == true || LocalPlayer.Alive() == null) return;
        var panel = CommonOptionPanel_Opening._instance;
        var choice = panel?.GetComponentInChildren<CommonOptionUI>();
        if (choice != null)
        {
            choice.Select();
            return;
        }
        // A batch-mode process may have no menu row. Invoke the native first option's callback.
        NetCharacterSave.instance?.OnSelectStarterWeapon(default(Il2CppSystem.Int32).BoxIl2CppObject());
        if (!NetCharacterSave.starterKitPending) panel?.ClosePanel();
    }

    internal bool TryGetPlayers(out int local, out int remote)
    {
        local = remote = -1;
        var network = NetworkManager.instance;
        var sync = NetPlayerSync.instance;
        if (network == null || sync == null || LocalPlayer.Alive() == null ||
            !NetworkManager.worldMessagesAllowed || GameInitPanel._instance?.isIniting == true ||
            (IsGuest && NetCharacterSave.starterKitPending))
            return false;
        local = network.localPlayerId;
        foreach (var member in network.members)
        {
            if (member.playerId == local ||
                !sync.TryGetRemoteController(member.playerId, out var controller) || controller == null)
                continue;
            remote = member.playerId;
            return true;
        }
        return false;
    }

    internal object Readiness() => new
    {
        alive = LocalPlayer.Alive() != null, hp = LocalPlayer.Current?.hp,
        messages = NetworkManager.worldMessagesAllowed, init = GameInitPanel._instance?.isIniting,
        timeScale = Time.timeScale, members = NetworkManager.instance?.members?.Count,
        sync = NetPlayerSync.instance != null,
        starterKitPending = NetCharacterSave.starterKitPending,
        peerIds = PeerIds(),
    };

    private static string PeerIds()
    {
        var network = NetworkManager.instance;
        var sync = NetPlayerSync.instance;
        if (network?.members == null || sync == null) return "";
        return string.Join(",", network.members.ToArray().Where(member => member.playerId != network.localPlayerId)
            .Select(member => $"{member.playerId}:{sync.TryGetRemoteController(member.playerId, out var controller) && controller != null}"));
    }
}
