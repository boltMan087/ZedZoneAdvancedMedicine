using System;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma.Conditions;

namespace AdvancedMedicine.Trauma;

/// <summary>
/// Показываем травмы мода в ванильном UI:
///  1) в списке частей тела панели персонажа ("ГОЛОВА  КРОВОТЕЧЕНИЕ" → добавляем наши статусы);
///  2) в подсказке при наведении на часть тела (с кэшированием строк без аллокаций в кадре);
///  3) на силуэте (инвентарь и часы): иконка кровотечения горит при сильном кровотечении, сломанная конечность подсвечивается.
/// </summary>
internal static class TraumaUi
{
    private const string Marker = "\u200B"; // невидимый маркер, чтобы не вставлять дважды

    public static bool Russian
    {
        get => Loc.Russian;
        set => Loc.SetRussianHint(value);
    }

    public static void EnsureLanguage(HumanCharacterController c) => Loc.EnsureLanguage(c);

    public static string PartLabel(int id) => Loc.Part(id);

    /// <summary>Ванильное системное уведомление (сырые строки).</summary>
    public static void Notify(string ru, string en)
    {
        if (!TraumaConfig.Notifications.Value) return;
        try { SystemNotificationPanel.ShowNotificationSafe(Loc.Russian ? ru : en, true); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[UI] notify failed: {e.Message}"); }
    }

    /// <summary>Ванильное системное уведомление по ключу локализации.</summary>
    public static void NotifyKey(string key, params object[] args)
    {
        if (!TraumaConfig.Notifications.Value) return;
        try
        {
            string msg = args != null && args.Length > 0 ? Loc.Format(key, args) : Loc.Get(key);
            SystemNotificationPanel.ShowNotificationSafe(msg, true);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[UI] notify failed: {e.Message}"); }
    }

    public static bool IsLocal(CharacterData cd)
    {
        var c = LocalPlayer.Alive();
        return cd != null && c != null && c.characterData != null && cd.Pointer == c.characterData.Pointer;
    }

    public static string PartName(CharacterBodyPartData d)
    {
        try { return TextManager.instance?.GetText(d.bodyPartTextId); }
        catch { return null; }
    }

    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.Compiled);

    /// <summary>Дописывает статусы в строку каждой части тела.</summary>
    public static string Inject(string text, CharacterData cd)
    {
        if (string.IsNullOrEmpty(text) || text.Contains(Marker)) return text;
        var data = cd?.bodypartsData;
        if (data == null) return text;

        var state = TraumaState.For(cd);
        var ctx = new ConditionContext(LocalPlayer.Alive(), cd, data, state, false);
        var lines = text.Split('\n');
        var sb = new StringBuilder();
        bool changed = false;

        for (int i = 0; i < CharacterTrauma.Count; i++)
        {
            var d = data.GetBodyPartDataByID(i);
            if (d == null) continue;
            string name = PartName(d);
            if (string.IsNullOrEmpty(name)) continue;
            Loc.EnsureLanguage(LocalPlayer.Alive());

            sb.Clear();
            foreach (var cond in ConditionRegistry.All)
                cond.AppendPanelStatus(ctx, i, sb);
            if (sb.Length == 0) continue;

            for (int l = 0; l < lines.Length; l++)
            {
                string plain = Tags.Replace(lines[l], "").Trim();
                if (!plain.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                lines[l] += sb.ToString();
                changed = true;
                break;
            }
        }

        // Стадия кровопотери — в строку с объёмом крови (ванильный формат «3148/5000ml»)
        var stage = (BloodState.Stage)state.BloodStage;
        string bloodLabel = BloodState.Label(stage);
        if (bloodLabel != null)
        {
            string maxTag = $"/{(int)BloodState.MaxBlood}";
            for (int l = 0; l < lines.Length; l++)
            {
                if (!lines[l].Contains(maxTag)) continue;
                lines[l] += $" <color={BloodState.Color(stage)}>{bloodLabel}</color>";
                changed = true;
                break;
            }
        }
        return changed ? string.Join("\n", lines) + Marker : text;
    }

    // ---------- Кэш подсказок без аллокаций в каждом кадре ----------
    private static readonly string[] TooltipCache = new string[CharacterTrauma.Count];
    private static readonly StringBuilder TooltipSb = new(256);
    private static int _cachedVersion = -1;
    private static string _cachedLang;
    private static int _cachedVitalMask = -1;

    private static int ComputeVitalMask(CharacterBodyPartsData data)
    {
        if (Balance.Preset != TraumaPreset.Standard || data == null) return 0;
        int mask = 0;
        var head = data.GetBodyPartDataByID(CharacterTrauma.Head);
        if (head != null && head.hp < TraumaSystem.DeadHp) mask |= 1;
        var torso = data.GetBodyPartDataByID(CharacterTrauma.Torso);
        if (torso != null && torso.hp < TraumaSystem.DeadHp) mask |= 2;
        return mask;
    }

    public static string TooltipExtra(int partId)
    {
        if (partId < 0 || partId >= CharacterTrauma.Count) return null;

        var c = LocalPlayer.Alive();
        var data = c?.characterData?.bodypartsData;
        var state = TraumaState.Local;
        int vitalMask = ComputeVitalMask(data);
        string lang = Loc.Lang;

        if (state.Version != _cachedVersion || lang != _cachedLang || vitalMask != _cachedVitalMask)
        {
            Array.Clear(TooltipCache, 0, TooltipCache.Length);
            _cachedVersion = state.Version;
            _cachedLang = lang;
            _cachedVitalMask = vitalMask;
        }

        string cached = TooltipCache[partId];
        if (cached != null) return cached.Length > 0 ? cached : null;

        TooltipSb.Clear();
        var ctx = new ConditionContext(c, c?.characterData, data, state, false);
        foreach (var cond in ConditionRegistry.All)
            cond.AppendTooltip(ctx, partId, TooltipSb);

        cached = TooltipSb.Length > 0 ? TooltipSb.ToString() : string.Empty;
        TooltipCache[partId] = cached;
        return cached.Length > 0 ? cached : null;
    }

    /// <summary>Проверяет, заканчивается ли строка уже на <paramref name="marker"/> + <paramref name="extra"/>, не создавая новых строк.</summary>
    internal static string ApplyMarkerSuffix(string current, string marker, string extra)
    {
        string text = current ?? string.Empty;
        int cut = text.IndexOf(marker, StringComparison.Ordinal);

        if (string.IsNullOrEmpty(extra))
            return cut >= 0 ? text.Substring(0, cut) : text;

        if (cut >= 0)
        {
            int expectedLen = cut + marker.Length + extra.Length;
            if (text.Length == expectedLen &&
                string.CompareOrdinal(text, cut + marker.Length, extra, 0, extra.Length) == 0)
                return text;
            return text.Substring(0, cut) + marker + extra;
        }

        return text + marker + extra;
    }
}

/// <summary>Список частей тела в панели персонажа.</summary>
[HarmonyPatch(typeof(CharacterBodyPartsPanel), nameof(CharacterBodyPartsPanel.Refresh))]
internal static class Ui_PanelRefresh
{
    static void Postfix(CharacterBodyPartsPanel __instance) => Apply(__instance);

    public static void Apply(CharacterBodyPartsPanel panel)
    {
        try
        {
            if (panel == null || (!TraumaState.Any && BloodState.Current == BloodState.Stage.Normal)
                || !TraumaUi.IsLocal(panel.characterData)) return;
            var t = panel.characterBodyDataText;
            if (t == null) return;
            string cur = t.text;
            string inj = TraumaUi.Inject(cur, panel.characterData);
            if (!ReferenceEquals(inj, cur) && inj != cur) t.text = inj;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[UI] panel {e.Message}"); }
    }
}

/// <summary>Ванильный Update может перезаписать текст, поэтому проверяем ещё и после него.</summary>
[HarmonyPatch(typeof(CharacterBodyPartsPanel), "Update")]
internal static class Ui_PanelUpdate
{
    static void Postfix(CharacterBodyPartsPanel __instance) => Ui_PanelRefresh.Apply(__instance);
}

/// <summary>Подсказка может пересобираться при наведении: дописываем наши строки и после OnHover.</summary>
[HarmonyPatch(typeof(CharacterBodyPartUI), nameof(CharacterBodyPartUI.OnHover))]
internal static class Ui_PartHover
{
    static void Postfix(CharacterBodyPartUI __instance) => Ui_PartRefresh.Postfix(__instance);
}

/// <summary>
/// Подсказку на экран выводит DescriptionTipPanel: ShowDescription при наведении и RefreshTextIfTarget
/// каждые несколько кадров с заново собранным ванильным текстом. Дописываем наши строки прямо в эти вызовы.
/// </summary>
internal static class TipDecorator
{
    private const string Marker = "\u2060";

    public static void Decorate(RectTransform target, ref string text)
    {
        try
        {
            if (target == null || text == null) return;
            CharacterBodyPartUI part = null;
            try { part = target.GetComponent<CharacterBodyPartUI>() ?? target.GetComponentInParent<CharacterBodyPartUI>(); } catch { }
            if (part == null || !TraumaUi.IsLocal(part.bodyPartsPanel?.characterData)) return;

            string extra = TraumaUi.TooltipExtra(part.bodyPartId);
            string updated = TraumaUi.ApplyMarkerSuffix(text, Marker, extra);
            if (!ReferenceEquals(updated, text)) text = updated;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[UI] tip {e.Message}"); }
    }
}

[HarmonyPatch(typeof(DescriptionTipPanel), nameof(DescriptionTipPanel.ShowDescription))]
internal static class Ui_TipShow
{
    static void Prefix(RectTransform m_targetRect, ref string descriptionStr) => TipDecorator.Decorate(m_targetRect, ref descriptionStr);
}

[HarmonyPatch(typeof(DescriptionTipPanel), nameof(DescriptionTipPanel.RefreshTextIfTarget))]
internal static class Ui_TipRefresh
{
    static void Prefix(RectTransform m_targetRect, ref string descriptionStr) => TipDecorator.Decorate(m_targetRect, ref descriptionStr);
}

/// <summary>
/// Ванильный код пересобирает подсказку и картинки в Update (Refresh встроен в Update),
/// поэтому применяем наши правки после Refresh и Update.
/// </summary>
[HarmonyPatch(typeof(CharacterBodyPartUI), "Update")]
internal static class Ui_PartUpdate
{
    static void Postfix(CharacterBodyPartUI __instance) => Ui_PartRefresh.Postfix(__instance);
}

/// <summary>Силуэт и подсказка одной части тела (используется и в инвентаре, и на часах).</summary>
[HarmonyPatch(typeof(CharacterBodyPartUI), nameof(CharacterBodyPartUI.Refresh))]
internal static class Ui_PartRefresh
{
    private static readonly Color FractureTint = new(1f, 0.69f, 0f, 1f);
    private static readonly Color TourniquetColor = new(0.75f, 0.1f, 0.1f, 1f);
    private static readonly Color SplintColor = new(0.85f, 0.65f, 0.35f, 1f);
    private const string TooltipMarker = "\u200C";

    public static void Postfix(CharacterBodyPartUI __instance)
    {
        try
        {
            var panel = __instance.bodyPartsPanel;
            if (panel == null) return;
            bool local = TraumaUi.IsLocal(panel.characterData);
            if (!local && !Items.CompanionHealthPanel.Owns(panel)) return;
            int id = __instance.bodyPartId;
            if (id < 0 || id >= CharacterTrauma.Count) return;
            var state = local ? TraumaState.Local : TraumaState.For(panel.characterData);
            var p = state.Parts[id];

            float pulse = p.HeavyBleed || p.Fracture
                ? 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 4f))
                : 1f;

            // Сильное кровотечение: капли ярко-красные и пульсируют
            var bleed = __instance.bleedingImage;
            if (bleed != null && p.HeavyBleed)
            {
                bleed.gameObject.SetActive(true);
                bleed.enabled = true;
                bleed.color = new Color(1f, 0.05f, 0.05f, pulse);
            }

            // Перелом: метка травмы оранжевая и мигает, сама часть тела подкрашена
            var injury = __instance.injuryImage;
            if (injury != null && p.Fracture)
            {
                injury.gameObject.SetActive(true);
                injury.enabled = true;
                injury.color = new Color(1f, 0.65f, 0f, pulse);
            }
            var img = __instance.bodyPartImage;
            if (img != null && p.Fracture)
            {
                var baseCol = img.color;
                img.color = new Color(Mathf.Lerp(baseCol.r, FractureTint.r, 0.5f), Mathf.Lerp(baseCol.g, FractureTint.g, 0.5f),
                                      Mathf.Lerp(baseCol.b, FractureTint.b, 0.5f), baseCol.a);
            }
            if (!local && img != null)
            {
                var wound = panel.characterData?.bodypartsData?.GetBodyPartDataByID(id);
                if (wound?.isBleeding == true || p.HeavyBleed)
                    img.color = new Color(0.95f, 0.50f, 0.41f, img.color.a);
                else if (wound != null && !wound.isFullyRecovered && !p.Fracture)
                    img.color = new Color(0.92f, 0.72f, 0.42f, img.color.a);
                else if (wound?.isFullyRecovered == true && !p.Fracture)
                {
                    // Instantiating the inventory panel can copy active graphics from the medic's silhouette.
                    img.color = new Color(0.72f, 0.72f, 0.72f, img.color.a);
                    injury?.gameObject.SetActive(false);
                    bleed?.gameObject.SetActive(false);
                }
            }

            // Жгут / шина: ванильная повязка, перекрашенная (жгут — тёмно-красный, шина — светло-коричневый)
            var band = __instance.bandageImage;
            if (band != null && (p.Tourniquet || p.Splinted))
            {
                band.gameObject.SetActive(true);
                band.enabled = true;
                band.color = p.Tourniquet ? TourniquetColor : SplintColor;
            }

            // Подсказка при наведении — обновляется только при изменении состояния или базового текста
            if (!local) return;
            string extra = TraumaUi.TooltipExtra(id);
            string cur = __instance.descriptionStr ?? string.Empty;
            string updated = TraumaUi.ApplyMarkerSuffix(cur, TooltipMarker, extra);
            if (!ReferenceEquals(updated, cur))
                __instance.descriptionStr = updated;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[UI] part {e.Message}"); }
    }
}
