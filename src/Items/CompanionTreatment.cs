using System;
using System.Collections.Generic;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using ZedZone.Net;

namespace AdvancedMedicine.Items;

internal static class CompanionTreatment
{
    internal const float Range = 2f;
    private const float DefaultTransfusionMl = 1000f;

    internal static bool IsAvailable(HumanCharacterController medic, HumanCharacterController patient)
    {
        if (NetworkManager.isOnline) return CoopTreatment.CanInspect(medic, patient);
        if (!LocalPlayer.Is(medic) || !CanAct(medic) || !CanAct(patient)) return false;
        var agent = patient.GetCachedGOAPAgent();
        if (patient.isPlayer || patient.isNetPuppet || agent == null || agent.npcData == null || !agent.IsPlayerTeammate())
            return false;
        if (medic.liftingTerrainObject != null || patient.netBeingAidedFlag || CharacterAidManager.IsBeingRescued(patient))
            return false;
        if (medic.characterData.zLevel != patient.characterData.zLevel) return false;
        return ((Vector2)(medic.transform.position - patient.transform.position)).sqrMagnitude <= Range * Range;
    }

    internal static bool CanAct(HumanCharacterController c) => c != null && !c.WasCollected &&
        c.Pointer != IntPtr.Zero && c.gameObject.activeInHierarchy && c.characterData != null && c.hp > 0f && !c.deadFlag &&
        c.drivingVehicle == null && !CharacterAidManager.IsDowned(c);

    private static IEnumerable<ItemData> CarriedFood(HumanCharacterController medic)
    {
        var carried = BasicCharacterController.GetAllCarriedItemListByType(medic.characterData, ItemType.Food);
        if (carried == null) yield break;
        var seen = new HashSet<IntPtr>();
        foreach (var item in carried)
        {
            if (item == null || item.itemNumberFloat <= 0f || !seen.Add(item.Pointer)) continue;
            yield return item;
        }
    }

    internal static IEnumerable<ItemData> CarriedTreatmentItems(HumanCharacterController medic)
    {
        var seen = new HashSet<IntPtr>();
        foreach (var item in CarriedFood(medic))
            if (MedItems.IsOurs(item.itemId) && seen.Add(item.Pointer)) yield return item;
        var bandages = AidTreatUtil.GetBandageCandidates(medic);
        if (bandages == null) yield break;
        foreach (var item in bandages)
            if (item != null && item.itemNumberFloat > 0f && seen.Add(item.Pointer)) yield return item;
    }

    internal static bool[] TreatableParts(HumanCharacterController medic, HumanCharacterController patient)
    {
        var available = new bool[TraumaState.Count];
        foreach (var item in CarriedTreatmentItems(medic))
        {
            var def = MedItems.Get(item.itemId);
            for (int part = 0; part < available.Length; part++)
                if (!available[part] && CanTreatPart(patient, item, def, part)) available[part] = true;
        }
        return available;
    }

    internal static bool HasGeneralOptions(HumanCharacterController medic, HumanCharacterController patient)
    {
        foreach (var item in CarriedFood(medic))
            if (item.itemId != AidTreatUtil.itemIdBloodBag && !MedItems.IsOurs(item.itemId) && !AidTreatUtil.IsBandageItem(item.itemId) &&
                AidTreatUtil.IsEdibleTreatItem(item, patient.characterData)) return true;
        return false;
    }

    internal static bool NeedsBlood(HumanCharacterController patient) =>
        ReadPatient(patient).Data?.characterStatusData is { } status && status.bloodVolume < BloodState.MaxBlood - 0.5f;

    internal static (CharacterData Data, CharacterTrauma State, MedLogic.TreatmentRules Rules) ReadPatient(HumanCharacterController patient) =>
        patient?.isNetPuppet == true ? CoopTreatment.ReadPatient(patient)
            : (patient?.characterData, patient != null ? TraumaState.For(patient) : null, MedLogic.TreatmentRules.Current);

    internal static ItemData FindBloodBag(HumanCharacterController medic)
    {
        var bags = BasicCharacterController.GetAllCarriedItemListById(medic.characterData, AidTreatUtil.itemIdBloodBag);
        if (bags != null)
            foreach (var item in bags)
                if (item != null && item.itemNumberFloat > 0f) return item;
        return null;
    }

