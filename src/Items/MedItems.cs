using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using UnityEngine;
using AdvancedMedicine.Core;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;

namespace AdvancedMedicine.Items;

/// <summary>Новые медицинские предметы мода. Регистрируются тем же путём, что и предметы из MOD Editor (тип Food).</summary>
internal static class MedItems
{
    public const string ModGuid = "advancedmedicine.items";

    public enum Kind { Tourniquet, Splint, Medkit, Painkiller, Hemostatic }

    public sealed class Def
    {
        public int Id;
        public Kind Kind;
        public int BaseItemId;       // ванильный Food-предмет-образец (данные, размер, звук)
        public int SpriteItemId;     // откуда брать иконку (0 = как BaseItemId)
        public Color Tint;
        public string NameRu, NameEn, DescRu, DescEn;
        public int Capacity;         // очки ресурса (для аптечек), иначе 0
        /// <summary>Native rarity metadata. New medical variants use shared budgets in LootRules.</summary>
        public float Rarity;
        public bool LimbTarget;      // применяется на конкретную часть тела через меню перевязки
        public float FailChance;     // шанс, что самодельная вещь не сработает
        public float PainkillerMinutes;
        public (int id, float n)[] Recipe; // рецепт крафта из ванильных предметов (null = только лут)
        public CraftPlatform Platform = CraftPlatform.byhand;
        public bool MedicalLoot;     // в списке медицинского лута (аптечные шкафы, дроп)

        public string GetName()
        {
            string s = Loc.Get($"item.{Id}.name");
            return s != $"item.{Id}.name" ? s : (Loc.Russian ? NameRu : NameEn) ?? $"Item {Id}";
        }

        public string GetDesc()
        {
            string s = Loc.Get($"item.{Id}.desc");
            return s != $"item.{Id}.desc" ? s : (Loc.Russian ? DescRu : DescEn) ?? "";
        }
    }

    // Ванильные материалы (id из выгрузки предметов игры)
    private const int Cloth = 30, Rope = 16, Branch = 20, Thread = 68, Needle = 69, PlantFiber = 23, Glue = 76;
    private const int Bandage = 220, FirstAid = 221, Painkiller = 222, Selfheal = 203, Sugar = 209;

