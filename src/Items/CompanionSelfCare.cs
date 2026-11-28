using System;
using System.Collections.Generic;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace AdvancedMedicine.Items;

internal static class CompanionSelfCare
{
    private static float _nextCheck;
    private static readonly Dictionary<IntPtr, float> NextRequest = new();

    internal static void Reset()
    {
        _nextCheck = 0f;
        NextRequest.Clear();
    }

    internal static void Tick(HumanCharacterController player)
    {
        if (NpcLoot.IsClient() || Time.timeScale <= 0f || Time.time < _nextCheck) return;
        _nextCheck = Time.time + 0.75f;
        var team = player.characterData?.teamNPCsTemp;
        if (team == null) return;
        foreach (var member in team)
        {
            var agent = member?.agentCache;
            var npc = agent?.humanCharacter;
            if (agent == null || !agent.isActiveAndEnabled || !CanTreat(agent, npc) || !agent.IsPlayerTeammate()) continue;
            if (npc.characterData.zLevel != player.characterData.zLevel ||
                ((Vector2)(npc.transform.position - player.transform.position)).sqrMagnitude > 24f * 24f)
                continue;
            TryStart(agent, npc);
        }
    }

    private static bool TryStart(GOAPAgent agent, HumanCharacterController npc)
    {
        var actions = CharacterActionManager.instance;
        if (actions == null || !CanTreat(agent, npc)) return false;
        foreach (var pending in actions.actionDataList)
            if (pending?.character?.Pointer == npc.Pointer) return false;

        var data = npc.characterData.bodypartsData;
        if (data == null) return false;
        var state = TraumaState.For(npc);
        var woundedParts = new List<(int Part, int Priority)>();
        for (int part = 0; part < TraumaState.Count; part++)
        {
            int priority = MedLogic.TriagePriority(state, data, data.GetBodyPartDataByID(part), part);
            if (priority > 0) woundedParts.Add((part, priority));
        }
        if (woundedParts.Count == 0) return false;
        woundedParts.Sort((left, right) => right.Priority.CompareTo(left.Priority));

        var supplies = new List<ItemData>(CompanionTreatment.CarriedTreatmentItems(npc));
        foreach (var (part, priority) in woundedParts)
        {
            var wound = data.GetBodyPartDataByID(part);
            ItemData best = null;
            float bestScore = float.PositiveInfinity;
            foreach (var supply in supplies)
            {
                var def = MedItems.Get(supply.itemId);
                if (!CompanionTreatment.CanTreatPart(npc, supply, def, part)) continue;
                float score = Score(supply, def, state, data, wound, part, priority);
                if (score >= bestScore) continue;
                bestScore = score;
                best = supply;
            }
            if (best != null) return Start(actions, agent, npc, best, part);
        }

        var player = LocalPlayer.Alive();
        if (player != null && ((Vector2)(player.transform.position - npc.transform.position)).sqrMagnitude <= 12f * 12f &&
            woundedParts[0].Priority >= 2 &&
            (!NextRequest.TryGetValue(npc.Pointer, out float next) || Time.time >= next))
        {
            NextRequest[npc.Pointer] = Time.time + 45f;
            TraumaUi.NotifyKey("ally.requests_help", npc.characterData.characterName, Loc.Part(woundedParts[0].Part));
        }
        return false;
    }

    private static float Score(ItemData item, MedItems.Def def, CharacterTrauma state,
        CharacterBodyPartsData data, CharacterBodyPartData wound, int part, int priority)
    {
        if (def == null) return priority == 3 ? 0f : float.PositiveInfinity;
        var kind = def.Kind;
        if (kind == MedItems.Kind.Medkit)
        {
            int points = MedItems.GetPoints(item, def);
            var outcome = MedLogic.AllocatePart(state, data, part, wound, points);
            if ((priority == 5 && !outcome.CuredHeavy) ||
                (priority == 3 && !outcome.CuredLight) || priority == 2)
                return float.PositiveInfinity;
            if (priority == 4 && MedLogic.RemainsCritical(wound, outcome.HealedHp)) return 2000f - points;
            return 1000f + points;
        }
        return priority switch
        {
            5 when kind is MedItems.Kind.Tourniquet or MedItems.Kind.Hemostatic => 1f + def.FailChance,
            3 when kind == MedItems.Kind.Hemostatic => 1f,
            2 when kind == MedItems.Kind.Splint => 1f + def.FailChance,
            _ => float.PositiveInfinity,
        };
    }

    private static bool CanTreat(GOAPAgent agent, HumanCharacterController npc)
    {
        if (NpcLoot.IsClient() || agent == null || agent.WasCollected || !CompanionTreatment.CanAct(npc) ||
            npc.isPlayer || npc.isNetPuppet || npc.isSleeping || npc.netBeingAidedFlag ||
            CharacterAidManager.IsBeingRescued(npc))
            return false;
        var threat = agent.GetMostThreatCharacter();
        return threat == null || threat.deadFlag ||
            agent.GetThreatLevelByPosition(npc.transform.position) <= 0f;
    }

    private static bool Start(CharacterActionManager actions, GOAPAgent agent,
        HumanCharacterController npc, ItemData item, int part)
    {
        bool ended = false;
        bool interrupted = false;
        var def = MedItems.Get(item.itemId);
        var action = actions.StartCharacterAction(npc,
            Convert(_ => interrupted |= !CanTreat(agent, npc)), Convert(_ => End(false)),
            Convert(_ => End(true)), item, CharacterAidManager.treatActionSeconds, moveFlag: false);
        return action != null;

        void End(bool complete)
        {
            if (ended) return;
            ended = true;
            try
            {
                if (!complete || interrupted || !CanTreat(agent, npc) || !agent.IsPlayerTeammate()) return;
                var available = MedLogic.FindAvailableItem(npc, item, null, matchSerial: false);
                if (available == null || available.itemNumberFloat <= 0f ||
                    !CompanionTreatment.CanTreatPart(npc, available, def, part)) return;
                var result = def == null ? CompanionTreatment.ApplyBandage(npc, npc, available, part)
                    : MedLogic.SettleUse(npc, available, def, part, () => MedLogic.ConsumeCarriedItem(npc, available), notify: false);
                if (result.Used)
                    Plugin.Logger.LogInfo($"[AllyTreat] self {npc.characterData.characterName}: {item.itemId}, {LocalPlayer.PartName(part)}");
            }
            catch (Exception e) { Plugin.Logger.LogError($"[AllyTreat] finish self treatment: {e}"); }
        }
    }

    private static CharacterActionManager.CharacterActionDelegate Convert(Action<CharacterActionData> callback) =>
        DelegateSupport.ConvertDelegate<CharacterActionManager.CharacterActionDelegate>(callback);
}
