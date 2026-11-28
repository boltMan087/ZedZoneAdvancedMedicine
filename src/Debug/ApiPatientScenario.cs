using System;
using System.IO;
using AdvancedMedicine.Api;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Trauma;
using HarmonyLib;

namespace AdvancedMedicine.DebugTools;

internal static class ApiPatientScenario
{
    private static string _npcId;
    private static bool _holdOffline;
    private static bool _treatmentFixture;
    private static bool _patched;
    private const string FixtureName = "AM Test Registry Patient";

    internal static object Spawn(bool treatment = false, bool replace = false)
    {
        if (_npcId != null && !replace) throw new InvalidOperationException("The registry fixture already exists.");
        if (!_patched)
        {
            new Harmony(Plugin.Guid + ".registry-test").Patch(
                AccessTools.DeclaredMethod(typeof(GOAPNPCManager), "ShouldActivate") ??
                    throw new MissingMethodException("GOAPNPCManager.ShouldActivate"),
                prefix: new HarmonyMethod(typeof(ApiPatientScenario), nameof(HoldOffline)));
            _patched = true;
        }
        _holdOffline = false;
        var npc = TestMode.SpawnTestAlly(selfTreatment: false, automated: true)
            ?? throw new InvalidOperationException("Could not create a native registry fixture.");
        _npcId = npc.npcGUID;
        _treatmentFixture = treatment;
        var actor = npc.agentCache.humanCharacter;
        npc.characterData.characterName = FixtureName;
        actor.characterData.characterName = FixtureName;
        var arm = actor.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.LArm);
        arm.hp = treatment ? arm.maxHP - 5f : arm.maxHP * .75f;
        if (treatment)
        {
            npc.agentCache.enabled = false;
        }
        TraumaState.For(actor).SetFracture(TraumaState.LArm, true);
        var patientId = new GameNpcPatients(GameController.instance.gameData.id).CreateId(Guid.Parse(_npcId));
        return new { passed = true, expectedLeftArmHp = arm.hp, npcId = _npcId, patientId };
    }

    internal static object WoundTreatmentFixture()
    {
        var npc = GOAPNPCManager.instance.GetNPCData(_npcId);
        var actor = npc.agentCache.humanCharacter;
        var arm = actor.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.LArm);
        arm.hp = arm.maxHP - 5f;
        arm.bleedingStopTime = 0f;
        actor.hp = TraumaSystem.MaxHp(actor) - 30f;
        TraumaState.For(actor).SetFracture(TraumaState.LArm, true);
        return new { passed = true, armHp = arm.hp, actor.hp };
    }

    private static bool HoldOffline(GOAPNPCData __0, ref bool __result)
    {
        if (!_holdOffline || __0?.npcGUID != _npcId) return true;
        __result = false;
        return false;
    }

    internal static object Unload()
    {
        var manager = GOAPNPCManager.instance;
        var npc = manager.GetNPCData(_npcId) ?? throw new InvalidOperationException("No registry NPC to unload.");
        _holdOffline = true;
        manager.DespawnNPCInstance(_npcId);
        return new { passed = !manager.activeNPCs.ContainsKey(_npcId) && manager.GetNPCData(_npcId)?.Pointer == npc.Pointer };
    }

    internal static object Reload()
    {
        var manager = GOAPNPCManager.instance;
        var npc = manager.GetNPCData(_npcId) ?? throw new InvalidOperationException("No registry NPC to reload.");
        _holdOffline = false;
        manager.InitNPC(npc);
        if (_treatmentFixture && npc.agentCache != null) npc.agentCache.enabled = false;
        return new
        {
            passed = manager.activeNPCs.TryGetValue(_npcId, out var agent) && agent != null,
            nativeName = npc.agentCache?.humanCharacter?.characterData?.characterName,
            characterId = npc.characterData.characterId,
        };
    }

    internal static object InspectTreatment(string directory, bool activate)
    {
        string npcId = File.ReadAllText(Path.Combine(directory, "api-npc-id.txt"));
        string serial = File.ReadAllText(Path.Combine(directory, "api-npc-kit.txt"));
        var manager = GOAPNPCManager.instance;
        var npc = manager.GetNPCData(npcId) ?? throw new InvalidOperationException("No native NPC for the treatment fixture.");
        if (activate && !manager.activeNPCs.ContainsKey(npcId)) manager.InitNPC(npc);
        if (activate && npc.agentCache != null) npc.agentCache.enabled = false;
        var actor = npc.agentCache?.humanCharacter ?? throw new InvalidOperationException("The fixture NPC is inactive.");
        var worldId = GameController.instance.gameData.id;
        var save = GameDataManager.instance.LoadGameData(worldId, GameDataManager.autoSaveSlotIndex);
        CharacterData saved = null;
        if (save?.npcList != null)
            foreach (var candidate in save.npcList)
                if (candidate?.npcGUID == npcId) { saved = candidate.characterData; break; }
        if (saved == null) throw new InvalidOperationException("The slot has no native copy of the treatment NPC.");
        var operations = GameMedkitSave.Read(save.playerData, worldId)?.Operations;
        long? revision = operations?.Length > 0 ? operations[^1].Receipt.ResultRevision : null;
        var patientId = new GameNpcPatients(worldId).CreateId(Guid.Parse(npcId));
        var world = MedicineConnection.Instance.Current?.World;
        return new
        {
            passed = true, liveHp = ArmHp(actor.characterData), savedHp = ArmHp(saved),
            savedGlobalHp = saved.characterStatusData.hp,
            livePoints = Points(LocalPlayer.Alive().characterData), savedPoints = Points(save.playerData),
            receiptRevision = revision, marker = TraumaPersistence.Read(saved, SavedNpcTreatment.PropertyKey),
            failedAttempts = ApiMedkitCheckpointScenario.FailedAttempts,
            name = actor.characterData.characterName, actor.hp, actor.deadFlag, actor.isActiveAndEnabled,
            sharedData = actor.characterData.Pointer == npc.characterData.Pointer,
            registered = manager.activeNPCs.ContainsKey(npcId), publicStatus = world?.Get(patientId).Status.ToString(),
        };

        float ArmHp(CharacterData data) => data.bodypartsData.GetBodyPartDataByID(TraumaState.LArm).hp;
        int Points(CharacterData data)
        {
            var kits = BasicCharacterController.GetAllCarriedItemListById(data, 221);
            foreach (var item in kits)
                if (Items.MedItems.GetSerial(item) == serial) return int.Parse(item.GetProperty("zzMedPts"));
            throw new InvalidOperationException("The fixture medkit is missing.");
        }
    }
}