    private static readonly Def[] Defaults =
    {
        // ----- Переработка ванильной аптечки под новую механику очков -----
        new Def
        {
            Id = 221, Kind = Kind.Medkit, BaseItemId = FirstAid, SpriteItemId = FirstAid, Tint = Color.white, LimbTarget = true, Capacity = 150,
            Rarity = 0.99f, MedicalLoot = true,
            NameRu = "Аптечка", NameEn = "First aid kit",
            DescRu = "Стандартная аптечка для первой помощи. Останавливает кровотечение и помогает обработать раны.",
            DescEn = "A standard first aid kit. Stops bleeding and helps treat wounds.",
        },

        // ----- Найденное (лут): мир, аптечные шкафы, бандиты, выжившие -----
        new Def
        {
            Id = 777001, Kind = Kind.Tourniquet, BaseItemId = Bandage, Tint = new Color(0.85f, 0.25f, 0.2f), LimbTarget = true,
            Rarity = 0.93f, MedicalLoot = true,
            NameRu = "Армейский жгут", NameEn = "Military tourniquet",
            DescRu = "Штатный армейский жгут с прочной застёжкой. Надёжно останавливает сильное кровотечение.",
            DescEn = "A military tourniquet with a sturdy buckle. Reliably stops heavy bleeding.",
        },
        new Def
        {
            Id = 777002, Kind = Kind.Splint, BaseItemId = Bandage, SpriteItemId = Cloth, Tint = new Color(0.95f, 0.75f, 0.3f), LimbTarget = true,
            Rarity = 0.94f, MedicalLoot = true,
            NameRu = "Шина SAM", NameEn = "SAM splint",
            DescRu = "Лёгкая гибкая шина. Фиксирует сломанную руку или ногу.",
            DescEn = "A lightweight, flexible splint. Holds a fractured arm or leg still.",
        },
        new Def
        {
            Id = 777003, Kind = Kind.Medkit, BaseItemId = FirstAid, Tint = new Color(1f, 0.55f, 0.15f), LimbTarget = true, Capacity = 100,
            Rarity = 0.94f, MedicalLoot = true,
            NameRu = "Аптечка АИ-2", NameEn = "AI-2 medkit",
            DescRu = "Компактный набор для первой помощи в оранжевом футляре. Подходит для обработки ран, но запасов в нём немного.",
            DescEn = "A compact first aid kit in an orange case. Useful for treating wounds when supplies are limited.",
        },
        new Def
        {
            Id = 777004, Kind = Kind.Medkit, BaseItemId = FirstAid, Tint = new Color(0.35f, 0.6f, 1f), LimbTarget = true, Capacity = 400,
            Rarity = 0.97f, MedicalLoot = true,
            NameRu = "Армейская аптечка", NameEn = "Military medkit",
            DescRu = "Полевой набор с большим запасом перевязочных материалов. Пригодится при тяжёлых ранениях и для повторной обработки ран.",
            DescEn = "A field kit stocked with plenty of dressings. Useful for serious wounds or repeated treatment.",
        },
        new Def
        {
            Id = 777005, Kind = Kind.Painkiller, BaseItemId = 223, Tint = new Color(0.6f, 0.95f, 0.6f), LimbTarget = false, PainkillerMinutes = 12f,
            Rarity = 0.95f, MedicalLoot = true,
            NameRu = "Морфин", NameEn = "Morphine",
            DescRu = "Сильное обезболивающее. Временно приглушает боль от переломов и действует дольше обычного обезболивающего.",
            DescEn = "A strong painkiller that temporarily dulls pain from fractures. Lasts longer than ordinary painkillers.",
        },

        // ----- Самодельное (крафт из ванильных материалов) -----
        new Def
        {
            Id = 777006, Kind = Kind.Tourniquet, BaseItemId = Bandage, SpriteItemId = Rope, Tint = new Color(0.65f, 0.35f, 0.25f), LimbTarget = true,
            FailChance = 0.25f, Rarity = 0f,
            Recipe = new[] { (Cloth, 2f), (Branch, 1f) }, Platform = CraftPlatform.byhand,
            NameRu = "Самодельный жгут", NameEn = "Improvised tourniquet",
            DescRu = "Полоска ткани с деревянной закруткой. Помогает остановить сильное кровотечение, но иногда соскальзывает.",
            DescEn = "A strip of cloth with a wooden windlass. Can stop heavy bleeding, but may slip.",
        },
        new Def
        {
            Id = 777007, Kind = Kind.Splint, BaseItemId = Bandage, SpriteItemId = Branch, Tint = new Color(0.8f, 0.6f, 0.35f), LimbTarget = true,
            FailChance = 0.15f, Rarity = 0f,
            Recipe = new[] { (Branch, 2f), (Cloth, 1f), (Rope, 1f) }, Platform = CraftPlatform.byhand,
            NameRu = "Самодельная шина", NameEn = "Improvised splint",
            DescRu = "Две ветки, обмотанные тканью и стянутые верёвкой. Могут зафиксировать перелом, но крепление иногда подводит.",
            DescEn = "Two branches held together with cloth and rope. Can support a fractured limb, but sometimes comes loose.",
        },
        new Def
        {
            Id = 777008, Kind = Kind.Medkit, BaseItemId = FirstAid, SpriteItemId = FirstAid, Tint = new Color(0.85f, 0.85f, 0.75f), LimbTarget = true, Capacity = 60,
            Rarity = 0.93f, MedicalLoot = true,
            Recipe = new[] { (Bandage, 2f), (Cloth, 2f), (Selfheal, 1f) }, Platform = CraftPlatform.byhand,
            NameRu = "Самодельная аптечка", NameEn = "Homemade medkit",
            DescRu = "Небольшой запас бинтов, ткани и черноголовки. Пригодится для первой помощи, когда под рукой нет готовой аптечки.",
            DescEn = "A small bundle of bandages, cloth and selfheal. Handy for first aid when a proper kit is hard to come by.",
        },
        new Def
        {
            Id = 777009, Kind = Kind.Medkit, BaseItemId = FirstAid, Tint = new Color(0.45f, 0.85f, 0.55f), LimbTarget = true, Capacity = 180,
            Rarity = 0f,
            Recipe = new[] { (777008, 1f), (Bandage, 2f), (Painkiller, 1f), (Thread, 1f), (Needle, 1f) }, Platform = CraftPlatform.MedicineBench,
            NameRu = "Улучшенная аптечка", NameEn = "Improved medkit",
            DescRu = "Самодельная аптечка с дополнительными бинтами, обезболивающим и набором для швов. Запасов хватит для обработки более серьёзных ран.",
            DescEn = "A homemade kit with extra bandages, painkillers and a suture kit. Better stocked for treating serious wounds.",
        },
        new Def
        {
            Id = 777010, Kind = Kind.Hemostatic, BaseItemId = Bandage, Tint = new Color(0.95f, 0.4f, 0.6f), LimbTarget = true,
            Rarity = 0.94f, MedicalLoot = true,
            Recipe = new[] { (Bandage, 1f), (Selfheal, 2f), (Sugar, 1f) }, Platform = CraftPlatform.MedicineBench,
            NameRu = "Кровоостанавливающая повязка", NameEn = "Hemostatic dressing",
            DescRu = "Бинт, пропитанный отваром черноголовки. Останавливает даже сильное кровотечение.",
            DescEn = "A bandage soaked in selfheal decoction. Stops even heavy bleeding.",
        },
    };

