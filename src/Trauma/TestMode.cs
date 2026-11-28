using System;
using HarmonyLib;
using UnityEngine;

namespace AdvancedMedicine.Trauma;

/// <summary>
/// Тестовый режим: попадания и травмы работают как обычно, но персонаж не умирает.
/// Общий HP доливается до максимума перед каждым ударом, а смертельные события
/// только пишутся в лог (WOULD DIE).
/// Управляется командами консоли (`): zz god | zz heal | zz med | zz ally | zz dump | zz status.
/// </summary>
internal static class TestMode
{
    public static bool On;
    private static HumanCharacterController _testAlly;
    private static float _woundAt;
    private static bool _selfTreatment;

    public static void TickAllyWound()
    {
        if (_testAlly == null || Time.unscaledTime < _woundAt) return;
        var ally = _testAlly;
        _testAlly = null;
        var arm = ally.characterData?.bodypartsData?.GetBodyPartDataByID(TraumaState.RArm);
        var gameData = GameController.instance?.gameData;
        if (arm == null || arm.maxHP <= 0f || gameData == null || ally.hp <= 0f)
        {
            Plugin.Logger.LogWarning("[Test] zz ally: could not wound the initialized NPC");
            return;
        }

        arm.hp = arm.maxHP * 0.5f;
        arm.bleedingStopTime = gameData.inGameTime + 300f;
        if (_selfTreatment) ally.hp *= 0.5f;
        Plugin.Logger.LogInfo($"[Test] ally wound ready: {ally.characterData.characterName}, RArm " +
                              $"hp={arm.hp:0.##}/{arm.maxHP:0.##}, bleeding={arm.isBleeding}, " +
                              $"bleedingUntil={arm.bleedingStopTime:0.##}");
        Plugin.Logger.LogInfo($"[Test] ally arms: {Patch_AllyBandageDiagnostics.DescribeArms(ally.characterData)}");
    }

    public static void Toggle()
    {
        On = !On;
        Plugin.Logger.LogInfo($"[Test] god mode {(On ? "ON" : "OFF")}");
        if (On) GiveMedicalKit();
    }

    /// <summary>
    /// Выдаёт все медицинские предметы игры (бинты, аптечки, всё со stopBleeding/healAllInjuries/кровью)
    /// через ванильную команду additem. Список пишется в лог.
    /// </summary>
    public static void GiveMedicalKit()
    {
        try
        {
            var im = ItemManager.instance;
            var console = CommandLineManager.instance;
            if (im == null || console == null || im.itemAttrDic == null)
            {
                Plugin.Logger.LogWarning("[Test] medkit: ItemManager/CommandLineManager not ready (зайди в мир)");
                return;
            }

            var ids = new System.Collections.Generic.List<int>();
            foreach (var kv in im.itemAttrDic)
            {
                var attr = kv.Value;
                if (attr == null || attr.hiddenItem || attr.isMissingMod) continue;
                int id = kv.Key;
                bool med = false;
                try { med = AidTreatUtil.IsBandageItem(id) || AidTreatUtil.IsMedicalConsumable(id); } catch { }
                var food = attr.TryCast<ItemAttr_Food>();
                if (food != null && (food.stopBleeding || food.healAllInjuries || food.bloodVolumeRecover > 0f)) med = true;
                if (TraumaSystem.IsPainkiller(attr)) med = true;
                if (!med) continue;
                ids.Add(id);
                Plugin.Logger.LogInfo($"[Test] medkit item {id} '{attr.itemName}' bandage={SafeBandage(id)} " +
                                      (food != null ? $"stopBleeding={food.stopBleeding} healAll={food.healAllInjuries} blood={food.bloodVolumeRecover:0}" : ""));
                if (ids.Count >= 30) break;
            }

            // Предметы мода: по 3 жгута/шины/обезбола, по 1 аптечке каждого вида
            if (!Items.MedItems.Registered) Items.MedItems.RegisterAll();
            foreach (var def in Items.MedItems.Available)
            {
                ids.Remove(def.Id);
                int n = def.Kind == Items.MedItems.Kind.Medkit ? 1 : 3;
                for (int k = 0; k < n; k++) console.ExecuteCommandLine($"additem {def.Id}");
            }

            foreach (int id in ids)
                for (int n = 0; n < 2; n++)
                    console.ExecuteCommandLine($"additem {id}");
            Plugin.Logger.LogInfo($"[Test] medkit: gave {ids.Count} item types x2");
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Test] medkit {e}"); }
    }

