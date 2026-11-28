using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using UnityEngine;

namespace AdvancedMedicine.DebugTools;

/// <summary>
/// Выгрузка игровых данных для аудита баланса: перки, навыки, узлы дерева навыков, константы здоровья
/// и текущие характеристики игрока. Пишет в BepInEx/advmed_dump_*.txt.
/// Статические данные — один раз после старта, данные игрока — один раз после входа в мир (и по "zz dump").
/// </summary>
internal static class DataDump
{
    private static bool _staticDone, _playerDone;
    private static float _nextTry;

    public static void Tick()
    {
        if (Time.unscaledTime < _nextTry) return;
        _nextTry = Time.unscaledTime + 3f;
        if (!_staticDone) TryStatic();
        if (!_playerDone && LocalPlayer.Alive() != null)
        {
            DumpPlayer();
            _playerDone = true;
            Plugin.Logger.LogInfo("[Balance] " + Trauma.Balance.Describe());
        }
    }

    public static void DumpAll()
    {
        _staticDone = false;
        TryStatic();
        DumpPlayer();
    }

    private static string T(int id)
    {
        try { return id > 0 ? TextManager.instance?.GetText(id) : null; } catch { return null; }
    }

    private static readonly string[] HealthWords =
    {
        "hp", "health", "bleed", "blood", "limb", "bodypart", "injur", "wound", "recover", "heal",
        "bandage", "firstaid", "medic", "constitution", "regen", "damage", "downed", "revive", "aid",
    };

