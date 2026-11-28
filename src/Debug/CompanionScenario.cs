using System;
using System.Collections.Generic;
using AdvancedMedicine.Items;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;
using UnityEngine;
using UnityEngine.UI;

namespace AdvancedMedicine.DebugTools;

internal sealed class CompanionScenario : IDisposable
{
    private const int Dressing = 777010;
    private const int Medkit = 221;
    private const int Cloth = 30;
    private readonly string _name;
    private readonly HumanCharacterController _medic;
    private readonly List<ItemData> _supplies = new();
    private GOAPNPCData _npc;
    private ItemData _chosen;
    private ItemData _otherKit;
    private float _readyAt;
    private float _startedAt;
    private float _startedGameTime;
    private float _preMenuScale;
    private float _menuScale;
    private float _restoredScale;
    private float _timeout;
    private bool _anatomyOpened;
    private bool _menuOpened;
    private bool _actionStarted;
    private bool _cancelled;
    private bool _woundClosed;
    private bool _bloodRestored;
    private bool _selfCarePrepared;
    private Snapshot _before;
    private Vector2 _heldPosition;
    private GOAPAction _moveOrder;
    private float _maxPatientDrift;
    private readonly string _medicTrauma;
    private readonly float _medicHp;
    private readonly float _medicBlood;
    private readonly bool _ownsMedicFreeze;
    private readonly (float Hp, float Bleed)[] _medicWounds = new (float, float)[TraumaState.Count];

    internal CompanionScenario(string name)
    {
        if (name is not ("companion_dressing" or "companion_medkit" or "companion_cancel" or "companion_wound_closed"
            or "companion_cloth" or "companion_transfusion" or "companion_transfusion_full" or "companion_self_care"
            or "companion_moving" or "companion_moving_cancel"))
            throw new ArgumentException("Unknown game test scenario.");
        _name = name;
        _medic = LocalPlayer.Alive() ?? throw new InvalidOperationException("The test player is absent.");
        _medicTrauma = TraumaState.For(_medic).Serialize();
        _medicHp = _medic.hp;
        _medicBlood = _medic.characterData.characterStatusData.bloodVolume;
        for (int id = 0; id < _medicWounds.Length; id++)
        {
            var wound = Part(_medic, id);
            _medicWounds[id] = (wound.hp, wound.bleedingStopTime);
            wound.hp = wound.maxHP;
            wound.bleedingStopTime = 0f;
        }
        TraumaState.For(_medic).Reset();
        _medic.hp = TraumaSystem.MaxHp(_medic);
        _medic.characterData.characterStatusData.bloodVolume = BloodState.MaxBlood;
        // The copied world can push the medic through physics while menus are
        // open. Keep the fixture's medic still; patient movement remains tested.
        _ownsMedicFreeze = !_medic.isScriptedMoveFreezeActive;
        if (_ownsMedicFreeze) _medic.BeginScriptedMoveFreeze();
    }

    private bool UsesMedkit => _name is "companion_medkit" or "companion_moving";
    private bool MovingPatient => _name is "companion_moving" or "companion_moving_cancel";
    private bool CancelTreatment => _name is "companion_cancel" or "companion_moving_cancel";
    private bool UsesBlood => _name is "companion_transfusion" or "companion_transfusion_full";
    private bool SelfCare => _name == "companion_self_care";
    private int ItemId => UsesBlood ? AidTreatUtil.itemIdBloodBag : UsesMedkit ? Medkit : _name == "companion_cloth" ? Cloth : Dressing;
    private HumanCharacterController Patient => _npc?.agentCache?.humanCharacter;
    internal bool ActionRunning => (_actionStarted || _selfCarePrepared) && !_cancelled;
    internal bool OwnsPatient(HumanCharacterController character) =>
        character != null && Patient?.Pointer == character.Pointer;
    internal bool IsSelfCareAgent(GOAPAgent agent) =>
        SelfCare && _selfCarePrepared && agent != null && _npc?.agentCache?.Pointer == agent.Pointer;

