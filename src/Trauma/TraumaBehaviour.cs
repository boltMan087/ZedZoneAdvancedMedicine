using System;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine;

namespace AdvancedMedicine.Trauma;

/// <summary>Тикает травмы, сохраняет их в сейв персонажа, обновляет счётчики аптечек. Своего UI не рисует.</summary>
public class TraumaBehaviour : MonoBehaviour
{
    public TraumaBehaviour(IntPtr ptr) : base(ptr) { }

    private void Update()
    {
        try
        {
            Localization.Loc.PollGameLanguage();
            Items.ItemUiPatches.RefreshAllMedkitNumbers(force: false);
            Items.HotbarMedUi.Tick();
            Items.CompanionHealthPanel.Tick();
        }
        catch (Exception e) { Plugin.Logger.LogError($"[UI Tick] {e}"); }

        // Optional diagnostics must never prevent the medical simulation.
        try
        {
            TestMode.TickAllyWound();
            if (DebugTools.GameTestBridge.Enabled) DebugTools.GameTestBridge.Tick();
            if (TraumaConfig.AutoDump.Value) DebugTools.DataDump.Tick();
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Debug Tick] {e}"); }

        bool measuring = DebugTools.ApiFrameSampler.Active;
        if (measuring) DebugTools.ApiFrameSampler.BeginFrame();
        long healthStarted = 0;
        long healthTicks = 0;
        try
        {
            var c = LocalPlayer.Alive();
            if (c == null)
            {
                if (measuring) healthStarted = Stopwatch.GetTimestamp();
                Api.GameHealthPublisher.Close();
                return;
            }
            TraumaPersistence.Tick(c);
            TraumaSystem.Tick(c, Time.deltaTime);
            Items.CompanionSelfCare.Tick(c);
            Items.CoopTreatment.Tick(c);
            if (measuring) healthStarted = Stopwatch.GetTimestamp();
            Api.GameHealthPublisher.Update(LocalPlayer.Alive());
            Api.GameCoopNpcTreatment.Tick(c);
        }
        catch (Exception e)
        {
            Api.GameHealthPublisher.Close();
            Plugin.Logger.LogError($"[Tick] {e}");
        }
        finally
        {
            long driverStarted = measuring ? Stopwatch.GetTimestamp() : 0;
            if (measuring && healthStarted != 0) healthTicks = driverStarted - healthStarted;
            try { Api.GameMedkitDriver.Tick(); }
            catch (Exception e) { Plugin.Logger.LogError($"[API treatment tick] {e}"); }
            if (measuring)
            {
                long now = Stopwatch.GetTimestamp();
                DebugTools.ApiFrameSampler.Record(healthTicks, now - driverStarted, now);
            }
        }
    }
}
