using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine.SceneManagement;

namespace MiniAirwaysVoiceMod.Game
{
    /// <summary>
    /// Soft reflection-based compatibility bridge for MiniRealisticAirways (altitude/speed mod)
    /// and MiniAirwaysBaseMod (Base Mod). Zero compile-time hard dependencies.
    /// </summary>
    public static class ModCompatibilityController
    {
        private const string MraHarmonyId = "MiniRealisticAirways";

        private static bool _initialized;
        private static bool _mraBound;
        private static Harmony _voiceHarmony;
        private static Assembly _mraAssembly;
        private static Type _mraPluginType;
        private static Action<bool> _notifyVoice;
        private static Func<bool> _isEditingInput;
        private static Func<bool> _inputBlocked;
        private static Func<Runway, bool> _isRunwayClosed;
        private static Func<string, bool> _usesFlightKey;
        internal delegate string WaypointName(Waypoint point, out bool displayed);
        internal static WaypointName ReadWaypointName { get; private set; }
        private static Func<Aircraft, bool> _restrictedLanding, _transit;
        private static Func<TakeoffTask, bool> _restrictedTakeoff;
        private static FieldInfo _mraHarmonyField;
        private static FieldInfo _mraHarmonyInstalledField;
        private static MethodInfo _mraResetSceneMethod;
        private static bool _mraPatchesActive = true;

        private delegate bool TopicKeys(string topic, out string title, out string heading, out string description);
        private static TopicKeys _mapTopicKeys;
        private static Func<string, bool> _mapTutorialDone;
        private static FieldInfo _mapTutorialCanvas, _mapTutorialFailed, _mapTutorialName;

        private static MethodInfo _harbinIsBlockedByIce;
        private static Func<TakeoffTask, string> _getStopoverCallsign;
        private static Func<UnityEngine.Transform, bool> _handlesVoiceModeRow;
        internal static bool UsesStartupCard(UnityEngine.Transform row) => _handlesVoiceModeRow?.Invoke(row) == true;
        private static PropertyInfo _barraActiveProp;
        private static PropertyInfo _barraIsHighTideProp;

        public static bool HasRealisticAirways => _mraPluginType != null;
        public static bool HasBaseMod { get; private set; }
        internal static bool IsEditingInput => _isEditingInput?.Invoke() == true;
        internal static bool ShortcutPressed => _inputBlocked?.Invoke() == true;

        private static T Bind<T>(Type type, string name, params Type[] args) where T : Delegate
        {
            var method = type?.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, args, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
        }

        public static void Initialize(Harmony voiceHarmony)
        {
            if (_initialized) return;
            _initialized = true;
            _voiceHarmony = voiceHarmony;
            EnsureBound();
        }