    private static bool SafeBandage(int id)
    {
        try { return AidTreatUtil.IsBandageItem(id); } catch { return false; }
    }

    public static GOAPNPCData SpawnTestAlly(bool selfTreatment, bool automated = false)
    {
        if (_testAlly != null)
        {
            Plugin.Logger.LogWarning("[Test] zz ally: the previous NPC is still initializing");
            return null;
        }
        var player = LocalPlayer.Alive();
        var world = InGameController.instance;
        var manager = GOAPNPCManager.instance;
        var game = GameController.instance;
        var gameData = game?.gameData;
        var map = MapController.instance;
        var itemManager = ItemManager.instance;
        if (Items.NpcLoot.IsClient() || player == null || world == null || manager == null ||
            gameData == null || map == null || itemManager == null)
        {
            Plugin.Logger.LogWarning("[Test] zz ally requires a loaded world on the host");
            return null;
        }

        GOAPNPCData npc = null;
        bool joined = false;
        bool ready = false;
        try
        {
            // AddNPC can evict existing world NPCs if either population limit is exceeded.
            int civilians = 0;
            int bandits = 0;
            if (gameData.npcList != null)
                foreach (var existing in gameData.npcList)
                {
                    if (existing == null) continue;
                    if (existing.isBandit) bandits++;
                    else civilians++;
                }
            if (civilians >= GOAPNPCManager.maxNPCNumber || bandits > GOAPNPCManager.maxBanditNumber)
            {
                Plugin.Logger.LogWarning("[Test] zz ally: the world NPC limit has been reached");
                return null;
            }

            var data = world.GenerateRandomHumanCharacterData();
            data.characterName = "AM Test Ally";
            data.characterPosition = (automated ? (Vector2)player.transform.position : (Vector2)game.playerWorldPosition)
                + new Vector2(1.25f, 0f);
            data.zLevel = map.currentZLevel;
            npc = new GOAPNPCData
            {
                npcGUID = Guid.NewGuid().ToString(),
                characterData = data,
            };
            manager.AddNPC(npc);
            if (manager.GetNPCData(npc.npcGUID)?.Pointer != npc.Pointer ||
                !player.characterData.AddTeamNPC(npc))
            {
                Plugin.Logger.LogWarning("[Test] zz ally: could not add the NPC to the team");
                return null;
            }

            joined = true;
            // The test target is already placed beside the player on the active layer.
            // InitNPCNow adds the world-streaming proximity gate before calling InitNPC.
            manager.InitNPC(npc);
            var agent = npc.agentCache;
            var ally = agent?.humanCharacter ?? agent?.GetComponent<HumanCharacterController>();
            if (ally == null)
            {
                Plugin.Logger.LogWarning($"[Test] zz ally: no human controller after InitNPC (agent={agent != null}, " +
                                         $"attr={data.characterAttrId}, position={data.characterPosition}, layer={data.zLevel})");
                return null;
            }

            var allyData = ally.characterData ?? npc.characterData;
            var arm = allyData?.bodypartsData?.GetBodyPartDataByID(TraumaState.RArm);
            if (arm == null || arm.maxHP <= 0f)
            {
                Plugin.Logger.LogWarning("[Test] zz ally: spawned human has no valid right arm");
                return null;
            }

            foreach (var item in Items.NpcLoot.CarriedMedicine(allyData))
            {
                var inventory = BasicCharacterController.FindCarriedOwnerInventoryData(allyData, item);
                if (inventory?.RemoveItem(item) != true)
                {
                    Plugin.Logger.LogWarning("[Test] zz ally: could not clear random medicine from the test NPC");
                    return null;
                }
            }

            if (!automated)
            {
                int itemId = selfTreatment ? 777010 : 220;
                var attr = itemManager.GetItemAttrById(itemId);
                var medicine = attr != null ? itemManager.GetRandomDataByAttr(attr, false) : null;
                var owner = selfTreatment ? ally : player;
                if (medicine == null || !owner.AddItemToCharacter(medicine))
                {
                    Plugin.Logger.LogWarning($"[Test] zz ally: could not supply item {itemId}");
                    return null;
                }

                _testAlly = ally;
                _selfTreatment = selfTreatment;
                _woundAt = Time.unscaledTime + 0.5f;
                player.characterData.currency += 1000f;
                Plugin.Logger.LogInfo($"[Test] spawned {allyData.characterName} ({npc.npcGUID}): right-arm wound scheduled, " +
                                      $"item {itemId} given to {(selfTreatment ? "ally" : "player")}, player currency +1000");
            }
            ready = true;
            return npc;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"[Test] zz ally: {e}");
            return null;
        }
        finally
        {
            if (!ready && npc != null)
            {
                try
                {
                    if (joined) player.characterData.RemoveTeamNPC(npc);
                    if (manager.GetNPCData(npc.npcGUID)?.Pointer == npc.Pointer) manager.RemoveNPC(npc.npcGUID);
                }
                catch (Exception e) { Plugin.Logger.LogError($"[Test] zz ally cleanup: {e}"); }
            }
        }
    }

    public static void HealEverything()
    {
        var c = LocalPlayer.Alive();
        TraumaState.Reset();
        if (c == null) return;
        var data = c.characterData?.bodypartsData;
        if (data != null)
            for (int i = 0; i < TraumaState.Count; i++)
            {
                var d = data.GetBodyPartDataByID(i);
                if (d != null) d.hp = d.maxHP;
            }
        c.hp = Mathf.Max(c.hp, TraumaSystem.MaxHp(c));
        Plugin.Logger.LogInfo("[Test] healed all parts and trauma");
    }

    public static void PrintStatus()
    {
        var c = LocalPlayer.Alive();
        Plugin.Logger.LogInfo($"[Test] status god={On} hp={(c != null ? c.hp : 0):0} maxHP={(c != null ? c.maxHP : 0):0} FullHP={(c != null ? c.FullHP : 0):0} " +
                              (TraumaSystem.HudText()?.Replace('\n', ';') ?? "no trauma"));
    }

    /// <summary>Перед ударом поднимаем HP до максимума, чтобы ванильный урон не убил.</summary>
    public static void BeforeHit(HumanCharacterController c)
    {
        if (On) c.hp = Mathf.Max(c.hp, TraumaSystem.MaxHp(c));
    }
}

