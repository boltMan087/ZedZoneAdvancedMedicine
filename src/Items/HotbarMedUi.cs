using System;
using System.Collections.Generic;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;
using HarmonyLib;
using UnityEngine;
using UiImage = UnityEngine.UI.Image;
using UiText = UnityEngine.UI.Text;

namespace AdvancedMedicine.Items;

/// <summary>Перехватывает выбор слота хотбара по клавише 0..9 для медицинского селектора частей тела.</summary>
[HarmonyPatch(typeof(ShortcutPanel), nameof(ShortcutPanel.SelectShotcut), new[] { typeof(int) })]
internal static class Patch_HotbarShortcutSelect
{
    [HarmonyPrefix]
    private static bool Prefix(ShortcutPanel __instance, int inputNumber)
        => !HotbarMedUi.OnPressShortcutKey(__instance, inputNumber);
}

/// <summary>Перехватывает прямой клик по слоту хотбара с медикаментом (SelectShotcut(ShortcutUI)).</summary>
[HarmonyPatch(typeof(ShortcutPanel), nameof(ShortcutPanel.SelectShotcut), new[] { typeof(ShortcutUI) })]
internal static class Patch_HotbarShortcutSelectUi
{
    [HarmonyPrefix]
    private static bool Prefix(ShortcutPanel __instance, ShortcutUI m_shortcutUI)
        => !HotbarMedUi.OnSelectShortcutSlot(__instance, m_shortcutUI);
}

/// <summary>Блокирует зум камеры колесом мыши, пока открыт или удерживается селектор частей тела.</summary>
[HarmonyPatch(typeof(CharacterInput), "UpdateCameraZoom")]
internal static class Patch_HotbarBlockCameraZoom
{
    [HarmonyPrefix]
    private static bool Prefix() => !HotbarMedUi.ShouldBlockScrollZoom;
}

/// <summary>Динамически забирает спрайты кровотечения и травмы/перелома из игрового UI частей тела.</summary>
[HarmonyPatch(typeof(CharacterBodyPartUI), nameof(CharacterBodyPartUI.Init))]
internal static class Patch_HotbarGrabPartIcons
{
    [HarmonyPostfix]
    private static void Postfix(CharacterBodyPartUI __instance) => HotbarMedUi.CaptureIcons(__instance);
}

/// <summary>
/// EFT-подобный селектор частей тела при удержании клавиши хотбара с медикаментом:
/// короткое нажатие лечит автоматически, удержание или прокрутка колеса мыши открывает список
/// повреждённых частей тела (и строку отмены) с выбором по отпусканию клавиши.
/// </summary>
internal static class HotbarMedUi
{
    private const float HoldDelaySeconds = 0.18f;
    private const float PopupScale = 0.5f;
    private const float CardGap = 3f;

    private static readonly Color BorderNormal = new(0.220f, 0.243f, 0.278f, 0.96f); // #383E47
    private static readonly Color BorderSelected = new(0.922f, 0.937f, 0.961f, 1f);  // #EBEFF5
    private static readonly Color FillNormal = new(0.078f, 0.090f, 0.106f, 0.94f);   // #14171B
    private static readonly Color FillSelected = new(0.118f, 0.137f, 0.165f, 0.97f);
    private static readonly Color HeaderStrip = new(0.125f, 0.145f, 0.176f, 0.92f);
    private static readonly Color BarTrackColor = new(0.039f, 0.047f, 0.059f, 0.98f);
    private static readonly Color TextPrimary = new(0.902f, 0.925f, 0.957f, 1f);
    private static readonly Color TextMuted = new(0.549f, 0.576f, 0.620f, 1f);
    private static readonly Color BarGreen = new(0.180f, 0.545f, 0.235f, 1f);
    private static readonly Color BarAmber = new(0.750f, 0.530f, 0.100f, 1f);
    private static readonly Color BarRed = new(0.720f, 0.160f, 0.160f, 1f);
    private static readonly Color BarZero = new(0.550f, 0.140f, 0.140f, 1f);

