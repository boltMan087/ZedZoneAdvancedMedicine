using System;
using System.Collections.Generic;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace AdvancedMedicine.Items;

internal static class CompanionHealthPanel
{
    private static readonly Color Surface = new(0.09f, 0.085f, 0.08f, 0.98f);
    private static readonly Color Row = new(0.15f, 0.14f, 0.13f, 1f);
    private static readonly Color Available = new(0.26f, 0.19f, 0.12f, 1f);
    private static readonly Color Accent = new(1f, 0.65f, 0.28f, 1f);
    private static readonly Color Primary = new(0.93f, 0.90f, 0.85f, 1f);
    private static readonly Color Muted = new(0.73f, 0.71f, 0.68f, 1f);
    private static readonly Color Wounded = new(0.98f, 0.52f, 0.43f, 1f);

    private sealed record PartRow(Button Button, Image Background, Text Name, Text Hp, Text Status);

    private static readonly PartRow[] Rows = new PartRow[TraumaState.Count];
    private static PartRow _bloodRow;
    private static Text _triage;
    private static RectTransform _root;
    private static CharacterBodyPartsPanel _anatomy;
    private static HumanCharacterController _medic;
    private static HumanCharacterController _patient;
    private static Action _general;
    private static float _nextRefresh;
    private static CompanionPatientHold _patientHold;
    internal static bool IsOpeningGeneral { get; private set; }
    internal static CharacterBodyPartsPanel Anatomy => _anatomy;
    internal static RectTransform Root => _root;

    internal static bool Owns(CharacterBodyPartsPanel panel) =>
        _anatomy != null && panel != null && panel.Pointer == _anatomy.Pointer;

