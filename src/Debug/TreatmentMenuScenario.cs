using System;
using System.Collections.Generic;
using System.Linq;
using AdvancedMedicine.Api;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AdvancedMedicine.DebugTools;

// Runs only in the isolated, opt-in game bridge.
internal sealed class TreatmentMenuScenario : IDisposable
{
    private readonly HumanCharacterController _player = LocalPlayer.Alive();
    private readonly List<ItemData> _supplies = new();
    private readonly List<(InventoryData Inventory, InventoryData.LayoutSnapshot Layout)> _inventories = new();
    private string _trauma;
    private (float Hp, float Bleed, ItemData Bandage)[] _wounds;
    private float _playerHp;
    private float _playerBlood;
    private float _timeScale;
    private ItemData _chosen;
    private float _deadline;
    private int _rows;
    private bool _started;
    private float _tooltipReadyAt;
    private float _menuReadyAt;

    internal bool ActionRunning => _started;

    internal object Tick()
    {
        if (_wounds == null)
        {
            Prepare();
            return null;
        }
        if (!_started)
        {
            var panel = ToolSelectPanel.instance;
            Require(panel.gameObject.activeInHierarchy && panel.rows.Count == _rows,
                "The native selector did not build all treatment rows.");
            Require(panel.scrollRect != null && panel.listContent.rect.height > panel.scrollAreaRT.rect.height,
                "A long treatment list did not use the native scroll viewport.");
            Require(panel.card.rect.height < Screen.height / panel.rootCanvas.scaleFactor,
                "The treatment card is taller than the screen.");
            if (_menuReadyAt == 0f)
            {
                _menuReadyAt = Time.realtimeSinceStartup + 0.5f;
                return null;
            }
            if (Time.realtimeSinceStartup < _menuReadyAt) return null;
            Require(panel.cardGroup.alpha > 0.9f, $"The native menu is invisible (alpha={panel.cardGroup.alpha}, timeScale={Time.timeScale}).");
            var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            panel.card.GetWorldCorners(corners);
            var camera = panel.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : panel.rootCanvas.worldCamera;
            foreach (var corner in corners)
            {
                var point = RectTransformUtility.WorldToScreenPoint(camera, corner);
                Require(point.x >= 0f && point.x <= Screen.width && point.y >= 0f && point.y <= Screen.height,
                    $"The treatment menu is outside the screen: {point}, screen={Screen.width}x{Screen.height}.");
            }
            GameTestBridge.CaptureUi("treatment_menu", panel.card.gameObject, center: true);
            // Exercise the real rendered row callback, then wait for native use-food completion.
            var chosen = panel.rows.ToArray().First(row => row.toolData?.itemData?.Pointer == _chosen.Pointer);
            if (_tooltipReadyAt == 0f)
            {
                chosen.OnPointerEnter(null);
                _tooltipReadyAt = Time.realtimeSinceStartup + 0.25f;
                return null;
            }
            if (Time.realtimeSinceStartup < _tooltipReadyAt) return null;
            string forecast = MedLogic.DescribePartUse(_player, _chosen, MedItems.Get(_chosen.itemId), TraumaState.RArm);
            Require(DescriptionTipPanel.instance.informationText.text.Contains(forecast) &&
                DescriptionTipPanel.instance.informationText.isActiveAndEnabled,
                "The treatment forecast is missing from the native hover tooltip.");
            GameTestBridge.CaptureUi("treatment_menu_tooltip", DescriptionTipPanel.instance.gameObject, center: true);
            chosen.OnPointerExit(null);
            ForecastChosenKit();
            _started = true;
            chosen.OnClick();
            Require(CharacterActionManager.instance.HasUseFoodAction(_player), "Selecting a kit did not start treatment.");
            GameController.instance.SetTimeScale(1f);
            _deadline = Time.realtimeSinceStartup + 12f;
            return null;
        }
        if (CharacterActionManager.instance.HasUseFoodAction(_player))
        {
            Require(Time.realtimeSinceStartup < _deadline, "Treatment did not finish.");
            return null;
        }
        var right = Part(TraumaState.RArm);
        var left = Part(TraumaState.LArm);
        Require(!right.isBleeding && !TraumaState.Local.Parts[TraumaState.RArm].HeavyBleed,
            "The selected right-arm wound was not treated.");
        Require(left.isBleeding, "Treatment changed the unselected left-arm wound.");
        Require(MedItems.GetPoints(_chosen, MedItems.Get(_chosen.itemId)) < 75,
            "The selected medkit was not charged.");
        return new { passed = true, rows = _rows, nativeScrolling = true, targetedTreatment = true };
    }