    internal static bool StartTransfusion(HumanCharacterController medic, HumanCharacterController patient)
    {
        if (!IsAvailable(medic, patient) || !NeedsBlood(patient)) return false;
        var bag = FindBloodBag(medic);
        return bag != null && Start(medic, patient, bag, null, null);
    }

    internal static bool CanTreatPart(HumanCharacterController patient, ItemData item, MedItems.Def def, int part)
    {
        var (data, state, rules) = ReadPatient(patient);
        var parts = data?.bodypartsData;
        var wound = parts?.GetBodyPartDataByID(part);
        if (wound == null) return false;
        if (def != null)
            return def.LimbTarget && def.Kind != MedItems.Kind.Painkiller &&
                MedLogic.CanApplyToPart(parts, state, item, def, part, out _, out _, rules);
        return AidTreatUtil.IsBandageItem(item.itemId) && wound.isWounded && wound.bandageData == null;
    }

    internal static ToolSelectData BuildPartMenu(HumanCharacterController medic, HumanCharacterController patient, int part,
        Action back)
    {
        var menu = new ToolSelectData
        {
            targetGameObject = patient.gameObject,
            targetIconSprite = patient.GetAuthoredHeadSprite(),
            targetStr = CompanionHealthPanel.PartName(patient, part),
            OnClosePanelDelegate = DelegateSupport.ConvertDelegate<InteractManager.InteractDelegate>(
                new Action<Il2CppSystem.Object>(_ => back())),
        };
        var (data, state, rules) = ReadPatient(patient);
        foreach (var item in CarriedTreatmentItems(medic))
        {
            var def = MedItems.Get(item.itemId);
            if (!CanTreatPart(patient, item, def, part)) continue;
            string stock = def?.Kind == MedItems.Kind.Medkit
                ? $"{MedItems.GetPoints(item, def)}/{def.Capacity}" : $"×{item.itemNumberFloat:0}";
            string preview = def == null ? null : MedLogic.DescribePartUse(data?.bodypartsData, state, item, def, part, rules);
            var details = preview == null ? new[] { stock } : new[] { stock, preview };
            menu.toolDataList_topside.Add(new ToolData
            {
                character = medic,
                itemData = item,
                interactStr = def?.GetName() ?? item.GetItemName(),
                extraPropertys = new Il2CppStringArray(details),
                onSelectToolAction = DelegateSupport.ConvertDelegate<ToolData.OnSelectToolDelegate>(
                    new Action<ToolData>(_ => Start(medic, patient, item, def, part))),
            });
        }
        return menu;
    }

