using System;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using MiniAirwaysVoiceMod.Core;
using MiniAirwaysVoiceMod.Game;
using MiniAirwaysVoiceMod.Grammar;
using MiniAirwaysVoiceMod.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MiniAirwaysVoiceMod
{
    public sealed class VoiceModConfig
    {
        public ConfigEntry<string> Language { get; set; }
        public ConfigEntry<KeyCode> PttKey { get; set; }
        public ConfigEntry<bool> BeginnerMode { get; set; }
        public ConfigEntry<bool> PauseWhileTalking { get; set; }
        public ConfigEntry<bool> AlwaysShowCallsigns { get; set; }
        public ConfigEntry<string> MicrophoneDevice { get; set; }
        public ConfigEntry<bool> PreventClipping { get; set; }
        public ConfigEntry<string> GitHubReleaseBaseUrl { get; set; }
        public ConfigEntry<bool> NoiseSuppression { get; set; }
        public ConfigEntry<string> ReadoutPosition { get; set; }
    }

    // Legacy identities are accepted only for users upgrading one plugin at a time.
    internal static class BaseModIdentity
    {
        internal const string PluginId = "com.mini.airways.basemod";
        internal const string PreviousId = "com.mini.airways.mapport";
        internal const string AssemblyName = "MiniAirwaysBaseMod";
        private const string PreviousName = "MiniAirwaysMapPort";
        internal static bool Matches(string name) => name == AssemblyName || name == PreviousName;

        internal static Type Api(System.Reflection.Assembly assembly)
        {
            string entry = assembly.GetName().Name == PreviousName
                ? PreviousName + ".MapPortCompatibilityApi" : AssemblyName + ".BaseModCompatibilityApi";
            return assembly.GetType(entry, false);
        }
        internal static string UiPrefix(string name) => name == PreviousName ? "MapPort_" : "BaseMod_";
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency(BaseModIdentity.PluginId, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(BaseModIdentity.PreviousId, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("MiniRealisticAirways", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.miniairways.voicemod";
        public const string PluginName = "Mini Airways Voice Control Mod";
        public const string PluginVersion = "1.0.17";

        internal static ManualLogSource Log;
        internal static VoiceModConfig ModConfig;
        internal static ApronCallsignRegistry Aprons;
        internal static string PluginDirectory;

        private static GameObject _hostObject;
        private Harmony _harmony;

        static Plugin()
        {
            EmbeddedAssemblyLoader.Register();
        }

        private void Awake()
        {
            EmbeddedAssemblyLoader.Register();
            Log = Logger;
            PluginDirectory = Path.GetDirectoryName(Info.Location) ?? AppDomain.CurrentDomain.BaseDirectory;
            LocalSenseVoiceRecognizer.Instance.InitializeDirectory(PluginDirectory);

            ModConfig = new VoiceModConfig
            {
                Language = Config.Bind("General", "Language", "zh-CN", "Speech recognition and airline roster language (zh-CN / en-US)."),
                PttKey = Config.Bind("Controls", "PushToTalkKey", KeyCode.F, "Key held to speak voice commands."),
                BeginnerMode = Config.Bind("Controls", "BeginnerMode", false, "Allow casual/fuzzy phrases (off = strict CAAC MH/T 4014 & FAA 7110.65 phraseology)."),
                PauseWhileTalking = Config.Bind("Controls", "PauseWhileTalking", false, "Pause gameplay while holding the push-to-talk key."),
                AlwaysShowCallsigns = Config.Bind("Gameplay", "AlwaysShowCallsigns", true, "Keep aircraft callsigns visible during Voice Mode gameplay."),
                ReadoutPosition = Config.Bind("Display", "ReadoutPosition", "",
                    "Drag the grip left of the flight readout. Double-click it to restore automatic placement. Normalized x,y from the top left."),
                MicrophoneDevice = Config.Bind("Audio", "MicrophoneDevice", "", "Preferred microphone device name (empty for system default)."),
                PreventClipping = Config.Bind("Audio", "PreventClipping", true, "Keep the microphone connected between presses in Voice Mode. Only offline recognition includes adjacent speech."),
                NoiseSuppression = Config.Bind("Audio", "NoiseSuppression", false, "Enable offline GTCRN neural speech denoising (recommended for speakers/noisy fans; keep off in quiet rooms)."),
                GitHubReleaseBaseUrl = Config.Bind("Offline", "GitHubReleaseBaseUrl", LocalSenseVoiceRecognizer.DefaultGitHubReleaseBaseUrl, "Optional GitHub Releases base URL for offline engine/model fallback (replace YOUR_GITHUB_USERNAME/MiniAirwaysVoiceMod when published).")
            };

            LocalSenseVoiceRecognizer.Instance.CustomReleaseBaseUrl = ModConfig.GitHubReleaseBaseUrl.Value;
            ModConfig.GitHubReleaseBaseUrl.SettingChanged += (_, __) =>
                LocalSenseVoiceRecognizer.Instance.CustomReleaseBaseUrl = ModConfig.GitHubReleaseBaseUrl.Value;
            LocalSenseVoiceRecognizer.Instance.PreferredLanguage = VoiceModeState.RadioLanguage;
            ModConfig.Language.SettingChanged += (_, __) =>
                {
                LocalSenseVoiceRecognizer.Instance.PreferredLanguage = VoiceModeState.RadioLanguage;
                VoiceModController.Instance?.OnSpeechLanguageChanged();
            };
            LocalSenseVoiceRecognizer.Instance.EnableNoiseSuppression = ModConfig.NoiseSuppression.Value;
            ModConfig.NoiseSuppression.SettingChanged += (_, __) =>
                LocalSenseVoiceRecognizer.Instance.EnableNoiseSuppression = ModConfig.NoiseSuppression.Value;

            Aprons = new ApronCallsignRegistry();

            _harmony = new Harmony(PluginGuid);
            MiniAirways.Presentation.AircraftLabels.Install();
            _harmony.PatchAll(typeof(TestFlightTaskPatch));
            _harmony.PatchAll(typeof(TakeoffCallsignPatch));
            _harmony.PatchAll(typeof(FlightCallsignPatch));
            _harmony.PatchAll(typeof(VoiceLandingReadbackPatch));
            _harmony.PatchAll(typeof(MapTutorialOpened));
            _harmony.PatchAll(typeof(DeferNativeOpeningTutorial));
            var updateMaterial = AccessTools.Method(typeof(TMPro.TMP_SubMeshUI), "UpdateMaterial");
            if (updateMaterial != null && Harmony.GetPatchInfo(updateMaterial)?.Prefixes
                    .Any(p => p.PatchMethod.DeclaringType?.Name == nameof(TmpSubMeshMaterialLifetimePatch)) != true)
                _harmony.PatchAll(typeof(TmpSubMeshMaterialLifetimePatch));
            VoiceModeTabInjector.Install(_harmony);
            UiLocalizationHelper.RefreshLocale();
            NativeOptionsInjector.Install(_harmony);
            ModCompatibilityController.Initialize(_harmony);

            SceneManager.sceneLoaded += OnSceneLoaded;
            EnsureHostAlive();
            ManualVoiceDialog.Capture();

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded from {PluginDirectory}");
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ManualVoiceDialog.Capture();
            if (mode == LoadSceneMode.Additive) return;
            EnsureHostAlive();
            VoiceModController.Instance?.OnSceneChanged();
        }

        internal static void EnsureHostAlive()
        {
            if (_hostObject != null && VoiceModController.Instance != null)
                return;

            _hostObject = new GameObject("MiniAirwaysVoiceMod.Host")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            DontDestroyOnLoad(_hostObject);
            _hostObject.AddComponent<VoiceModController>();
        }
    }

    // In a voice-only install no other mod protects the shipped TMP version
    // from reading a destroyed parent material during menu teardown.
    [HarmonyPatch(typeof(TMPro.TMP_SubMeshUI), "UpdateMaterial")]
    internal static class TmpSubMeshMaterialLifetimePatch
    {
        private static bool Prefix(TMPro.TMP_SubMeshUI __instance)
        {
            var material = __instance.sharedMaterial;
            if (material == null || !material.HasProperty(TMPro.ShaderUtilities.ShaderTag_CullMode)) return true;
            var parent = __instance.textComponent;
            if (parent != null && parent.fontSharedMaterial != null) return true;
            __instance.canvasRenderer.Clear();
            return false;
        }
    }

    public sealed class VoiceModController : MonoBehaviour
    {
        public static VoiceModController Instance { get; private set; }

        private VoiceSession _session;
        private PauseController _pauseController;
        private InGameVoiceBar _voiceBar;
        private VoiceFlightUi _flightUi;
        internal static VoiceDestinationLabels Destinations => Instance != null ? Instance._flightUi?.Destinations : null;
        internal OpeningMapTutorials MapTutorials { get; private set; } = new OpeningMapTutorials();
        private bool _openingReleased;
        internal static bool HoldsMapIntro => VoiceModeState.IsVoiceModeActive && Instance != null &&
            !Instance._openingReleased && !Instance._uiFailed;
        internal static bool Transmitting => Instance != null && Instance._session?.IsHoldingPtt == true;
        internal static bool BlocksFlightInput => Instance != null && GameCommandExecutor.IsInGameplayScene() &&
            (HoldsMapIntro || Instance._flightUi?.IsGuide == true || Instance._pauseController?.OwnsPause == true ||
             Instance._session?.IsHoldingPtt == true || Input.GetKey(Plugin.ModConfig.PttKey.Value));
        private bool _uiFailed;
        private float _nextApronSyncTime;
        private float _nextMenuCheckTime;
        private float _nextCallsignRefresh;
        private bool _wasListeningAllowed;
        private bool _waitForPttRelease;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            _session = new VoiceSession();
            _session.Recorder.PreferredDevice = Plugin.ModConfig.MicrophoneDevice.Value ?? "";
            _pauseController = new PauseController();
            _voiceBar = new InGameVoiceBar(Plugin.ModConfig, _session, Plugin.Aprons);
        }

        public void SetPreferredMicrophone(string device)
        {
            if (_session != null)
                _session.Recorder.PreferredDevice = device ?? "";
        }

        internal void OnSpeechLanguageChanged()
        {
            if (!VoiceModeState.IsVoiceModeActive || !GameCommandExecutor.IsInGameplayScene()) return;
            // Language and flights are decoupled: do NOT alter or regenerate aircraft/apron callsigns here.
            _session?.InvalidateAll();
        }

        public void OnSceneChanged()
        {
            VoiceModeState.OnSceneChanged(SceneManager.GetActiveScene().name);
            MapTutorials = new OpeningMapTutorials();
            _openingReleased = false;
            _flightUi?.Dispose();
            _flightUi = null;
            _voiceBar?.Dispose();
            _uiFailed = false;
            _session?.InvalidateAll();
            _session?.Recorder.SetKeepInputOpen(false);
            _waitForPttRelease = true;
            _wasListeningAllowed = false;
            _pauseController?.Reset();
            Plugin.Aprons?.Clear();
            ModCompatibilityController.ApplyVoiceModeForCurrentScene(VoiceModeState.IsVoiceModeActive, sceneLoaded: true);
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused) return;
            _session?.InvalidateAll();
            NativeOptionsInjector.CancelInput();
            _waitForPttRelease = true;
            _wasListeningAllowed = false;
            // TimeManager caches zero on focus loss while we own the pause.
            // Keep ownership so the next Tick can restore the exact pre-PTT speed.
        }

        private void Update()
        {
            if (SharedHost.SubscribeLocale == null) UiLocalizationHelper.RefreshLocale();
            NativeOptionsInjector.TickMainThread();

            if (_session == null) return;
            VoiceModeState.TickWarmup();

            bool inGame = GameCommandExecutor.IsInGameplayScene();
            if (!inGame && Time.realtimeSinceStartup >= _nextMenuCheckTime)
            {
                _nextMenuCheckTime = Time.realtimeSinceStartup + 0.4f;
                VoiceModeTabInjector.TickEnsure();
            }
            bool voiceActive = inGame && VoiceModeState.IsVoiceModeActive;
            // Menu/settings maintenance above still runs. An ordinary flight
            // needs no microphone polling, recognition callbacks or PTT reads.
            if (!voiceActive && _flightUi == null && !_wasListeningAllowed &&
                !_pauseController.OwnsPause && !_session.IsHoldingPtt && _session.ActiveJobCount == 0)
                return;
            if (voiceActive) LocalSenseVoiceRecognizer.Instance.PreferredLanguage = VoiceModeState.RadioLanguage;

            if (voiceActive && Plugin.ModConfig.AlwaysShowCallsigns.Value && Time.unscaledTime >= _nextCallsignRefresh)
            {
                _nextCallsignRefresh = Time.unscaledTime + 0.25f;
                GameCommandExecutor.EnsureCallsignsVisible();
            }

            if (voiceActive && Time.realtimeSinceStartup >= _nextApronSyncTime)
            {
                _nextApronSyncTime = Time.realtimeSinceStartup + 0.35f;
                GameCommandExecutor.SyncVoiceTraffic(Plugin.Aprons, VoiceModeState.RadioLanguage);
            }

            // On mod_feat OptionsRT stays active while its window is off-screen.
            bool optionsOpen = LevelManager.Instance != null && (LevelManager.Instance.ShowingPauseMenu || LevelManager.Instance.ShowingOptions);

            bool ended = GameOverManager.Instance != null && GameOverManager.Instance.GameOverFlag;
            if (voiceActive && !ended && _flightUi == null && !_uiFailed)
            {
                try { _flightUi = new VoiceFlightUi(_session, _voiceBar); }
                catch (Exception ex)
                {
                    _uiFailed = true;
                    Plugin.Log.LogError("Failed to load the voice guide: " + ex);
                }
            }
            bool guide = _flightUi?.IsGuide == true;
            if (voiceActive && !guide && !_openingReleased && _flightUi != null)
            {
                // Return the clock before the map tutorial takes its own pause snapshot.
                _pauseController.Tick(false);
                _openingReleased = true;
            }
            bool mapTutorial = voiceActive && !guide && MapTutorials.BlocksFlightReadout();
            _flightUi?.Tick(voiceActive && !optionsOpen && !ended && !mapTutorial);
            bool canListen = voiceActive && !optionsOpen && !mapTutorial && Application.isFocused &&
                             (!guide || _flightUi.CanPractice) &&
                             (guide || _pauseController.AllowsFlightCommands) &&
                             (GameOverManager.Instance == null || !GameOverManager.Instance.GameOverFlag) &&
                             (UpgradeManager.Instance == null || !UpgradeManager.Instance.HasShowingUpgradePanel) &&
                             (WaypointPropsManager.Instance == null || !WaypointPropsManager.Instance.HasPlacingProps) &&
                             !(SharedHost.HasInput ? SharedHost.InputBlocked("voice") :
                               NativeOptionsInjector.IsConsumingInput || ModCompatibilityController.IsEditingInput);

            bool keyDown = Input.GetKey(Plugin.ModConfig.PttKey.Value);
            if (_flightUi?.WaitForRelease == true)
            {
                _waitForPttRelease = keyDown;
                _flightUi.WaitForRelease = false;
            }
            if (_wasListeningAllowed && !canListen) _session.InvalidateAll();
            // Only open the input when the player can actually speak. Re-prime
            // after the options window, focus loss or a scene change.
            if (canListen && (!_wasListeningAllowed || _session.Recorder.KeepInputOpen != Plugin.ModConfig.PreventClipping.Value))
                _session.Recorder.SetPreventClipping(Plugin.ModConfig.PreventClipping.Value);
            if (!canListen || !keyDown) _waitForPttRelease = keyDown;
            // Do not start PTT on the same press as a realism shortcut. An unrelated
            // shortcut during a recording must not discard queued voice commands.
            if (canListen && keyDown && !_session.IsHoldingPtt &&
                (SharedHost.HasInput ? SharedHost.InputBlocked("voice-start") : ModCompatibilityController.ShortcutPressed))
                _waitForPttRelease = true;
            _wasListeningAllowed = canListen;
            bool pttHeld = canListen && keyDown && !_waitForPttRelease;
            _session.SetPushToTalk(
                pttHeld,
                () => guide ? VoiceTutorial.Vocabulary(VoiceModeState.RadioLanguage, Plugin.ModConfig.BeginnerMode.Value) : GameCommandExecutor.CaptureVocabulary(Plugin.Aprons, VoiceModeState.RadioLanguage, Plugin.ModConfig.BeginnerMode.Value),
                VoiceModeState.RadioLanguage);

            if (!mapTutorial)
                _pauseController.Tick((voiceActive && guide && !ended) ||
                    (Plugin.ModConfig.PauseWhileTalking.Value && pttHeld && _session.Recorder.IsRecording));

            _session.TickMainThread((result, phase, elapsedMs) =>
            {
                _flightUi?.Display(result);
                if (guide) return;
                if (!result.Accepted)
                {
                    _voiceBar.PushCommandFeedback(false, UiLocalizationHelper.ShapeIfArabic(result.Feedback(UiLocalizationHelper.Locale)));
                    return;
                }

                if (!canListen) return;
                try
                {
                    var (ok, feedback) = GameCommandExecutor.Execute(result, Plugin.Aprons, UiLocalizationHelper.Locale);
                    _voiceBar.PushCommandFeedback(ok, feedback);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning("Voice command failed: " + ex.GetType().Name);
                    _voiceBar.PushCommandFeedback(false, UiLocalizationHelper.L("ExecCmdFailed"));
                }
            });

            bool upgradeOpen = UpgradeManager.Instance != null && UpgradeManager.Instance.HasShowingUpgradePanel;
            _voiceBar.Update(voiceActive && (!guide || _flightUi.CanPractice) && !optionsOpen && !mapTutorial && !upgradeOpen && !ended);
        }

        private void OnApplicationQuit()
        {
            VoiceModeState.CancelWarmup();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
            _flightUi?.Dispose();
            _voiceBar?.Dispose();
            _session?.InvalidateAll();
        }
    }

    [HarmonyPatch(typeof(MU919), "SelectTakeoffTask")]
    internal static class TestFlightTaskPatch
    {
        private static void Postfix(MU919 __instance, TakeoffTask __0)
        {
            if (VoiceModeState.IsVoiceModeActive && __0 != null && __instance.EventTakeoffTask == __0)
                Plugin.Aprons.TestFlightTask = __0;
        }
    }

    [HarmonyPatch(typeof(Aircraft), "InitCallSign")]
    internal static class FlightCallsignPatch
    {
        private static void Postfix(Aircraft __instance)
        {
            if (VoiceModeState.IsVoiceModeActive && GameCommandExecutor.IsInGameplayScene())
                Plugin.Aprons.AssignAircraft(__instance);
        }
    }

    [HarmonyPatch(typeof(Tutorial.TutorialWindow), nameof(Tutorial.TutorialWindow.Enable))]
    internal static class MapTutorialOpened
    {
        private static void Postfix(Tutorial.TutorialWindow __instance) =>
            VoiceModController.Instance?.MapTutorials.WindowShown(__instance);
    }

    [HarmonyPatch(typeof(TakeoffTask), nameof(TakeoffTask.SetupTakeoff))]
    internal static class TakeoffCallsignPatch
    {
        private static void Prefix(TakeoffTask __instance, out UnityEngine.Events.UnityAction<Aircraft> __state)
        {
            __state = null;
            string callsign = VoiceModeState.IsVoiceModeActive ? Plugin.Aprons?.GetCallsign(__instance) : null;
            if (string.IsNullOrEmpty(callsign)) return;
            __state = aircraft =>
            {
                if (aircraft == null) return;
                GameCommandExecutor.ApplyCallsignToAircraft(aircraft, callsign);
                if (aircraft.takeOffRunway == null) return;
                var runway = aircraft.takeOffRunway;
                bool start = runway.TakeoffStart != null &&
                    (Vector2)aircraft.takeOffStartPoint == (Vector2)runway.TakeoffStart.transform.position;
                aircraft.RunwayLeftRight = GameCommandExecutor.ReadbackSide(runway, start, aircraft.RunwayLeftRight);
            };
            __instance.AircraftCreateEvent.AddListener(__state);
        }

        private static void Finalizer(TakeoffTask __instance, UnityEngine.Events.UnityAction<Aircraft> __state)
        {
            if (__state != null) __instance.AircraftCreateEvent.RemoveListener(__state);
        }
    }
}