    private sealed class RowUi
    {
        public int PartId; // -1 для строки отмены
        public UiImage Border;
        public UiImage Fill;
        public UiImage BarFill;
        public RectTransform BarFillRect;
        public UiText Label;
        public UiText HpText;
        public UiImage Icon0;
        public UiImage Icon1;
    }

    private static bool _active;
    private static bool _popupVisible;
    private static KeyCode _heldKey;
    private static float _pressTime;
    private static int _itemId;
    private static MedItems.Def _def;
    private static bool _isBandage;
    private static ShortcutPanel _panel;
    private static ShortcutUI _slot;
    private static readonly List<int> _parts = new();
    private static int _selectedIndex;
    private static float _scrollAccum;
    private static float _pulseTimer;

    private static Sprite _bleedSprite;
    private static Sprite _injurySprite;
    private static Font _cachedFont;

    private static RectTransform _popupRoot;
    private static readonly List<RowUi> _rows = new();

    public static bool ShouldBlockScrollZoom => _active;

    public static void CaptureIcons(CharacterBodyPartUI ui)
    {
        if (!IsAlive(ui)) return;
        if (!IsAlive(_bleedSprite) && IsAlive(ui.bleedingImage) && IsAlive(ui.bleedingImage.sprite))
            _bleedSprite = ui.bleedingImage.sprite;
        if (!IsAlive(_injurySprite) && IsAlive(ui.injuryImage) && IsAlive(ui.injuryImage.sprite))
            _injurySprite = ui.injuryImage.sprite;
    }

    public static bool OnPressShortcutKey(ShortcutPanel panel, int inputNumber)
    {
        if (_active) Cancel();

        if (inputNumber < 0 || inputNumber > 9) return false;
        if (!IsAlive(panel) || !IsAlive(panel.grid)) return false;

        int childIndex = inputNumber == 0 ? 9 : inputNumber - 1;
        var gridTf = panel.grid.transform;
        if (childIndex < 0 || childIndex >= gridTf.childCount) return false;

        var slot = gridTf.GetChild(childIndex).GetComponent<ShortcutUI>();
        return TryBeginMedicalShortcut(panel, slot, inputNumber);
    }

    public static bool OnSelectShortcutSlot(ShortcutPanel panel, ShortcutUI slot)
    {
        if (_active) Cancel();
        return TryBeginMedicalShortcut(panel, slot, inputNumber: -1);
    }

    private static bool TryBeginMedicalShortcut(ShortcutPanel panel, ShortcutUI slot, int inputNumber)
    {
        if (!IsAlive(panel) || !IsAlive(slot) || slot.shortcutData == null) return false;

        var sd = slot.shortcutData;
        if (sd.actionType != ActionType.Item || sd.id <= 0) return false;

        var def = MedItems.Get(sd.id);
        bool isBandage = def == null && AidTreatUtil.IsBandageItem(sd.id);
        if (def == null && !isBandage) return false;

        var c = LocalPlayer.Alive();
        if (c == null) return false;

        var camMgr = CharacterActionManager.instance;
        if (camMgr != null && camMgr.HasUseFoodAction(c)) return true;

        var item = ItemUiPatches.BestCarriedItem(c, sd.id);
        if (item == null || item.WasCollected || item.Pointer == IntPtr.Zero) return false;

        // Нецелевые препараты (морфин и т.п.) запускаем сразу с анимацией без селектора
        if (def != null && !def.LimbTarget)
        {
            MedLogic.StartUse(c, item, def, -1);
            return true;
        }

        var parts = MedLogic.GetTreatableParts(c, item, def);
        if (parts == null || parts.Count == 0)
        {
            if (def != null)
            {
                MedLogic.StartUse(c, item, def, -1);
                return true;
            }
            string msg = TextManager.instance?.GetText(AidTreatUtil.textNoWoundToBandage);
            if (!string.IsNullOrEmpty(msg)) SystemNotificationPanel.ShowNotificationSafe(msg, true);
            return true;
        }

        // Прямой клик по слоту хотбара мышью — сразу запускаем автолечение с анимацией
        if (inputNumber < 0)
        {
            if (isBandage) MedLogic.StartVanillaBandageUse(c, item, parts[0]);
            else MedLogic.StartUse(c, item, def, -1);
            return true;
        }

        _active = true;
        _popupVisible = false;
        _heldKey = (KeyCode)((int)KeyCode.Alpha0 + inputNumber);
        _pressTime = Time.unscaledTime;
        _itemId = sd.id;
        _def = def;
        _isBandage = isBandage;
        _panel = panel;
        _slot = slot;
        _parts.Clear();
        _parts.AddRange(parts);
        _selectedIndex = 0;
        _scrollAccum = 0f;
        _pulseTimer = 0f;

        slot.OnSelect();
        return true;
    }