    internal object Tick()
    {
        if (_npc == null)
        {
            _npc = TestMode.SpawnTestAlly(selfTreatment: false, automated: true);
            Require(_npc != null, "Could not create the test companion.");
            _npc.agentCache.enabled = false;
            _readyAt = Time.realtimeSinceStartup + 0.5f;
            return null;
        }

        if (!_actionStarted)
        {
            if (Time.realtimeSinceStartup < _readyAt) return null;
            if (SelfCare) StartSelfCare();
            else if (!_anatomyOpened) OpenTreatment();
            else if (!_menuOpened) SelectBodyPart();
            else SelectTreatment();
            return null;
        }

        if (CancelTreatment && !_cancelled)
        {
            CharacterActionManager.instance.CancelPlayerAction();
            _cancelled = true;
        }
        if (_name == "companion_wound_closed" && !_woundClosed)
        {
            Part(Patient, TraumaState.RArm).bleedingStopTime = 0f;
            _woundClosed = true;
        }
        if (_name == "companion_transfusion_full" && !_bloodRestored)
        {
            Patient.characterData.characterStatusData.bloodVolume = BloodState.MaxBlood;
            _bloodRestored = true;
        }

        if (SelfCare ? HasSelfAction() : CharacterActionManager.instance.HasPlayerAction())
        {
            if (MovingPatient)
            {
                float drift = Vector2.Distance(_heldPosition, Patient.transform.position);
                _maxPatientDrift = Mathf.Max(_maxPatientDrift, drift);
                Require(!Patient.canMove && !_npc.agentCache.enabled && drift < 0.1f,
                    $"The moving patient was not held during treatment (drift={drift}).");
            }
            Require(Time.realtimeSinceStartup < _timeout,
                $"Treatment timed out (scale before/during/after menu: {_preMenuScale}/{_menuScale}/{_restoredScale}, " +
                $"current scale={Time.timeScale}, game seconds={Time.time - _startedGameTime:0.###}).");
            return null;
        }

        var after = Observe();
        if (MovingPatient)
        {
            Require(!Patient.isScriptedMoveFreezeActive && _npc.agentCache.enabled && Patient.canMove,
                "Treatment left the companion's movement or AI disabled.");
            Require(_npc.agentCache.forcedAction?.Pointer == _moveOrder.Pointer,
                "Treatment discarded the companion's existing movement order.");
        }
        string[] errors = Validate(after);
        return new { scenario = _name, passed = errors.Length == 0, errors, before = _before, after,
            elapsedSeconds = Time.realtimeSinceStartup - _startedAt, maxPatientDrift = _maxPatientDrift };
    }

    private bool HasSelfAction()
    {
        foreach (var action in CharacterActionManager.instance.actionDataList)
            if (action?.character?.Pointer == Patient.Pointer) return true;
        return false;
    }

    private void StartSelfCare()
    {
        if (_selfCarePrepared)
        {
            if (Time.realtimeSinceStartup >= _timeout)
            {
                var agent = _npc.agentCache;
                throw new InvalidOperationException($"The companion did not start self-treatment autonomously. " +
                    $"team={_medic.characterData.teamNPCsTemp?.Contains(_npc)}, enabled={agent.isActiveAndEnabled}, " +
                    $"threat={agent.GetThreatLevelByPosition(Patient.transform.position):0.##}, " +
                    $"range={Vector2.Distance(_medic.transform.position, Patient.transform.position):0.##}, scale={Time.timeScale}");
            }
            if (!HasSelfAction()) return;
            _npc.agentCache.enabled = false;
            _actionStarted = true;
            _startedAt = Time.realtimeSinceStartup;
            _startedGameTime = Time.time;
            _timeout = _startedAt + 15f;
            return;
        }
        if (Time.timeScale <= 0.01f) GameController.instance.SetTimeScale(1f);
        var patient = Patient;
        _chosen = Add(Dressing, null, patient);
        _otherKit = Add(Medkit, 80, patient);
        var right = Part(patient, TraumaState.RArm);
        right.hp = Mathf.Max(1f, right.maxHP - 20f);
        var left = Part(patient, TraumaState.LArm);
        left.bleedingStopTime = GameController.instance.gameData.inGameTime + 300f;
        var state = TraumaState.For(patient);
        HeavyBleedCondition.SetActive(state, TraumaState.RArm, right, true);
        _before = Observe();

        _selfCarePrepared = true;
        _timeout = Time.realtimeSinceStartup + 5f;
        _npc.agentCache.enabled = true;
    }

