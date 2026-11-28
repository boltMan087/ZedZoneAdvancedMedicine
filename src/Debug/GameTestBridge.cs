using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Trauma;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using ZedZone.Net;

namespace AdvancedMedicine.DebugTools;

internal static class GameTestBridge
{
    private const string SceneMainMenu = "MainMenu";
    private static string _directory;
    private static string _profile;
    private static string _seed;
    private static string _phase;
    private static float _nextPoll;
    private static CompanionScenario _scenario;
    private static TreatmentMenuScenario _treatmentMenu;
    private static MedkitInventoryScenario _medkitInventory;
    private static RuntimeTraumaScenario _runtime;
    private static Action _apiMedkitAction;
    private static ApiMedkitCheckpointScenario.ReloadClient _apiMedkitReloadClient;
    private static float _apiMedkitReloadDeadline;
    private static string _response;
    private static bool _captureUi;
    private static bool _muteAudio;
    private static CoopTestSession _coop;
    private static bool _tickFailed;

    internal static bool Enabled => _directory != null && !_tickFailed;

    // Keep disabled tools free of game API references: resolving a stale call can
    // fail while JIT-compiling a method, before its own guard or catch executes.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Initialize()
    {
        var directory = Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_TEST_DIR");
        if (string.IsNullOrEmpty(directory) || !TraumaConfig.EnableTestTools.Value) return;
        InitializeEnabled(directory);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InitializeEnabled(string directory)
    {
        if (
            (!Application.isBatchMode && Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_SHOWCASE") != "1") ||
            !TraumaConfig.EnableTestTools.Value) return;
        try
        {
            _directory = Path.GetFullPath(directory);
            _captureUi = Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_CAPTURE_UI") == "1";
            _muteAudio = Application.isBatchMode;
            if (_muteAudio)
            {
                AudioListener.pause = true;
                AudioListener.volume = 0f;
            }
            _profile = Path.Combine(_directory, "profile");
            _seed = File.ReadAllText(Path.Combine(_directory, "seed.txt")).Trim();
            if (Path.GetFileName(_seed) != _seed || !File.Exists(Path.Combine(_profile, "GameData", "GameData", _seed)))
                throw new InvalidOperationException("The isolated profile has no seed save.");

            var pathGetter = AccessTools.PropertyGetter(typeof(Application), nameof(Application.persistentDataPath));
            var harmony = new Harmony(Plugin.Guid + ".tests");
            harmony.Patch(pathGetter,
                prefix: new HarmonyMethod(typeof(GameTestBridge), nameof(UseTestProfile)));
            if (!string.Equals(Application.persistentDataPath, _profile, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFullPath(GameConfigs.gameDataSavingPath).StartsWith(_profile + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The engine did not use the isolated test profile.");
            harmony.Patch(AccessTools.Method(typeof(SteamCloudManager), nameof(SteamCloudManager.SteamCloudSave)),
                prefix: new HarmonyMethod(typeof(GameTestBridge), nameof(SkipCloudUpload)));
            // Native code can construct the coroutine without calling the managed factory.
            var cloudRoutine = typeof(GameDataInitController).GetNestedTypes(System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic).Single(type => type.Name.TrimStart('_', '<').StartsWith("LoadCloudSaveCoroutine", StringComparison.Ordinal));
            harmony.Patch(AccessTools.Method(cloudRoutine, "MoveNext"),
                prefix: new HarmonyMethod(typeof(GameTestBridge), nameof(SkipCloudDownload)));
            harmony.Patch(AccessTools.Method(typeof(GameController), nameof(GameController.SetTimeScale)),
                prefix: new HarmonyMethod(typeof(GameTestBridge), nameof(AllowTimeScaleChange)));
            harmony.Patch(AccessTools.Method(typeof(HumanCharacterController), nameof(HumanCharacterController.OnHit)),
                prefix: new HarmonyMethod(typeof(GameTestBridge), nameof(ProtectTestActors)));
            harmony.Patch(AccessTools.Method(typeof(GOAPAgent), nameof(GOAPAgent.GetMostThreatCharacter)),
                prefix: new HarmonyMethod(typeof(GameTestBridge), nameof(UseSafeSelfCareFixture)));

            _coop = CoopTestSession.Create(harmony);
            Application.runInBackground = true;
            SetPhase("starting");
            Plugin.Logger.LogInfo($"[GameTest] isolated game enabled, audio muted={_muteAudio}");
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"[GameTest] initialization: {e}");
            if (_directory != null) SetPhase("failed", e.Message);
            _directory = null;
            Application.Quit(3);
        }
    }

    internal static void CaptureUi(string scenario, GameObject view = null, bool center = false)
    {
        if (!_captureUi) return;
        view ??= Items.CompanionHealthPanel.Root?.gameObject;
        if (view == null) return;

        const int width = 1280;
        const int height = 720;
        const int captureLayer = 30;
        var objects = new GameObject("AM_TestCapture");
        var oldTarget = RenderTexture.active;
        var target = RenderTexture.GetTemporary(width, height, 24);
        Texture2D pixels = null;
        try
        {
            var camera = objects.AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.18f, 0.16f, 0.13f);
            camera.cullingMask = 1 << captureLayer;
            camera.targetTexture = target;
            camera.orthographic = true;
            camera.orthographicSize = height * 0.5f;

            var canvasObject = new GameObject("Canvas");
            canvasObject.layer = captureLayer;
            canvasObject.transform.SetParent(objects.transform, false);
            var canvas = canvasObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            var rect = canvas.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(width, height);
            rect.localPosition = new Vector3(0f, 0f, 2f);
            var copy = UnityEngine.Object.Instantiate(view, canvas.transform, false);
            if (center)
            {
                var source = view.GetComponent<RectTransform>();
                var frame = copy.GetComponent<RectTransform>();
                frame.anchorMin = frame.anchorMax = frame.pivot = new Vector2(0.5f, 0.5f);
                frame.anchoredPosition = Vector2.zero;
                frame.sizeDelta = source.rect.size;
                frame.localScale = Vector3.one;
                var background = copy.gameObject.AddComponent<UnityEngine.UI.Image>();
                background.color = new Color(0.10f, 0.095f, 0.087f, 1f);
            }
            foreach (var item in copy.GetComponentsInChildren<Transform>(true)) item.gameObject.layer = captureLayer;

            Canvas.ForceUpdateCanvases();
            camera.Render();
            RenderTexture.active = target;
            pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
            pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            pixels.Apply();
            File.WriteAllBytes(Path.Combine(_directory, scenario + "-health.png"), pixels.EncodeToPNG());
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[GameTest] UI capture: {e.Message}"); }
        finally
        {
            RenderTexture.active = oldTarget;
            if (pixels != null) UnityEngine.Object.Destroy(pixels);
            objects.SetActive(false);
            UnityEngine.Object.Destroy(objects);
            RenderTexture.ReleaseTemporary(target);
        }
    }

    private static bool UseTestProfile(ref string __result)
    {
        __result = _profile;
        return false;
    }

    private static bool SkipCloudUpload() => false;

    private static bool AllowTimeScaleChange(float m_timeScale) =>
        m_timeScale > 0.01f || (_scenario?.ActionRunning != true && _treatmentMenu?.ActionRunning != true &&
            _runtime?.ActionRunning != true && _coop?.Treating != true);

    private static bool ProtectTestActors(HumanCharacterController __instance) =>
        (NetworkManager.isOnline && _coop == null) || string.IsNullOrEmpty(_directory) ||
        (!LocalPlayer.Is(__instance) && _scenario?.OwnsPatient(__instance) != true);

    private static bool UseSafeSelfCareFixture(GOAPAgent __instance, ref BasicCharacterController __result)
    {
        if (_scenario?.IsSelfCareAgent(__instance) != true) return true;
        __result = null;
        return false;
    }

    private static bool SkipCloudDownload(ref bool __result)
    {
        __result = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Tick()
    {
        if (!Enabled) return;
        try { TickEnabled(); }
        catch (Exception e)
        {
            _tickFailed = true;
            Plugin.Logger.LogError($"[GameTest] disabled after tick failure: {e}");
            try { SetPhase("failed", e.GetBaseException().Message); }
            catch (Exception stateError) { Plugin.Logger.LogWarning($"[GameTest] failed state: {stateError.Message}"); }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TickEnabled()
    {
        if (_directory == null) return;
        if (ApiBackgroundSave.Enabled) ApiBackgroundSave.PollPublications();
        if (_muteAudio && AudioListener.volume != 0f) AudioListener.volume = 0f;
        if (Time.realtimeSinceStartup < _nextPoll) return;
        _nextPoll = Time.realtimeSinceStartup + 0.05f;
        try
        {
            if (File.Exists(Path.Combine(_directory, "stop")))
            {
                _scenario?.Dispose();
                _treatmentMenu?.Dispose();
                _medkitInventory?.Dispose();
                _runtime?.Dispose();
                _directory = null;
                Application.Quit();
                return;
            }

            if ((_phase == "starting" || _phase == "returning") && SceneManager.GetActiveScene().name == SceneMainMenu &&
                GameDataManager.instance != null && UnityEngine.Object.FindObjectOfType<MainMenuController>() != null)
            {
                if (NetworkManager.isOnline)
                    throw new InvalidOperationException("The test game must run offline.");
                var settings = GameController.instance?.gameSettings;
                if (settings == null) throw new InvalidOperationException("The game settings are unavailable.");
                settings.pauseOnFocusLoss = 0;
                settings.tutorialDisabled = 1;
                if (_coop?.IsGuest == true)
                {
                    _coop.Join();
                    SetPhase("connecting");
                    return;
                }
                var save = _phase == "returning"
                    ? GameDataManager.instance.LoadGameDataFromPath(Path.Combine(_directory, ApiMedkitCheckpointScenario.RollbackSaveName))
                    : RestartProfile == null
                        ? GameDataManager.instance.LoadGameDataFromPath(Path.Combine(GameConfigs.gameDataSavingPath, _seed))
                        : GameDataManager.instance.LoadGameData(RestartProfile, GameDataManager.autoSaveSlotIndex);
                if (save?.playerData == null) throw new InvalidOperationException("The seed save has no player snapshot.");
                SetPhase("loading");
                if (!EnterTestWorld(save))
                    throw new InvalidOperationException("The game rejected the seed save's character snapshot.");
            }

            if (_phase == "loading" && InGameController.instance != null && LocalPlayer.Alive() != null &&
                CharacterActionManager.instance != null && GOAPNPCManager.instance != null && MapController.instance != null &&
                GameInitPanel._instance?.isIniting != true)
            {
                if (_coop == null) SetPhase("ready");
                else
                {
                    _coop.Listen();
                    SetPhase("listening");
                }
            }

            if (_coop != null)
            {
                if (_phase == "connecting" && _coop.IsGuest) _coop.CompleteStarterKit();
                if ((_phase == "listening" || _phase == "connecting") && _coop.TryGetPlayers(out int local, out int remote))
                    SetPhase("ready", playerId: local, remoteId: remote);
                else if (_phase == "listening" && File.Exists(Path.Combine(_directory, "restart-character.txt")))
                {
                    WriteJson(Path.Combine(_directory, "restart-readiness.json"), _coop.Readiness());
                    AcknowledgeRestartDialog();
                }
                if (_phase == "ready" && _coop.DisconnectIfAided())
                    SetPhase("disconnected");
            }

            if (_phase != "ready") return;
            if (_coop == null && NetworkManager.isOnline) throw new InvalidOperationException("The test game entered co-op.");
            if (_runtime != null)
            {
                var result = _runtime.Tick();
                if (result != null) Complete(result);
                return;
            }
            if (_coop?.Treating == true)
            {
                var result = _coop.PollTreatment();
                if (result != null) Complete(result);
                return;
            }
            if (_medkitInventory != null)
            {
                var result = _medkitInventory.Tick();
                if (result != null) Complete(result);
                return;
            }
            if (_treatmentMenu != null)
            {
                var result = _treatmentMenu.Tick();
                if (result != null) Complete(result);
                return;
            }
            if (_scenario != null)
            {
                var result = _scenario.Tick();
                if (result != null) Complete(result);
                return;
            }
            if (_apiMedkitAction != null)
            {
                if (InGameController.instance?.isSaveInProgress != false) return;
                var action = _apiMedkitAction;
                _apiMedkitAction = null;
                action();
                return;
            }

            string requestText = ReadRequest();
            if (requestText == null) return;
            using var request = JsonDocument.Parse(requestText);
            string id = request.RootElement.GetProperty("id").GetString();
            if (!Guid.TryParseExact(id, "N", out _)) return;
            _response = Path.Combine(_directory, $"{id}.json");
            string name = request.RootElement.GetProperty("scenario").GetString();
            if (name is "api_perf_idle" or "api_perf_reads" or "api_perf_treatments" ||
                (name == "api_perf_coop" && _coop != null && ZedZone.Net.NetworkManager.isHost))
                Complete(ApiFrameSampler.Start(name));
            else if (name == "api_perf_stop") Complete(ApiFrameSampler.Stop());
            else if (name == "api_world_save_probe") Complete(ApiWorldSaveProbe.Install());
            else if (name == "api_world_save_report") Complete(ApiWorldSaveProbe.Report());
            else if (_coop != null)
            {
                var result = name.StartsWith("api_coop_npc_", StringComparison.Ordinal)
                    ? ApiCoopNpcScenario.Run(name, _directory) : _coop.Command(name);
                if (result != null) Complete(result);
            }
            else if (name.StartsWith("showcase_", StringComparison.Ordinal) &&
                     Environment.GetEnvironmentVariable("ADVANCED_MEDICINE_SHOWCASE") == "1")
                Complete(ShowcaseScenario.Run(name));
            else if (name == "bleed_severity") Complete(BleedSeverityScenario.Run());
            else if (name == "med_item_codex") Complete(MedItemCodexScenario.Run());
            else if (name == "medicine_bench") Complete(MedicalBenchScenario.Run());
            else if (name == "medkit_inventory") _medkitInventory = new MedkitInventoryScenario();
            else if (name == "shelter_recovery") Complete(ShelterRecoveryScenario.Run());
            else if (name == "treatment_menu") _treatmentMenu = new TreatmentMenuScenario();
            else if (name == "trauma_runtime") _runtime = new RuntimeTraumaScenario();
            else if (name == "api_health") Complete(ApiHealthScenario.Run());
            else if (name == "api_patients_spawn") Complete(ApiPatientScenario.Spawn());
            else if (name == "api_npc_treatment_spawn") Complete(ApiPatientScenario.Spawn(treatment: true));
            else if (name == "api_npc_treatment_wound") Complete(ApiPatientScenario.WoundTreatmentFixture());
            else if (name == "api_npc_treatment_inspect") Complete(ApiPatientScenario.InspectTreatment(_directory, activate: false));
            else if (name == "api_npc_treatment_activate") Complete(ApiPatientScenario.InspectTreatment(_directory, activate: true));
            else if (name == "api_npc_treatment_release") Complete(ApiMedkitCheckpointScenario.ReleaseSaveFailure());
            else if (name == "api_patients_unload") Complete(ApiPatientScenario.Unload());
            else if (name == "api_patients_reload") Complete(ApiPatientScenario.Reload());
            else if (name == "api_patients_switch_world") _apiMedkitAction = ReturnForPatientRegistry;
            else if (name == "api_perf_fixture") Complete(ApiMedkitCheckpointScenario.ResetPerformanceFixture());
            else if (name == "api_perf_validate") Complete(ApiMedkitCheckpointScenario.CheckPerformanceSave());
            else if (name == "api_background_save_enable") Complete(ApiBackgroundSave.Enable(_profile, memoryStream: false));
            else if (name == "api_background_save_memory") Complete(ApiBackgroundSave.Enable(_profile, memoryStream: true));
            else if (name == "api_background_save_compare") Complete(ApiBackgroundSave.Arm("compare"));
            else if (name == "api_background_save_report") Complete(ApiBackgroundSave.Report());
            else if (name == "api_background_save_fail") Complete(ApiBackgroundSave.Arm("fail"));
            else if (name == "api_background_save_hold") Complete(ApiBackgroundSave.Arm("hold"));
            else if (name == "api_background_save_compete") Complete(ApiBackgroundSave.WriteCompetingGeneration());
            else if (name == "api_background_save_release") Complete(ApiBackgroundSave.Release());
            else if (name == "api_background_save_receipts") Complete(ApiBackgroundSave.ReadReceipts());
            else if (name == "native_persistence") Complete(PersistenceScenario.Run());
            else if (name == "api_medkit_checkpoint_prepare") _apiMedkitAction = () => ApiMedkitCheckpointScenario.Prepare(Complete);
            else if (name == "api_medkit_checkpoint") _apiMedkitAction = () => ApiMedkitCheckpointScenario.Save(_directory, Complete);
            else if (name == "api_medkit_checkpoint_verify_public")
                _apiMedkitAction = () => Complete(ApiMedkitCheckpointScenario.VerifyPublic(_directory));
            else if (name == "api_legacy_seed_trauma") Complete(ApiMedkitCheckpointScenario.SeedLegacyTrauma());
            else if (name == "api_legacy_snapshot_before") Complete(ApiMedkitCheckpointScenario.InspectLegacySave(_directory, treated: false));
            else if (name == "api_legacy_snapshot_after") Complete(ApiMedkitCheckpointScenario.InspectLegacySave(_directory, treated: true));
            else if (name == "api_legacy_reloaded_trauma") Complete(ApiMedkitCheckpointScenario.InspectLiveLegacyTrauma());
            else if (name == "api_medkit_save_failure_arm") Complete(ApiMedkitCheckpointScenario.ArmSaveFailure());
            else if (name == "api_medkit_save_failure_probe") Complete(ApiMedkitCheckpointScenario.ProbeSaveFailure(release: false));
            else if (name == "api_medkit_save_failure_release") Complete(ApiMedkitCheckpointScenario.ProbeSaveFailure(release: true));
            else if (name == "api_medkit_checkpoint_reload")
            {
                _apiMedkitReloadDeadline = Time.realtimeSinceStartup + 15f;
                _apiMedkitAction = ReturnForApiMedkitRollback;
            }
            else if (name == "api_medkit_checkpoint_recover")
            {
                var client = _apiMedkitReloadClient;
                _apiMedkitReloadClient = null;
                Complete(ApiMedkitCheckpointScenario.Recover(_directory, client));
            }
            else _scenario = new CompanionScenario(name);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"[GameTest] {e}");
            if (_response != null) Complete(new { passed = false, error = e.Message });
            else SetPhase("failed", e.Message);
        }
    }

    private static void ReturnForApiMedkitRollback()
    {
        if (!File.Exists(Path.Combine(_directory, ApiMedkitCheckpointScenario.RollbackSaveName)))
            throw new InvalidOperationException("The isolated pre-treatment save is missing.");
        if (!MedicineApi.Connect().OpenCurrentWorld().IsSuccess && Time.realtimeSinceStartup < _apiMedkitReloadDeadline)
        {
            // The save flag can clear before the normal medical tick republishes the world.
            _apiMedkitAction = ReturnForApiMedkitRollback;
            return;
        }
        _apiMedkitReloadClient = ApiMedkitCheckpointScenario.HoldForReload(_directory);
        SetPhase("returning");
        GameController.instance.AbortToMainMenuNoSave();
        Complete(new { passed = true });
    }

    private static void ReturnForPatientRegistry()
    {
        if (!File.Exists(Path.Combine(_directory, ApiMedkitCheckpointScenario.RollbackSaveName)))
            throw new InvalidOperationException("Missing isolated destination world.");
        SetPhase("returning");
        GameController.instance.AbortToMainMenuNoSave();
        Complete(new { passed = true });
    }

    private static string ReadRequest()
    {
        var path = Path.Combine(_directory, "request.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string request = reader.ReadToEnd();
            File.Delete(path);
            return request;
        }
        catch (FileNotFoundException) { return null; }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            // A newly published Windows file may still be locked. Retry on the next frame.
            return null;
        }
    }

    private static bool EnterTestWorld(GameData save)
    {
        // Steam build 26773715 added an optional fifth argument. Resolve the
        // runtime signature so a test-only API change cannot poison normal play.
        var enter = typeof(WorldEntry).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .FirstOrDefault(method => method.Name == "Enter" && method.ReturnType == typeof(bool) &&
                method.GetParameters() is var args && args.Length >= 4 &&
                args[0].ParameterType == typeof(GameData) && args[1].ParameterType == typeof(string) &&
                args[2].ParameterType == typeof(CharacterSource) && args[3].ParameterType == typeof(bool) &&
                args.Skip(4).All(arg => arg.HasDefaultValue));
        if (enter == null) throw new MissingMethodException("No compatible WorldEntry.Enter is available.");
        var parameters = enter.GetParameters();
        var values = new object[parameters.Length];
        values[0] = save;
        values[1] = save.playerData.characterId;
        values[2] = CharacterSource.Snapshot;
        values[3] = false;
        for (int i = 4; i < values.Length; i++) values[i] = parameters[i].DefaultValue;
        return (bool)enter.Invoke(null, values);
    }

    internal static void MarkRestartCheckpoint(bool allowNpcVerificationStamp = false)
    {
        if (!Enabled) throw new InvalidOperationException("Restart snapshots require an isolated test profile.");
        var data = LocalPlayer.Alive()?.characterData ?? throw new InvalidOperationException("No restart character.");
        bool guest = NetworkManager.isClient;
        string profile = guest ? NetCharacterSave.s_sessionProfileId : GameController.instance.gameData.id;
        var persisted = guest ? NetCharacterSave.LoadProfileCharacterForDisplay(profile)
            : GameDataManager.instance.LoadGameData(profile, GameDataManager.autoSaveSlotIndex)?.playerData;
        string journal = TraumaPersistence.Read(data, "zzCoopTreatment");
        string persistedJournal = persisted == null ? null : TraumaPersistence.Read(persisted, "zzCoopTreatment");
        if (allowNpcVerificationStamp && persistedJournal != null)
        {
            var saved = Core.CoopJournal.Deserialize(persistedJournal);
            var live = Core.CoopJournal.Deserialize(journal);
            saved.VerifiedNpcReceipt = live.VerifiedNpcReceipt;
            persistedJournal = saved.Serialize();
        }
        if (string.IsNullOrEmpty(journal) || persisted?.characterId != data.characterId ||
            persistedJournal != journal)
            throw new InvalidOperationException($"The native {(guest ? "guest profile" : "host autosave")} has not committed the treatment journal.");
        File.WriteAllText(Path.Combine(_directory, "restart-character.txt"), profile);
    }

    internal static string RestartProfile
    {
        get
        {
            if (_directory == null) return null;
            var path = Path.Combine(_directory, "restart-character.txt");
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
    }

    private static void AcknowledgeRestartDialog()
    {
        var panel = GenericConfirmPanel._instance;
        if (panel?.isVisible != true) return;
        var text = AccessTools.Property(typeof(GenericConfirmPanel), "fullText")?.GetValue(panel)?.ToString();
        WriteJson(Path.Combine(_directory, "restart-dialog.json"), new { text });
        if (text?.StartsWith("Dear survivor,", StringComparison.Ordinal) != true || !text.Contains("Zed Zone 1.0"))
            throw new InvalidOperationException("Unexpected startup dialog after restart; inspect restart-dialog.json.");
        // Drive the native acknowledgement, preserving its callback. Do not
        // bypass loading readiness or alter the restored character/journal.
        AccessTools.Method(typeof(GenericConfirmPanel), "OnConfirmClick").Invoke(panel, null);
    }

    private static void Complete(object result)
    {
        try { _scenario?.Dispose(); _treatmentMenu?.Dispose(); _medkitInventory?.Dispose(); _runtime?.Dispose(); }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"[GameTest] cleanup: {e}");
            result = new { passed = false, error = e.Message };
        }
        _scenario = null;
        _treatmentMenu = null;
        _medkitInventory = null;
        _runtime = null;
        string response = _response;
        _response = null;
        WriteJson(response, result);
    }

    private static void SetPhase(string phase, string error = null, int? playerId = null, int? remoteId = null)
    {
        _phase = phase;
        WriteJson(Path.Combine(_directory, "state.json"), new { phase, error, playerId, remoteId,
            worldId = GameController.instance?.gameData?.id, networkWorldId = Items.CoopTreatmentTransport.WorldId });
    }

    private static void WriteJson(string path, object value)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value));
        File.Move(temp, path, overwrite: true);
    }
}