        public static void EnsureBound()
        {
            if (_mraBound && HasBaseMod)
                return;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = asm.GetName().Name;
                if (!_mraBound && string.Equals(name, "MiniRealisticAirways", StringComparison.OrdinalIgnoreCase))
                {
                    _mraAssembly = asm;
                    _mraPluginType = asm.GetType("MiniRealisticAirways.Plugin");
                    if (_mraPluginType != null)
                    {
                        // Candidate8+ owns the decision to combine realism with another mode.
                        // Never remove its patches or reset its state when the public bridge exists.
                        var api = asm.GetType("MiniRealisticAirways.RealisticAirwaysCompatibilityApi");
                        _notifyVoice = Bind<Action<bool>>(api, "SetVoiceModeActive", typeof(bool));
                        if (_notifyVoice != null)
                        {
                            _mraBound = true;
                            RealisticFlightInput.Bind(asm, api);
                            _isEditingInput = Bind<Func<bool>>(api, "get_IsEditingInput");
                            _inputBlocked = Bind<Func<bool>>(api, "get_IsFlightInputBlocked");
                            _usesFlightKey = Bind<Func<string, bool>>(api, "UsesFlightKey", typeof(string));
                            var register = Bind<Action<Func<string>, Func<bool>>>(api, "RegisterVoiceKey", typeof(Func<string>), typeof(Func<bool>));
                            register?.Invoke(() => Plugin.ModConfig?.PttKey?.Value.ToString(), () => VoiceModController.Transmitting);
                            ReadWaypointName = Bind<WaypointName>(api, "GetWaypointName", typeof(Waypoint), typeof(bool).MakeByRefType());
                            _restrictedLanding = Bind<Func<Aircraft, bool>>(api, "CanUseRestrictedLanding", typeof(Aircraft));
                            _restrictedTakeoff = Bind<Func<TakeoffTask, bool>>(api, "CanUseRestrictedTakeoff", typeof(TakeoffTask));
                            _isRunwayClosed = Bind<Func<Runway, bool>>(api, "IsRunwayClosed", typeof(Runway));
                            Plugin.Log?.LogInfo("MiniRealisticAirways detected: session compatibility enabled.");
                            continue;
                        }

                        // Older versions have no per-mode switch and require the original bypass.
                        _mraHarmonyField = AccessTools.Field(_mraPluginType, "harmony_");
                        _mraHarmonyInstalledField = AccessTools.Field(_mraPluginType, "harmonyInstalled_");
                        _mraResetSceneMethod = AccessTools.Method(_mraPluginType, "ResetSceneState");
                        _mraBound = true;

                        if (_voiceHarmony != null)
                        {
                            try
                            {
                                var initScene = AccessTools.Method(_mraPluginType, "InitializeScene",
                                    new[] { typeof(Scene), typeof(LoadSceneMode) });
                                if (initScene != null)
                                {
                                    var prefix = new HarmonyMethod(typeof(ModCompatibilityController), nameof(MraInitializeScenePrefix))
                                    {
                                        priority = Priority.First
                                    };
                                    _voiceHarmony.Patch(initScene, prefix: prefix);
                                }

                                var tryInitServices = AccessTools.Method(_mraPluginType, "TryInitializeMapServices");
                                if (tryInitServices != null)
                                {
                                    var prefix = new HarmonyMethod(typeof(ModCompatibilityController), nameof(MraTryInitializeMapServicesPrefix))
                                    {
                                        priority = Priority.First
                                    };
                                    _voiceHarmony.Patch(tryInitServices, prefix: prefix);
                                }

                                Plugin.Log?.LogInfo("MiniRealisticAirways detected: Voice Mode auto-bypass hook installed.");
                            }
                            catch (Exception ex)
                            {
                                Plugin.Log?.LogWarning("Failed to hook MiniRealisticAirways: " + ex.Message);
                            }
                        }
                    }
                }
                else if (!HasBaseMod && BaseModIdentity.Matches(name))
                {
                    HasBaseMod = true;
                    CorridorInput.Bind(asm);
                    var api = BaseModIdentity.Api(asm);
                    _transit = Bind<Func<Aircraft, bool>>(api, "IsTransitAircraft", typeof(Aircraft));
                    _getStopoverCallsign = Bind<Func<TakeoffTask, string>>(api, "GetStopoverCallsign", typeof(TakeoffTask));
                    _handlesVoiceModeRow = Bind<Func<UnityEngine.Transform, bool>>(
                        api, "HandlesVoiceModeRow", typeof(UnityEngine.Transform));
                    var library = asm.GetType("SpecialTutorialLibrary");
                    var popup = asm.GetType("SpecialTutorialPopup");
                    if (library != null && popup != null)
                    {
                        _mapTopicKeys = AccessTools.Method(library, "GetTopicKeys")?.CreateDelegate(typeof(TopicKeys)) as TopicKeys;
                        _mapTutorialDone = AccessTools.Method(library, "IsTutorialDone")?.CreateDelegate(typeof(Func<string, bool>)) as Func<string, bool>;
                        _mapTutorialCanvas = AccessTools.Field(popup, "canvasRoot");
                        _mapTutorialFailed = AccessTools.Field(popup, "showFailureLogged");
                        _mapTutorialName = AccessTools.Field(popup, "currentMapName");
                        var show = AccessTools.Method(popup, "Show", new[] { typeof(string) });
                        if (show != null)
                            _voiceHarmony.Patch(show, prefix: new HarmonyMethod(typeof(ModCompatibilityController), nameof(AllowMapIntro)));
                    }
                    var harbinReg = asm.GetType(name + ".HarbinIcingRegistry");
                    if (harbinReg != null)
                        _harbinIsBlockedByIce = AccessTools.Method(harbinReg, "IsBlockedByIce", new[] { typeof(TakeoffTask) });

                    var barraComp = asm.GetType(name + ".BarraTideCompatibility");
                    if (barraComp != null)
                    {
                        _barraActiveProp = AccessTools.Property(barraComp, "Active");
                        _barraIsHighTideProp = AccessTools.Property(barraComp, "IsHighTide");
                    }
                    Plugin.Log?.LogInfo("Mini Airways Base Mod compatibility enabled.");
                }
            }
        }

        public static void ApplyVoiceModeForCurrentScene(bool voiceModeActive) =>
            ApplyVoiceModeForCurrentScene(voiceModeActive, sceneLoaded: false);

