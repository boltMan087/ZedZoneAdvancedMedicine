using System;
using System.IO;
using System.Linq;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;
using HarmonyLib;
using UnityEngine;
using ZedZone.Net;
using static AdvancedMedicine.Items.CoopTreatmentTransport;

namespace AdvancedMedicine.DebugTools;

internal static class ApiCoopNpcScenario
{
    private static bool _patched;
    private static bool _unload;
    private static bool _drop;
    private static int _dropped;
    private static IntPtr _fixtureActor;

    internal static object Run(string command, string directory)
    {
        var player = LocalPlayer.Alive();
        switch (command)
        {
            case "api_coop_npc_spawn":
            case "api_coop_npc_spawn_next":
                Patch();
                return ApiPatientScenario.Spawn(treatment: true, replace: command == "api_coop_npc_spawn_next");
            case "api_coop_npc_wound":
                string fixture = File.ReadAllText(Path.Combine(directory, "api-coop-npc-id.txt"));
                var target = GOAPNPCManager.instance.GetNPCData(fixture).agentCache.humanCharacter;
                _fixtureActor = target.Pointer;
                target.hp = TraumaSystem.MaxHp(target);
                target.characterData.characterStatusData.bloodVolume = BloodState.MaxBlood;
                var body = target.characterData.bodypartsData;
                for (int part = 0; part < CharacterTrauma.Count; part++)
                {
                    var wound = body.GetBodyPartDataByID(part);
                    wound.hp = wound.maxHP;
                    wound.bleedingStopTime = 0f;
                }
                HeavyBleedCondition.SetActive(TraumaState.For(target), TraumaState.LArm,
                    body.GetBodyPartDataByID(TraumaState.LArm), true);
                return new { passed = true, heavy = true, target.hp };
            case "api_coop_npc_unload_next":
                _unload = true;
                return new { passed = true };
            case "api_coop_npc_drop":
                _drop = true;
                return new { passed = true };
            case "api_coop_npc_move":
                var host = Player(HostPlayerId);
                player.TeleportTo((Vector2)host.transform.position);
                return new { passed = true, z = player.characterData.zLevel, hostZ = host.characterData.zLevel };
            case "api_coop_npc_kit":
                var manager = ItemManager.instance;
                var item = manager.GetRandomDataByAttr(manager.GetItemAttrById(221), false);
                MedItems.SetPoints(item, MedItems.Get(221), 137, player.characterData);
                return new { passed = player.AddItemToCharacter(item), serial = MedItems.GetSerial(item) };
            case "api_coop_npc_guest_state":
                var journal = CoopTreatment.NpcJournal(player);
                var pending = journal.PendingOperations.FirstOrDefault(entry => entry.Npc != null && entry.World == WorldId);
                bool committed = CoopTreatment.CheckpointComplete(player);
                if (committed && pending != null) GameTestBridge.MarkRestartCheckpoint();
                string serial = File.ReadAllText(Path.Combine(directory, "api-coop-npc-serial.txt"));
                var kits = BasicCharacterController.GetAllCarriedItemListById(player.characterData, 221);
                var selected = kits?.ToArray().Where(kit => MedItems.GetSerial(kit) == serial).ToArray();
                int? points = selected?.Length == 1 ? MedItems.GetPoints(selected[0], MedItems.Get(221)) : null;
                return new { passed = true, committed, pending = pending?.Operation, copies = selected?.Length ?? 0, points,
                    character = player.characterData.characterId, completed = journal.CompletedNpcs.Count };
            case "api_coop_npc_host_state":
            case "api_coop_npc_host_activate":
                string id = File.ReadAllText(Path.Combine(directory, "api-coop-npc-id.txt"));
                var npcManager = GOAPNPCManager.instance;
                var npc = npcManager.GetNPCData(id);
                if (command == "api_coop_npc_host_activate" && !npcManager.activeNPCs.ContainsKey(id))
                    npcManager.InitNPC(npc);
                var arm = npc.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.LArm);
                var profile = GameDataManager.instance.LoadGameData(WorldId, GameDataManager.autoSaveSlotIndex);
                var stored = profile?.npcList?.ToArray().SingleOrDefault(candidate => candidate.npcGUID == id);
                var persistedTrauma = new CharacterTrauma();
                string marker = stored == null ? null : TraumaPersistence.Read(stored.characterData, Api.SavedNpcTreatment.PropertyKey);
                bool savedTrauma = marker?.Length > 33 && persistedTrauma.Deserialize(marker[33..]);
                var receipts = CoopTreatment.NpcJournal(player).Receipts.Values.Where(receipt => receipt.Npc != null)
                    .Select(receipt => new { receipt.Operation, status = receipt.Npc.Status.ToString(), receipt.Used,
                        receipt.Npc.Revision }).ToArray();
                return new { passed = true, armHp = arm.hp, savedArmHp = stored?.characterData?.bodypartsData?
                    .GetBodyPartDataByID(TraumaState.LArm)?.hp, dropped = _dropped, receipts,
                    heavy = TraumaState.For(npc.characterData).Parts[TraumaState.LArm].HeavyBleed,
                    savedHeavy = savedTrauma ? (bool?)persistedTrauma.Parts[TraumaState.LArm].HeavyBleed : null,
                    character = player.characterData.characterId, active = npcManager.activeNPCs.ContainsKey(id) };
            default:
                throw new ArgumentException("Unknown API co-op NPC test command.");
        }
    }

    private static void Patch()
    {
        if (_patched) return;
        var harmony = new Harmony(Plugin.Guid + ".api-coop-npc-test");
        harmony.Patch(AccessTools.Method(typeof(CoopTreatment), nameof(CoopTreatment.Receive)),
            prefix: new HarmonyMethod(typeof(ApiCoopNpcScenario), nameof(UnloadBeforeApply)));
        harmony.Patch(AccessTools.Method(typeof(CoopTreatmentTransport), nameof(Send)),
            prefix: new HarmonyMethod(typeof(ApiCoopNpcScenario), nameof(DropReceipt)));
        var freeze = new HarmonyMethod(typeof(ApiCoopNpcScenario), nameof(UpdateFixtureHealth));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HumanCharacterController), nameof(HumanCharacterController.OnTimeUpdate)),
            prefix: freeze);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HumanCharacterController), nameof(HumanCharacterController.UpdateStatus)),
            prefix: freeze);
        _patched = true;
    }

    private static bool UpdateFixtureHealth(HumanCharacterController __instance) => __instance.Pointer != _fixtureActor;

    private static void UnloadBeforeApply(Packet packet)
    {
        if (!_unload || packet.Type != Message.NpcTreat) return;
        _unload = false;
        ApiPatientScenario.Unload();
    }

    private static bool DropReceipt(Packet packet)
    {
        if (!_drop || packet.Type != Message.NpcReceipt) return true;
        _dropped++;
        GameTestBridge.MarkRestartCheckpoint(allowNpcVerificationStamp: true);
        return false;
    }
}