    public static void Tick()
    {
        if (!_active) return;

        var c = LocalPlayer.Alive();
        var charInput = CharacterInput.instance;
        var camMgr = CharacterActionManager.instance;

        if (c == null
            || !IsAlive(_slot)
            || !IsAlive(_panel)
            || (charInput != null && !charInput.characterInputFlag)
            || (camMgr != null && camMgr.HasUseFoodAction(c))
            || GameInputManager.GetKeyDown(KeyCode.Escape)
            || GameInputManager.GetMouseButtonDown(1))
        {
            Cancel();
            return;
        }

        float scroll = GameInputManager.mouseScrollDelta.y;
        if (Mathf.Abs(scroll) > 0.01f)
        {
            if (!_popupVisible) ShowPopup(c.characterData, TraumaState.For(c));
            _scrollAccum += scroll;
            int totalRows = _parts.Count + 1; // части тела + строка отмены
            while (Mathf.Abs(_scrollAccum) >= 0.5f && totalRows > 0)
            {
                int dir = _scrollAccum < 0f ? 1 : -1;
                _selectedIndex = (_selectedIndex + dir + totalRows) % totalRows;
                _scrollAccum = Mathf.Abs(_scrollAccum) >= 1f
                    ? _scrollAccum - Mathf.Sign(_scrollAccum) * 1f
                    : 0f;
            }
            if (_popupVisible) RefreshPopupVisuals(c.characterData, TraumaState.For(c));
        }

        if (!_popupVisible && Time.unscaledTime - _pressTime >= HoldDelaySeconds)
            ShowPopup(c.characterData, TraumaState.For(c));

        if (_popupVisible)
        {
            _pulseTimer += Time.unscaledDeltaTime;
            RefreshPopupVisuals(c.characterData, TraumaState.For(c));
        }

        if (!GameInputManager.GetKey(_heldKey))
        {
            bool wasVisible = _popupVisible;
            int sel = _selectedIndex;
            int itemId = _itemId;
            var def = _def;
            bool isBandage = _isBandage;
            int chosenPart = (sel >= 0 && sel < _parts.Count) ? _parts[sel] : -1;
            int autoPart = _parts.Count > 0 ? _parts[0] : -1;

            Close();

            var item = ItemUiPatches.BestCarriedItem(c, itemId);
            if (item == null || item.WasCollected || item.Pointer == IntPtr.Zero) return;

            if (!wasVisible)
            {
                if (isBandage)
                {
                    if (autoPart >= 0) MedLogic.StartVanillaBandageUse(c, item, autoPart);
                }
                else
                {
                    MedLogic.StartUse(c, item, def, -1);
                }
                return;
            }

            // Выбрана строка отмены
            if (chosenPart < 0) return;

            if (isBandage) MedLogic.StartVanillaBandageUse(c, item, chosenPart);
            else MedLogic.StartUse(c, item, def, chosenPart);
        }
    }

    private static void Cancel() => Close();

    private static void Close()
    {
        if (IsAlive(_slot))
        {
            try { _slot.OnDeselect(); } catch { }
        }
        DestroyPopup();
        _active = false;
        _popupVisible = false;
        _heldKey = KeyCode.None;
        _itemId = 0;
        _def = null;
        _isBandage = false;
        _panel = null;
        _slot = null;
        _parts.Clear();
        _selectedIndex = 0;
        _scrollAccum = 0f;
    }

    private static void ShowPopup(CharacterData data, CharacterTrauma state)
    {
        if (_popupVisible || !IsAlive(_panel) || !IsAlive(_slot)) return;
        EnsureIconsCaptured();
        Loc.EnsureLanguage(LocalPlayer.Alive());
        BuildPopup(data, state);
        _popupVisible = true;
        RefreshPopupVisuals(data, state);
    }

