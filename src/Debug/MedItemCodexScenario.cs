using System;
using System.Collections.Generic;
using AdvancedMedicine.Items;
using AdvancedMedicine.Localization;
using UnityEngine.UI;

namespace AdvancedMedicine.DebugTools;

internal static class MedItemCodexScenario
{
    internal static object Run()
    {
        var manager = ItemManager.instance;
        var entries = ItemCodexIndex.AllEntries;
        var craftRows = new Dictionary<int, CodexLine>();
        int repairableVanilla = 0;
        foreach (var attr in entries)
            if (attr.itemId < 100000 && !MedItems.IsOurs(attr.itemId) && attr.Repairable) repairableVanilla++;
        Require(repairableVanilla > 0, "No repairable vanilla items remain in the Codex.");

        foreach (var def in MedItems.All)
        {
            var attr = manager.GetItemAttrById(def.Id);
            Require(attr != null, $"Item {def.Id} is not registered.");
            bool listed = entries.Contains(attr), collected = ItemCodexIndex.IsCollected(attr);
            var entry = ItemCodexIndex.GetEntry(def.Id);
            Require(listed && collected && ItemCodexIndex.Contains(def.Id) && entry != null,
                $"Item {def.Id} is missing from the Codex.");
            Require(!attr.Repairable && attr.repairData == null, $"Item {def.Id} still has a repair recipe.");
            if (def.Recipe == null) continue;

            foreach (var source in entry.sources)
            {
                if (source.kind != CodexLineKind.Craft) continue;
                Require(craftRows.TryAdd(def.Id, source), $"Item {def.Id} has duplicate Codex recipes.");
            }
            Require(craftRows.TryGetValue(def.Id, out var craft), $"Item {def.Id} has no Codex recipe.");
            Require(craft.recipe?.Pointer == attr.recipeDataAry[0]?.Pointer && craft.recipe.craftPlatform == def.Platform,
                $"Item {def.Id} has the wrong Codex recipe or crafting station.");
            foreach (var (ingredientId, _) in def.Recipe)
            {
                var ingredient = ItemCodexIndex.GetEntry(ingredientId);
                bool linked = false;
                if (ingredient != null)
                    foreach (var use in ingredient.uses)
                        if (use.kind == CodexLineKind.UseCraft && use.refIds.Contains(def.Id)) { linked = true; break; }
                Require(linked, $"Ingredient {ingredientId} is missing the Codex link to {def.Id}.");
            }
        }

        var settings = GameController.instance?.gameSettings ?? throw new InvalidOperationException("No native language settings.");
        string originalLanguageCode = settings.languageCode;
        ItemCodexPanel panel = null;
        try
        {
            foreach (string language in Loc.SupportedLangs)
            {
                settings.languageCode = language == "zh" ? "zh-CN" : language;
                Require(Loc.SyncGameLanguage() && Loc.Lang == language,
                    $"The mod did not follow native language setting {settings.languageCode}.");
                foreach (var def in MedItems.All)
                {
                    var attr = manager.GetItemAttrById(def.Id);
                    Require(attr.itemName_Runtime == def.GetName() && !string.IsNullOrWhiteSpace(def.GetName()),
                        $"Item {def.Id} has no localized Codex name for {language}.");
                    Require(attr.itemDescription_WithLanguage == def.GetDesc() && !string.IsNullOrWhiteSpace(def.GetDesc()),
                        $"Item {def.Id} has no localized Codex description for {language}.");
                }
            }

            settings.languageCode = originalLanguageCode;
            Loc.SyncGameLanguage();
            const int sampleId = 777009;
            panel = ItemCodexPanel.instance;
            panel.OpenPanel();
            foreach (var def in MedItems.All)
            {
                Require(ItemCodexPanel.OpenFor(def.Id) && panel.selectedId == def.Id,
                    $"The native Codex panel could not open item {def.Id}.");
                var recipeRow = def.Recipe == null ? null :
                    ItemCodexFormatter.Format(craftRows[def.Id], manager.GetItemAttrById(def.Id));
                bool showsDescription = false, showsRecipe = recipeRow == null;
                foreach (var label in panel.detailContent.GetComponentsInChildren<Text>(true))
                {
                    showsDescription |= label.text == def.GetDesc();
                    if (recipeRow != null) showsRecipe |= label.text == recipeRow.text;
                }
                Require(showsDescription && showsRecipe && (recipeRow == null || recipeRow.chips.Count == def.Recipe.Length),
                    $"The native Codex panel did not show the expected details for item {def.Id}.");
            }

            ItemCodexPanel.OpenFor(sampleId);
            GameTestBridge.CaptureUi("med_item_codex", panel.detailContent.gameObject, center: true);
            return new { passed = true, checkedItems = MedItems.All.Count, recipes = craftRows.Count, repairableVanilla,
                recipe = ItemCodexFormatter.Format(craftRows[sampleId], manager.GetItemAttrById(sampleId)).text };
        }
        finally
        {
            panel?.ClosePanel();
            settings.languageCode = originalLanguageCode;
            Loc.SyncGameLanguage();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