    internal static bool Start(HumanCharacterController medic, HumanCharacterController patient,
        ItemData chosen, MedItems.Def def, int? part)
    {
        CompanionPatientHold patientHold = null;
        CharacterActionData startedAction = null;
        try
        {
            var actions = CharacterActionManager.instance;
            if (!IsAvailable(medic, patient) || actions == null || actions.HasPlayerAction() || PlayerAidInteract.isAiding)
            {
                NotifyFailed(patient);
                return false;
            }
            if (patient.isNetPuppet && !CoopTreatment.CanStart(medic, patient)) return false;

            var item = MedLogic.FindAvailableItem(medic, chosen, null, matchSerial: false);
            if (item == null || item.itemNumberFloat <= 0f ||
                !(part.HasValue ? CanTreatPart(patient, item, def, part.Value) : NeedsBlood(patient)))
            {
                NotifyFailed(patient);
                return false;
            }

            patientHold = CompanionPatientHold.Acquire(patient);
            if (part.HasValue) ToolSelectPanel.instance?.ClosePanel(false);
            bool ended = false;
            bool interrupted = false;
            float seconds = CharacterAidManager.treatActionSeconds;
            var action = actions.StartCharacterAction(medic, Convert(Update), Convert(_ => End(false)),
                Convert(_ => End(true)), item, seconds, moveFlag: false);
            if (action == null)
            {
                patientHold?.Dispose();
                NotifyFailed(patient);
                return false;
            }
            startedAction = action;

            medic.NetSetAidVisual(true);
            var title = part.HasValue ? TextManager.instance?.GetText(NetPlayerAid.textHealing) : Loc.Get("ally.transfuse");
            CharacterActionPanel.instance?.OpenPanel(title,
                ItemManager.instance?.GetItemSprite(item), seconds);
            return true;

            void Update(CharacterActionData _)
            {
                try { interrupted |= !IsAvailable(medic, patient); }
                catch (Exception e)
                {
                    interrupted = true;
                    Plugin.Logger.LogWarning($"[AllyTreat] validate: {e.Message}");
                }
            }

            void End(bool complete)
            {
                if (ended) return;
                ended = true;
                try
                {
                    if (!complete) return;
                    var available = !interrupted && IsAvailable(medic, patient)
                        ? MedLogic.FindAvailableItem(medic, item, null, matchSerial: false) : null;
                    if (patient.isNetPuppet && available != null && available.itemNumberFloat > 0f)
                    {
                        if (!CoopTreatment.Reserve(medic, patient, available, part)) NotifyFailed();
                        return;
                    }
                    var result = available == null || available.itemNumberFloat <= 0f
                        ? default : ApplyReserved(patient, available, def, part,
                            () => MedLogic.ConsumeCarriedItem(medic, available), medic.characterData);
                    if (!result.Used)
                    {
                        NotifyFailed();
                        return;
                    }
                    MedLogic.PlaySound(patient, available);
                    GameController.instance?.RefreshInventoryPanels();
                    if (result.Consumed && ShortcutManager.instance != null && ShortcutManager.instance.IsSelectedShortcutItem(item.itemId))
                        ShortcutManager.instance.OnRemoveItem();
                    ShortcutPanel.RefreshAllItemShortcutsIfExists();
                    MedLogic.AfterChange();
                    string target = part.HasValue ? LocalPlayer.PartName(part.Value) : "blood";
                    Plugin.Logger.LogInfo($"[AllyTreat] {patient.characterData.characterName}: {item.itemId}, {target}");
                }
                catch (Exception e) { Plugin.Logger.LogError($"[AllyTreat] finish: {e}"); }
                finally
                {
                    try
                    {
                        patientHold?.Dispose();
                        if (medic != null && !medic.WasCollected) medic.NetSetAidVisual(false);
                        CharacterActionPanel.instance?.ClosePanel();
                        RefreshTarget(patient);
                    }
                    catch (Exception e) { Plugin.Logger.LogWarning($"[AllyTreat] cleanup: {e.Message}"); }
                }
            }
        }
        catch (Exception e)
        {
            try
            {
                if (startedAction != null) CharacterActionManager.instance?.CancelCharacterActions(medic);
            }
            finally { patientHold?.Dispose(); }
            Plugin.Logger.LogError($"[AllyTreat] start: {e}");
            return false;
        }
    }

    internal static MedLogic.Result ApplyReserved(HumanCharacterController patient,
        ItemData item, MedItems.Def def, int? part, Func<bool> consume, CharacterData owner)
    {
        if (!part.HasValue)
            return item.itemId == AidTreatUtil.itemIdBloodBag ? ApplyTransfusion(patient, item, consume) : default;
        if (part.Value < 0 || part.Value >= TraumaState.Count || !CanTreatPart(patient, item, def, part.Value)) return default;
        if (def == null) return ApplyBandage(patient, item, part.Value, consume);
        return MedLogic.SettleUse(patient, item, def, part.Value, consume, owner);
    }

    private static MedLogic.Result ApplyTransfusion(HumanCharacterController patient, ItemData bag, Func<bool> consume)
    {
        if (!NeedsBlood(patient)) return default;
        var status = patient.characterData.characterStatusData;
        var attr = ItemManager.instance?.GetItemAttrById(bag.itemId)?.TryCast<ItemAttr_Food>();
        float configured = attr?.bloodVolumeRecover ?? 0f;
        float amount = configured > 0f ? configured : DefaultTransfusionMl;
        if (!consume()) return default;
        status.bloodVolume = Mathf.Min(BloodState.MaxBlood, status.bloodVolume + amount);
        return new MedLogic.Result { Used = true, Consumed = true };
    }

    internal static MedLogic.Result ApplyBandage(HumanCharacterController medic, HumanCharacterController patient,
        ItemData item, int part) =>
        ApplyBandage(patient, item, part, () => MedLogic.ConsumeCarriedItem(medic, item));

    private static MedLogic.Result ApplyBandage(HumanCharacterController patient, ItemData item, int part, Func<bool> consume)
    {
        if (!CanTreatPart(patient, item, null, part)) return default;
        var wound = patient.characterData.bodypartsData.GetBodyPartDataByID(part);
        var bandage = item.CopyItemData();
        if (bandage == null || !consume()) return default;
        bandage.itemNumberFloat = 1f;
        patient.UseBandage(wound, bandage);
        return new MedLogic.Result { Used = true, Consumed = true };
    }