    private static void BuildPopup(CharacterData data, CharacterTrauma state)
    {
        DestroyPopup();
        if (!IsAlive(_panel) || !IsAlive(_slot)) return;

        var panelRt = _panel.GetComponent<RectTransform>();
        var slotRt = _slot.GetComponent<RectTransform>();
        if (!IsAlive(panelRt) || !IsAlive(slotRt)) return;

        Font font = ResolveFont(_panel, _slot);

        var rootGo = new GameObject("AM_HotbarMedSelector");
        rootGo.transform.SetParent(panelRt, false);
        rootGo.transform.SetAsLastSibling();

        _popupRoot = rootGo.AddComponent<RectTransform>();
        _popupRoot.anchorMin = new Vector2(0.5f, 0.5f);
        _popupRoot.anchorMax = new Vector2(0.5f, 0.5f);

        Rect sr = slotRt.rect;
        Vector3 topMidWorld = slotRt.TransformPoint(new Vector3(sr.center.x, sr.yMax, 0f));
        Vector3 botMidWorld = slotRt.TransformPoint(new Vector3(sr.center.x, sr.yMin, 0f));
        Vector3 leftWorld = slotRt.TransformPoint(new Vector3(sr.xMin, sr.center.y, 0f));
        Vector3 rightWorld = slotRt.TransformPoint(new Vector3(sr.xMax, sr.center.y, 0f));

        Vector3 topMidLocal = panelRt.InverseTransformPoint(topMidWorld);
        Vector3 botMidLocal = panelRt.InverseTransformPoint(botMidWorld);
        Vector3 leftLocal = panelRt.InverseTransformPoint(leftWorld);
        Vector3 rightLocal = panelRt.InverseTransformPoint(rightWorld);

        float slotW = Mathf.Clamp(Mathf.Abs(rightLocal.x - leftLocal.x), 24f, 64f);
        float slotH = Mathf.Clamp(Mathf.Abs(topMidLocal.y - botMidLocal.y), 24f, 64f);

        var canvas = _panel.GetComponentInParent<Canvas>();
        var rootCanvas = IsAlive(canvas) ? canvas.rootCanvas : null;
        var canvasRt = IsAlive(rootCanvas) ? rootCanvas.GetComponent<RectTransform>() : null;
        bool openUp = IsAlive(canvasRt)
            ? canvasRt.InverseTransformPoint(topMidWorld).y <= 0f
            : topMidWorld.y <= Screen.height * 0.55f;

        float cardW = Mathf.Round(slotW * 3.0f);
        float cardH = Mathf.Round(slotH * 1.05f);
        float cancelH = Mathf.Round(slotH * 0.6f);
        float visualHalfW = cardW * PopupScale * 0.5f;

        Vector3 localAnchor = openUp ? topMidLocal : botMidLocal;
        if (IsAlive(canvasRt))
        {
            Rect cr = canvasRt.rect;
            float minX = panelRt.InverseTransformPoint(canvasRt.TransformPoint(new Vector3(cr.xMin, cr.center.y, 0f))).x + visualHalfW + 2f;
            float maxX = panelRt.InverseTransformPoint(canvasRt.TransformPoint(new Vector3(cr.xMax, cr.center.y, 0f))).x - visualHalfW - 2f;
            if (minX <= maxX)
                localAnchor.x = Mathf.Clamp(localAnchor.x, minX, maxX);
        }

        _popupRoot.pivot = new Vector2(0.5f, openUp ? 0f : 1f);
        float totalHeight = _parts.Count * cardH + cancelH + _parts.Count * CardGap;
        _popupRoot.sizeDelta = new Vector2(cardW, totalHeight);
        _popupRoot.localPosition = new Vector3(localAnchor.x, localAnchor.y + (openUp ? 2f : -2f), 0f);
        _popupRoot.localScale = new Vector3(PopupScale, PopupScale, 1f);

        for (int i = 0; i < _parts.Count; i++)
        {
            int partId = _parts[i];
            float topY = -i * (cardH + CardGap);
            _rows.Add(CreatePartCard(_popupRoot, partId, topY, cardW, cardH, font));
        }

        float cancelY = -_parts.Count * (cardH + CardGap);
        _rows.Add(CreateCancelCard(_popupRoot, cancelY, cardW, cancelH, font));

        RefreshPopupVisuals(data, state);
    }