    private void OpenTreatment()
    {
        var patient = Patient;
        Require(patient != null && patient.hp > 0f, "The test companion is absent or incapacitated.");
        Require(!CharacterActionManager.instance.HasPlayerAction(), "The test player is already busy.");
        if (Time.timeScale <= 0.01f) GameController.instance?.SetTimeScale(1f);
        var right = Part(patient, TraumaState.RArm);
        var left = Part(patient, TraumaState.LArm);
        Require(right != null && left != null && right.Pointer != left.Pointer && right.maxHP > 0f,
            "The test companion has invalid arm data.");

        _chosen = Add(ItemId, UsesMedkit ? 80 : null);
        if (UsesMedkit) _otherKit = Add(Medkit, 55);
        if (UsesBlood)
        {
            patient.characterData.characterStatusData.bloodVolume = BloodState.MaxBlood - 1700f;
            right.bleedingStopTime = left.bleedingStopTime = 0f;
        }
        else
        {
            right.hp = Mathf.Max(1f, right.maxHP - 20f);
            var game = GameController.instance.gameData;
            right.bleedingStopTime = UsesMedkit ? 0f : game.inGameTime + 300f;
            left.bleedingStopTime = game.inGameTime + 300f;
        }
        _before = Observe();

        _heldPosition = patient.transform.position;
        if (_name == "companion_moving_cancel")
        {
            patient.BeginScriptedMoveFreeze();
            using (CompanionPatientHold.Acquire(patient)) { }
            Require(patient.isScriptedMoveFreezeActive && !_npc.agentCache.enabled,
                "Treatment released an existing freeze or enabled an already disabled AI.");
            patient.EndScriptedMoveFreeze();
        }
        if (MovingPatient)
        {
            _moveOrder = new GOAPAction_TeamOrder_MoveTo(_heldPosition + Vector2.right * 8f);
            _npc.agentCache.ForceAction(_moveOrder);
            _npc.agentCache.enabled = true;
            patient.movementInput = Vector2.right;
        }

        int kind = PlayerAidInteract.ComputeKind(patient);
        Require(kind == PlayerAidInteract.kindTreat, $"Expected the native Treat interaction, got {kind}.");
        var interact = PlayerAidInteract.BuildInteractData(patient, kind);
        Require(interact?.interactAction != null, "The native Treat interaction has no callback.");
        _preMenuScale = Time.timeScale;
        interact.interactAction.Invoke(interact.interactObjectTemp);
        var anatomy = CompanionHealthPanel.Anatomy;
        Require(anatomy != null && anatomy.gameObject.activeInHierarchy, "The companion silhouette did not open.");
        Require(!patient.canMove && !_npc.agentCache.enabled,
            "Opening the treatment panel did not stop the moving companion.");
        Require(anatomy.characterData?.Pointer == patient.characterData.Pointer &&
            PlayerPanel.instance.bodyPartsPanel?.characterData?.Pointer != patient.characterData.Pointer,
            "The silhouette is bound to the wrong character or replaced the player's inventory panel.");
        Require(anatomy.bodyPartUIAry?.Length == TraumaState.Count, "The companion silhouette does not show six body parts.");
        var card = CompanionHealthPanel.Root.Find("Card");
        if (UsesBlood)
        {
            var blood = card.Find("Blood");
            Require(blood.GetComponent<Button>().interactable &&
                blood.Find("HP").GetComponent<Text>().text == Loc.Format("ally.blood_volume", _before.patientBlood, BloodState.MaxBlood),
                "The panel does not show the patient's blood volume and transfusion action.");
        }
        else
        {
            Require(card.Find("Part3/HP").GetComponent<Text>().text == $"{right.hp:0}/{right.maxHP:0}" &&
                card.Find("Part2/Status").GetComponent<Text>().text == Loc.Get("ally.bleeding"),
                "The health panel does not show the companion's right-arm HP and left-arm bleeding.");
            Require(!card.Find("Part0").GetComponent<Button>().interactable && card.Find("Part3").GetComponent<Button>().interactable,
                "The healthy head and treatable arm do not have the expected action states.");
            string first = Loc.Format("triage.first", CompanionHealthPanel.PartName(patient, TraumaState.LArm));
            Require(card.Find("Triage").GetComponent<Text>().text == first, "The panel did not prioritize the bleeding arm.");
        }
        _anatomyOpened = true;
        _readyAt = Time.realtimeSinceStartup + 0.25f;
    }

