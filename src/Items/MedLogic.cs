using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using UnityEngine;
using AdvancedMedicine.Core;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;
using AdvancedMedicine.Trauma.Conditions;
using static AdvancedMedicine.Trauma.TraumaState;

namespace AdvancedMedicine.Items;

/// <summary>Что делает каждый предмет мода при применении на часть тела или «из инвентаря».</summary>
internal static class MedLogic
{
    public const int HeavyBleedCost = MedkitTreatment.HeavyBleedCost;
    public const int LightBleedCost = MedkitTreatment.LightBleedCost;

    internal readonly record struct TreatmentRules(TraumaPreset Preset, float StabilizationPercent)
    {
        internal static TreatmentRules Current => new(Balance.Preset, TraumaConfig.StabilizationPercent.Value);
    }

    /// <summary>Результат: сколько использовано и нужно ли удалить предмет.</summary>
    public struct Result { public bool Used; public bool Consumed; }

    public static int SettledFrame = -1000;
    public static int ActiveVanillaBandagePartId = -1;
    public static int ActiveVanillaBandageStartFrame = -1000;

    private static ItemData _pendingItem;
    private static int _pendingPartId = -1;
    private static int _pendingFrame = -1000;
    private static InventoryData _pendingSourceInventory;

    public static void ClearPendingVanillaBandage()
    {
        ActiveVanillaBandagePartId = -1;
        ActiveVanillaBandageStartFrame = -1000;
    }

    public static bool TakePendingTarget(int itemId, out ItemData item, out int partId, out InventoryData sourceInventory)
    {
        item = null;
        partId = -1;
        sourceInventory = null;
        if (_pendingItem == null || _pendingItem.itemId != itemId || Time.frameCount - _pendingFrame > 10)
            return false;
        item = _pendingItem;
        partId = _pendingPartId;
        sourceInventory = _pendingSourceInventory;
        _pendingItem = null;
        _pendingPartId = -1;
        _pendingFrame = -1000;
        _pendingSourceInventory = null;
        return true;
    }

    /// <summary>Проверяет без изменения состояния, можно ли применить предмет на указанную часть тела.</summary>
    public static bool CanApplyToPart(HumanCharacterController c, ItemData item, MedItems.Def def, int partId, out string failKey, out object[] failArgs)
    {
        if (c != null) Loc.EnsureLanguage(c);
        return CanApplyToPart(c?.characterData?.bodypartsData, c != null ? For(c) : null,
            item, def, partId, out failKey, out failArgs);
    }

    internal static bool CanApplyToPart(CharacterBodyPartsData data, CharacterTrauma state, ItemData item,
        MedItems.Def def, int partId, out string failKey, out object[] failArgs, TreatmentRules? rules = null)
    {
        failKey = null;
        failArgs = Array.Empty<object>();
        if (state == null || item == null || def == null || partId < 0 || partId >= Count) return false;
        var d = data?.GetBodyPartDataByID(partId);

        switch (def.Kind)
        {
            case MedItems.Kind.Tourniquet:
                if (state.Parts[partId].HeavyBleed) return true;
                failKey = "notify.med.no_heavy_bleed_on_part";
                failArgs = new object[] { Loc.Part(partId) };
                return false;
            case MedItems.Kind.Splint:
                if (IsLimb(partId) && state.Parts[partId].Fracture) return true;
                failKey = "notify.med.no_fracture_on_part";
                failArgs = new object[] { Loc.Part(partId) };
                return false;
            case MedItems.Kind.Hemostatic:
                if (state.Parts[partId].HeavyBleed || (d != null && d.isBleeding)) return true;
                failKey = "notify.med.no_bleed_on_part";
                failArgs = new object[] { DefName(def), Loc.Part(partId) };
                return false;
            case MedItems.Kind.Medkit:
                int points = MedItems.GetPoints(item, def);
                if (d != null && AllocatePart(state, data, partId, d, points, rules).PointsLeft < points)
                    return true;
                failKey = "notify.med.nothing_to_treat";
                failArgs = new object[] { DefName(def) };
                return false;
            case MedItems.Kind.Painkiller:
                return true;
        }
        return false;
    }