    private static RowUi CreatePartCard(RectTransform parent, int partId, float topY, float cardW, float cardH, Font font)
    {
        var borderGo = CreateUiObject($"PartCard_{partId}", parent, out var borderRt);
        borderRt.anchorMin = new Vector2(0.5f, 1f);
        borderRt.anchorMax = new Vector2(0.5f, 1f);
        borderRt.pivot = new Vector2(0.5f, 1f);
        borderRt.anchoredPosition = new Vector2(0f, topY);
        borderRt.sizeDelta = new Vector2(cardW, cardH);

        var borderImg = AddImage(borderGo, BorderNormal);

        var fillGo = CreateUiObject("Fill", borderRt, out var fillRt);
        Stretch(fillRt, 1.5f, 1.5f, -1.5f, -1.5f);
        var fillImg = AddImage(fillGo, FillNormal);

        // Верхняя плашка заголовка
        var hdrGo = CreateUiObject("HeaderBg", fillRt, out var hdrRt);
        hdrRt.anchorMin = new Vector2(0f, 1f);
        hdrRt.anchorMax = new Vector2(1f, 1f);
        hdrRt.offsetMin = new Vector2(0f, -16f);
        hdrRt.offsetMax = new Vector2(0f, 0f);
        AddImage(hdrGo, HeaderStrip);

        // Название части тела (из локализации игры)
        var lblGo = CreateUiObject("PartName", fillRt, out var lblRt);
        lblRt.anchorMin = new Vector2(0f, 1f);
        lblRt.anchorMax = new Vector2(1f, 1f);
        lblRt.offsetMin = new Vector2(4f, -16f);
        lblRt.offsetMax = new Vector2(-31f, 0f);
        var lblTxt = AddText(lblGo, font, Loc.Part(partId), 10, FontStyle.Bold, TextAnchor.MiddleLeft, TextPrimary);
        lblTxt.resizeTextForBestFit = true;
        lblTxt.resizeTextMinSize = 7;
        lblTxt.resizeTextMaxSize = 10;

        // Правые бейджи статусов (кровотечение / травма) 13x13
        var ic0Go = CreateUiObject("Icon0", fillRt, out var ic0Rt);
        ic0Rt.anchorMin = new Vector2(1f, 1f);
        ic0Rt.anchorMax = new Vector2(1f, 1f);
        ic0Rt.pivot = new Vector2(1f, 1f);
        ic0Rt.anchoredPosition = new Vector2(-2f, -1.5f);
        ic0Rt.sizeDelta = new Vector2(13f, 13f);
        var ic0Img = AddImage(ic0Go, Color.white);
        ic0Img.preserveAspect = true;
        ic0Go.SetActive(false);

        var ic1Go = CreateUiObject("Icon1", fillRt, out var ic1Rt);
        ic1Rt.anchorMin = new Vector2(1f, 1f);
        ic1Rt.anchorMax = new Vector2(1f, 1f);
        ic1Rt.pivot = new Vector2(1f, 1f);
        ic1Rt.anchoredPosition = new Vector2(-16f, -1.5f);
        ic1Rt.sizeDelta = new Vector2(13f, 13f);
        var ic1Img = AddImage(ic1Go, Color.white);
        ic1Img.preserveAspect = true;
        ic1Go.SetActive(false);

        // Полоса HP внизу карточки
        var barBgGo = CreateUiObject("HpTrack", fillRt, out var barBgRt);
        barBgRt.anchorMin = new Vector2(0f, 0f);
        barBgRt.anchorMax = new Vector2(1f, 0f);
        barBgRt.offsetMin = new Vector2(4f, 2.5f);
        barBgRt.offsetMax = new Vector2(-4f, 14.5f);
        AddImage(barBgGo, BarTrackColor);

        var barFillGo = CreateUiObject("HpFill", barBgRt, out var barFillRt);
        barFillRt.anchorMin = new Vector2(0f, 0f);
        barFillRt.anchorMax = new Vector2(1f, 1f);
        barFillRt.offsetMin = new Vector2(1f, 1f);
        barFillRt.offsetMax = new Vector2(-1f, -1f);
        var barFillImg = AddImage(barFillGo, BarGreen);

        var hpGo = CreateUiObject("HpText", barBgRt, out var hpRt);
        Stretch(hpRt, 0f, 0f, 0f, 0f);
        var hpTxt = AddText(hpGo, font, string.Empty, 9, FontStyle.Bold, TextAnchor.MiddleCenter, TextPrimary);
        hpTxt.resizeTextForBestFit = true;
        hpTxt.resizeTextMinSize = 6;
        hpTxt.resizeTextMaxSize = 9;

        return new RowUi
        {
            PartId = partId,
            Border = borderImg,
            Fill = fillImg,
            BarFill = barFillImg,
            BarFillRect = barFillRt,
            Label = lblTxt,
            HpText = hpTxt,
            Icon0 = ic0Img,
            Icon1 = ic1Img
        };
    }

