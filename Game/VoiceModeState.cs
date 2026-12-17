using System;
using System.Threading;
using System.Threading.Tasks;
using MiniAirwaysVoiceMod.Core;

namespace MiniAirwaysVoiceMod.Game
{
    public static class VoiceModeState
    {
        private static string _sessionLanguage;
        private static Grammar.AirportRadio _airport;
        private static string _airportMap;
        private static bool _airportChinese;
        public static bool IsVoiceModeActive { get; private set; }
        // Read by the optional base mod before handling clock shortcuts. Check the
        // bound key directly as its Update may run before our PTT state transitions.
        public static bool IsFlightInputBlocked => IsVoiceModeActive &&
            (UI.NativeOptionsInjector.IsConsumingInput || VoiceModController.BlocksFlightInput);

        internal static Grammar.AirportRadio Airport
        {
            get
            {
                if (!IsVoiceModeActive || !GameCommandExecutor.IsInGameplayScene()) return null;
                bool chinese = UI.UiLocalizationHelper.IsChinese();
                if (_airport == null || _airportMap != MapManager.mapName || _airportChinese != chinese)
                {
                    // Workshop profiles are synthesized and the options panel uses
                    // reference identity to detect when it needs to rebuild the text.
                    _airportMap = MapManager.mapName;
                    _airportChinese = chinese;
                    _airport = Grammar.AirportRadio.Resolve(_airportMap,
                        UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, chinese);
                }
                return _airport;
            }
        }

        internal static bool EnglishOnly => Airport?.EnglishOnly == true;

        internal static string RadioLanguage =>
            EnglishOnly ? "en-US" :
            !string.IsNullOrEmpty(_sessionLanguage)
                ? _sessionLanguage
                : (Plugin.ModConfig?.Language?.Value ?? "zh-CN");

        internal static void SetRadioLanguage(string language, bool persistConfig = true)
        {
            // Keep the player's preferred language for the next unrestricted flight.
            if (EnglishOnly) return;
            string normalized = language != null && language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                ? "en-US" : "zh-CN";
            _sessionLanguage = normalized;
            if (persistConfig && Plugin.ModConfig?.Language != null &&
                !string.Equals(Plugin.ModConfig.Language.Value, normalized, StringComparison.OrdinalIgnoreCase))
            {
                Plugin.ModConfig.Language.Value = normalized;
            }
        }

        private static int _warmGeneration;
        private static bool _warmRequested;
        private static int? _selectedFrame;

        internal static void OnSceneChanged(string scene)
        {
            _sessionLanguage = null;
            _airport = null;
            var profile = Grammar.AirportRadio.Find(MapManager.mapName) ?? Grammar.AirportRadio.Find(scene);
            if (IsVoiceModeActive && scene != "Menu" && profile?.EnglishOnly == true)
                _sessionLanguage = "en-US";
            LocalSenseVoiceRecognizer.Instance.PreferredLanguage = RadioLanguage;
            if (scene == "Menu") CancelWarmup();
            else if (IsVoiceModeActive && (scene == "MapPlayer" || scene == "London" || scene == "CreatorPlayer"))
                PrepareVoice();
        }

        internal static void CancelWarmup()
        {
            _selectedFrame = null;
            _warmRequested = false;
            Interlocked.Increment(ref _warmGeneration);
            VoiceCredentials.CloseSession();
        }

        // Wait until the airport is known so a Chinese menu preference cannot
        // warm the wrong decoder before an English-only flight.
        internal static void TickWarmup()
        {
            if (_selectedFrame.HasValue && _selectedFrame.Value != UnityEngine.Time.frameCount &&
                IsVoiceModeActive && GameCommandExecutor.IsInGameplayScene())
                PrepareVoice();
        }

        private static void PrepareVoice()
        {
            _selectedFrame = null;
            // A new controller can be created while a scene is loading. Own the
            // warmup at the mode level and never read a saved key from host Awake.
            if (_warmRequested) return;
            _warmRequested = true;
            VoiceCredentials.OpenSession();
            int generation = Volatile.Read(ref _warmGeneration);
            Task.Run(() =>
            {
                if (generation != Volatile.Read(ref _warmGeneration) ||
                    !VoiceCredentials.TryReadSessionProfile(out var profile) ||
                    generation != Volatile.Read(ref _warmGeneration)) return;
                if (profile.Protocol == "local")
                    LocalSenseVoiceRecognizer.Instance.WarmAsync(profile.Model);
                else
                    VoiceApiClient.PrewarmConnectionAsync(profile);
            });
        }

        public static event Action<bool> OnVoiceModeChanged;

        public static void SetVoiceMode(bool active)
        {
            if (active)
            {
                if (!_warmRequested && !_selectedFrame.HasValue)
                    _selectedFrame = UnityEngine.Time.frameCount;
            }
            else if (_warmRequested || _selectedFrame.HasValue) CancelWarmup();
            if (IsVoiceModeActive == active)
                return;

            IsVoiceModeActive = active;
            ModCompatibilityController.ApplyVoiceModeForCurrentScene(active);
            OnVoiceModeChanged?.Invoke(active);
        }
    }
}