    private void ForecastChosenKit()
    {
        GameHealthPublisher.Update(_player);
        var world = MedicineApi.Connect().OpenCurrentWorld().Value;
        var capture = new GameMedkitCapture(world);
        var publication = capture.Capture();
        var patient = world.LocalPatient;
        var procedure = MedkitPublication.Procedure;
        var selected = publication.ListAvailable(patient, procedure).Value
            .Single(item => item.ItemDefinitionId == _chosen.itemId && item.Available.MedkitPoints == 75);
        var request = new TreatmentQuoteRequest(patient, patient, procedure, selected.Reference, new(BodyPart.RightArm));
        var def = MedItems.Get(_chosen.itemId);
        try
        {
            MedItems.SetPoints(_chosen, def, 74, _player.characterData);
            var updated = capture.Capture();
            var changed = updated.ListAvailable(patient, procedure).Value.Single(item => item.Reference.Key == selected.Reference.Key);
            Require(changed.Reference.Version > selected.Reference.Version &&
                updated.Prepare(request).Status == ApiStatus.RevisionConflict, "The previous kit version remains valid.");
        }
        finally { MedItems.SetPoints(_chosen, def, 75, _player.characterData); }
        var restored = capture.Capture();
        var current = restored.ListAvailable(patient, procedure).Value.Single(item => item.Reference.Key == selected.Reference.Key);
        var forecast = restored.Prepare(request with { Item = current.Reference });
        var native = MedLogic.AllocatePart(TraumaState.Local, _player.characterData.bodypartsData,
            TraumaState.RArm, Part(TraumaState.RArm), 75);
        Require(forecast.IsSuccess && forecast.Value.Quote.Cost.MedkitPoints == 75 - native.PointsLeft,
            "The API forecast disagrees with native allocation for the same observations.");
    }