    private static RowUi CreateCancelCard(RectTransform parent, float topY, float cardW, float cancelH, Font font)
    {
        var borderGo = CreateUiObject("CancelCard", parent, out var borderRt);
        borderRt.anchorMin = new Vector2(0.5f, 1f);
        borderRt.anchorMax = new Vector2(0.5f, 1f);
        borderRt.pivot = new Vector2(0.5f, 1f);
        borderRt.anchoredPosition = new Vector2(0f, topY);
        borderRt.sizeDelta = new Vector2(cardW, cancelH);

        var borderImg = AddImage(borderGo, BorderNormal);

        var fillGo = CreateUiObject("Fill", borderRt, out var fillRt);
        Stretch(fillRt, 1.5f, 1.5f, -1.5f, -1.5f);
        var fillImg = AddImage(fillGo, FillNormal);

        var lblGo = CreateUiObject("CancelLabel", fillRt, out var lblRt);
        Stretch(lblRt, 0f, 0f, 0f, 0f);
        var lblTxt = AddText(lblGo, font, "\u2715", 10, FontStyle.Bold, TextAnchor.MiddleCenter, TextMuted);

        return new RowUi
        {
            PartId = -1,
            Border = borderImg,
            Fill = fillImg,
            Label = lblTxt
        };
    }