    private static CharacterActionManager.CharacterActionDelegate Convert(Action<CharacterActionData> callback) =>
        DelegateSupport.ConvertDelegate<CharacterActionManager.CharacterActionDelegate>(callback);

    private static void NotifyFailed(HumanCharacterController patient)
    {
        NotifyFailed();
        RefreshTarget(patient);
    }

    internal static void NotifyFailed()
    {
        string message = TextManager.instance?.GetText(NetPlayerAid.textAidFailed);
        if (!string.IsNullOrEmpty(message)) SystemNotificationPanel.ShowNotificationSafe(message, true);
    }

    private static void RefreshTarget(HumanCharacterController patient)
    {
        if (patient != null && !patient.WasCollected && !patient.isNetPuppet) PlayerAidInteract.OnTargetStateChanged(patient);
    }

    public static bool AllowVanillaTreatment(HumanCharacterController patient, ItemData chosen)
    {
        if (chosen == null || !MedItems.IsOurs(chosen.itemId)) return true;
        try { NotifyFailed(patient); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[AllyTreat] rejected vanilla use: {e.Message}"); }
        return false;
    }
}

[HarmonyPatch(typeof(PlayerAidInteract), nameof(PlayerAidInteract.ComputeKind))]
internal static class Patch_CompanionTreatmentKind
{
    static void Postfix(HumanCharacterController m_target, ref int __result)
    {
        if (__result != PlayerAidInteract.kindNone) return;
        try
        {
            if (CompanionTreatment.IsAvailable(LocalPlayer.Alive(), m_target)) __result = PlayerAidInteract.kindTreat;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[AllyTreat] interaction: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(PlayerAidInteract), nameof(PlayerAidInteract.BuildInteractData))]
internal static class Patch_CompanionTreatmentInteraction
{
    static void Postfix(HumanCharacterController m_target, int m_kind, InteractData __result)
    {
        if (m_kind != PlayerAidInteract.kindTreat || NetworkManager.isOnline || __result?.interactAction == null) return;
        var fallback = __result.interactAction;
        __result.interactAction = DelegateSupport.ConvertDelegate<InteractManager.InteractDelegate>(
            new Action<Il2CppSystem.Object>(target =>
            {
                try
                {
                    if (CompanionHealthPanel.TryOpen(LocalPlayer.Alive(), m_target, () => fallback.Invoke(target))) return;
                }
                catch (Exception e) { Plugin.Logger.LogError($"[AllyTreat] health panel: {e}"); }
                fallback.Invoke(target);
            }));
    }
}

[HarmonyPatch(typeof(AidTreatUtil), nameof(AidTreatUtil.BuildTreatToolSelect))]
internal static class Patch_CompanionGeneralTreatment
{
    static void Postfix(HumanCharacterController m_player, BasicCharacterController m_target, ToolSelectData __result)
    {
        if (__result == null || !LocalPlayer.Is(m_player) || m_target == null)
            return;
        if (NetworkManager.isOnline ? !m_target.isNetPuppet || !CompanionHealthPanel.IsOpeningGeneral : m_target.isPlayer)
            return;
        RemoveLimbItems(__result.toolDataList_topside);
        RemoveLimbItems(__result.toolDataList_leftside);
        RemoveLimbItems(__result.toolDataList_rightside);
    }

    private static void RemoveLimbItems(Il2CppSystem.Collections.Generic.List<ToolData> tools)
    {
        if (tools == null) return;
        for (int i = tools.Count - 1; i >= 0; i--)
        {
            var item = tools[i]?.itemData;
            if (item != null && (MedItems.IsOurs(item.itemId) ||
                (CompanionHealthPanel.IsOpeningGeneral && (item.itemId == AidTreatUtil.itemIdBloodBag ||
                    AidTreatUtil.IsBandageItem(item.itemId)))))
                tools.RemoveAt(i);
        }
    }
}

[HarmonyPatch(typeof(PlayerAidInteract), "StartTreat")]
internal static class Patch_CompanionTreatmentVanillaEscrow
{
    static bool Prefix(HumanCharacterController m_target, ItemData m_chosen) =>
        CompanionTreatment.AllowVanillaTreatment(m_target, m_chosen);
}