    public static readonly List<Def> All = new(Defaults);
    private static readonly Dictionary<int, Def> ById = new();
    public static IEnumerable<Def> Available => ById.Values;

    public static Def Get(int itemId) => ById.TryGetValue(itemId, out var d) ? d : null;
    public static bool IsOurs(int itemId) => ById.ContainsKey(itemId);

    public static bool Registered;

    private static string LocOrFallback(string key, bool ru, string fallback)
    {
        string v = Loc.Get(key, ru);
        return v != key ? v : fallback;
    }

    private static void LoadDefinitions(ItemManager manager)
    {
        Loc.EnsureLoaded();
        var loaded = new Dictionary<int, Def>();
        foreach (var definition in Defaults) loaded.Add(definition.Id, definition);
        foreach (var row in MedicalItemCatalog.Load(Loc.ReadEmbeddedDataText("items.json"),
                     Loc.ReadDataOverrideText("items.json"), IsValid, warning => Plugin.Logger.LogWarning($"[Items] {warning}")))
        {
            var kind = Enum.Parse<Kind>(row.Kind, ignoreCase: true);
            var platform = string.IsNullOrEmpty(row.Platform)
                ? CraftPlatform.byhand : Enum.Parse<CraftPlatform>(row.Platform, ignoreCase: true);
            var tint = row.Tint != null ? new Color(row.Tint[0], row.Tint[1], row.Tint[2]) : Color.white;
            (int id, float n)[] recipe = null;
            if (row.Recipe?.Length > 0)
            {
                recipe = new (int, float)[row.Recipe.Length];
                for (int i = 0; i < recipe.Length; i++) recipe[i] = (row.Recipe[i].Id, row.Recipe[i].Count);
            }
            loaded[row.Id] = new Def
            {
                Id = row.Id,
                Kind = kind,
                BaseItemId = row.BaseItemId,
                SpriteItemId = row.SpriteItemId,
                Tint = tint,
                Capacity = row.Capacity,
                Rarity = row.Rarity,
                LimbTarget = row.LimbTarget,
                FailChance = row.FailChance,
                PainkillerMinutes = row.PainkillerMinutes,
                Platform = platform,
                MedicalLoot = row.MedicalLoot,
                Recipe = recipe,
                NameRu = row.NameRu,
                NameEn = row.NameEn,
                DescRu = row.DescRu,
                DescEn = row.DescEn,
            };
        }

        All.Clear();
        All.AddRange(loaded.Values);
        foreach (var d in All)
        {
            d.NameRu = LocOrFallback($"item.{d.Id}.name", true, d.NameRu ?? $"Item {d.Id}");
            d.NameEn = LocOrFallback($"item.{d.Id}.name", false, d.NameEn ?? $"Item {d.Id}");
            d.DescRu = LocOrFallback($"item.{d.Id}.desc", true, d.DescRu ?? "");
            d.DescEn = LocOrFallback($"item.{d.Id}.desc", false, d.DescEn ?? "");
        }

        bool IsValid(MedicalItemCatalog.Definition row)
        {
            if (!Enum.TryParse<Kind>(row.Kind, true, out var kind) || !Enum.IsDefined(kind) ||
                (kind == Kind.Medkit && row.Capacity == 0)) return false;
            if (!string.IsNullOrEmpty(row.Platform) &&
                (!Enum.TryParse<CraftPlatform>(row.Platform, true, out var platform) || !Enum.IsDefined(platform))) return false;
            int templateId = row.Id < 100000 ? row.Id : row.BaseItemId;
            return templateId > 0 && manager.GetItemAttrById(templateId)?.TryCast<ItemAttr_Food>() != null;
        }
    }