    private void Prepare()
    {
        Require(_player != null, "No local player.");
        _trauma = TraumaState.Local.Serialize();
        _playerHp = _player.hp;
        _playerBlood = _player.characterData.characterStatusData.bloodVolume;
        _timeScale = Time.timeScale;
        _wounds = new (float, float, ItemData)[TraumaState.Count];
        for (int id = 0; id < _wounds.Length; id++)
        {
            var wound = Part(id);
            _wounds[id] = (wound.hp, wound.bleedingStopTime, wound.bandageData);
            wound.hp = wound.maxHP;
            wound.bleedingStopTime = 0f;
            wound.bandageData = null;
        }
        TraumaState.Local.Reset();
        // Free the copied save's packed bags, then restore their native layout after the test.
        foreach (var inventory in _player.characterData.GetCarriedInventoryList())
            _inventories.Add((inventory, inventory.CaptureLayoutSnapshot()));
        foreach (var (inventory, _) in _inventories)
            foreach (var item in inventory.itemList.ToArray()) inventory.RemoveItem(item, false);
        foreach (var def in MedItems.Available) Add(def.Id, def.Capacity);
        _chosen = Add(777003, 75);
        Add(777003, 0); // An empty kit must never replace the usable candidate.
        Add(AidTreatUtil.itemIdBandage, null);
        var right = Part(TraumaState.RArm);
        var left = Part(TraumaState.LArm);
        right.hp = right.maxHP - 20f;
        left.bleedingStopTime = GameController.instance.gameData.inGameTime + 300f;
        HeavyBleedCondition.SetActive(TraumaState.Local, TraumaState.RArm, right, true);
        TraumaState.Local.SetFracture(TraumaState.RArm, true);
        PlayerPanel.instance.OpenPanel();
        var part = PlayerPanel.instance.bodyPartsPanel.bodyPartUIAry.First(p => p.bodyPartId == TraumaState.RArm);
        part.OnPointerClick(new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left });
        var panel = ToolSelectPanel.instance;
        Require(panel.gameObject.activeInHierarchy && Ui_BodyPartMenu.Origin(panel)?.Pointer == part.Pointer &&
            panel.toolSelectData?.targetGameObject == _player.gameObject,
            "Clicking the local silhouette did not open its treatment selector.");
        var menu = panel.toolSelectData;
        var ids = new HashSet<int>();
        foreach (var tool in menu.toolDataList_topside)
        {
            Require(tool.itemData != null && ids.Add(tool.itemData.itemId), "A generic or duplicate treatment row remains.");
            Require(!tool.interactStr.Contains('\n'), "Treatment forecasts are still embedded in row titles.");
        }
        Require(ids.Contains(AidTreatUtil.itemIdBandage) && ids.Contains(_chosen.itemId), "Native bandages or kits disappeared.");
        Require(!ButtonsPanel.instance.gameObject.activeInHierarchy, "The old button panel is still open.");
        _rows = ids.Count;
        part.OnPointerClick(new PointerEventData(UnityEngine.EventSystems.EventSystem.current)
            { button = PointerEventData.InputButton.Right });
        Require(panel.gameObject.activeInHierarchy, "Right-click changed the treatment selector.");
        part.OnPointerClick(null);
        Require(!panel.gameObject.activeInHierarchy, "A repeated limb click did not close the menu.");
        // Preserve the native removal action alongside mod treatment on a bandaged part.
        right.bandageData = new ItemData { itemId = AidTreatUtil.itemIdBandage, itemNumberFloat = 1f };
        var bandaged = Ui_BodyPartMenu.Build(part, _player);
        Require(bandaged.toolDataList_rightside.Count == 1 &&
            bandaged.toolDataList_topside.ToArray().All(t => t.itemData.itemId != AidTreatUtil.itemIdBandage),
            "Bandage removal or native bandage availability is incorrect.");
        bandaged.toolDataList_rightside[0].Execute();
        Require(right.bandageData == null, "The native remove-bandage callback failed.");
        part.OnPointerClick(null);
    }

    private ItemData Add(int id, int? points)
    {
        var item = ItemManager.instance.GetRandomDataByAttr(ItemManager.instance.GetItemAttrById(id), false);
        var def = MedItems.Get(id);
        if (def?.Kind == MedItems.Kind.Medkit) MedItems.SetPoints(item, def, points.Value, _player.characterData);
        item.itemNumberFloat = 1f;
        Require(_player.AddItemToCharacter(item), $"No room for test supply {id}.");
        var carried = MedLogic.FindAvailableItem(_player, item, null, matchSerial: def?.Kind == MedItems.Kind.Medkit);
        if (carried == null && def?.Kind != MedItems.Kind.Medkit)
            carried = ItemUiPatches.BestCarriedItem(_player, id);
        Require(carried != null, $"Test supply {id} was not carried.");
        _supplies.Add(carried);
        return carried;
    }

    private CharacterBodyPartData Part(int id) => _player.characterData.bodypartsData.GetBodyPartDataByID(id);

    public void Dispose()
    {
        CharacterActionManager.instance?.CancelPlayerAction();
        ToolSelectPanel.instance?.ClosePanel(false);
        PlayerPanel.CloseAllInventoryUI();
        if (_wounds == null) return;
        for (int id = 0; id < _wounds.Length; id++)
        {
            var wound = Part(id);
            wound.hp = _wounds[id].Hp;
            wound.bleedingStopTime = _wounds[id].Bleed;
            wound.bandageData = _wounds[id].Bandage;
        }
        TraumaState.Local.Deserialize(_trauma);
        _player.hp = _playerHp;
        _player.characterData.characterStatusData.bloodVolume = _playerBlood;
        foreach (var item in _supplies)
        {
            var carried = MedLogic.FindAvailableItem(_player, item, null, matchSerial: MedItems.Get(item.itemId)?.Kind == MedItems.Kind.Medkit);
            if (carried != null) MedLogic.ConsumeCarriedItem(_player, carried);
        }
        foreach (var (inventory, layout) in _inventories) inventory.RestoreLayoutSnapshot(layout);
        GameController.instance.SetTimeScale(_timeScale);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
