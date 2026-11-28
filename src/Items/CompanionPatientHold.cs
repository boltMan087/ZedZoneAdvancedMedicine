using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using ZedZone.Net;

namespace AdvancedMedicine.Items;

/// <summary>Temporarily suspend a companion's movement without discarding its AI orders.</summary>
internal sealed class CompanionPatientHold : IDisposable
{
    private sealed class State
    {
        internal HumanCharacterController Patient;
        internal GOAPAgent Agent;
        internal bool ResumeAgent;
        internal int Users;
    }

    private static readonly Dictionary<IntPtr, State> Held = new();
    private static CompanionPatientHold _selectionHold;
    private static ToolSelectData _selection;
    private State _state;

    private CompanionPatientHold(State state) => _state = state;

    internal static CompanionPatientHold Acquire(HumanCharacterController patient)
    {
        if (patient == null || patient.isPlayer || patient.isNetPuppet || NetworkManager.isClient) return null;
        if (Held.TryGetValue(patient.Pointer, out var existing))
        {
            existing.Users++;
            return new CompanionPatientHold(existing);
        }
        var agent = patient.GetCachedGOAPAgent();
        if (agent == null) return null;
        var state = new State
        {
            Patient = patient,
            Agent = agent,
            ResumeAgent = agent.enabled,
            Users = 1,
        };
        var hold = new CompanionPatientHold(state);
        Held.Add(patient.Pointer, state);
        try
        {
            // PauseGOAP clears forced orders. Disabling the component preserves the plan.
            agent.enabled = false;
            patient.movementInput = Vector2.zero;
            return hold;
        }
        catch { hold.Dispose(); throw; }
    }

    internal static void OpenSelection(HumanCharacterController patient, ToolSelectData menu)
    {
        var hold = Acquire(patient);
        try
        {
            ToolSelectManager.instance.SelectTool_Player(menu);
            var panel = ToolSelectPanel.instance;
            if (panel == null || !panel.gameObject.activeInHierarchy || panel.toolSelectData?.Pointer != menu.Pointer)
            {
                hold?.Dispose();
                return;
            }
            _selectionHold?.Dispose();
            _selectionHold = hold;
            _selection = menu;
        }
        catch { hold?.Dispose(); throw; }
    }

    internal static void CloseSelection(ToolSelectPanel panel)
    {
        if (_selection == null || panel.toolSelectData?.Pointer != _selection.Pointer) return;
        var hold = _selectionHold;
        _selectionHold = null;
        _selection = null;
        hold?.Dispose();
    }

    internal static bool Holds(HumanCharacterController patient) =>
        patient != null && Held.ContainsKey(patient.Pointer);

    public void Dispose()
    {
        var state = _state;
        _state = null;
        if (state == null || --state.Users > 0) return;
        Held.Remove(state.Patient.Pointer);
        if (state.ResumeAgent && state.Agent != null && !state.Agent.WasCollected && state.Agent.Pointer != IntPtr.Zero)
            state.Agent.enabled = true;
    }
}

[HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.canMove), MethodType.Getter)]
internal static class Patch_HoldCompanionMovement
{
    private static void Postfix(HumanCharacterController __instance, ref bool __result)
    {
        if (__result && CompanionPatientHold.Holds(__instance)) __result = false;
    }
}

[HarmonyPatch(typeof(ToolSelectPanel), nameof(ToolSelectPanel.OpenPanel))]
internal static class Patch_ReplaceCompanionSelectionHold
{
    private static void Prefix(ToolSelectPanel __instance)
    {
        try { CompanionPatientHold.CloseSelection(__instance); }
        catch (Exception e) { Plugin.Logger.LogError($"[AllyTreat] replace selection: {e}"); }
    }
}

[HarmonyPatch(typeof(ToolSelectPanel), "OnDisable")]
internal static class Patch_ReleaseCompanionSelectionHold
{
    private static void Prefix(ToolSelectPanel __instance)
    {
        try { CompanionPatientHold.CloseSelection(__instance); }
        catch (Exception e) { Plugin.Logger.LogError($"[AllyTreat] release selection: {e}"); }
    }
}