    private static void ApplyLocalizationToAttr(ItemAttr attr, Def def)
    {
        if (attr == null || def == null) return;
        string name = def.GetName();
        string desc = def.GetDesc();
        attr.itemName_Runtime = name;
        attr.modLocaleName = name;
        attr.itemDescription_WithLanguage = desc;
        attr.modLocaleDescription = desc;
        try { attr.InvalidateDescriptionCache(); } catch { }
    }

    public static void RefreshLocalization()
    {
        var im = ItemManager.instance;
        if (im?.itemAttrDic == null) return;
        foreach (var def in All)
        {
            if (!im.itemAttrDic.ContainsKey(def.Id)) continue;
            var attr = im.itemAttrDic[def.Id];
            if (attr == null) continue;
            if (def.Id >= 100000 && attr.modGuid != ModGuid) continue;
            ApplyLocalizationToAttr(attr, def);
        }
    }

    /// <summary>Регистрируем предметы в ItemManager. Вызывается после ItemManager.Init и при необходимости повторно.</summary>
    public static void RegisterAll()
    {
        var im = ItemManager.instance;
        if (im == null || im.itemAttrDic == null) return;
        LoadDefinitions(im);
        ById.Clear();
        Registered = false;
        Loc.SyncGameLanguage();
        int ok = 0;
        bool catalogChanged = false;
        var handler = new ModHandler_Food();
        foreach (var def in All)
        {
            try
            {
                if (def.Id < 100000)
                {
                    var vanillaFood = im.GetItemAttrById(def.Id)?.TryCast<ItemAttr_Food>();
                    if (vanillaFood == null) { Plugin.Logger.LogWarning($"[Items] vanilla {def.Id} missing"); continue; }
                    vanillaFood.hp = 0f;
                    vanillaFood.sanity = 0f;
                    vanillaFood.stopBleeding = false;
                    vanillaFood.healAllInjuries = false;
                    vanillaFood.bloodVolumeRecover = 0f;
                    vanillaFood.repairData = null;
                    if (def.Kind == Kind.Medkit) vanillaFood.stackNumber = 1;
                    // Preserve the native medkit rarity; variants use a shared slot budget.
                    ApplyLocalizationToAttr(vanillaFood, def);
                    ById[def.Id] = def;
                    ok++;
                    Plugin.Logger.LogInfo($"[Items] reworked vanilla {def.Id} '{def.GetName()}' capacity={def.Capacity}");
                    continue;
                }

                if (im.itemAttrDic.ContainsKey(def.Id))
                {
                    // Уже есть: наш (повторная регистрация) — ок; чужой (другой мод занял ID) — не трогаем
                    var existing = im.itemAttrDic[def.Id];
                    if (existing != null && existing.modGuid == ModGuid)
                    {
                        existing.repairData = null;
                        ApplyLocalizationToAttr(existing, def);
                        EnsureInFoodTypeList(im, existing);
                        ById[def.Id] = def;
                        ok++;
                        continue;
                    }
                    Plugin.Logger.LogError($"[Items] ID {def.Id} уже занят другим предметом '{existing?.itemName}' (mod '{existing?.modGuid}'). " +
                                           $"'{def.NameEn}' не зарегистрирован — конфликт ID с другим модом.");
                    continue;
                }
                var baseAttr = im.GetItemAttrById(def.BaseItemId);
                if (baseAttr == null) { Plugin.Logger.LogWarning($"[Items] base {def.BaseItemId} missing"); continue; }

                var data = handler.ImportFromItemAttr(baseAttr)?.TryCast<FoodModData>();
                if (data == null) { Plugin.Logger.LogWarning($"[Items] import failed for {def.Id}"); continue; }

                data.runtimeId = def.Id;
                data.modGuid = ModGuid;
                data.targetNativeItemId = 0;
                data.spritePath = null;
                data.itemName = def.GetName();
                data.itemName_EN = def.NameEn;
                data.itemDescription = def.GetDesc();
                data.itemDescription_EN = def.DescEn;
                data.primaryLangCode = Loc.Lang;
                data.hiddenItem = false;
                data.generateItemInRoom = false;
                data.generateItemInField = false;
                data.itemRarity = def.Rarity > 0f ? def.Rarity : 1f;
                data.stackNumber = 1;

                // Рецепт: только свой (импорт из образца мог принести рецепт ванильной аптечки)
                data.craftRecipeItems = new Il2CppSystem.Collections.Generic.List<RecipeItemData>();
                if (def.Recipe != null)
                    foreach (var (rid, n) in def.Recipe)
                        data.craftRecipeItems.Add(new RecipeItemData { itemId = rid, itemNumber = n });
                data.craftPlatform = def.Platform;
                data.craftOutputNumber = 1;
                data.repairRecipeItems = null;
                // Ванильные эффекты еды выключены: всю работу делает мод
                data.hp = 0; data.hunger = 0; data.thirst = 0; data.fatigue = 0; data.sanity = 0; data.energy = 0;
                data.bodyTemperture = 0; data.perishTime = 0; data.addiction = 0; data.badStomach = false;
                data.stopBleeding = false; data.bloodVolumeRecover = 0; data.buffConfigs = null; data.returnItemData = null;

                var attr = handler.BuildItemAttr(data);
                if (attr == null) { Plugin.Logger.LogWarning($"[Items] build failed for {def.Id}"); continue; }
                ApplyLocalizationToAttr(attr, def);
                attr.unlockByDefault = true; // рецепты открыты сразу; верстак (если нужен) всё равно требует исследования
                if (def.Recipe == null) attr.recipeDataAry = null;

                try { handler.RegisterToItemManager(attr, data, false); }
                catch (Exception e)
                {
                    Plugin.Logger.LogWarning($"[Items] RegisterToItemManager failed ({e.GetBaseException().Message}), manual add");
                }
                // BuildItemAttr creates a default repair recipe even when none was authored.
                attr.repairData = null;
                if (!im.itemAttrDic.ContainsKey(def.Id)) im.itemAttrDic[def.Id] = attr;
                try { if (im.foodList != null && !im.foodList.Contains(attr)) im.foodList.Add(attr); } catch { }
                EnsureInFoodTypeList(im, attr);
                ById[def.Id] = def;
                catalogChanged = true;

                RegisterSprite(im, def);
                ok++;
                int recipes = attr.recipeDataAry != null ? attr.recipeDataAry.Length : 0;
                Plugin.Logger.LogInfo($"[Items] registered {def.Id} '{data.itemName}' recipes={recipes} room={data.generateItemInRoom}");
            }
            catch (Exception e) { Plugin.Logger.LogError($"[Items] {def.Id}: {e}"); }
        }
        if (catalogChanged) ItemManager.registryVersion++;
        Registered = ok == All.Count;
        Plugin.Logger.LogInfo($"[Items] {ok}/{All.Count} items ready");
        NpcLoot.IntegrateWithVanillaLists();
    }