/// <summary>Команды тестового режима в консоли игры.</summary>
[HarmonyPatch(typeof(CommandLineManager), nameof(CommandLineManager.ExecuteCommandLine))]
internal static class Patch_ConsoleCommands
{
    static bool Prefix(string str)
    {
        if (string.IsNullOrWhiteSpace(str) || !TraumaConfig.EnableTestTools.Value) return true;
        var parts = str.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!parts[0].Equals("zz", StringComparison.OrdinalIgnoreCase)) return true;

        string cmd = parts.Length > 1 ? parts[1].ToLowerInvariant() : "status";
        switch (cmd)
        {
            case "god": TestMode.Toggle(); break;
            case "heal": TestMode.HealEverything(); break;
            case "med": TestMode.GiveMedicalKit(); break;
            case "ally":
                if (parts.Length == 2) TestMode.SpawnTestAlly(false);
                else if (parts.Length == 3 && parts[2].Equals("self", StringComparison.OrdinalIgnoreCase))
                    TestMode.SpawnTestAlly(true);
                else Plugin.Logger.LogWarning("[Test] usage: zz ally [self]");
                break;
            case "dump": DebugTools.DataDump.DumpAll(); break;
            default: TestMode.PrintStatus(); break;
        }
        return false; // не отдаём команду игре
    }
}