        internal static void ApplyVoiceModeForCurrentScene(bool voiceModeActive, bool sceneLoaded)
        {
            EnsureBound();
            if (_mraPluginType == null) return;

            string sceneName = SceneManager.GetActiveScene().name;
            bool isMenu = string.Equals(sceneName, "Menu", StringComparison.OrdinalIgnoreCase);

            if (_notifyVoice != null)
            {
                // Returning to Menu ends the voice flight. Selecting the card while in
                // Menu is different: notify the next flight before sceneLoaded callbacks.
                _notifyVoice(voiceModeActive && !(isMenu && sceneLoaded));
                return;
            }

            // Keep MiniRealisticAirways patched in Menu so its main-menu/options hooks stay intact,
            // and toggle its patches strictly for gameplay scenes (or immediately when toggled).
            if (!isMenu)
            {
                SetRealisticAirwaysPatched(!voiceModeActive);
                if (voiceModeActive)
                {
                    try { _mraResetSceneMethod?.Invoke(null, null); } catch { }
                }
            }
            else if (!voiceModeActive)
            {
                SetRealisticAirwaysPatched(true);
            }
        }

        internal static bool UsesFlightKey(string key) => _usesFlightKey?.Invoke(key) == true;
        internal static bool IsTransit(Aircraft aircraft) => _transit?.Invoke(aircraft) == true;
        internal static bool RestrictedLanding(Aircraft aircraft) => _restrictedLanding?.Invoke(aircraft) == true;
        internal static bool RestrictedTakeoff(TakeoffTask task) => _restrictedTakeoff?.Invoke(task) == true;

        internal static bool IsRealisticRunwayClosed(Runway runway) => _isRunwayClosed?.Invoke(runway) == true;
        internal static string StopoverCallsign(TakeoffTask task) => _getStopoverCallsign?.Invoke(task);

        private static bool MraInitializeScenePrefix(Scene scene)
        {
            if (_mraPluginType == null) return true;

            bool isMenu = string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase);
            if (isMenu)
            {
                SetRealisticAirwaysPatched(true);
                return true;
            }

            if (VoiceModeState.IsVoiceModeActive)
            {
                SetRealisticAirwaysPatched(false);
                try { _mraResetSceneMethod?.Invoke(null, null); } catch { }
                return false;
            }

            SetRealisticAirwaysPatched(true);
            return true;
        }

        private static bool MraTryInitializeMapServicesPrefix()
        {
            return !VoiceModeState.IsVoiceModeActive;
        }

        private static void SetRealisticAirwaysPatched(bool shouldBePatched)
        {
            if (_mraAssembly == null || _mraPluginType == null) return;
            if (_mraPatchesActive == shouldBePatched) return;

            try
            {
                if (!shouldBePatched)
                {
                    var harmony = _mraHarmonyField?.GetValue(null) as Harmony;
                    if (harmony != null)
                        harmony.UnpatchSelf();
                    else
                        Harmony.UnpatchID(MraHarmonyId);

                    _mraHarmonyInstalledField?.SetValue(null, false);
                    _mraPatchesActive = false;
                    Plugin.Log?.LogInfo("Voice Mode active: MiniRealisticAirways suspended for this flight.");
                }
                else
                {
                    var harmony = _mraHarmonyField?.GetValue(null) as Harmony ?? new Harmony(MraHarmonyId);
                    _mraHarmonyField?.SetValue(null, harmony);
                    harmony.PatchAll(_mraAssembly);
                    _mraHarmonyInstalledField?.SetValue(null, true);
                    _mraPatchesActive = true;
                    Plugin.Log?.LogInfo("Normal Mode active: MiniRealisticAirways restored.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("Error toggling MiniRealisticAirways patches: " + ex.Message);
            }
        }

        // BaseMod keeps checking its own unread topic until it is shown and dismissed.
        private static bool AllowMapIntro() => !VoiceModController.HoldsMapIntro;

        internal static bool HasOpeningTopic(string map) => _mapTutorialDone != null && _mapTutorialCanvas != null &&
            _mapTopicKeys != null && _mapTopicKeys(map, out _, out _, out _);

        internal static bool OpeningTopicPending(string map)
        {
            if (_mapTutorialCanvas.GetValue(null) is UnityEngine.GameObject popup && popup != null && popup.activeInHierarchy)
                return true;
            if (_mapTutorialDone(map)) return false;
            // BaseMod logs a failed template load and retries. Do not strand the player if its dialog is unavailable.
            return !string.Equals(_mapTutorialName?.GetValue(null) as string, map, StringComparison.OrdinalIgnoreCase) ||
                   !Equals(_mapTutorialFailed?.GetValue(null), true);
        }

        public static bool IsBlockedByHarbinIce(TakeoffTask task)
        {
            if (!HasBaseMod || _harbinIsBlockedByIce == null || task == null)
                return false;
            try
            {
                object res = _harbinIsBlockedByIce.Invoke(null, new object[] { task });
                return res is bool b && b;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsBarraHighTideActive()
        {
            if (!HasBaseMod || _barraActiveProp == null || _barraIsHighTideProp == null)
                return false;
            try
            {
                object active = _barraActiveProp.GetValue(null);
                if (active == null) return false;
                object high = _barraIsHighTideProp.GetValue(active);
                return high is bool b && b;
            }
            catch
            {
                return false;
            }
        }
    }
}