    private static void EnsureInFoodTypeList(ItemManager im, ItemAttr attr)
    {
        try
        {
            if (im?.itemTypeAttrDic == null || attr == null) return;
            if (im.itemTypeAttrDic.ContainsKey(ItemType.Food))
            {
                var list = im.itemTypeAttrDic[ItemType.Food];
                if (list != null && !list.Contains(attr)) list.Add(attr);
            }
        }
        catch { }
    }

    /// <summary>Попытка загрузить кастомный спрайт из файла или внедрённых ресурсов.</summary>
    private static Sprite TryLoadCustomSprite(int itemId)
    {
        try
        {
            byte[] bytes = null;

            // 1. Попытка загрузить с диска (data/sprites/{id}.png рядом с DLL)
            string pluginDir = Path.GetDirectoryName(typeof(MedItems).Assembly.Location) ?? "";
            string diskPath = Path.Combine(pluginDir, "data", "sprites", $"{itemId}.png");
            if (File.Exists(diskPath))
            {
                bytes = File.ReadAllBytes(diskPath);
            }

            // 2. Попытка загрузить из внедрённых ресурсов сборки
            if (bytes == null || bytes.Length == 0)
            {
                var asm = typeof(MedItems).Assembly;
                string suffix = $"data.sprites.{itemId}.png";
                foreach (string name in asm.GetManifestResourceNames())
                {
                    if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        using var stream = asm.GetManifestResourceStream(name);
                        if (stream != null)
                        {
                            using var ms = new MemoryStream();
                            stream.CopyTo(ms);
                            bytes = ms.ToArray();
                        }
                        break;
                    }
                }
            }

            if (bytes == null || bytes.Length == 0) return null;

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte> il2cppBytes = bytes;
            if (!ImageConversion.LoadImage(tex, il2cppBytes))
            {
                Plugin.Logger?.LogWarning($"[Items] ImageConversion.LoadImage failed for {itemId}");
                return null;
            }

            var pivot = new Vector2(0.5f, 0.5f);
            var sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot, 32f);
            sprite.name = $"advmed_custom_{itemId}";
            return sprite;
        }
        catch (Exception e)
        {
            Plugin.Logger?.LogWarning($"[Items] failed to load custom sprite {itemId}: {e.Message}");
            return null;
        }
    }

    /// <summary>Иконка: кастомный спрайт (если есть) либо перекрашенная копия ванильной иконки образца.</summary>
    private static void RegisterSprite(ItemManager im, Def def)
    {
        try
        {
            var custom = TryLoadCustomSprite(def.Id);
            if (custom != null)
            {
                ModSpriteRegistry.Register(def.Id, ModSpriteRegistry.Slots.Main, custom);
                ModSpriteRegistry.Register(def.Id, ModSpriteRegistry.Slots.Icon, custom);
                ModSpriteRegistry.RegisterPPU(def.Id, (int)custom.pixelsPerUnit);
                Plugin.Logger?.LogInfo($"[Items] custom sprite loaded for {def.Id} ({custom.texture.width}x{custom.texture.height})");
                return;
            }

            var src = im.GetItemSprite(def.SpriteItemId != 0 ? def.SpriteItemId : def.BaseItemId);
            if (src == null) return;
            Sprite result = src;
            if (ItemManager.CanReadSpritePixels(src))
            {
                var r = src.textureRect;
                int w = (int)r.width, h = (int)r.height;
                var px = src.texture.GetPixels((int)r.x, (int)r.y, w, h);
                for (int i = 0; i < px.Length; i++)
                {
                    var c = px[i];
                    if (c.a < 0.05f) continue;
                    float lum = c.r * 0.3f + c.g * 0.59f + c.b * 0.11f;
                    px[i] = new Color(lum * def.Tint.r * 1.4f, lum * def.Tint.g * 1.4f, lum * def.Tint.b * 1.4f, c.a);
                }
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                tex.SetPixels(px);
                tex.Apply();
                var pivot = new Vector2(src.pivot.x / w, src.pivot.y / h);
                result = Sprite.Create(tex, new Rect(0, 0, w, h), pivot, src.pixelsPerUnit);
                result.name = $"advmed_{def.Id}";
            }
            ModSpriteRegistry.Register(def.Id, ModSpriteRegistry.Slots.Main, result);
            ModSpriteRegistry.RegisterPPU(def.Id, (int)src.pixelsPerUnit);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Items] sprite {def.Id}: {e.GetBaseException().Message}"); }
    }

    // ---------- очки ресурса аптечки ----------
    // durability у еды игра пересчитывает как свежесть, поэтому храним очки в itemPropertyPairs
    // (постоянные пары ключ-значение предмета, сохраняются в сейв). Серийный номер нужен, чтобы
    // найти настоящий предмет в инвентаре, если игра передала в UseFood его копию.
    private const string PtsKey = "zzMedPts";
    private const string SerialKey = "zzMedId";

    private static string GetPair(ItemData item, string key)
    {
        var list = item?.itemPropertyPairs;
        if (list == null) return null;
        for (int i = 0; i < list.Count; i++)
        {
            var kv = list[i];
            if (kv != null && kv.key == key) return kv.value;
        }
        return null;
    }

    private static void SetPair(ItemData item, string key, string value)
    {
        if (item == null) return;
        item.itemPropertyPairs ??= new Il2CppSystem.Collections.Generic.List<KeyValueDataPair>();
        var list = item.itemPropertyPairs;
        for (int i = 0; i < list.Count; i++)
        {
            var kv = list[i];
            if (kv != null && kv.key == key) { kv.value = value; return; }
        }
        list.Add(new KeyValueDataPair { key = key, value = value });
    }

    public static string EnsureSerial(ItemData item)
    {
        string s = GetPair(item, SerialKey);
        if (string.IsNullOrEmpty(s))
        {
            s = Guid.NewGuid().ToString("N").Substring(0, 12);
            SetPair(item, SerialKey, s);
        }
        return s;
    }

    public static void EnsurePointsInitialized(ItemData item)
    {
        if (item == null) return;
        var def = Get(item.itemId);
        if (def == null || def.Kind != Kind.Medkit || def.Capacity <= 0) return;
        string serial = EnsureSerial(item);
        if (string.IsNullOrEmpty(GetPair(item, PtsKey)))
        {
            SetPair(item, PtsKey, def.Capacity.ToString());
            PointsBySerial[serial] = def.Capacity;
        }
    }

    /// <summary>Последнее известное значение очков по серийнику — на случай, если UI держит копию предмета.</summary>
    private static readonly Dictionary<string, int> PointsBySerial = new();
    private static readonly ConditionalWeakTable<ItemData, object> DetachedMedkits = new();
    private static readonly object DetachedMedkit = new();

    public static void ClearPointCache() => PointsBySerial.Clear();

    public static string GetSerial(ItemData item) => GetPair(item, SerialKey);

    // A network escrow item is a detached copy owned by the medic. The packet
    // carries its current charges, even if this patient treated it before.
    internal static bool UseSerializedPoints(ItemData item, Def def)
    {
        if (string.IsNullOrEmpty(GetSerial(item)) || !int.TryParse(GetPair(item, PtsKey), out int points) ||
            points < 0 || points > def.Capacity) return false;
        DetachedMedkits.GetValue(item, _ => DetachedMedkit);
        return true;
    }

    public static int GetPoints(ItemData item, Def def)
    {
        string serial = GetPair(item, SerialKey);
        if (serial != null && !DetachedMedkits.TryGetValue(item, out _) && PointsBySerial.TryGetValue(serial, out int cached))
            return Mathf.Clamp(cached, 0, def.Capacity);
        string v = GetPair(item, PtsKey);
        return v != null && int.TryParse(v, out int p) ? Mathf.Clamp(p, 0, def.Capacity) : def.Capacity;
    }

    public static void SetPoints(ItemData item, Def def, int points, CharacterData owner = null)
    {
        int clamped = Mathf.Clamp(points, 0, def.Capacity);
        string val = clamped.ToString();
        SetPair(item, PtsKey, val);
        if (DetachedMedkits.TryGetValue(item, out _)) return;
        string serial = EnsureSerial(item);
        PointsBySerial[serial] = clamped;

        // Синхронизируем с настоящим предметом в инвентаре (если нам дали копию)
        try
        {
            var cd = owner ?? LocalPlayer.Alive()?.characterData;
            var carried = cd != null ? BasicCharacterController.GetAllCarriedItemListById(cd, item.itemId) : null;
            if (carried == null) return;
            foreach (var it in carried)
                if (it != null && it.Pointer != item.Pointer && GetPair(it, SerialKey) == serial)
                    SetPair(it, PtsKey, val);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[Items] sync points: {e.Message}"); }
    }
}