    private static void RefreshPopupVisuals(CharacterData data, CharacterTrauma state)
    {
        if (!IsAlive(_popupRoot)) return;
        float pulse = 0.55f + 0.45f * Mathf.Sin(_pulseTimer * 6f);

        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            bool selected = i == _selectedIndex;

            if (IsAlive(row.Border)) row.Border.color = selected ? BorderSelected : BorderNormal;
            if (IsAlive(row.Fill)) row.Fill.color = selected ? FillSelected : FillNormal;

            if (row.PartId < 0)
            {
                if (IsAlive(row.Label)) row.Label.color = selected ? BorderSelected : TextMuted;
                continue;
            }

            if (IsAlive(row.Label))
                row.Label.text = Loc.Part(row.PartId);

            var bd = data?.bodypartsData?.GetBodyPartDataByID(row.PartId);
            float hp = bd != null ? bd.hp : 0f;
            float maxHp = bd != null ? Mathf.Max(1f, bd.maxHP) : 1f;
            float ratio = Mathf.Clamp01(hp / maxHp);

            if (IsAlive(row.BarFillRect))
                row.BarFillRect.anchorMax = new Vector2(ratio, 1f);
            if (IsAlive(row.BarFill))
            {
                row.BarFill.color = ratio <= 0f
                    ? BarZero
                    : ratio > 0.5f
                        ? Color.Lerp(BarAmber, BarGreen, (ratio - 0.5f) * 2f)
                        : Color.Lerp(BarRed, BarAmber, ratio * 2f);
            }
            if (IsAlive(row.HpText))
            {
                int dispHp = hp <= 0f ? 0 : Mathf.Max(1, Mathf.RoundToInt(hp));
                int dispMax = Mathf.Max(1, Mathf.RoundToInt(maxHp));
                row.HpText.text = $"{dispHp}/{dispMax}";
            }

            var partTrauma = state != null ? state.Parts[row.PartId] : null;
            bool bleed = (partTrauma != null && partTrauma.HeavyBleed) || (bd != null && bd.isBleeding);
            bool fracture = partTrauma != null && partTrauma.Fracture;

            UpdateBadges(row, bleed, fracture, pulse);
        }
    }

    private static void UpdateBadges(RowUi row, bool bleed, bool fracture, float pulse)
    {
        int slot = 0;
        if (bleed && IsAlive(_bleedSprite))
        {
            AssignBadge(slot == 0 ? row.Icon0 : row.Icon1, _bleedSprite,
                new Color(1f, 0.24f + 0.16f * pulse, 0.24f + 0.16f * pulse, 0.65f + 0.35f * pulse));
            slot++;
        }
        if (fracture && IsAlive(_injurySprite))
        {
            AssignBadge(slot == 0 ? row.Icon0 : row.Icon1, _injurySprite,
                new Color(1f, 0.68f + 0.16f * pulse, 0.22f, 0.65f + 0.35f * pulse));
            slot++;
        }

        if (slot < 1 && IsAlive(row.Icon0)) row.Icon0.gameObject.SetActive(false);
        if (slot < 2 && IsAlive(row.Icon1)) row.Icon1.gameObject.SetActive(false);
    }

    private static void AssignBadge(UiImage img, Sprite sprite, Color tint)
    {
        if (!IsAlive(img)) return;
        img.sprite = sprite;
        img.color = tint;
        img.gameObject.SetActive(true);
    }

    private static void DestroyPopup()
    {
        _rows.Clear();
        if (IsAlive(_popupRoot))
            UnityEngine.Object.Destroy(_popupRoot.gameObject);
        _popupRoot = null;
    }

    private static Font ResolveFont(ShortcutPanel panel, ShortcutUI slot)
    {
        if (IsAlive(_cachedFont)) return _cachedFont;
        if (IsAlive(slot) && IsAlive(slot.numberText) && IsAlive(slot.numberText.font))
            return _cachedFont = slot.numberText.font;
        if (IsAlive(panel))
        {
            var txt = panel.GetComponentInChildren<UiText>(true);
            if (IsAlive(txt) && IsAlive(txt.font))
                return _cachedFont = txt.font;
        }
        var builtin = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (IsAlive(builtin)) return _cachedFont = builtin;
        builtin = Resources.GetBuiltinResource<Font>("Arial.ttf");
        if (IsAlive(builtin)) return _cachedFont = builtin;
        return null;
    }

    private static void EnsureIconsCaptured()
    {
        if (IsAlive(_bleedSprite) && IsAlive(_injurySprite)) return;
        var found = UnityEngine.Object.FindObjectsOfType<CharacterBodyPartUI>(true);
        if (found == null) return;
        for (int i = 0; i < found.Length; i++)
            CaptureIcons(found[i]);
    }

    private static GameObject CreateUiObject(string name, RectTransform parent, out RectTransform rt)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        rt = go.AddComponent<RectTransform>();
        rt.localScale = Vector3.one;
        return go;
    }

    private static void Stretch(RectTransform rt, float left, float bottom, float right, float top)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(right, top);
    }

    private static UiImage AddImage(GameObject go, Color color)
    {
        var img = go.AddComponent<UiImage>();
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    private static UiText AddText(GameObject go, Font font, string text, int size, FontStyle style, TextAnchor align, Color color)
    {
        var txt = go.AddComponent<UiText>();
        if (IsAlive(font)) txt.font = font;
        txt.text = text;
        txt.fontSize = size;
        txt.fontStyle = style;
        txt.alignment = align;
        txt.color = color;
        txt.horizontalOverflow = HorizontalWrapMode.Wrap;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        txt.raycastTarget = false;
        return txt;
    }

    private static bool IsAlive(UnityEngine.Object obj)
        => obj != null && !obj.WasCollected && obj.Pointer != IntPtr.Zero;
}
