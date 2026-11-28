using System;
using System.Linq;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using UnityEngine;

namespace AdvancedMedicine.DebugTools;

// Scene staging is restricted to the opt-in bridge and its disposable save profile.
internal static class ShowcaseScenario
{
    private static bool _prepared;
    private static GOAPNPCData _ally;
    private static GameObject _bench;

    internal static object Run(string name)
    {
        var player = LocalPlayer.Alive() ?? throw new InvalidOperationException("No local player.");
        if (!_prepared)
        {
            foreach (var def in MedItems.Available)
            {
                var item = ItemManager.instance.GetRandomDataByAttr(ItemManager.instance.GetItemAttrById(def.Id), false);
                if (def.Capacity > 0) MedItems.SetPoints(item, def, def.Capacity, player.characterData);
                player.AddItemToCharacter(item);
            }
            for (int part = 0; part < TraumaState.Count; part++)
            {
                var body = player.characterData.bodypartsData.GetBodyPartDataByID(part);
                body.hp = body.maxHP * (part < 2 ? 0.85f : 0.55f);
                body.bleedingStopTime = 0f;
            }
            _prepared = true;
        }
        ToolSelectPanel.instance?.ClosePanel(false);
        CompanionHealthPanel.Close();
        if (name != "showcase_bench")
        {
            CraftPanel.instance?.ClosePanel();
            PlayerPanel.CloseAllInventoryUI();
        }
        GameController.instance.SetTimeScale(0f);
        switch (name)
        {
            case "showcase_inventory":
                PlayerPanel.instance.OpenPanel();
                ShowParents(PlayerPanel.instance.transform);
                GameController.instance.RefreshInventoryPanels();
                break;
            case "showcase_silhouette":
                PlayerPanel.instance.OpenPanel();
                ShowParents(PlayerPanel.instance.transform);
                foreach (var part in PlayerPanel.instance.bodyPartsPanel.bodyPartUIAry)
                    if (part.bodyPartId == TraumaState.RArm) part.OnPointerClick(null);
                break;
            case "showcase_ally":
            case "showcase_ally_menu":
                if (_ally == null)
                {
                    _ally = TestMode.SpawnTestAlly(selfTreatment: false, automated: true);
                    if (_ally == null) throw new InvalidOperationException("No test ally.");
                    _ally.agentCache.enabled = false;
                    var patient = _ally.agentCache.humanCharacter;
                    patient.characterData.characterName = "Andrew";
                    var arm = patient.characterData.bodypartsData.GetBodyPartDataByID(TraumaState.RArm);
                    arm.hp = arm.maxHP * 0.4f;
                    arm.bleedingStopTime = GameController.instance.gameData.inGameTime + 600f;
                }
                if (!CompanionHealthPanel.TryOpen(player, _ally.agentCache.humanCharacter, () => { }))
                    throw new InvalidOperationException("The ally health panel could not open.");
                if (name == "showcase_ally_menu") CompanionHealthPanel.SelectPart(TraumaState.RArm);
                break;
            case "showcase_bench":
                var native = UnityEngine.Object.FindObjectsOfType<TerrainObject_Furniture_Workbench>()
                    .FirstOrDefault(x => x.craftPlatform == CraftPlatform.MedicineBench);
                if (native != null)
                {
                    player.TeleportTo((Vector2)native.transform.position + Vector2.down);
                    _bench = native.gameObject;
                }
                else
                {
                    _bench = new GameObject("AM_ShowcaseBench");
                    _bench.transform.position = player.transform.position;
                    var station = _bench.AddComponent<TerrainObject_Furniture_Workbench>();
                    station.craftPlatform = CraftPlatform.MedicineBench;
                    station.objectData = new TerrainObjectData { craftFinishFlag = true, standVz = player.standVz };
                }
                CraftPanel.instance.OpenPanel(CraftPlatform.MedicineBench, _bench);
                ShowParents(CraftPanel.instance.transform);
                var recipe = ItemManager.instance.GetItemAttrById(777009)?.recipeDataAry;
                if (recipe?.Length > 0) CraftPanel.instance.OpenCraftDetail(recipe[0]);
                GameController.instance.SetTimeScale(1f);
                break;
            case "showcase_hotbar":
                var kit = ItemUiPatches.BestCarriedItem(player, 777004);
                ShortcutUI slot = null;
                for (int index = 0; index < ShortcutPanel.instance.grid.transform.childCount; index++)
                {
                    var candidate = ShortcutPanel.instance.grid.transform.GetChild(index).GetComponent<ShortcutUI>();
                    if (candidate == null || candidate.TryCast<ShortcutUI_WeaponSlot>() != null) continue;
                    slot = candidate;
                    break;
                }
                if (slot == null) throw new InvalidOperationException("No medical shortcut slot.");
                if (kit == null) throw new InvalidOperationException("No military kit in inventory.");
                slot.SetShortcut(kit);
                GameController.instance.SetTimeScale(1f);
                return new { passed = true, key = slot.shortcutData.shotcutIndex + 1, item = slot.shortcutData.id };
            default: throw new ArgumentException("Unknown showcase scene.");
        }
        return new { passed = true, scene = name, x = player.transform.position.x, y = player.transform.position.y };
    }

    private static void ShowParents(Transform view)
    {
        for (var current = view; current != null; current = current.parent)
        {
            current.gameObject.SetActive(true);
            if (current.GetComponent<Canvas>() != null) break;
        }
    }
}