    /// <summary>Проверяет без изменения состояния, можно ли применить предмет автоматически.</summary>
    public static bool CanApplyAuto(HumanCharacterController c, ItemData item, MedItems.Def def, out string failKey, out object[] failArgs)
    {
        failKey = null;
        failArgs = Array.Empty<object>();
        if (c == null || item == null || def == null) return false;
        Loc.EnsureLanguage(c);
        var state = For(c);
        var data = c.characterData?.bodypartsData;

        switch (def.Kind)
        {
            case MedItems.Kind.Tourniquet:
                for (int i = 0; i < Count; i++)
                    if (state.Parts[i].HeavyBleed) return true;
                failKey = "notify.med.no_heavy_bleed";
                return false;
            case MedItems.Kind.Splint:
                foreach (int i in new[] { LLeg, RLeg, LArm, RArm })
                    if (state.Parts[i].Fracture) return true;
                failKey = "notify.med.no_fracture";
                return false;
            case MedItems.Kind.Hemostatic:
                for (int i = 0; i < Count; i++)
                {
                    var d = data?.GetBodyPartDataByID(i);
                    if (state.Parts[i].HeavyBleed || (d != null && d.isBleeding)) return true;
                }
                failKey = "notify.med.no_bleed";
                return false;
            case MedItems.Kind.Medkit:
                if (MedkitPointsLeft(c, state, item, def, PriorityParts(c, state)) < MedItems.GetPoints(item, def))
                    return true;
                failKey = "notify.med.nothing_to_treat";
                failArgs = new object[] { DefName(def) };
                return false;
            case MedItems.Kind.Painkiller:
                return true;
        }
        return false;
    }

    /// <summary>Возвращает части тела в порядке приоритета, которые сейчас может вылечить предмет (или ванильный бинт при def == null).</summary>
    public static List<int> GetTreatableParts(HumanCharacterController c, ItemData item, MedItems.Def def)
    {
        var result = new List<int>();
        if (c == null || item == null) return result;
        var state = For(c);
        var data = c.characterData?.bodypartsData;
        foreach (int partId in PriorityParts(c, state))
        {
            if (def != null)
            {
                if (CanApplyToPart(c, item, def, partId, out _, out _))
                    result.Add(partId);
            }
            else
            {
                var d = data?.GetBodyPartDataByID(partId);
                if (d != null && (!d.isFullyRecovered || state.Parts[partId].HeavyBleed || state.Parts[partId].Fracture))
                    result.Add(partId);
            }
        }
        return result;
    }

    /// <summary>Применение на конкретную часть тела (через меню перевязки на силуэте).</summary>
    public static Result ApplyToPart(HumanCharacterController c, ItemData item, MedItems.Def def, int partId,
        CharacterData itemOwner = null, bool notify = true)
    {
        Loc.EnsureLanguage(c);
        var state = For(c);
        switch (def.Kind)
        {
            case MedItems.Kind.Tourniquet: return Tourniquet(c, state, def, partId, notify);
            case MedItems.Kind.Splint: return Splint(state, def, partId, notify);
            case MedItems.Kind.Medkit: return Medkit(c, state, item, def, new[] { partId }, itemOwner, notify);
            case MedItems.Kind.Painkiller: return Painkiller(def);
            case MedItems.Kind.Hemostatic: return Hemostatic(c, state, def, partId, notify);
        }
        return default;
    }

    /// <summary>Применение без выбора части тела (кнопка «использовать» в инвентаре): мод сам выбирает, что лечить.</summary>
    public static Result ApplyAuto(HumanCharacterController c, ItemData item, MedItems.Def def,
        CharacterData itemOwner = null)
    {
        Loc.EnsureLanguage(c);
        var state = For(c);
        switch (def.Kind)
        {
            case MedItems.Kind.Tourniquet:
                foreach (int i in new[] { LLeg, RLeg, LArm, RArm, Torso, Head })
                    if (state.Parts[i].HeavyBleed) return Tourniquet(c, state, def, i);
                return NothingKey("notify.med.no_heavy_bleed");
            case MedItems.Kind.Splint:
                foreach (int i in new[] { LLeg, RLeg, LArm, RArm })
                    if (state.Parts[i].Fracture) return Splint(state, def, i);
                return NothingKey("notify.med.no_fracture");
            case MedItems.Kind.Medkit:
                return Medkit(c, state, item, def, PriorityParts(c, state), itemOwner);
            case MedItems.Kind.Painkiller:
                return Painkiller(def);
            case MedItems.Kind.Hemostatic:
                foreach (int i in PriorityParts(c, state))
                {
                    var d = c.characterData?.bodypartsData?.GetBodyPartDataByID(i);
                    if (state.Parts[i].HeavyBleed || (d != null && d.isBleeding)) return Hemostatic(c, state, def, i);
                }
                return NothingKey("notify.med.no_bleed");
        }
        return default;
    }