    internal static bool TryOpen(HumanCharacterController medic, HumanCharacterController patient, Action general)
    {
        if (!CompanionTreatment.IsAvailable(medic, patient)) return false;
        var (patientData, _, _) = CompanionTreatment.ReadPatient(patient);
        if (patientData == null) return false;
        var player = PlayerPanel.instance;
        if (player == null || GameController.instance?.mainCanvas == null) return false;
        var source = player.bodyPartsPanel ?? player.transform.Find("CharacterBodyPartsPanel")?.GetComponent<CharacterBodyPartsPanel>();
        var sourceRect = source != null ? source.GetComponent<RectTransform>() : null;
        if (sourceRect == null || sourceRect.rect.width <= 0f || sourceRect.rect.height <= 0f) return false;

        Close();
        try
        {
            Loc.EnsureLanguage(medic);
            _medic = medic;
            _patient = patient;
            _patientHold = CompanionPatientHold.Acquire(patient);
            _general = general;
            _root = Box("AM_CompanionHealth", GameController.instance.mainCanvas.transform);
            _root.gameObject.SetActive(false);
            _root.anchorMin = Vector2.zero;
            _root.anchorMax = Vector2.one;
            _root.offsetMin = Vector2.zero;
            _root.offsetMax = Vector2.zero;
            Fill(_root, new Color(0f, 0f, 0f, 0.35f));
            _root.SetAsLastSibling();

            const float width = 466f;
            const float height = 448f;
            var card = Box("Card", _root, width, height);
            Fill(card, Surface);
            var canvasRect = GameController.instance.mainCanvas.GetComponent<RectTransform>();
            if (canvasRect != null && canvasRect.rect.width > 0f && canvasRect.rect.height > 0f)
            {
                float scale = Mathf.Min(1f, Mathf.Min((canvasRect.rect.width - 16f) / width, (canvasRect.rect.height - 16f) / height));
                card.localScale = new Vector3(scale, scale, 1f);
            }
            Fill(Box("Divider", card, width - 24f, 1f, 0f, 176f), new Color(0.38f, 0.27f, 0.16f, 1f));

            var figure = Box("Silhouette", card, 176f, 352f, -130f, -6f);
            var clone = UnityEngine.Object.Instantiate(source.gameObject, figure, false);
            var cloneRect = clone.GetComponent<RectTransform>();
            cloneRect.anchorMin = cloneRect.anchorMax = cloneRect.pivot = new Vector2(0.5f, 0.5f);
            cloneRect.anchoredPosition = Vector2.zero;
            cloneRect.sizeDelta = sourceRect.rect.size;
            cloneRect.localScale = Vector3.one;
            Fill(figure, new Color(0.12f, 0.115f, 0.11f, 1f)).raycastTarget = false;
            _anatomy = clone.GetComponent<CharacterBodyPartsPanel>();
            _anatomy.characterData = patientData;
            _anatomy.Init();
            if (_anatomy.bodyPartUIAry?.Length != TraumaState.Count)
                throw new InvalidOperationException("The native health panel does not contain six parts.");
            foreach (var part in _anatomy.bodyPartUIAry)
                if (part != null) part.hitEffectEndFrameFlag = 0f;
            clone.SetActive(true);

            var font = _anatomy.characterBodyDataText?.font ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_anatomy.characterBodyDataText != null) _anatomy.characterBodyDataText.gameObject.SetActive(false);
            Label(Box("Patient", card, 384f, 38f, -26f, 199f), font, patientData.characterName, 22, Accent);
            var close = Box("Close", card, 34f, 32f, 201f, 199f);
            Click(close, Fill(close, Row), () => Close());
            Label(Box("Label", close, 34f, 32f), font, "×", 23, Primary).alignment = TextAnchor.MiddleCenter;

            for (int part = 0; part < Rows.Length; part++)
            {
                int partId = part;
                Rows[part] = MakeRow(card, font, $"Part{part}", 146f - part * 50f, 67f, () => SelectPart(partId));
            }
            _bloodRow = MakeRow(card, font, "Blood", -154f, 112f, Transfuse);
            _bloodRow.Name.text = Loc.Get("ally.blood");
            _triage = Label(Box("Triage", card, 176f, 32f, -130f, -199f), font, "", 14, Wounded);
            _triage.alignment = TextAnchor.MiddleCenter;

            if (general != null && CompanionTreatment.HasGeneralOptions(medic, patient))
            {
                var generalRow = Box("GeneralAid", card, 230f, 28f, 93f, -196f);
                Click(generalRow, Fill(generalRow, Row), OpenGeneral);
                Label(Box("Label", generalRow, 210f, 28f), font, Loc.Get("ally.general_aid"), 14, Primary).alignment = TextAnchor.MiddleCenter;
            }

            _root.gameObject.SetActive(true);
            foreach (var image in clone.GetComponentsInChildren<Image>(true))
                if (image.GetComponentInParent<CharacterBodyPartUI>(true) == null) image.enabled = false;
            // The treatment rows show injury text. Keep the cloned silhouette's clickable graphics.
            foreach (var text in clone.GetComponentsInChildren<Text>(true))
            {
                text.enabled = false;
                text.raycastTarget = false;
            }
            FitSilhouette(cloneRect, figure.rect.size - new Vector2(16f, 16f));
            _anatomy.Refresh();
            Refresh();
            return true;
        }
        catch
        {
            Close();
            throw;
        }
    }

    private static void FitSilhouette(RectTransform clone, Vector2 space)
    {
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        foreach (var part in _anatomy.bodyPartUIAry)
        {
            var rect = part?.bodyPartImage?.rectTransform;
            if (rect == null) continue;
            var bounds = rect.rect;
            Include(bounds.xMin, bounds.yMin);
            Include(bounds.xMin, bounds.yMax);
            Include(bounds.xMax, bounds.yMin);
            Include(bounds.xMax, bounds.yMax);

            void Include(float x, float y)
            {
                Vector2 point = clone.InverseTransformPoint(rect.TransformPoint(new Vector3(x, y, 0f)));
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
        }
        var size = max - min;
        if (size.x <= 0f || size.y <= 0f) return;
        float scale = Mathf.Min(space.x / size.x, space.y / size.y);
        clone.localScale = new Vector3(scale, scale, 1f);
        clone.anchoredPosition = -(min + max) * (0.5f * scale);
    }

    internal static bool Close()
    {
        var hold = _patientHold;
        _patientHold = null;
        hold?.Dispose();
        var root = _root;
        if (ReferenceEquals(root, null)) return false;
        var bodyParts = _anatomy != null ? _anatomy.bodyPartUIAry : null;
        if (bodyParts != null)
            foreach (var part in bodyParts)
                if (part != null) DescriptionTipPanel.CloseIfTarget(part.GetComponent<RectTransform>());
        _root = null;
        _anatomy = null;
        _medic = null;
        _patient = null;
        _general = null;
        _bloodRow = null;
        _triage = null;
        Array.Clear(Rows, 0, Rows.Length);
        if (root == null) return false;
        root.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(root.gameObject);
        return true;
    }

    internal static void Tick()
    {
        if (_root == null) { Close(); return; }
        if (!CompanionTreatment.IsAvailable(_medic, _patient)) { Close(); return; }
        if (_patient.isNetPuppet) CoopTreatment.Refresh(_patient);
        if (Time.unscaledTime < _nextRefresh) return;
        Refresh();
    }

    internal static string PartName(HumanCharacterController patient, int part)
    {
        var wound = CompanionTreatment.ReadPatient(patient).Data?.bodypartsData?.GetBodyPartDataByID(part);
        string name = wound != null ? TraumaUi.PartName(wound) : null;
        return string.IsNullOrEmpty(name) ? Loc.Part(part) : name;
    }

    internal static void SelectPart(int part)
    {
        var medic = _medic;
        var patient = _patient;
        var general = _general;
        var tools = ToolSelectManager.instance;
        if (tools == null || !CompanionTreatment.IsAvailable(medic, patient) || part < 0 || part >= TraumaState.Count) return;
        var menu = CompanionTreatment.BuildPartMenu(medic, patient, part, () => TryOpen(medic, patient, general));
        if (menu.toolDataList_topside.Count == 0)
        {
            TraumaUi.NotifyKey("ally.no_treatment");
            return;
        }
        Close();
        CompanionPatientHold.OpenSelection(patient, menu);
    }

    private static void OpenGeneral()
    {
        var open = _general;
        Close();
        InvokeGeneral(open);
    }

    private static void InvokeGeneral(Action open)
    {
        IsOpeningGeneral = true;
        try { open?.Invoke(); }
        finally { IsOpeningGeneral = false; }
    }

    private static void Transfuse()
    {
        if (CompanionTreatment.StartTransfusion(_medic, _patient)) Close();
        else Tick();
    }

    private static void Refresh()
    {
        _nextRefresh = Time.unscaledTime + 0.2f;
        var (patientData, state, rules) = CompanionTreatment.ReadPatient(_patient);
        if (patientData == null || state == null) { Close(); return; }
        var data = patientData.bodypartsData;
        if (_patient.isNetPuppet) _anatomy.Refresh();
        var treatable = CompanionTreatment.TreatableParts(_medic, _patient);
        int first = -1;
        int highest = 0;
        for (int part = 0; part < Rows.Length; part++)
        {
            var row = Rows[part];
            var wound = data?.GetBodyPartDataByID(part);
            row.Button.interactable = treatable[part];
            row.Background.color = treatable[part] ? Available : Row;
            row.Name.text = PartName(_patient, part);
            row.Name.color = treatable[part] ? Accent : Primary;
            row.Hp.text = wound == null ? "—" : $"{wound.hp:0}/{wound.maxHP:0}";
            row.Status.text = wound == null ? "—" : Status(wound, state, data, part, rules);
            int priority = MedLogic.TriagePriority(state, data, wound, part, rules);
            row.Status.color = priority > 0 ? Wounded : Muted;
            if (priority > highest)
            {
                highest = priority;
                first = part;
            }
        }
        _triage.text = first >= 0 ? Loc.Format("triage.first", PartName(_patient, first)) : "";

        var blood = patientData.characterStatusData;
        bool needsBlood = CompanionTreatment.NeedsBlood(_patient);
        bool canTransfuse = needsBlood && CompanionTreatment.FindBloodBag(_medic) != null;
        _bloodRow.Button.interactable = canTransfuse;
        _bloodRow.Background.color = canTransfuse ? Available : Row;
        _bloodRow.Name.color = needsBlood ? Wounded : Primary;
        _bloodRow.Hp.text = blood == null ? "—" : Loc.Format("ally.blood_volume", blood.bloodVolume, BloodState.MaxBlood);
        _bloodRow.Status.text = blood == null ? "—" :
            Loc.Get(canTransfuse ? "ally.transfuse" : needsBlood ? "ally.no_blood_bag" : "ally.blood_full");
        _bloodRow.Status.color = canTransfuse ? Accent : Muted;
    }

    private static string Status(CharacterBodyPartData wound, CharacterTrauma state, CharacterBodyPartsData data,
        int part, MedLogic.TreatmentRules rules)
    {
        var p = state.Parts[part];
        var labels = new List<string>(3);
        if (p.HeavyBleed) labels.Add(Loc.Get("status.heavy_bleed"));
        else if (wound.isBleeding) labels.Add(Loc.Get("ally.bleeding"));
        if (p.Fracture) labels.Add(Loc.Get("status.fracture"));
        if (VitalZeroCondition.IsCriticalPart(state, data, part, rules.Preset)) labels.Add(Loc.Get("status.critical"));
        if (p.Tourniquet) labels.Add(Loc.Get("status.tourniquet"));
        if (p.Splinted) labels.Add(Loc.Get("status.splinted"));
        if (wound.bandageData != null) labels.Add(Loc.Get("ally.bandaged"));
        if (labels.Count == 0) labels.Add(Loc.Get(wound.isFullyRecovered ? "ally.healthy" : "ally.injured"));
        return string.Join(" · ", labels);
    }

    private static PartRow MakeRow(RectTransform card, Font font, string id, float y, float valueWidth, Action action)
    {
        var root = Box(id, card, 230f, 44f, 93f, y);
        var bg = Fill(root, Row);
        var button = Click(root, bg, action);
        float nameWidth = 205f - valueWidth;
        var name = Label(Box("Name", root, nameWidth, 22f, -104.5f + nameWidth * 0.5f, 9f), font, "", 15, Primary);
        var hp = Label(Box("HP", root, valueWidth, 22f, 104.5f - valueWidth * 0.5f, 9f), font, "", 14, Primary);
        hp.alignment = TextAnchor.MiddleRight;
        var status = Label(Box("Status", root, 209f, 18f, 0f, -11f), font, "", 13, Muted);
        return new PartRow(button, bg, name, hp, status);
    }

    private static RectTransform Box(string name, Transform parent, float w = 0, float h = 0, float x = 0, float y = 0)
    {
        var obj = new GameObject(name);
        var rect = obj.AddComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(w, h);
        rect.anchoredPosition = new Vector2(x, y);
        return rect;
    }

    private static Image Fill(RectTransform rect, Color color)
    {
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        return image;
    }

    private static Text Label(RectTransform rect, Font font, string value, int size, Color color)
    {
        var label = rect.gameObject.AddComponent<Text>();
        label.font = font;
        label.fontSize = size;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 9;
        label.resizeTextMaxSize = size;
        label.alignment = TextAnchor.MiddleLeft;
        label.color = color;
        label.raycastTarget = false;
        label.supportRichText = false;
        label.text = value;
        return label;
    }

    private static Button Click(RectTransform rect, Image background, Action action)
    {
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = background;
        button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(action));
        return button;
    }
}

[HarmonyPatch(typeof(CharacterBodyPartUI), nameof(CharacterBodyPartUI.OnPointerClick))]
internal static class Patch_CompanionBodyPartClick
{
    private static bool Prefix(CharacterBodyPartUI __instance, PointerEventData eventData)
    {
        if (!CompanionHealthPanel.Owns(__instance.bodyPartsPanel)) return true;
        try
        {
            if (eventData == null || eventData.button == PointerEventData.InputButton.Left)
                CompanionHealthPanel.SelectPart(__instance.bodyPartId);
        }
        catch (Exception e) { Plugin.Logger.LogError($"[AllyTreat] select body part: {e}"); }
        return false;
    }
}

[HarmonyPatch(typeof(PauseMenuPanel), nameof(PauseMenuPanel.OpenPanel))]
internal static class Patch_CloseCompanionHealthOnPause
{
    private static bool Prefix() => !CompanionHealthPanel.Close();
}