    private void SelectBodyPart()
    {
        var anatomy = CompanionHealthPanel.Anatomy;
        Require(anatomy != null && anatomy.gameObject.activeInHierarchy, "The companion silhouette closed before selection.");
        GameTestBridge.CaptureUi(_name);
        if (UsesBlood)
        {
            CompanionHealthPanel.Root.Find("Card/Blood").GetComponent<Button>().onClick.Invoke();
            RecordActionStart();
            return;
        }
        CharacterBodyPartUI target = null;
        foreach (var part in anatomy.bodyPartUIAry)
            if (part?.bodyPartId == TraumaState.RArm) target = part;
        Require(target?.bodyPartImage?.raycastTarget == true, "The right arm is not clickable.");
        if (CancelTreatment)
        {
            foreach (var part in anatomy.bodyPartUIAry)
                if (part?.bodyPartId == TraumaState.Head) part.OnPointerClick(null);
            Require(CompanionHealthPanel.Owns(anatomy), "A healthy body part opened a treatment list.");
        }
        target.OnPointerClick(null);
        var menu = ToolSelectPanel.instance;
        Require(menu?.gameObject.activeInHierarchy == true && menu.toolSelectData?.targetStr == CompanionHealthPanel.PartName(Patient, TraumaState.RArm),
            "Clicking the right arm did not open its treatment list.");
        Require(!Patient.canMove && !_npc.agentCache.enabled,
            "The companion was released while selecting a supply.");
        if (_name == "companion_moving_cancel")
        {
            menu.ClosePanel(false);
            Require(!Patient.isScriptedMoveFreezeActive && _npc.agentCache.enabled,
                "Closing the supply selector left the companion held.");
            Require(CompanionHealthPanel.TryOpen(_medic, Patient, null), "Could not reopen companion care.");
            CompanionHealthPanel.Close();
            Require(!Patient.isScriptedMoveFreezeActive && _npc.agentCache.enabled,
                "Closing the health panel left the companion held.");
            Require(CompanionHealthPanel.TryOpen(_medic, Patient, null), "Could not reopen companion care.");
            CompanionHealthPanel.SelectPart(TraumaState.RArm);
        }
        _menuOpened = true;
        _timeout = Time.realtimeSinceStartup + 5f;
    }