    private static string DefName(MedItems.Def def) => def.GetName();

    internal static int TriagePriority(CharacterTrauma state, CharacterBodyPartsData data,
        CharacterBodyPartData wound, int part, TreatmentRules? rules = null)
    {
        if (wound == null) return 0;
        var trauma = state.Parts[part];
        if (trauma.HeavyBleed) return 5;
        if (VitalZeroCondition.IsCriticalPart(state, data, part, rules?.Preset)) return 4;
        if (wound.isBleeding) return 3;
        if (trauma.Fracture) return 2;
        return wound.hp < wound.maxHP * 0.5f ? 1 : 0;
    }

    internal static string DescribePartUse(HumanCharacterController c, ItemData item, MedItems.Def def, int partId)
        => DescribePartUse(c.characterData?.bodypartsData, For(c), item, def, partId);

    internal static string DescribePartUse(CharacterBodyPartsData data, CharacterTrauma state,
        ItemData item, MedItems.Def def, int partId, TreatmentRules? rules = null)
    {
        if (def.Kind != MedItems.Kind.Medkit)
            return def.FailChance > 0f ? Loc.Format("triage.failure", def.FailChance) : null;

        var part = data?.GetBodyPartDataByID(partId);
        if (part == null) return null;
        int points = MedItems.GetPoints(item, def);
        var alloc = AllocatePart(state, data, partId, part, points, rules);
        var details = new List<string> { Loc.Format("triage.points", points - alloc.PointsLeft, alloc.PointsLeft) };
        if (alloc.CuredHeavy || alloc.CuredLight) details.Add(Loc.Get("triage.bleeding_stops"));
        else if (state.Parts[partId].HeavyBleed || part.isBleeding) details.Add(Loc.Get("triage.bleeding_remains"));
        if (alloc.HealedHp > 0)
            details.Add(Loc.Format("triage.hp", Mathf.Min(part.maxHP - part.hp, alloc.HealedHp)));
        if (VitalZeroCondition.IsCriticalPart(state, data, partId, rules?.Preset))
            details.Add(Loc.Get(RemainsCritical(part, alloc.HealedHp, rules) ? "triage.critical_remains" : "triage.stabilized"));
        return string.Join(" · ", details);
    }

    internal static (int PointsLeft, bool CuredHeavy, bool CuredLight, int HealedHp) AllocatePart(
        CharacterTrauma state, CharacterBodyPartsData data, int partId, CharacterBodyPartData part, int points,
        TreatmentRules? rules = null)
    {
        var effectiveRules = rules ?? TreatmentRules.Current;
        var wound = ObserveWound(state, data, partId, part, effectiveRules);
        var step = MedkitTreatment.Assess(wound, points, effectiveRules.StabilizationPercent);
        return (step.PointsLeft, step.CuredHeavy, step.CuredLight, step.HealPoints);
    }

    internal static bool RemainsCritical(CharacterBodyPartData part, int heal, TreatmentRules? rules = null) =>
        MedkitTreatment.RemainsCritical(Mathf.Min(part.maxHP, part.hp + heal), part.maxHP, heal,
            (rules ?? TreatmentRules.Current).StabilizationPercent);

    private static int MedkitPointsLeft(HumanCharacterController c, CharacterTrauma state, ItemData item, MedItems.Def def, int[] parts)
    {
        Span<MedkitTreatment.Step> steps = stackalloc MedkitTreatment.Step[Count];
        return PlanMedkit(state, c.characterData?.bodypartsData, parts, MedItems.GetPoints(item, def), steps).PointsLeft;
    }

    private static (int PointsLeft, int StepCount) PlanMedkit(CharacterTrauma state, CharacterBodyPartsData data,
        int[] parts, int points, Span<MedkitTreatment.Step> steps)
    {
        Span<MedkitTreatment.Wound> wounds = stackalloc MedkitTreatment.Wound[Count];
        var rules = TreatmentRules.Current;
        int count = 0;
        foreach (int partId in parts)
        {
            if (partId < 0 || partId >= Count) continue;
            var d = data?.GetBodyPartDataByID(partId);
            if (d == null) continue;
            wounds[count++] = ObserveWound(state, data, partId, d, rules);
        }
        return MedkitTreatment.Plan(wounds[..count], steps, points, rules.StabilizationPercent);
    }