    /// <summary>Все простые свойства interop-объекта с непустыми значениями.</summary>
    private static string Props(object o, bool onlyNonDefault = true, Func<string, bool> filter = null)
    {
        if (o == null) return "null";
        var sb = new StringBuilder();
        foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
            var t = p.PropertyType;
            if (!(t.IsPrimitive || t == typeof(string) || t.IsEnum)) continue;
            if (filter != null && !filter(p.Name)) continue;
            object v;
            try { v = p.GetValue(o); } catch { continue; }
            if (onlyNonDefault && (v == null || v.Equals(0) || v.Equals(0f) || v.Equals(false) || (v is string s && s.Length == 0))) continue;
            sb.Append(p.Name).Append('=').Append(v is float f ? f.ToString("0.####") : v).Append("; ");
        }
        return sb.ToString();
    }

    private static void Write(string name, string text)
    {
        string path = Path.Combine(Paths.BepInExRootPath, $"advmed_dump_{name}.txt");
        File.WriteAllText(path, text, Encoding.UTF8);
        Plugin.Logger.LogInfo($"[Dump] wrote {path} ({text.Length} chars)");
    }

    private static void TryStatic()
    {
        try
        {
            if (CharacterPerkAttrManager.instance == null || SkillTreeNodeManager.instance == null || TextManager.instance == null) return;
            var sb = new StringBuilder();

            sb.AppendLine("===== PERKS (CharacterPerkAttrManager.perkList) =====");
            foreach (var p in CharacterPerkAttrManager.instance.perkList)
                sb.AppendLine($"[perk {p.perkId}] {T(p.perkTextId)} | {T(p.perkTextId + 1)} || {Props(p)}");

            sb.AppendLine().AppendLine("===== SKILLS (CharacterSkillAttrManager.skillList) =====");
            var sm = CharacterSkillAttrManager.instance;
            if (sm?.skillList != null)
                foreach (var s in sm.skillList)
                {
                    string perks = s.perkUnloadAry != null ? string.Join(",", s.perkUnloadAry.ToArray()) : "";
                    sb.AppendLine($"[skill {s.skillID}] {T(s.skillNameTextID)} | {T(s.skillDescriptionTextID)} | maxLevel={s.maxLevel} perksByLevel=[{perks}]");
                }

            sb.AppendLine().AppendLine("===== SKILL TREE (SkillTreeNodeManager.skillTreeNodeDic) =====");
            foreach (var kv in SkillTreeNodeManager.instance.skillTreeNodeDic)
            {
                int lvl = 0;
                foreach (var n in kv.Value)
                {
                    lvl++;
                    string full = null;
                    try { full = SkillTreeNodeManager.instance.GetFullDescriptionString(n.skillTreeNodeID); } catch { }
                    sb.AppendLine($"[node {kv.Key} lvl{lvl}] cat={n.skillCategory} parent={n.parentSkillTreeNodeID} " +
                                  $"name='{n.skillNameString}' effect='{n.skillEffectString}' desc='{n.skillDescriptionString}' " +
                                  $"bonus S{n.strengthBonus}/A{n.agilityBonus}/C{n.constitutionBonus} active={n.isActiveSkill} hidden={n.isHiddenSkill} dev={n.inDevelopment}");
                    if (!string.IsNullOrEmpty(full)) sb.AppendLine("    full: " + full.Replace("\n", " / "));
                }
            }

            sb.AppendLine().AppendLine("===== GameConfigs (health-related statics) =====");
            foreach (var p in typeof(GameConfigs).GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                string n = p.Name.ToLowerInvariant();
                if (!HealthWords.Any(w => n.Contains(w))) continue;
                try
                {
                    object v = p.GetValue(null);
                    if (v is Il2CppSystem.Object io && p.PropertyType.Name.Contains("Array"))
                        v = string.Join(",", ((System.Collections.IEnumerable)v).Cast<object>());
                    sb.AppendLine($"{p.Name} = {v}");
                }
                catch { }
            }

            sb.AppendLine().AppendLine("===== CharacterStatusData statics =====");
            sb.AppendLine($"maxBloodVolume={CharacterStatusData.maxBloodVolume} deadBloodVolume={CharacterStatusData.deadBloodVolume}");

            Write("static", sb.ToString());
            DumpItems();
            _staticDone = true;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Dump] static: {e.Message}"); _staticDone = true; }
    }

    /// <summary>Все предметы: id, тип, название, редкость, медицинские флаги и рецепты крафта.</summary>
    private static void DumpItems()
    {
        try
        {
            var im = ItemManager.instance;
            if (im?.itemAttrDic == null) return;
            var sb = new StringBuilder();
            var ids = new System.Collections.Generic.List<int>();
            foreach (var kv in im.itemAttrDic) ids.Add(kv.Key);
            ids.Sort();
            foreach (int id in ids)
            {
                var a = im.itemAttrDic[id];
                if (a == null) continue;
                string name = a.itemName_Runtime;
                if (string.IsNullOrEmpty(name)) name = a.modLocaleName;
                if (string.IsNullOrEmpty(name)) name = a.itemName;
                sb.Append($"[{id}] {a.itemType}/{a.toolType} '{name}' raw='{a.itemName}' rar={a.itemRarity:0.###} room={a.generateItemInRoom} field={a.generateItemInField} stack={a.stackNumber} w={a.weight:0.##} hidden={a.hiddenItem} unlock={a.unlockByDefault}");
                var f = a.TryCast<ItemAttr_Food>();
                if (f != null)
                    sb.Append($" | food hp={f.hp:0} hunger={f.hunger:0} thirst={f.thirst:0} stopBleed={f.stopBleeding} healAll={f.healAllInjuries} blood={f.bloodVolumeRecover:0} addiction={f.addiction:0.##} sanity={f.sanity:0}");
                if (a.recipeDataAry != null)
                    foreach (var r in a.recipeDataAry)
                    {
                        if (r == null) continue;
                        var parts = new System.Collections.Generic.List<string>();
                        if (r.recipeItems != null) foreach (var ri in r.recipeItems) parts.Add($"{ri.itemId}x{ri.itemNumber:0.##}");
                        sb.Append($"\n    recipe: [{string.Join(", ", parts)}] -> x{r.outputItemNumber} platform={r.craftPlatform} tool={r.toolType} time={r.craftTime:0.##} diff={r.craftDifficultyLevel}");
                    }
                sb.AppendLine();
            }
            sb.AppendLine().AppendLine("== GameConfigs.medicalLootItemIds ==");
            if (GameConfigs.medicalLootItemIds != null) sb.AppendLine(string.Join(",", GameConfigs.medicalLootItemIds.ToArray()));
            sb.AppendLine("== GOAPAgent.healingItemIDs ==");
            if (GOAPAgent.healingItemIDs != null) foreach (int i in GOAPAgent.healingItemIDs) sb.Append(i).Append(',');
            sb.AppendLine().AppendLine("== GOAPAgent.staminaItemIDs ==");
            if (GOAPAgent.staminaItemIDs != null) foreach (int i in GOAPAgent.staminaItemIDs) sb.Append(i).Append(',');
            Write("items", sb.ToString());
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Dump] items: {e}"); }
    }

    private static void DumpPlayer()
    {
        try
        {
            var c = LocalPlayer.Alive();
            if (c == null) return;
            var cd = c.characterData;
            var sb = new StringBuilder();
            sb.AppendLine($"hp={c.hp:0.#} maxHP(field)={c.maxHP:0.#} FullHP={c.FullHP:0.#} statusMaxhp={cd.characterStatusData?.maxhp:0.#}");
            try { sb.AppendLine($"GetMaxHPBalanceFloat={cd.GetMaxHPBalanceFloat():0.###} Rebase={cd.GetMaxHPBalanceRebaseFloat():0.###}"); } catch { }
            sb.AppendLine($"hpRecoverScale={c.hpRecoverScale:0.###}");
            sb.AppendLine();
            sb.AppendLine("== CharacterData (all non-default simple values) ==");
            sb.AppendLine(Props(cd).Replace("; ", "\n"));
            sb.AppendLine("== CharacterStatusData ==");
            sb.AppendLine(Props(cd.characterStatusData).Replace("; ", "\n"));
            sb.AppendLine("== Body parts ==");
            var bp = cd.bodypartsData;
            for (int i = 0; i < 6; i++)
            {
                var d = bp?.GetBodyPartDataByID(i);
                if (d != null) sb.AppendLine($"{LocalPlayer.PartName(i)}: hp={d.hp:0.#} max={d.maxHP:0.#} default={d.defaultHP:0.#}");
            }
            sb.AppendLine("== Perks owned ==");
            if (cd.perkList != null)
                foreach (int id in cd.perkList)
                {
                    var p = CharacterPerkAttrManager.instance?.GetPerkByID(id);
                    sb.AppendLine($"{id} {(p != null ? T(p.perkTextId) : "?")}");
                }
            sb.AppendLine("== Skills ==");
            if (cd.skillDataList != null)
                foreach (var s in cd.skillDataList)
                    sb.AppendLine($"skill {s.skillID} exp={s.skillExperience:0.#}");
            sb.AppendLine("== Unlocked skill nodes ==");
            if (cd.unlockedSkillNodeList != null)
                foreach (var s in cd.unlockedSkillNodeList) sb.AppendLine(s);
            Write("player", sb.ToString());
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Dump] player: {e}"); }
    }
}