    private void SelectTreatment()
    {
        var panel = ToolSelectPanel.instance;
        Require(panel != null && panel.gameObject.activeInHierarchy, "The native Treat menu closed before selection.");
        if (panel.openAnimT < 1f)
        {
            Require(Time.realtimeSinceStartup < _timeout, "The native Treat menu did not finish opening.");
            return;
        }
        if (UsesMedkit) GameTestBridge.CaptureUi("triage-medkit", panel.gameObject);

        foreach (var row in panel.rows)
        {
            var tool = row?.toolData;
            if (tool?.itemData?.Pointer != _chosen.Pointer) continue;
            if (UsesMedkit)
            {
                string expected = Loc.Format("triage.points", 20, 60);
                Require(tool.extraPropertys != null && tool.extraPropertys.Length == 2 &&
                    tool.extraPropertys[1].Contains(expected), "The menu did not forecast the medkit cost.");
            }
            _menuScale = Time.timeScale;
            row.OnClick();
            RecordActionStart();
            return;
        }

        throw new InvalidOperationException("The selected item and right-arm wound were absent from the Treat menu.");
    }

    private void RecordActionStart()
    {
        if (Time.timeScale <= 0.01f) GameController.instance?.SetTimeScale(1f);
        _restoredScale = Time.timeScale;
        Require(CharacterActionManager.instance.HasPlayerAction(), "Selecting the treatment did not start a native action.");
        Require(!Patient.canMove && !_npc.agentCache.enabled,
            "The patient was released when treatment started.");
        _actionStarted = true;
        _startedAt = Time.realtimeSinceStartup;
        _startedGameTime = Time.time;
        _timeout = _startedAt + 15f;
    }

    private ItemData Add(int id, int? points, HumanCharacterController owner = null)
    {
        owner ??= _medic;
        var manager = ItemManager.instance;
        var attr = manager?.GetItemAttrById(id);
        var item = attr != null ? manager.GetRandomDataByAttr(attr, false) : null;
        Require(item != null, $"Test supply {id} is unavailable.");
        if (points.HasValue) MedItems.SetPoints(item, MedItems.Get(id), points.Value, owner.characterData);
        Require(owner.AddItemToCharacter(item), $"The test inventory has no room for item {id}.");
        var carried = MedLogic.FindAvailableItem(owner, item, null);
        if (carried == null && !points.HasValue)
        {
            var list = BasicCharacterController.GetAllCarriedItemListById(owner.characterData, id);
            if (list != null && list.Count > 0) carried = list[0];
        }
        Require(carried != null, $"Test supply {id} was not found in carried inventory.");
        if (!SelfCare) _supplies.Add(carried);
        return carried;
    }

    private Snapshot Observe()
    {
        var right = Part(Patient, TraumaState.RArm);
        var left = Part(Patient, TraumaState.LArm);
        var def = MedItems.Get(ItemId);
        bool heavy = TraumaState.For(Patient).Parts[TraumaState.RArm].HeavyBleed;
        return new Snapshot(right.isBleeding || heavy, right.hp, left.isBleeding,
            Part(_medic, TraumaState.RArm)?.isBleeding == true, (SelfCare ? Patient : _medic).GetTotalItemNumberByID(ItemId),
            UsesMedkit ? MedItems.GetPoints(_chosen, def) : null,
            UsesMedkit || SelfCare ? MedItems.GetPoints(_otherKit, MedItems.Get(Medkit)) : null,
            Vector2.Distance(_medic.transform.position, Patient.transform.position), right.bandageData?.itemId,
            Patient.characterData.characterStatusData.bloodVolume, _medic.characterData.characterStatusData.bloodVolume);
    }