    private static MedkitTreatment.Wound ObserveWound(CharacterTrauma state, CharacterBodyPartsData data, int partId,
        CharacterBodyPartData part, TreatmentRules rules) => new(partId, part.hp, part.maxHP,
            state.Parts[partId].HeavyBleed, part.isBleeding, VitalZeroCondition.IsCriticalPart(state, data, partId, rules.Preset));

    /// <summary>Повторно проверяем лечение и списываем одноразовый предмет до применения эффекта.</summary>
    public static Result SettleUse(HumanCharacterController c, ItemData item, MedItems.Def def, int partId,
        Func<bool> consume, CharacterData itemOwner = null, bool notify = true)
    {
        bool canUse = partId >= 0
            ? CanApplyToPart(c, item, def, partId, out _, out _)
            : CanApplyAuto(c, item, def, out _, out _);
        if (!canUse) return default;

        bool consumesItem = def.Kind != MedItems.Kind.Medkit;
        if (def.Kind == MedItems.Kind.Medkit)
        {
            var state = For(c);
            int[] parts = partId >= 0 ? new[] { partId } : PriorityParts(c, state);
            consumesItem = MedkitPointsLeft(c, state, item, def, parts) == 0;
        }
        if (consumesItem && !consume()) return default;
        return partId >= 0 ? ApplyToPart(c, item, def, partId, itemOwner, notify) : ApplyAuto(c, item, def, itemOwner);
    }

    public static ItemData FindAvailableItem(HumanCharacterController c, ItemData item, InventoryData sourceInventory,
        bool matchSerial = true)
    {
        if (c == null || item == null || item.WasCollected || item.Pointer == IntPtr.Zero) return null;
        string serial = matchSerial ? MedItems.GetSerial(item) : null;
        var carried = BasicCharacterController.GetAllCarriedItemListById(c.characterData, item.itemId);
        if (carried != null)
            foreach (var candidate in carried)
                if (Matches(candidate)) return candidate;
        if (sourceInventory != null && !sourceInventory.WasCollected && sourceInventory.itemList != null)
            foreach (var candidate in sourceInventory.itemList)
                if (Matches(candidate)) return candidate;
        return null;

        bool Matches(ItemData candidate) => candidate != null && !candidate.WasCollected && candidate.Pointer != IntPtr.Zero
            && candidate.itemId == item.itemId && (candidate.Pointer == item.Pointer
                || (!string.IsNullOrEmpty(serial) && MedItems.GetSerial(candidate) == serial));
    }

    /// <summary>Самодельные вещи иногда не срабатывают: предмет тратится, травма остаётся.</summary>
    private static bool Failed(MedItems.Def def, int partId, bool notify)
    {
        if (def.FailChance <= 0f || UnityEngine.Random.value >= def.FailChance) return false;
        Plugin.Logger.LogInfo($"[Med] {def.NameEn} FAILED on {LocalPlayer.PartName(partId)}");
        if (notify) TraumaUi.NotifyKey("notify.med.failed", DefName(def), Loc.Part(partId));
        return true;
    }

    /// <summary>Кровоостанавливающая повязка: снимает и сильное, и обычное кровотечение с части тела, без метки жгута.</summary>
    private static Result Hemostatic(HumanCharacterController c, CharacterTrauma state, MedItems.Def def, int partId, bool notify = true)
    {
        var d = c.characterData?.bodypartsData?.GetBodyPartDataByID(partId);
        bool heavy = partId >= 0 && partId < Count && state.Parts[partId].HeavyBleed;
        bool light = d != null && d.isBleeding;
        if (!heavy && !light)
            return NothingKey("notify.med.no_bleed_on_part", DefName(def), Loc.Part(partId));
        if (heavy) HeavyBleedCondition.SetActive(state, partId, d, false);
        else if (d != null) d.bleedingStopTime = 0f;
        Plugin.Logger.LogInfo($"[Med] hemostatic -> {LocalPlayer.PartName(partId)} heavy={heavy} light={light}");
        if (notify) TraumaUi.NotifyKey("notify.bleed.stopped", Loc.Part(partId));
        return new Result { Used = true, Consumed = true };
    }

    private static Result Tourniquet(HumanCharacterController c, CharacterTrauma state, MedItems.Def def, int partId, bool notify = true)
    {
        if (partId < 0 || partId >= Count || !state.Parts[partId].HeavyBleed)
            return NothingKey("notify.med.no_heavy_bleed_on_part", Loc.Part(partId));
        if (Failed(def, partId, notify)) return new Result { Used = true, Consumed = true };
        var d = c.characterData?.bodypartsData?.GetBodyPartDataByID(partId);
        HeavyBleedCondition.SetActive(state, partId, d, false);
        state.SetTourniquet(partId, true);
        Plugin.Logger.LogInfo($"[Med] tourniquet -> {LocalPlayer.PartName(partId)}");
        if (notify) TraumaUi.NotifyKey("notify.med.tourniquet_applied", Loc.Part(partId));
        return new Result { Used = true, Consumed = true };
    }

    private static Result Splint(CharacterTrauma state, MedItems.Def def, int partId, bool notify = true)
    {
        if (partId < 0 || partId >= Count || !IsLimb(partId) || !state.Parts[partId].Fracture)
            return NothingKey("notify.med.no_fracture_on_part", Loc.Part(partId));
        if (Failed(def, partId, notify)) return new Result { Used = true, Consumed = true };
        state.SetFracture(partId, false);
        state.SetSplinted(partId, true);
        Plugin.Logger.LogInfo($"[Med] splint -> {LocalPlayer.PartName(partId)}");
        if (notify) TraumaUi.NotifyKey("notify.med.splint_applied", Loc.Part(partId));
        return new Result { Used = true, Consumed = true };
    }

    private static Result Painkiller(MedItems.Def def)
    {
        TraumaSystem.UsePainkiller(def.NameEn, def.PainkillerMinutes > 0f ? def.PainkillerMinutes : TraumaConfig.PainkillerMinutes.Value);
        return new Result { Used = true, Consumed = true };
    }

    /// <summary>
    /// NPC (бандиты, выжившие) применяют наши предметы через ванильное «лечить себя».
    /// Травм мода у них нет, поэтому эффект упрощённый: аптечка лечит части тела 1 к 1 за очки и общий HP,
    /// жгут/повязка останавливают ванильное кровотечение.
    /// </summary>
    public static Result ApplyNpc(HumanCharacterController npc, ItemData item, MedItems.Def def, Func<bool> consume)
    {
        var data = npc.characterData?.bodypartsData;
        float maxHp = Mathf.Max(npc.maxHP, npc.FullHP);
        if (def.Kind != MedItems.Kind.Medkit && !consume()) return default;
        switch (def.Kind)
        {
            case MedItems.Kind.Medkit:
            {
                int points = MedItems.GetPoints(item, def);
                int start = points;
                var allocations = new List<(CharacterBodyPartData Part, bool CuredLight, int HealedHp)>();
                if (data != null)
                    for (int i = 0; i < Count && points > 0; i++)
                    {
                        var d = data.GetBodyPartDataByID(i);
                        if (d == null) continue;
                        var alloc = PureLogic.AllocateMedkitPoints(points, false, d.isBleeding, d.maxHP - d.hp, HeavyBleedCost, LightBleedCost);
                        allocations.Add((d, alloc.CuredLight, alloc.HealedHp));
                        points = alloc.PointsLeft;
                    }
                int spent = start - points;
                float hpPerPoint = TraumaConfig.MedkitGlobalHpPerPoint.Value;
                if (npc.hp < maxHp && points > 0 && hpPerPoint > 0f)
                {
                    int extraPts = Mathf.Min(points, Mathf.CeilToInt((maxHp - npc.hp) / hpPerPoint));
                    if (extraPts > 0)
                    {
                        points -= extraPts;
                        spent += extraPts;
                    }
                }
                if (spent == 0 && points > 0)
                {
                    points--;
                    spent = 1;
                }
                if (points <= 0 && !consume()) return default;
                MedItems.SetPoints(item, def, points, npc.characterData);
                foreach (var (part, curedLight, healedHp) in allocations)
                {
                    if (curedLight) part.bleedingStopTime = 0f;
                    if (healedHp > 0) part.hp = Mathf.Min(part.maxHP, part.hp + healedHp);
                }
                npc.hp = Mathf.Min(maxHp, npc.hp + spent * hpPerPoint);
                return new Result { Used = true, Consumed = points <= 0 };
            }
            case MedItems.Kind.Tourniquet:
            case MedItems.Kind.Hemostatic:
                if (data != null)
                    for (int i = 0; i < Count; i++) { var d = data.GetBodyPartDataByID(i); if (d != null) d.bleedingStopTime = 0f; }
                npc.hp = Mathf.Min(maxHp, npc.hp + 100f);
                return new Result { Used = true, Consumed = true };
            default:
                npc.hp = Mathf.Min(maxHp, npc.hp + 50f);
                return new Result { Used = true, Consumed = true };
        }
    }