    private string[] Validate(Snapshot after)
    {
        var errors = new List<string>();
        Check(after.medicBleeding == _before.medicBleeding, "Treatment changed the medic's bleeding.");
        if (!SelfCare)
        {
            if (!MovingPatient) Check(_before.leftBleeding == after.leftBleeding, "Treatment changed the other arm's bleeding.");
            Check(_before.distance <= CompanionTreatment.Range, "The test companion started out of treatment range.");
        }
        if (UsesBlood)
        {
            if (_bloodRestored)
                Check(Mathf.Abs(after.patientBlood - BloodState.MaxBlood) < 1f, "The patient's full blood volume changed.");
            else
            {
                // A resting companion also regains a small amount of blood during the native animation.
                float gained = after.patientBlood - _before.patientBlood;
                Check(gained >= 999f && gained <= 1030f, "The bag did not restore the patient's blood volume.");
            }
            Check(after.itemCount == _before.itemCount - (_bloodRestored ? 0 : 1), "The blood bag count did not match the transfusion result.");
            Check(Mathf.Abs(after.medicBlood - _before.medicBlood) < 5f, "The transfusion changed the medic's blood volume.");
        }
        else if (UsesMedkit)
        {
            Check(after.rightHp > _before.rightHp + 10f, "The medkit did not restore the chosen limb.");
            Check(_before.chosenPoints == 80 && after.chosenPoints is > 0 and < 80, "The chosen medkit was not partially spent.");
            Check(_before.otherPoints == 55 && after.otherPoints == 55, "The second medkit's charge changed.");
            Check(after.itemCount == _before.itemCount, "A partially spent medkit was removed.");
        }
        else if (SelfCare)
        {
            Check(_before.rightBleeding && !after.rightBleeding, "The companion did not stop its own heavy bleeding.");
            Check(after.itemCount == _before.itemCount - 1, "The companion did not spend exactly one dressing.");
            Check(_before.otherPoints == 80 && after.otherPoints == 80, "The companion spent medkit points instead of its dressing.");
        }
        else
        {
            Check(_before.rightBleeding, "The fixture's right arm was not bleeding before treatment.");
            Check(after.rightBleeding == _cancelled, _cancelled ? "Cancelled treatment stopped bleeding." : "The dressing did not stop bleeding.");
            Check(after.itemCount == _before.itemCount - (_cancelled || _woundClosed ? 0 : 1),
                "The dressing count did not match the action result.");
            if (ItemId == Cloth) Check(after.bandageId == Cloth, "The right arm did not receive the native cloth bandage.");
        }
        return errors.ToArray();

        void Check(bool condition, string message)
        {
            if (!condition) errors.Add(message);
        }
    }

    public void Dispose()
    {
        if (_selfCarePrepared && Patient != null)
            CharacterActionManager.instance?.CancelCharacterActions(Patient);
        if (_actionStarted && !SelfCare && CharacterActionManager.instance?.HasPlayerAction() == true)
            CharacterActionManager.instance.CancelPlayerAction();
        ToolSelectPanel.instance?.ClosePanel(false);
        CompanionHealthPanel.Close();
        foreach (var item in _supplies)
        {
            var remaining = MedLogic.FindAvailableItem(_medic, item, null, matchSerial: false);
            if (remaining != null && (UsesMedkit || _medic.GetTotalItemNumberByID(ItemId) >= _before.itemCount))
                MedLogic.ConsumeCarriedItem(_medic, remaining);
        }
        for (int id = 0; id < _medicWounds.Length; id++)
        {
            var wound = Part(_medic, id);
            wound.hp = _medicWounds[id].Hp;
            wound.bleedingStopTime = _medicWounds[id].Bleed;
        }
        TraumaState.For(_medic).Deserialize(_medicTrauma);
        _medic.hp = _medicHp;
        _medic.characterData.characterStatusData.bloodVolume = _medicBlood;
        if (_ownsMedicFreeze) _medic.EndScriptedMoveFreeze();
        if (_npc == null) return;
        _medic.characterData.RemoveTeamNPC(_npc);
        if (GOAPNPCManager.instance?.GetNPCData(_npc.npcGUID)?.Pointer == _npc.Pointer)
            GOAPNPCManager.instance.RemoveNPC(_npc.npcGUID);
    }

    private static CharacterBodyPartData Part(HumanCharacterController c, int id) =>
        c?.characterData?.bodypartsData?.GetBodyPartDataByID(id);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private readonly record struct Snapshot(bool rightBleeding, float rightHp, bool leftBleeding,
        bool medicBleeding, float itemCount, int? chosenPoints, int? otherPoints, float distance, int? bandageId,
        float patientBlood, float medicBlood);
}