    private static Result Medkit(HumanCharacterController c, CharacterTrauma state, ItemData item, MedItems.Def def,
        int[] parts, CharacterData itemOwner = null, bool notify = true)
    {
        var data = c.characterData?.bodypartsData;
        if (data == null) return default;
        int start = MedItems.GetPoints(item, def);
        Span<MedkitTreatment.Step> steps = stackalloc MedkitTreatment.Step[Count];
        var (remaining, stepCount) = PlanMedkit(state, data, parts, start, steps);
        if (remaining >= start) return NothingKey("notify.med.nothing_to_treat", DefName(def));
        MedItems.SetPoints(item, def, remaining, itemOwner ?? c.characterData);
        var done = new List<string>();
        float hpPerPoint = TraumaConfig.MedkitGlobalHpPerPoint.Value;

        foreach (var step in steps[..stepCount])
        {
            int i = step.Part;
            var d = data.GetBodyPartDataByID(i);

            if (step.CuredHeavy)
            {
                HeavyBleedCondition.SetActive(state, i, d, false);
                done.Add(Loc.Format("med.done.heavy_bleed", Loc.Part(i)));
            }
            if (step.CuredLight)
            {
                d.bleedingStopTime = 0f;
                done.Add(Loc.Format("med.done.light_bleed", Loc.Part(i)));
            }
            if (step.HealPoints > 0)
            {
                d.hp = step.ResultHp;
                c.hp = Mathf.Min(TraumaSystem.MaxHp(c), c.hp + step.HealPoints * hpPerPoint);
                done.Add(Loc.Format("med.done.hp", step.HealPoints, Loc.Part(i)));
            }
            if (step.WasCritical)
            {
                state.SetCritical(i, step.RemainsCritical);
                if (!step.RemainsCritical) done.Add(Loc.Format("med.done.stabilized", Loc.Part(i)));
            }
        }

        bool empty = remaining <= 0;
        Plugin.Logger.LogInfo($"[Med] {def.NameEn} {start}->{remaining}/{def.Capacity}: {string.Join(", ", done)}");
        if (notify) TraumaUi.NotifyKey("notify.med.medkit_used", DefName(def), string.Join(", ", done), remaining, def.Capacity);
        return new Result { Used = true, Consumed = empty };
    }

    private static int[] PriorityParts(HumanCharacterController c, CharacterTrauma state)
    {
        var data = c.characterData?.bodypartsData;
        var list = new List<int> { Torso, Head, LLeg, RLeg, LArm, RArm };
        if (data == null) return list.ToArray();
        list.Sort((a, b) => Score(a).CompareTo(Score(b)));
        return list.ToArray();

        float Score(int i)
        {
            if (VitalZeroCondition.IsCriticalPart(state, data, i)) return -2000f + i;
            var d = data.GetBodyPartDataByID(i);
            return PureLogic.PartPriorityScore(
                state.Parts[i].HeavyBleed,
                d != null && d.isBleeding,
                d?.hp ?? 0f,
                d?.maxHP ?? 0f,
                IsVital(i));
        }
    }

    private static Result NothingKey(string key, params object[] args)
    {
        TraumaUi.NotifyKey(key, args);
        return new Result { Used = false, Consumed = false };
    }

    /// <summary>Списывает 1 предмет из инвентаря персонажа (или исходного контейнера), обновляя UI и хотбар.</summary>
    public static bool ConsumeOne(HumanCharacterController c, ItemData item, InventoryData sourceInventory = null)
    {
        if (c == null || item == null) return false;
        try
        {
            var cd = c.characterData;
            InventoryData inv = sourceInventory ?? (cd != null ? BasicCharacterController.FindOwnerInventoryData(cd, item) : null);
            bool removed = inv != null
                ? CharacterActionManager.ConsumeOneFood(cd, inv, item)
                : BasicCharacterController.ConsumeOneItemFromCharacter(cd, item, true);

            if (!removed && cd != null)
                removed = BasicCharacterController.ConsumeOneItemFromCharacter(cd, item, true);

            if (!removed) return false;
            try
            {
                GameController.instance?.RefreshInventoryPanels();
                if (ShortcutManager.instance != null && ShortcutManager.instance.IsSelectedShortcutItem(item.itemId))
                    ShortcutManager.instance.OnRemoveItem();
                ShortcutPanel.RefreshAllItemShortcutsIfExists();
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"[Med] refresh after consumption: {e.Message}"); }
            return removed;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"[Med] consume failed: {e.Message}");
            return false;
        }
    }

    public static bool ConsumeCarriedItem(HumanCharacterController medic, ItemData item)
    {
        var owner = medic.characterData;
        var inventory = owner != null ? BasicCharacterController.FindCarriedOwnerInventoryData(owner, item) : null;
        return inventory != null && CharacterActionManager.ConsumeOneFood(owner, inventory, item);
    }

    /// <summary>Запускает ванильную анимацию лечения для предмета мода (прицельно на часть тела или авто).</summary>
    public static bool StartUse(HumanCharacterController c, ItemData item, MedItems.Def def, int partId = -1, InventoryData sourceInventory = null)
    {
        if (c == null || item == null || def == null) return false;
        if (CharacterActionManager.instance != null && CharacterActionManager.instance.HasUseFoodAction(c))
            return false;

        bool canUse = partId >= 0
            ? CanApplyToPart(c, item, def, partId, out var failKey, out var failArgs)
            : CanApplyAuto(c, item, def, out failKey, out failArgs);
        if (!canUse)
        {
            if (!string.IsNullOrEmpty(failKey)) TraumaUi.NotifyKey(failKey, failArgs);
            return false;
        }

        _pendingItem = item;
        _pendingPartId = partId;
        _pendingFrame = Time.frameCount;
        _pendingSourceInventory = sourceInventory;

        var consumeDelegate = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(
            new Func<bool>(() => ConsumeOne(c, item, sourceInventory)));

        c.UseFood(item, consumeDelegate);
        return true;
    }

    /// <summary>Запускает ванильную анимацию лечения для обычного бинта с выбором конкретной части тела.</summary>
    public static bool StartVanillaBandageUse(HumanCharacterController c, ItemData item, int partId, InventoryData sourceInventory = null)
    {
        if (c == null || item == null) return false;
        if (CharacterActionManager.instance != null && CharacterActionManager.instance.HasUseFoodAction(c))
            return false;

        if (partId >= 0)
        {
            var d = c.characterData?.bodypartsData?.GetBodyPartDataByID(partId);
            var state = For(c);
            if (d == null || (d.isFullyRecovered && !state.Parts[partId].HeavyBleed && !state.Parts[partId].Fracture))
            {
                string msg = TextManager.instance?.GetText(AidTreatUtil.textNoWoundToBandage);
                if (!string.IsNullOrEmpty(msg)) SystemNotificationPanel.ShowNotificationSafe(msg, true);
                return false;
            }
        }

        ActiveVanillaBandagePartId = partId;
        ActiveVanillaBandageStartFrame = Time.frameCount;
        var consumeDelegate = DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(
            new Func<bool>(() => ConsumeOne(c, item, sourceInventory)));

        c.UseFood(item, consumeDelegate);
        return true;
    }

    public static Result Use(HumanCharacterController c, ItemData item, MedItems.Def def, int partId, bool removeNow = true)
    {
        bool started = StartUse(c, item, def, partId);
        return new Result { Used = started, Consumed = false };
    }

    public static void PlaySound(HumanCharacterController c, ItemData item)
    {
        try
        {
            var food = ItemManager.instance?.GetItemAttrById(item.itemId)?.TryCast<ItemAttr_Food>();
            if (food != null) c.PlayMedicalUseSound(food);
        }
        catch { }
    }

    /// <summary>Обновить панели здоровья и счётчики очков на иконках.</summary>
    public static void AfterChange()
    {
        try
        {
            foreach (var panel in UnityEngine.Object.FindObjectsOfType<CharacterBodyPartsPanel>())
                try { panel.Refresh(); } catch { }
            ItemUiPatches.RefreshAllMedkitNumbers();
        }
        catch { }
    }
}
