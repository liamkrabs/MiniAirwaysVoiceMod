using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MiniAirwaysVoiceMod.Core;
using MiniAirwaysVoiceMod.Grammar;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI
{
    /// <summary>
    /// Integrates Voice Control settings directly into the game's native OptionsManager UI
    /// with [常规设置 / General] and [语音控制 / Voice] tabs, matching stock fonts, arrows,
    /// On/Off toggle sprites, and Light/Dark theme colors.
    /// </summary>
    public static class NativeOptionsInjector
    {
        private const string TabHeaderName = "VoiceModOptionsTabs";
        private const string VoiceRootName = "VoiceModOptionsRoot";
        private const string BaseModVoiceTabId = "com.miniairways.voicemod.voice";

        private static Vector2 _lastOptionsSize;
        private static OptionsManager _currentManager;
        private static bool _showingVoiceTab;
        private static bool _hostedByBaseMod;
        private static bool _tabRegisteredWithCoordinator;
        private static RectTransform _hostedPageRoot;
        private static string _builtVoiceLocale;
        private static GameObject _tabHeaderGo;
        private static Image _standalonePlate;
        private static GameObject _voiceRootGo;
        private static Button _generalTabBtn, _voiceTabBtn;
        private static TMP_Text _generalTabTxt, _voiceTabTxt;
        private static readonly List<GameObject> _generalObjects = new List<GameObject>();

        // Form controls inside VoiceSettingsRoot
        private static TMP_Text _modeValTxt, _langValTxt, _micValTxt, _pttValTxt, _serviceTxt, _keySaveTxt, _speedResult, _fieldError;
        private static RectTransform _generalRows;
        private static ScrollRect _settingsScroll;
        private static Transform _lastGeneralRow;
        private static int _lastGeneralChildCount;
        private static GameObject _localRowGo;
        private static float ColumnX, RowHeight, FontSize, ValueSize, RowPitch, LeftX, RightX;
        private static TMP_Text _stockTitle, _stockValue;
        private static RectTransform _stockToggle, _stockLeft, _stockRight;
        private static RectTransform _resolutionValue, _fullscreenToggle, _bgmVolume;
        private static TMP_FontAsset _titleFace, _valueFace;
        private static Vector2 _leftSize, _rightSize, _toggleSize;
        private static TMP_Text _localModelTxt;
        private static Image _progressFill;
        private static string _localModel = OfflineFile.SenseVoice;
        private static bool _offline;
        private static string _operationModel, _repairModel, _modelResultKey;
        private static Task _installation;
        private static volatile float _progress;
        private static bool _verifyOnly;
        private static CancellationTokenSource _downloadCancel;
        private static Task<(bool matched, long ms)> _testTask;
        private static bool _micTestActive;
        private static System.Diagnostics.Stopwatch _testTimer;
        private static int _formVersion, _testVersion;
        private static float _rowCenterX;
        private static Vector3 _fieldGeometry;
        private static BaseModPageStyle _hostStyle; // Compatible with older hosts without CreateTabScroll.
        private static BaseModOptionsBridge.TabFrame _sharedFrame;
        private static TMP_Text _localBtnTxt, _micResult;
        private static Button _localDownloadBtn, _beginnerBtn, _pauseBtn, _denoiseBtn, _preventClippingBtn, _testBtn, _micTestBtn, _saveKeyBtn;
        private static TMP_InputField _baseUrlInput, _modelInput, _keyInput;
        private static Sprite _onSprite, _offSprite;
        private static AudioRecorder _sandboxRecorder;
        private static bool _waitingForMic;
        private static float _nextMicCheck;
        private static int _sandboxPromptIdx;

        // Form state
        private static int _modeIdx;
        private static VoiceCredentials.Settings _settings = new VoiceCredentials.Settings();
        private static readonly Dictionary<string, string> KeyDrafts = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> InvalidModels = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> InvalidAddresses = new Dictionary<string, string>();
        private static SettingsTestAction _speedAction, _micAction;
        private const string MaskedKey = "••••••••";
        private static bool _loading;
        private static string _keyReceipt;
        private static bool _capturingKey;
        private static int _capturedFrame = -1;
        private static bool Testing => _testTask != null;
        private static bool _lastDarkMode;

        public static bool IsCapturingKey => _capturingKey;
        internal static bool IsConsumingInput => _capturingKey || _capturedFrame == Time.frameCount || IsTypingInField;

        public static bool IsTypingInField
        {
            get
            {
                return (_baseUrlInput != null && _baseUrlInput.isFocused) ||
                       (_modelInput != null && _modelInput.isFocused) ||
                       (_keyInput != null && _keyInput.isFocused);
            }
        }

        internal static void OpenDuringFlight()
        {
            if (LevelManager.Instance == null) return;
            LevelManager.Instance.OnOptionButtonPressed();
            var options = OptionsManager.instance;
            if (options == null || options.OptionsRT == null) return;
            _currentManager = options;
            EnsureInjected(options);
            if (_hostedByBaseMod)
                BaseModOptionsBridge.TrySelectTab(BaseModVoiceTabId);
            else
                SwitchTab(true);
        }

        public static void Install(Harmony harmony)
        {
            if (harmony == null) return;
            if (SharedHost.HasInput)
                SharedHost.RegisterInput("voice", key => Plugin.ModConfig.PttKey.Value.ToString() == key,
                    () => IsConsumingInput, null);
            var optType = typeof(OptionsManager);
            // Other branches can persist a voice pack that is absent from the Mono catalog.
            var setup = AccessTools.Method(optType, "StartGuiSetUp");
            if (setup != null && Harmony.GetPatchInfo(setup)?.Prefixes.Any(p =>
                    p.PatchMethod.DeclaringType?.Name == "ModOptionsVoicePackCompatibilityPatch") != true)
                harmony.Patch(setup, prefix: new HarmonyMethod(typeof(NativeOptionsInjector), nameof(ValidateVoicePack)));
            harmony.Patch(AccessTools.Method(optType, "Start"),
                postfix: new HarmonyMethod(typeof(NativeOptionsInjector), nameof(AfterStockOptionsStart)));
            harmony.Patch(AccessTools.Method(optType, "OnDisable"),
                postfix: new HarmonyMethod(typeof(NativeOptionsInjector), nameof(OnDisablePostfix)));
        }

        private static void ValidateVoicePack(List<string> ___VoicePackList, ref int ___VoicePackIndex)
        {
            if (___VoicePackList.Count > 0 && (___VoicePackIndex < 0 || ___VoicePackIndex >= ___VoicePackList.Count))
            {
                Plugin.Log.LogInfo($"Saved voice pack {___VoicePackIndex} is unavailable on this branch; using its default pack for this session.");
                ___VoicePackIndex = 0;
            }
        }

        private static void AfterStockOptionsStart(OptionsManager __instance)
        {
            if (__instance != null && __instance.OptionsRT != null)
            {
                try
                {
                    _currentManager = __instance;
                    EnsureInjected(__instance);
                    if (!_hostedByBaseMod && !_showingVoiceTab)
                        ApplyTabVisibility(false);
                    ApplyThemeColors();
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning("NativeOptionsInjector error: " + ex.Message);
                }
            }
        }

        private static void OnDisablePostfix()
        {
            _showingVoiceTab = false;
            CancelInput();
            if (!_hostedByBaseMod && _tabHeaderGo != null && _voiceRootGo != null)
                ApplyTabVisibility(false);
        }

        private static void ToggleCapture()
        {
            if (_capturingKey) { CancelCapture(); return; }
            if (SharedHost.HasInput) SharedHost.BeginCapture("voice", AcceptCapture, EndCapture);
            _capturingKey = true;
            RefreshFieldTexts();
        }

        private static bool AcceptCapture(string key)
        {
            _capturedFrame = Time.frameCount;
            if (!Enum.TryParse(key, out KeyCode code) || code == KeyCode.None || code >= KeyCode.Mouse0 ||
                (SharedHost.HasInput ? SharedHost.CheckBinding("voice", key, false) != 0 :
                    code is KeyCode.Escape or KeyCode.Tab or KeyCode.Space or KeyCode.Alpha1 or KeyCode.Alpha2
                        or KeyCode.Alpha3 or KeyCode.Alpha5 or KeyCode.Keypad1 or KeyCode.Keypad2
                        or KeyCode.Keypad3 or KeyCode.Keypad5 or KeyCode.Z or KeyCode.X ||
                    Game.ModCompatibilityController.UsesFlightKey(key)))
            {
                if (_pttValTxt != null) _pttValTxt.text = UiLocalizationHelper.L("OptKeyUnavailable");
                return false;
            }
            Plugin.ModConfig.PttKey.Value = code;
            EndCapture();
            return true;
        }

        private static void EndCapture()
        {
            _capturingKey = false;
            _capturedFrame = Time.frameCount;
            if (_voiceRootGo != null) RefreshFieldTexts();
        }

        private static void CancelCapture()
        {
            if (SharedHost.HasInput) SharedHost.CancelCapture("voice");
            if (_capturingKey) EndCapture();
        }

        internal static void CancelInput()
        {
            bool wasRecording = _sandboxRecorder?.IsRecording == true;
            CancelCapture();
            if (wasRecording || _waitingForMic) StopSandboxRecording();
            if (_voiceRootGo == null) return;
            if (wasRecording) RefreshTestAvailability();
        }

        private static string _formLocale;
        private static Grammar.AirportRadio _formAirport;

        public static void TickMainThread()
        {
            if (OptionsManager.instance != null && OptionsManager.instance.OptionsRT != null)
            {
                bool needReinject = _currentManager != OptionsManager.instance ||
                                    (_formLocale != UiLocalizationHelper.Locale);
                if (!_hostedByBaseMod)
                    needReinject |= OptionsManager.instance.OptionsRT.Find(TabHeaderName) == null;

                if (needReinject)
                {
                    _currentManager = OptionsManager.instance;
                    if (!_hostedByBaseMod && _voiceRootGo == null) _showingVoiceTab = false;
                    try
                    {
                        EnsureInjected(_currentManager);
                        if (!_hostedByBaseMod) ApplyTabVisibility(_showingVoiceTab);
                        ApplyThemeColors();
                    }
                    catch (Exception ex) { Plugin.Log?.LogWarning("Voice settings layout: " + ex); }
                }
            }

            if (_currentManager == null) return;
            if (!_hostedByBaseMod && !_showingVoiceTab && _lastGeneralRow != null && _lastGeneralRow.childCount != _lastGeneralChildCount)
                CenterGeneralRows();
            var airport = Game.VoiceModeState.Airport;
            if (_formAirport != airport)
            {
                _formAirport = airport;
                if (_voiceRootGo != null) RefreshFieldTexts();
            }
            bool layoutNeedsFit = _hostedByBaseMod
                ? (_voiceRootGo != null && _voiceRootGo.activeInHierarchy)
                : (_tabHeaderGo != null && _tabHeaderGo.activeInHierarchy);
            if (layoutNeedsFit && _currentManager.OptionsRT.rect.size != _lastOptionsSize)
                FitVoiceControls();

            if (_voiceRootGo != null && _voiceRootGo.activeInHierarchy && _stockTitle != null && _stockValue != null)
            {
                AlignNativeRows();
                FitActionRows();
                if (_stockTitle.font != null && _stockValue.font != null && (_stockTitle.font != _titleFace || _stockValue.font != _valueFace)) SyncNativeFonts();
                _hostStyle?.Refresh(_stockToggle);
            }

            if (_capturingKey && !SharedHost.HasInput && Input.anyKeyDown)
            {
                foreach (KeyCode kc in Enum.GetValues(typeof(KeyCode)))
                {
                    if (kc == KeyCode.None || kc >= KeyCode.Mouse0) continue;
                    if (Input.GetKeyDown(kc))
                    {
                        if (kc == KeyCode.Escape) EndCapture();
                        else AcceptCapture(kc.ToString());
                        break;
                    }
                }
            }

            if (_waitingForMic && Time.unscaledTime >= _nextMicCheck)
            {
                _nextMicCheck = Time.unscaledTime + .25f;
                var permission = MicrophoneAccess.Check();
                _waitingForMic = permission == MicPermission.Waiting;
                if (!_waitingForMic && _micResult != null)
                    _micResult.text = permission == MicPermission.Authorized
                        ? ""
                        : UiLocalizationHelper.ShapeIfArabic(MicrophoneAccess.Message(permission, UiLocalizationHelper.Locale));
            }
            if (_sandboxRecorder != null && _sandboxRecorder.IsRecording) _sandboxRecorder.Tick();
            if (_testTask != null && _testTask.IsCompleted)
            {
                var output = _micTestActive ? _micResult : _speedResult;
                try
                {
                    var result = _testTask.GetAwaiter().GetResult();
                    if (_testVersion == _formVersion && output != null)
                        output.text = _micTestActive ? UiLocalizationHelper.L(result.matched ? "OptMatched" : "OptMissed", result.ms) : UiLocalizationHelper.L("OptLatency", result.ms);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning("Voice test: " + ex.GetType().Name);
                    if (_testVersion == _formVersion && output != null) output.text = UiLocalizationHelper.L("OptTestError", _testTimer.ElapsedMilliseconds);
                }
                _testTask = null;
                RefreshTestAvailability();
            }
            if (_installation != null)
            {
                if (_installation.IsCompleted)
                {
                    try
                    {
                        _installation.GetAwaiter().GetResult();
                        _repairModel = null;
                        _modelResultKey = "OptVerified";
                    }
                    catch (OperationCanceledException) { _modelResultKey = null; }
                    catch (Exception ex)
                    {
                        if (_verifyOnly && ex is InvalidDataException) _repairModel = _operationModel;
                        _modelResultKey = _repairModel == _operationModel ? "OptRepair" : "OptRetry";
                        Plugin.Log?.LogWarning("Offline model: " + ex.Message);
                    }
                    _installation = null;
                    RefreshTestAvailability();
                    _downloadCancel.Dispose();
                    _downloadCancel = null;
                }
                RefreshModelButton();
            }

            bool dark = UiLocalizationHelper.IsDarkMode();
            if (dark != _lastDarkMode)
            {
                _lastDarkMode = dark;
                ApplyThemeColors();
            }
        }

        private static void EnsureInjected(OptionsManager om)
        {
            if (om == null || om.OptionsRT == null) return;
            _hostedByBaseMod = BaseModOptionsBridge.IsAvailable;
            _formLocale = UiLocalizationHelper.Locale;

            if (_hostedByBaseMod)
            {
                foreach (string legacyName in new[] { TabHeaderName, "VoiceOptionsBackdrop", VoiceRootName })
                {
                    var old = om.OptionsRT.Find(legacyName);
                    if (old != null)
                    {
                        old.gameObject.SetActive(false);
                        old.SetParent(null, false);
                        UnityEngine.Object.Destroy(old.gameObject);
                    }
                }

                if (!_tabRegisteredWithCoordinator)
                {
                    _tabRegisteredWithCoordinator = BaseModOptionsBridge.TryRegisterTab(
                        BaseModVoiceTabId,
                        100,
                        () => UiLocalizationHelper.L("op_tt_VoiceControl"),
                        MountHostedVoicePage,
                        OnHostedTabSelected);
                }

                // A hidden form can wait for the next selection before it
                // needs fresh labels. Do not read account settings on locale changes.
                if (_showingVoiceTab && _hostedPageRoot != null && EnsureVoiceForm(_hostedPageRoot))
                    PopulateForm();
                BaseModOptionsBridge.RequestRefresh();
                return;
            }

            var rt = om.OptionsRT;
            if (_tabHeaderGo != null && _tabHeaderGo.transform.parent == rt)
            {
                _generalTabTxt.text = UiLocalizationHelper.L("TabGeneral");
                _voiceTabTxt.text = UiLocalizationHelper.L("op_tt_VoiceControl");
                if (_showingVoiceTab && EnsureVoiceForm(rt)) PopulateForm();
                return;
            }

            var tr = Traverse.Create(om);
            var font = UiLocalizationHelper.FindStockFont(rt.gameObject);
            _generalObjects.Clear();
            var resolution = tr.Field("ResolutionText").GetValue<TMP_Text>();
            _generalRows = resolution != null ? resolution.transform.parent.parent as RectTransform : null;
            _lastGeneralRow = _generalRows != null ? _generalRows.Find("ColorAccessibility") : null;
            EnsureStandaloneGeneralScrollClip(rt);
            // The host supplies the backing panel when present. On its own,
            // the stock menu otherwise draws aircraft at full brightness.
            _standalonePlate = new GameObject("VoiceOptionsBackdrop", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            _standalonePlate.raycastTarget = false;
            _standalonePlate.rectTransform.SetParent(rt, false);
            _standalonePlate.rectTransform.SetAsFirstSibling();
            _standalonePlate.color = new Color(0, 0, 0, om.UseDarkMode ? .84f : .24f);
            var canvas = rt.GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas != null && canvas.renderMode == RenderMode.ScreenSpaceOverlay)
                canvas.sortingOrder = Mathf.Max(1, canvas.sortingOrder);
            // Tab header bar near top of OptionsRT (calibrated to OptionsRT local coordinate grid)
            _tabHeaderGo = new GameObject(TabHeaderName, typeof(RectTransform));
            _tabHeaderGo.transform.SetParent(rt, false);
            var hrt = _tabHeaderGo.GetComponent<RectTransform>();
            hrt.anchorMin = new Vector2(0.5f, 0.5f);
            hrt.anchorMax = new Vector2(0.5f, 0.5f);
            hrt.pivot = new Vector2(0.5f, 0.5f);
            hrt.localPosition = new Vector3(0f, 255f, 0f);
            hrt.sizeDelta = new Vector2(400f, 38f);

            _generalTabBtn = UiLocalizationHelper.CreateRectButton(_tabHeaderGo.transform, "TabGeneral",
                UiLocalizationHelper.L("TabGeneral"), Vector2.zero, new Vector2(48, 32),
                () => SwitchTab(false), out _generalTabTxt, font);
            _voiceTabBtn = UiLocalizationHelper.CreateRectButton(_tabHeaderGo.transform, "TabVoice",
                UiLocalizationHelper.L("op_tt_VoiceControl"), Vector2.zero, new Vector2(48, 32),
                () => SwitchTab(true), out _voiceTabTxt, font);

            var bar = _tabHeaderGo.AddComponent<HorizontalLayoutGroup>();
            bar.childAlignment = TextAnchor.MiddleCenter;
            bar.childControlHeight = bar.childControlWidth = false;
            bar.childForceExpandHeight = bar.childForceExpandWidth = false;
            var divider = new GameObject("Splitter", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            divider.rectTransform.SetParent(hrt, false);
            divider.rectTransform.SetSiblingIndex(1);
            divider.rectTransform.sizeDelta = new Vector2(1, 32);
            divider.raycastTarget = false;
            _generalTabBtn.gameObject.AddComponent<StandaloneButtonSize>().Bind(_generalTabTxt, true);
            _voiceTabBtn.gameObject.AddComponent<StandaloneButtonSize>().Bind(_voiceTabTxt, true);
            VoiceFontCoverage.Attach(_tabHeaderGo);
            FitVoiceControls();
            Plugin.Log?.LogInfo("Injected native Voice Control tab into OptionsManager.");
        }

        private static void HideGeneralControls(Transform parent, Transform back)
        {
            foreach (Transform child in parent)
            {
                if (!child.gameObject.activeSelf || child.gameObject == _tabHeaderGo ||
                    child.gameObject == _voiceRootGo || child == _standalonePlate?.transform || child == back) continue;
                if (back != null && back.IsChildOf(child))
                {
                    HideGeneralControls(child, back);
                    continue;
                }
                _generalObjects.Add(child.gameObject);
                child.gameObject.SetActive(false);
            }
        }

        private static void MountHostedVoicePage(RectTransform pageRoot)
        {
            if (pageRoot == null || _currentManager == null || _currentManager.OptionsRT == null) return;
            _hostedPageRoot = pageRoot;
            var hostedTab = _currentManager.OptionsRT.Find(BaseModOptionsBridge.UiPrefix + "OptionsTabBar/Tab_" + BaseModVoiceTabId);
            if (hostedTab != null && SharedHost.WatchText == null) VoiceFontCoverage.Attach(hostedTab.gameObject);
            _tabHeaderGo = null;
        }

        // Both standalone and hosted options use the same lazily constructed
        // form. The parent is supplied by the active OptionsManager only.
        private static bool EnsureVoiceForm(RectTransform parent)
        {
            string locale = UiLocalizationHelper.Locale;
            if (_voiceRootGo != null)
            {
                if (_voiceRootGo.transform.parent == parent && _builtVoiceLocale == locale) return false;
                _voiceRootGo.SetActive(false);
                _voiceRootGo.transform.SetParent(null, false);
                UnityEngine.Object.Destroy(_voiceRootGo);
            }
            var tr = Traverse.Create(_currentManager);
            _onSprite = tr.Field("On").GetValue<Sprite>();
            _offSprite = tr.Field("Off").GetValue<Sprite>();
            var arrowLeftTemplate = tr.Field("LanguageLeft").GetValue<Button>() ?? tr.Field("VolumeLeft").GetValue<Button>();
            var arrowRightTemplate = tr.Field("LanguageRight").GetValue<Button>() ?? tr.Field("VolumeRight").GetValue<Button>();
            var toggleTemplate = tr.Field("BGMButton").GetValue<Button>();
            var font = UiLocalizationHelper.FindStockFont(_currentManager.OptionsRT.gameObject);

            _voiceRootGo = new GameObject(VoiceRootName, typeof(RectTransform));
            _voiceRootGo.transform.SetParent(parent, false);
            var vrt = _voiceRootGo.GetComponent<RectTransform>();
            vrt.anchorMin = vrt.anchorMax = vrt.pivot = new Vector2(0.5f, 0.5f);
            vrt.localPosition = new Vector3(0f, -5f, 0f);
            vrt.sizeDelta = new Vector2(680f, 470f);
            BuildVoiceRows(vrt, font, arrowLeftTemplate, arrowRightTemplate, toggleTemplate);
            VoiceFontCoverage.Attach(_voiceRootGo, settings: true);
            _builtVoiceLocale = locale;
            ApplyThemeColors();
            Plugin.Log?.LogDebug("Built Voice Control form for " + locale);
            return true;
        }

        private static void OnHostedTabSelected(bool selected)
        {
            if (_showingVoiceTab == selected && _voiceRootGo != null) return;
            _showingVoiceTab = selected;
            CancelCapture();
            if (!selected)
            {
                StopSandboxRecording();
                return;
            }
            if (_hostedPageRoot == null) return;
            EnsureVoiceForm(_hostedPageRoot);
            FitVoiceControls();
            LoadSavedIntoForm();
            Canvas.ForceUpdateCanvases();
            if (_settingsScroll != null)
                _settingsScroll.verticalNormalizedPosition = 1f;
            ApplyThemeColors();
        }

        private static void EnsureStandaloneGeneralScrollClip(RectTransform optionsRt)
        {
            if (_generalRows == null || _generalRows.parent == null || _generalRows.GetComponentInParent<ScrollRect>() != null)
                return;
            var outer = _generalRows.parent;
            if (outer.Find("VoiceMod_GeneralViewport") != null) return;
            var size = optionsRt.rect.size;
            if (size.x <= 0 || size.y <= 0) return;
            float scale = Mathf.Min(size.x / 1280f, size.y / 720f);
            var vpGo = new GameObject("VoiceMod_GeneralViewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
            var vpRt = vpGo.GetComponent<RectTransform>();
            vpRt.SetParent(outer, false);
            vpRt.anchorMin = vpRt.anchorMax = vpRt.pivot = new Vector2(0.5f, 0.5f);
            float top = 218f * scale;
            float bottom = -280f * scale;
            Vector3 lpMin = outer.InverseTransformPoint(optionsRt.TransformPoint(new Vector3(-460f * scale, bottom, 0f)));
            Vector3 lpMax = outer.InverseTransformPoint(optionsRt.TransformPoint(new Vector3(460f * scale, top, 0f)));
            vpRt.localPosition = new Vector3((lpMin.x + lpMax.x) * 0.5f, (lpMin.y + lpMax.y) * 0.5f, 0f);
            vpRt.sizeDelta = new Vector2(Mathf.Abs(lpMax.x - lpMin.x), Mathf.Abs(lpMax.y - lpMin.y));
            var hit = vpGo.GetComponent<Image>();
            hit.color = Color.clear;
            hit.raycastTarget = true;

            _generalRows.SetParent(vpRt, true);
            var sr = vpGo.GetComponent<ScrollRect>();
            sr.viewport = vpRt;
            sr.content = _generalRows;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 55f;
        }

        private static void FitVoiceControls()
        {
            if (_currentManager == null) return;
            if (!_hostedByBaseMod && _tabHeaderGo == null) return;
            var parent = _currentManager.OptionsRT;
            // Anchor to the native settings frame; the canvas already fits it to the usable viewport.
            var size = parent.rect.size;
            if (size.x <= 0 || size.y <= 0) return;
            _lastOptionsSize = size;
            float scale = Mathf.Min(size.x / 1280f, size.y / 720f);
            if (_voiceRootGo != null)
            {
                _voiceRootGo.transform.localScale = Vector3.one * scale;
                ((RectTransform)_voiceRootGo.transform).anchoredPosition = new Vector2(0, -5f * scale);
            }
            if (!_hostedByBaseMod && _tabHeaderGo != null)
            {
                _standalonePlate.rectTransform.sizeDelta = new Vector2(1064, 574) * scale;
                _standalonePlate.rectTransform.anchoredPosition = new Vector2(0, -5 * scale);
                _tabHeaderGo.transform.localScale = Vector3.one * scale;
                ((RectTransform)_tabHeaderGo.transform).anchoredPosition = new Vector2(0, 255f * scale);
            }
        }

        // The game's values are centered in the right column. Mirror that column for the labels,
        // including rows appended by other mods, while preserving each control's hit area.
        private static void CenterGeneralRows()
        {
            if (_generalRows == null) return;
            var value = Traverse.Create(_currentManager).Field("ResolutionText").GetValue<TMP_Text>();
            if (value == null) return;
            var rowRect = (RectTransform)value.transform.parent;
            float column = rowRect.InverseTransformPoint(value.rectTransform.TransformPoint(value.rectTransform.rect.center)).x - rowRect.rect.center.x;
            if (column <= 0) return;
            foreach (Transform childRow in _generalRows)
            {
                if (!(childRow is RectTransform row)) continue;
                foreach (Transform child in row)
                {
                    var rect = child as RectTransform;
                    if (rect == null) continue;
                    float x = row.InverseTransformPoint(rect.TransformPoint(rect.rect.center)).x;
                    if (x >= row.rect.center.x) continue;
                    var label = child.GetComponent<TMP_Text>();
                    bool languageIcon = row.name == "Language" && child.name == "Image" && child.GetComponent<Button>() == null;
                    if (label == null && !languageIcon) continue;
                    rect.anchorMin = new Vector2(.5f, rect.anchorMin.y);
                    rect.anchorMax = new Vector2(.5f, rect.anchorMax.y);
                    rect.pivot = new Vector2(.5f, rect.pivot.y);
                    rect.anchoredPosition = new Vector2(-column, rect.anchoredPosition.y);
                    if (label == null) continue;
                    rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 2 * column - 24);
                    label.alignment = TextAlignmentOptions.Midline;
                }
            }
            _lastGeneralChildCount = _lastGeneralRow != null ? _lastGeneralRow.childCount : 0;
        }

        private static RectTransform CreateList(RectTransform root)
        {
            _sharedFrame = _hostedByBaseMod ? BaseModOptionsBridge.CreateFrame(root) : null;
            if (_sharedFrame != null)
            {
                _settingsScroll = _sharedFrame.Scroll;
                _settingsScroll.content.GetComponent<VerticalLayoutGroup>().spacing = RowPitch - RowHeight;
                return _settingsScroll.content;
            }
            var scrollArea = new GameObject("SettingList", typeof(RectTransform), typeof(ScrollRect));
            var outer = (RectTransform)scrollArea.transform;
            outer.SetParent(root, false);
            outer.sizeDelta = new Vector2(920, 452);
            outer.anchoredPosition = new Vector2(_rowCenterX, -5);
            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D));
            var clip = (RectTransform)viewport.transform;
            clip.SetParent(outer, false);
            clip.anchorMin = Vector2.zero;
            clip.anchorMax = Vector2.one;
            clip.offsetMin = new Vector2(12, 0);
            clip.offsetMax = new Vector2(-12, 0);
            var hitSurface = viewport.GetComponent<Image>();
            hitSurface.color = Color.clear;
            hitSurface.canvasRenderer.cullTransparentMesh = false;
            var content = new GameObject("Rows", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var rect = (RectTransform)content.transform;
            rect.SetParent(clip, false);
            rect.anchorMin = new Vector2(0, 1);
            rect.anchorMax = rect.pivot = new Vector2(1, 1);
            rect.sizeDelta = rect.anchoredPosition = Vector2.zero;
            var layout = content.GetComponent<VerticalLayoutGroup>();
            layout.childControlWidth = layout.childForceExpandWidth = true;
            layout.childControlHeight = layout.childForceExpandHeight = false;
            layout.spacing = RowPitch - RowHeight;
            content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var track = new GameObject("Scrollbar", typeof(RectTransform), typeof(Image), typeof(Scrollbar));
            var rail = (RectTransform)track.transform;
            rail.SetParent(outer, false);
            rail.anchorMin = new Vector2(1, 0);
            rail.anchorMax = Vector2.one;
            rail.pivot = new Vector2(1, .5f);
            rail.sizeDelta = new Vector2(8, 0);
            track.GetComponent<Image>().color = new Color(.5f, .5f, .5f, .18f);
            var thumb = new GameObject("Handle", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            thumb.rectTransform.SetParent(rail, false);
            thumb.rectTransform.sizeDelta = Vector2.zero;
            thumb.color = new Color(.55f, .55f, .55f, .92f);
            var bar = track.GetComponent<Scrollbar>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.handleRect = thumb.rectTransform;
            bar.targetGraphic = thumb;
            _settingsScroll = scrollArea.GetComponent<ScrollRect>();
            _settingsScroll.horizontal = false;
            _settingsScroll.movementType = ScrollRect.MovementType.Clamped;
            _settingsScroll.scrollSensitivity = 40;
            _settingsScroll.viewport = clip;
            _settingsScroll.content = rect;
            _settingsScroll.verticalScrollbar = bar;
            _settingsScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return rect;
        }

        private static void BuildVoiceRows(RectTransform root, TMP_FontAsset font, Button leftArrowTpl, Button rightArrowTpl, Button toggleTpl)
        {
            FitVoiceControls();
            var tr = Traverse.Create(_currentManager);
            _stockValue = tr.Field("LanguageText").GetValue<TMP_Text>();
            var toggleRect = _stockToggle = (RectTransform)toggleTpl.transform;
            _resolutionValue = tr.Field("ResolutionText").GetValue<TMP_Text>().rectTransform;
            _fullscreenToggle = (RectTransform)tr.Field("FullScreenButton").GetValue<Button>().transform;
            _bgmVolume = tr.Field("BGMVolumeText").GetValue<TMP_Text>().rectTransform;
            _stockLeft = (RectTransform)leftArrowTpl.transform;
            _stockRight = (RectTransform)rightArrowTpl.transform;
            var rowRect = (RectTransform)toggleRect.parent;
            _stockTitle = rowRect.GetComponentInChildren<TMP_Text>(true);
            float CenterX(RectTransform rect) => root.InverseTransformPoint(rect.TransformPoint(rect.rect.center)).x;
            Vector2 Size(RectTransform rect) => new Vector2(
                root.InverseTransformVector(rect.TransformVector(Vector3.right * rect.rect.width)).magnitude,
                root.InverseTransformVector(rect.TransformVector(Vector3.up * rect.rect.height)).magnitude);
            ColumnX = CenterX(toggleRect) - CenterX(rowRect);
            _rowCenterX = CenterX(rowRect);
            float fontUnit = root.InverseTransformVector(_stockTitle.transform.TransformVector(Vector3.up)).magnitude;
            FontSize = _stockTitle.fontSize * fontUnit;
            ValueSize = _stockValue.fontSize * root.InverseTransformVector(_stockValue.transform.TransformVector(Vector3.up)).magnitude;
            RowHeight = Size(rowRect).y;
            RowPitch = RowHeight;
            var rowsLayout = rowRect.parent.GetComponent<VerticalLayoutGroup>();
            if (rowsLayout != null) RowPitch += rowsLayout.spacing * fontUnit;
            _leftSize = Size((RectTransform)leftArrowTpl.transform);
            _rightSize = Size((RectTransform)rightArrowTpl.transform);
            _toggleSize = Size(toggleRect);
            LeftX = ColumnX + CenterX((RectTransform)leftArrowTpl.transform) - CenterX(_stockValue.rectTransform);
            RightX = ColumnX + CenterX((RectTransform)rightArrowTpl.transform) - CenterX(_stockValue.rectTransform);
            _titleFace = _stockTitle.font != null ? _stockTitle.font : font;
            _valueFace = _stockValue.font != null ? _stockValue.font : _titleFace;
            font = _titleFace;
            _speedAction = _micAction = null;
            _fieldGeometry = Vector3.zero;
            var content = CreateList(root);
            _hostStyle = _hostedByBaseMod && _sharedFrame == null ? new BaseModPageStyle(root, _settingsScroll) : null;
            string Loc(string key) => UiLocalizationHelper.L(key);
            BuildVoiceSectionHeader(content, font, Loc("OptPlanSection"), false);
            RectTransform Row(string name) => CreateRowContainer(content, name);
            RectTransform TitledRow(string name, string caption)
            {
                var row = Row(name);
                AddRowLabel(row, caption, font);
                return row;
            }

            var service = Row("Service");
            AddArrowSelectorRow(service, font, Loc("OptProvider"), ToggleService, ToggleService,
                out _serviceTxt, leftArrowTpl, rightArrowTpl);
            var model = Row("OfflineModel");
            AddArrowSelectorRow(model, font, Loc("OptOfflineModel"), ToggleModel, ToggleModel,
                out _localModelTxt, leftArrowTpl, rightArrowTpl);
            OptionHelp.Attach(model, root, Loc("OptModelsHelp"), FontSize);
            var local = TitledRow("ModelStatus", Loc("OptModelStatus"));
            _localRowGo = local.gameObject;
            _localDownloadBtn = RowButton(local, "ModelAction", "", OnLocalActionClick, out _localBtnTxt, font);
            _progressFill = new GameObject("Progress", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var fill = _progressFill.rectTransform;
            fill.SetParent(_localDownloadBtn.transform, false);
            fill.SetAsFirstSibling();
            fill.pivot = fill.anchorMin = fill.anchorMax = Vector2.zero;
            fill.sizeDelta = new Vector2(0, 3);
            _progressFill.raycastTarget = false;
            _speedAction = BuildTestAction(service, model, "SpeedTest", Loc("OptSpeedTest"), OnTestClicked, font);
            _testBtn = _speedAction.Button;
            _speedResult = _speedAction.Result;
            // The model ID row offers space for the speed readout without covering Save.
            _modelInput = AddInputRowToContainer(Row("Model"), font, Loc("OptModelId"), "", false);
            _keyInput = AddInputRowToContainer(Row("ApiKey"), font, Loc("OptApiKey"), "", true);
            _saveKeyBtn = RowButton(_keyInput.transform.parent, "KeySave", Loc("OptSaveKey"), SaveKey, out _keySaveTxt, font);
            var url = Row("BaseUrlRow");
            _baseUrlInput = AddInputRowToContainer(url, font, Loc("OptBaseUrl"), "", false);
            _fieldError = UiLocalizationHelper.CreateTmpLabel(url, "FieldError", "", ValueSize * .8f,
                UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.MidlineLeft, font);
            _fieldError.enableWordWrapping = true;
            ConnectionValueSize.Attach(_baseUrlInput, RowHeight);
            ConnectionValueSize.Attach(_modelInput, RowHeight);
            BindField(_baseUrlInput, true);
            BindField(_modelInput, false);
            _keyInput.onValueChanged.AddListener(OnKeyEdited);
            AddArrowSelectorRow(Row("ParseMode"), font, Loc("OptParseMode"),
                () => CycleMode(-1), () => CycleMode(1), out _modeValTxt, leftArrowTpl, rightArrowTpl);
            AddArrowSelectorRow(Row("RadioLanguage"), font, Loc("OptVoiceLang"),
                ToggleLanguage, ToggleLanguage, out _langValTxt, leftArrowTpl, rightArrowTpl);
            BuildVoiceSectionHeader(content, font, Loc("OptInputSection"), true);
            AddArrowSelectorRow(Row("Microphone"), font, Loc("OptMic"),
                () => CycleMic(-1), () => CycleMic(1), out _micValTxt, leftArrowTpl, rightArrowTpl);
            var pushToTalk = TitledRow("PushToTalk", Loc("OptPttKey"));
            _micAction = BuildTestAction((RectTransform)_micValTxt.transform.parent, pushToTalk, "MicTest", Loc("OptMicTest"), OnMicTestClicked, font);
            _micTestBtn = _micAction.Button;
            _micResult = _micAction.Result;
            RowButton(pushToTalk, "PttBtn", "F",
                ToggleCapture, out _pttValTxt, font);
            var preventClipping = TitledRow("PreventClipping", Loc("OptPreventClipping"));
            OptionHelp.Attach(preventClipping, root, Loc("OptPreventClippingHelp"), FontSize);
            _preventClippingBtn = CreateStockToggleButton(preventClipping, toggleTpl, new Vector2(ColumnX, 0),
                () =>
                {
                    Plugin.ModConfig.PreventClipping.Value = !Plugin.ModConfig.PreventClipping.Value;
                    RefreshToggleSprites();
                });
            var beginner = TitledRow("Beginner", Loc("OptBeginner"));
            OptionHelp.Attach(beginner, root, Loc("OptLenientHelp"), FontSize);
            _beginnerBtn = CreateStockToggleButton(beginner, toggleTpl, new Vector2(ColumnX, 0),
                () =>
                {
                    Plugin.ModConfig.BeginnerMode.Value = !Plugin.ModConfig.BeginnerMode.Value;
                    RefreshToggleSprites();
                });
            _pauseBtn = CreateStockToggleButton(TitledRow("PauseOnTalk", Loc("OptPauseOnTalk")), toggleTpl, new Vector2(ColumnX, 0),
                () =>
                {
                    Plugin.ModConfig.PauseWhileTalking.Value = !Plugin.ModConfig.PauseWhileTalking.Value;
                    RefreshToggleSprites();
                });
            _denoiseBtn = CreateStockToggleButton(TitledRow("Denoise", Loc("OptDenoise")), toggleTpl, new Vector2(ColumnX, 0),
                () =>
                {
                    bool next = !Plugin.ModConfig.NoiseSuppression.Value;
                    Plugin.ModConfig.NoiseSuppression.Value = next;
                    LocalSenseVoiceRecognizer.Instance.EnableNoiseSuppression = next;
                    RefreshToggleSprites();
                });
            if (_sharedFrame != null)
                foreach (var text in content.GetComponentsInChildren<TMP_Text>(true))
                {
                    if (text.name == "TestResult" || text.name == "FieldError" || text.name == "SectionTitle" || text.name == "i") continue;
                    string role = text.name == "Placeholder" ? "placeholder" : text.GetComponentInParent<Button>(true) != null ? "button" :
                        text.name == "Title" || text.name == "Value" ? "setting" : "field";
                    _sharedFrame.RegisterText(text, role);
                }
            FitActionRows();
        }

        private static SettingsTestAction BuildTestAction(RectTransform row, RectTransform feedbackRow,
            string name, string caption, Action run, TMP_FontAsset font)
        {
            var button = RowButton(row, name, caption, run, out _, font);
            var result = UiLocalizationHelper.CreateTmpLabel(row, "TestResult", "", 12,
                UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.Midline, VoiceFontCoverage.RegularFace(font));
            result.fontStyle = FontStyles.Normal;
            result.enableWordWrapping = true;
            result.enableAutoSizing = true;
            result.fontSizeMax = result.fontSize;
            result.fontSizeMin = result.fontSize * .72f;
            result.overflowMode = TextOverflowModes.Ellipsis;
            result.richText = false;
            return new SettingsTestAction(row, feedbackRow, button, result);
        }

        private static void FitActionRows()
        {
            if (_speedAction == null || _micAction == null || _settingsScroll == null) return;
            float half = _settingsScroll.viewport.rect.width / 2;
            if (half < 200) return;
            float left = RightX + _rightSize.x / 2 + 7;
            float right = half - 7;
            // The standalone viewport has more space to the right than the
            // shared tab. Leave a gap next to the model field instead of forcing
            // longer translations onto two lines outside the short button.
            float available = _hostedByBaseMod ? (right - left) * .55f :
                Mathf.Min(right - left, 2 * (left - ColumnX - 7));
            float width = Mathf.Min(2 * ColumnX - 16, Mathf.Max(64, available));
            float FeedbackStart(RectTransform adjacent) => ColumnX + adjacent.rect.width / 2 + 7;
            // The offline model has an arrow where the online model has a field.
            // Reserve its full hit area before centering the result under the test.
            _speedAction.Fit(left, right, _offline ? left : FeedbackStart((RectTransform)_modelInput.transform), RowHeight);
            _micAction.Fit(left, right, FeedbackStart((RectTransform)_pttValTxt.transform.parent), RowHeight);
            var geometry = new Vector3(left, width, ColumnX);
            if (geometry == _fieldGeometry) return;
            _fieldGeometry = geometry;
            foreach (var field in new[] { _keyInput, _modelInput, _baseUrlInput })
            {
                var input = (RectTransform)field.transform;
                input.sizeDelta = new Vector2(width, 26);
                input.anchoredPosition = new Vector2(ColumnX, 0);
            }
            var save = (RectTransform)_saveKeyBtn.transform;
            save.pivot = new Vector2(0, .5f);
            save.anchoredPosition = new Vector2(left, 0);
            _fieldError.rectTransform.sizeDelta = new Vector2(Mathf.Max(1, right-left), RowHeight);
            _fieldError.rectTransform.anchoredPosition = new Vector2((left+right)/2, 0);
        }

        private static RectTransform CreateRowContainer(RectTransform parent, string name)
        {
            var row = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            row.SetParent(parent, false);
            row.sizeDelta = new Vector2(0, RowHeight);
            return row;
        }

        private static void Cell(TMP_Text text, float x, float width, float height)
        {
            text.rectTransform.sizeDelta = new Vector2(width, height);
            text.rectTransform.anchoredPosition = new Vector2(x, 0);
        }

        private static void AddRowLabel(Transform row, string title, TMP_FontAsset font)
        {
            var label = UiLocalizationHelper.CreateTmpLabel(row,"Title", title, 17, UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.Midline, font);
            Cell(label, -ColumnX, 2 * ColumnX - 16, RowHeight);
            StyleText(label, _stockTitle, FontSize, true);
        }

        // The host finishes arranging its stock scroll content after mounting our tab,
        // and can change its horizontal inset when the native scrollbar appears.
        private static void AlignNativeRows()
        {
            if (_settingsScroll == null || _stockToggle == null) return;
            var page = (RectTransform)_voiceRootGo.transform;
            float X(RectTransform rect) => page.InverseTransformPoint(rect.TransformPoint(rect.rect.center)).x;
            float Y(RectTransform rect) => page.InverseTransformPoint(rect.TransformPoint(rect.rect.center)).y;
            var first = _resolutionValue.parent.gameObject.activeSelf ? _resolutionValue :
                _fullscreenToggle.parent.gameObject.activeSelf ? _fullscreenToggle : _stockToggle;
            float pitch = Mathf.Abs(Y(_stockToggle) - Y(_bgmVolume));
            if (pitch >= RowHeight * .9f && pitch <= RowHeight * 1.5f && Mathf.Abs(pitch - RowPitch) > .05f)
            {
                RowPitch = pitch;
                _settingsScroll.content.GetComponent<VerticalLayoutGroup>().spacing = pitch - RowHeight;
            }
            var outer = (RectTransform)_settingsScroll.transform;
            if (_sharedFrame == null)
            {
                float bottom = -275f;
                float top = _hostedByBaseMod ? 223f : Mathf.Clamp(Y(first) + RowHeight / 2, 80, 223);
                if (_hostedByBaseMod && _stockToggle.parent.parent.parent is RectTransform hostView && hostView.name == BaseModOptionsBridge.UiPrefix + "OptionsViewport")
                {
                    Vector2 low = page.InverseTransformPoint(hostView.TransformPoint(hostView.rect.min));
                    Vector2 high = page.InverseTransformPoint(hostView.TransformPoint(hostView.rect.max));
                    top = high.y;
                    bottom = low.y;
                    var hostScroll = hostView.parent.GetComponent<ScrollRect>();
                    if (hostScroll != null)
                    {
                        float ux = page.InverseTransformVector(hostView.TransformVector(Vector3.right)).magnitude;
                        float uy = page.InverseTransformVector(hostView.TransformVector(Vector3.up)).magnitude;
                        float inset = hostView.offsetMin.x * ux;
                        float w = high.x - low.x + 2 * inset;
                        if (Mathf.Abs(outer.rect.width - w) > .05f || Mathf.Abs(_settingsScroll.viewport.offsetMin.x - inset) > .05f)
                        {
                            outer.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
                            _settingsScroll.viewport.offsetMin = new Vector2(inset, 0);
                            _settingsScroll.viewport.offsetMax = new Vector2(-inset, 0);
                        }
                        if (hostScroll.verticalScrollbar != null)
                        {
                            var src = (RectTransform)hostScroll.verticalScrollbar.transform;
                            var rail = (RectTransform)_settingsScroll.verticalScrollbar.transform;
                            float width = src.rect.width * ux, x = src.anchoredPosition.x * ux;
                            if (Mathf.Abs(rail.rect.width - width) > .05f || Mathf.Abs(rail.anchoredPosition.x - x) > .05f)
                            {
                                rail.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
                                rail.anchoredPosition = new Vector2(x, 0);
                            }
                        }
                        _settingsScroll.scrollSensitivity = hostScroll.scrollSensitivity * uy;
                    }
                }
                if (Mathf.Abs(outer.rect.height - (top - bottom)) > .05f)
                {
                    outer.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, top - bottom);
                    outer.anchoredPosition = new Vector2(outer.anchoredPosition.x, (top + bottom) / 2);
                }
            }
            float titleX = X(_stockTitle.rectTransform), toggleX = X(_stockToggle);
            float center = (titleX + toggleX) / 2, column = (toggleX - titleX) / 2;
            float left = X(_stockLeft) - center, right = X(_stockRight) - center;
            if (column <= 0 || Mathf.Abs(center - _rowCenterX) + Mathf.Abs(column - ColumnX) +
                Mathf.Abs(left - LeftX) + Mathf.Abs(right - RightX) < .05f) return;
            _rowCenterX = center;
            ColumnX = column;
            LeftX = left;
            RightX = right;
            if (_sharedFrame == null) outer.anchoredPosition = new Vector2(center, outer.anchoredPosition.y);
            foreach (Transform row in _settingsScroll.content)
            {
                if (row.name == "VoiceMod_SectionHeader" || row.name == BaseModOptionsBridge.UiPrefix + "TabSection") continue;
                foreach (RectTransform cell in row)
                {
                    if (cell.name == "InputBox") continue;
                    if (cell.name == "Info" || cell.name == "TestControls" || cell.name == "TestResult" ||
                        cell.name == "FieldError" || cell.name == "KeySave") continue;
                    float x = column;
                    if (cell.name == "Title") x = -column;
                    else if (cell.name == "Left") x = left;
                    else if (cell.name == "Right") x = right;
                    cell.anchoredPosition = new Vector2(x, cell.anchoredPosition.y);
                    if (cell.name == "Title")
                        cell.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 2 * column - 16);
                    else if (cell.name == "Value")
                        cell.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                            Mathf.Min(column - left - _leftSize.x / 2, right - column - _rightSize.x / 2) * 2);
                }
            }
        }

        private static void BuildVoiceSectionHeader(RectTransform parent, TMP_FontAsset font, string title, bool addGap)
        {
            if (_sharedFrame != null) { _sharedFrame.AddHeader(title); return; }
            var hdrGo = new GameObject("VoiceMod_SectionHeader", typeof(RectTransform));
            var hdrRt = hdrGo.GetComponent<RectTransform>();
            hdrRt.SetParent(parent, false);
            float unit = RowHeight / 74f;
            float gap = addGap ? 28f * unit : 0;
            hdrRt.sizeDelta = new Vector2(0f, 84f * unit + gap);

            var titleTmp = UiLocalizationHelper.CreateTmpLabel(hdrRt, "SectionTitle", title, FontSize * 1.12f,
                UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.MidlineLeft, font);
            StyleText(titleTmp, _stockTitle, FontSize * 1.12f, true);
            titleTmp.alignment = TextAlignmentOptions.MidlineLeft;
            titleTmp.enableWordWrapping = false;
            titleTmp.overflowMode = _formLocale == "ar" ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
            titleTmp.isRightToLeftText = false;
            var trt = titleTmp.rectTransform;
            trt.anchorMin = new Vector2(0f, 0.5f);
            trt.anchorMax = new Vector2(1f, 0.5f);
            trt.pivot = new Vector2(0.5f, 0.5f);
            trt.anchoredPosition = new Vector2(0f, 8f * unit - gap / 2);
            trt.sizeDelta = new Vector2(-48f * unit, 48f * unit);

            var divGo = new GameObject("Divider", typeof(RectTransform), typeof(Image));
            var divRt = divGo.GetComponent<RectTransform>();
            divRt.SetParent(hdrRt, false);
            divRt.anchorMin = new Vector2(0f, 0f);
            divRt.anchorMax = new Vector2(1f, 0f);
            divRt.pivot = new Vector2(0.5f, 0f);
            divRt.anchoredPosition = new Vector2(0f, 12f * unit);
            divRt.sizeDelta = new Vector2(-48f * unit, 2f * unit);
            divGo.GetComponent<Image>().raycastTarget = false;
        }

        // Unity Localization may finish loading a language's fonts after its text has changed.
        private static void SyncNativeFonts()
        {
            _sharedFrame?.RefreshStyle();
            if (_hostStyle != null) _hostStyle.Dirty = true;
            _titleFace = _stockTitle.font;
            _valueFace = _stockValue.font;
            if (_sharedFrame != null && SharedHost.WatchText != null) return;
            foreach (var label in _voiceRootGo.GetComponentsInChildren<TMP_Text>(true))
            {
                if (label.name == "Note" || label.name == "TestResult" || label.name == "FieldError")
                {
                    label.font = VoiceFontCoverage.RegularFace(_stockTitle.font);
                    label.fontStyle = FontStyles.Normal;
                    continue;
                }
                bool title = label.name == "Title" || label.name == "SectionTitle" || label.name == "i";
                ApplyStockFont(label, title ? _stockTitle : _stockValue);
            }
        }

        private static void ApplyStockFont(TMP_Text text, TMP_Text stock)
        {
            if (stock.font != null)
                text.font = stock.font;
            // Stock labels can already use a bold face. Match their TMP weight
            // and bold flag so the font isn't emboldened a second time.
            text.fontWeight = stock.fontWeight;
            text.fontStyle = stock.fontStyle & FontStyles.Bold;
        }

        private static void StyleText(TMP_Text text, TMP_Text stock, float size, bool fit)
        {
            ApplyStockFont(text, stock);
            text.color = stock.color;
            text.characterSpacing = stock.characterSpacing;
            text.fontSize = size;
            text.enableAutoSizing = fit;
            text.fontSizeMin = size * .72f;
            text.fontSizeMax = size;
            text.enableWordWrapping = true;
            text.isRightToLeftText = false;
        }

        private static Button RowButton(Transform row, string name, string title, Action action, out TMP_Text label, TMP_FontAsset font)
        {
            var button = UiLocalizationHelper.CreateRectButton(row, name, title, new Vector2(ColumnX, 0),
                new Vector2(39, 26), action, out label, font);
            StyleText(label, _stockValue, 14, false);
            label.enableWordWrapping = label.enableAutoSizing = false;
            label.alignment = TextAlignmentOptions.Midline;
            if (_sharedFrame == null) button.gameObject.AddComponent<StandaloneButtonSize>().Bind(label);
            return button;
        }

        private static void AddArrowSelectorRow(RectTransform row, TMP_FontAsset font, string title, Action onLeft, Action onRight,
            out TMP_Text valueTxt, Button leftTpl, Button rightTpl)
        {
            AddRowLabel(row, title, font);
            CreateArrowButton(row, leftTpl,"<", new Vector2(LeftX, 0), onLeft, font).name = "Left";
            valueTxt = UiLocalizationHelper.CreateTmpLabel(row,"Value","", 16, UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.Midline, font);
            Cell(valueTxt, ColumnX, Mathf.Min(ColumnX - LeftX - _leftSize.x / 2, RightX - ColumnX - _rightSize.x / 2) * 2, RowHeight);
            StyleText(valueTxt, _stockValue, ValueSize, true);
            CreateArrowButton(row, rightTpl,">", new Vector2(RightX, 0), onRight, font).name = "Right";
        }

        private static Button CloneControl(Transform parent, Button template, Vector2 position, Vector2 size, Action action)
        {
            var button = UnityEngine.Object.Instantiate(template, parent, false);
            UiLocalizationHelper.DetachLocalization(button.gameObject);
            var rect = (RectTransform)button.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.localScale = Vector3.one;
            rect.sizeDelta = size;
            rect.anchoredPosition = position;
            if (button.image != null) button.image.preserveAspect = true;
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => action?.Invoke());
            return button;
        }

        private static Button CreateArrowButton(Transform parent, Button tpl, string fallbackText, Vector2 pos, Action onClick, TMP_FontAsset font)
        {
            if (tpl != null)
            {
                return CloneControl(parent, tpl, pos, fallbackText == "<" ? _leftSize : _rightSize, onClick);
            }
            return UiLocalizationHelper.CreateRectButton(parent, "Arrow_" + fallbackText, fallbackText, pos, new Vector2(34f, 28f), onClick, out _, font);
        }

        private static Button CreateStockToggleButton(Transform parent, Button tpl, Vector2 pos, Action onClick)
        {
            if (tpl != null)
            {
                return CloneControl(parent, tpl, pos, _toggleSize, onClick);
            }
            var created = UiLocalizationHelper.CreateRectButton(parent, "ToggleBtn", "ON", pos, new Vector2(46f, 28f), onClick, out _);
            return created;
        }

        private static TMP_InputField AddInputRowToContainer(Transform row, TMP_FontAsset font, string title, string placeholder, bool isPassword)
        {
            AddRowLabel(row, title, font);
            var boxGo = new GameObject("InputBox", typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            boxGo.transform.SetParent(row, false);
            var brt = boxGo.GetComponent<RectTransform>();
            brt.anchoredPosition = new Vector2(ColumnX, 0f);
            brt.sizeDelta = new Vector2(2 * ColumnX - 10, RowHeight * .66f);

            var bg = boxGo.GetComponent<Image>();
            bg.color = BaseModOptionsBridge.FieldFace(UiLocalizationHelper.IsDarkMode());

            var viewport = new GameObject("TextArea", typeof(RectTransform), typeof(RectMask2D));
            viewport.transform.SetParent(boxGo.transform, false);
            var vprt = viewport.GetComponent<RectTransform>();
            vprt.anchorMin = Vector2.zero;
            vprt.anchorMax = Vector2.one;
            vprt.offsetMin = new Vector2(8f, 2f);
            vprt.offsetMax = new Vector2(-8f, -2f);

            var textTmp = UiLocalizationHelper.CreateTmpLabel(viewport.transform, "Text", "", 15f,
                UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.Left, font);
            textTmp.rectTransform.anchorMin = Vector2.zero;
            textTmp.rectTransform.anchorMax = Vector2.one;
            textTmp.rectTransform.offsetMin = Vector2.zero;
            textTmp.rectTransform.offsetMax = Vector2.zero;

            var phTmp = UiLocalizationHelper.CreateTmpLabel(viewport.transform, "Placeholder", placeholder, 14f,
                UiLocalizationHelper.MutedTextColor(), TextAlignmentOptions.Left, font);
            phTmp.rectTransform.anchorMin = Vector2.zero;
            phTmp.rectTransform.anchorMax = Vector2.one;
            phTmp.rectTransform.offsetMin = Vector2.zero;
            phTmp.rectTransform.offsetMax = Vector2.zero;

            var input = boxGo.GetComponent<TMP_InputField>();
            input.textViewport = vprt;
            input.textComponent = textTmp;
            input.placeholder = phTmp;
            input.fontAsset = font;
            input.contentType = isPassword ? TMP_InputField.ContentType.Password : TMP_InputField.ContentType.Standard;
            input.asteriskChar = '*';
            textTmp.richText = phTmp.richText = false;
            input.lineType = TMP_InputField.LineType.SingleLine;
            StyleText(textTmp, _stockValue, ValueSize, true);
            StyleText(phTmp, _stockValue, ValueSize, true);
            textTmp.enableWordWrapping = phTmp.enableWordWrapping = false;
            string idleHint = "";
            input.onSelect.AddListener(_ =>
            {
                idleHint = phTmp.text;
                phTmp.text = "";
            });
            input.onDeselect.AddListener(_ => phTmp.text = idleHint);

            return input;
        }

        private static void SwitchTab(bool showVoice)
        {
            if (showVoice && _showingVoiceTab && _voiceRootGo != null && _voiceRootGo.activeSelf) return;
            if (showVoice) EnsureVoiceForm(_currentManager.OptionsRT);
            _showingVoiceTab = showVoice;
            CancelCapture();
            if (!showVoice)
                StopSandboxRecording();
            ApplyTabVisibility(showVoice);
            if (showVoice)
            {
                LoadSavedIntoForm();
                Canvas.ForceUpdateCanvases();
                _settingsScroll.verticalNormalizedPosition = 1;
            }
        }

        private static void ApplyTabVisibility(bool showVoice)
        {
            if (_hostedByBaseMod) return;
            if (showVoice && _currentManager != null)
            {
                HideGeneralControls(_currentManager.OptionsRT, _currentManager.backButton?.transform);
            }
            else
            {
                foreach (var go in _generalObjects)
                    if (go != null) go.SetActive(true);
                _generalObjects.Clear();
            }
            FitVoiceControls();
            if (!showVoice) CenterGeneralRows();
            if (_voiceRootGo != null)
                _voiceRootGo.SetActive(showVoice);
            UpdateTabButtonColors();
        }

        private static void UpdateTabButtonColors()
        {
            void Paint(Button button, TMP_Text label, bool selected)
            {
                if (button == null || label == null) return;
                button.image.color = selected ? new Color32(45,45,45,255) : new Color32(90,90,90,153);
                SetGrayTint(button, !selected);
                label.color = Color.white;
                label.alignment = TextAlignmentOptions.Midline;
                label.fontStyle = FontStyles.Bold;
            }
            Paint(_generalTabBtn, _generalTabTxt, !_showingVoiceTab);
            Paint(_voiceTabBtn, _voiceTabTxt, _showingVoiceTab);
        }

        private static ProviderPreset Preset => ProviderCatalog.GetPreset(_offline ? "local" : ProviderCatalog.Custom);
        private static VoiceCredentials.ProviderSettings Entry => _settings.For(Preset.Code);
        private static string KeyScope => Preset.Code + "\n" + Entry.Endpoint(Preset);

        private static void LoadSavedIntoForm()
        {
            try { _settings = VoiceCredentials.LoadSettings(); }
            catch (Exception ex) { Plugin.Log?.LogWarning("Voice settings: " + ex.GetType().Name); }
            PopulateForm();
        }

        private static void PopulateForm()
        {
            _offline = _settings.Active == "local";
            _localModel = _settings.For("local").Model == OfflineFile.Whisper ? OfflineFile.Whisper : OfflineFile.SenseVoice;
            ApplySelectedProviderToForm();
            RefreshFieldTexts();
            RefreshToggleSprites();
        }

        private static bool Store(Action<VoiceCredentials.Settings> change, TMP_Text feedback)
        {
            try { _settings = VoiceCredentials.UpdateSettings(change); return true; }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("Voice settings write: " + ex.GetType().Name);
                if (feedback != null) feedback.text = UiLocalizationHelper.L("OptWriteError");
                return false;
            }
        }

        private static void ToggleService()
        {
            string code = _offline ? ProviderCatalog.Custom : "local";
            if (!Store(settings => settings.Select(code), _speedResult)) return;
            _offline = code == "local";
            ApplySelectedProviderToForm();
            RefreshFieldTexts();
        }

        private static void ToggleModel()
        {
            string next = _localModel == OfflineFile.Whisper ? OfflineFile.SenseVoice : OfflineFile.Whisper;
            if (!Store(settings => settings.For("local").Model = next, _speedResult)) return;
            _localModel = next;
            ResetTestButtons();
            RefreshFieldTexts();
            RefreshModelButton();
        }

        private static void ResetTestButtons()
        {
            _formVersion++;
            StopSandboxRecording();
            if (_speedResult != null) _speedResult.text = "";
            RefreshTestAvailability();
        }

        private static void RefreshTestAvailability()
        {
            if (_testBtn == null || _micTestBtn == null) return;
            bool ready;
            try { var profile = BuildCurrentFormProfile(); ready = !_offline || LocalSenseVoiceRecognizer.Instance.IsOfflineReady(profile.Model); }
            catch (ArgumentException) { ready = false; }
            ready &= _offline || (!InvalidAddresses.ContainsKey(Preset.Code) && !InvalidModels.ContainsKey(Preset.Code));
            SetActionEnabled(_testBtn, ready && !Testing && _sandboxRecorder?.IsRecording != true);
            SetActionEnabled(_micTestBtn, ready && !Testing);
        }

        private static void ApplySelectedProviderToForm()
        {
            _loading = true;
            try
            {
                var preset = Preset;
                var entry = Entry;
                _modeIdx = entry.Mode == "direct" ? 1 : entry.Mode == "asr" ? 2 : 0;
                _baseUrlInput.SetTextWithoutNotify(InvalidAddresses.TryGetValue(preset.Code, out var invalidAddress) ? invalidAddress : entry.Endpoint(preset));
                _modelInput.SetTextWithoutNotify(InvalidModels.TryGetValue(preset.Code, out var invalidModel) ? invalidModel : entry.Model ?? preset.DefaultModel ?? "");
                _keyInput.SetTextWithoutNotify(KeyDrafts.TryGetValue(KeyScope, out var draft)
                    ? draft : string.IsNullOrEmpty(entry.BoundKey(preset)) ? "" : MaskedKey);
                ((TMP_Text)_keyInput.placeholder).text = UiLocalizationHelper.L("OptApiKey");
                ((TMP_Text)_modelInput.placeholder).text = string.IsNullOrEmpty(preset.DefaultModel) ? UiLocalizationHelper.L("OptModelId") : preset.DefaultModel;
                ((TMP_Text)_baseUrlInput.placeholder).text = string.IsNullOrEmpty(preset.BaseUrl) ? "https://…/v1" : preset.BaseUrl;
                _localModelTxt.transform.parent.gameObject.SetActive(_offline);
                _localRowGo.SetActive(_offline);
                _keyInput.transform.parent.gameObject.SetActive(!_offline);
                _speedAction.SetFeedbackRow((RectTransform)(_offline ? _localModelTxt.transform.parent : _modelInput.transform.parent));
                RefreshFieldError();
                RefreshConnectionRows();
                RefreshKeyAction();
            }
            finally { _loading = false; }
            ResetTestButtons();
            RefreshModelButton();
            FitActionRows();
        }

        private static void RefreshConnectionRows()
        {
            _modelInput.transform.parent.gameObject.SetActive(!_offline);
            _baseUrlInput.transform.parent.gameObject.SetActive(!_offline);
            _modeValTxt.transform.parent.gameObject.SetActive(!_offline);
        }

        private static void RefreshKeyAction()
        {
            SetActionEnabled(_saveKeyBtn, KeyDrafts.ContainsKey(KeyScope) && !InvalidAddresses.ContainsKey(Preset.Code));
            _keySaveTxt.text = UiLocalizationHelper.L(_keyReceipt == KeyScope && !_saveKeyBtn.interactable ? "OptSavedMsg" : "OptSaveKey");
        }

        private static void OnKeyEdited(string value)
        {
            if (_loading || _offline) return;
            _keyReceipt = null;
            // Existing keys are represented by bullets. Never persist these placeholder characters.
            string draft = value.Replace("•", "");
            if (draft != value) _keyInput.SetTextWithoutNotify(draft);
            KeyDrafts[KeyScope] = draft;
            RefreshKeyAction();
        }

        private static void SaveKey()
        {
            string scope = KeyScope;
            if (!KeyDrafts.TryGetValue(scope, out var draft)) return;
            string key;
            try { key = VoiceCredentials.ValidateKey(draft); }
            catch (ArgumentException) { _keySaveTxt.text = UiLocalizationHelper.L("OptInvalidKey"); return; }
            var preset = Preset;
            if (!Store(settings =>
            {
                var entry = settings.For(preset.Code);
                entry.Key = key;
                entry.KeyBase = entry.Endpoint(preset);
            }, _keySaveTxt)) return;
            KeyDrafts.Remove(scope);
            _keyReceipt = scope;
            _keyInput.SetTextWithoutNotify(key.Length == 0 ? "" : MaskedKey);
            RefreshKeyAction();
            ResetTestButtons();
        }

        private static void BindField(TMP_InputField field, bool address)
        {
            field.onEndEdit.AddListener(value =>
            {
                if (_loading || _offline || field != (address ? _baseUrlInput : _modelInput) || field.readOnly) return;
                CommitField(value, address);
            });
        }

        private static void CommitField(string raw, bool address)
        {
            var preset = Preset;
            var field = address ? _baseUrlInput : _modelInput;
            string value = (raw ?? "").Trim();
            var invalid = address ? InvalidAddresses : InvalidModels;
            if ((address ? Entry.Endpoint(preset) : Entry.Model ?? preset.DefaultModel ?? "") == value)
            {
                invalid.Remove(preset.Code);
                RefreshFieldError();
                RefreshKeyAction();
                RefreshTestAvailability();
                return;
            }
            try
            {
                if (value.Length != 0)
                    value = address ? VoiceCredentials.ValidateBaseUrl(value).url : VoiceCredentials.ValidateModel(preset, value);
            }
            catch (ArgumentException)
            {
                invalid[preset.Code] = value;
                RefreshFieldError();
                RefreshKeyAction();
                ResetTestButtons();
                return;
            }
            string oldScope = KeyScope;
            bool firstAddress = string.IsNullOrEmpty(Entry.Endpoint(preset));
            bool restored = false;
            if (!Store(settings =>
            {
                if (settings.TryRestoreCustom(preset, value, address)) { restored = true; return; }
                var entry = settings.For(preset.Code);
                if (address)
                {
                    entry.BaseUrl = value;
                    if (string.IsNullOrEmpty(entry.KeyBase) && !string.IsNullOrEmpty(entry.Key)) entry.KeyBase = entry.Endpoint(preset);
                }
                else entry.Model = value.Length == 0 ? null : value;
            }, _fieldError)) return;
            if (restored)
            {
                InvalidModels.Remove(preset.Code);
                InvalidAddresses.Remove(preset.Code);
                ApplySelectedProviderToForm();
                RefreshFieldTexts();
                return;
            }
            field.SetTextWithoutNotify(address ? Entry.Endpoint(preset) : Entry.Model ?? preset.DefaultModel ?? "");
            invalid.Remove(preset.Code);
            RefreshFieldError();
            RefreshKeyAction();
            if (address && oldScope != KeyScope)
            {
                if (firstAddress && KeyDrafts.TryGetValue(oldScope, out var draft))
                {
                    KeyDrafts.Remove(oldScope);
                    KeyDrafts[KeyScope] = draft;
                }
                _keyInput.SetTextWithoutNotify(KeyDrafts.TryGetValue(KeyScope, out var pending) ? pending :
                    string.IsNullOrEmpty(Entry.BoundKey(preset)) ? "" : MaskedKey);
                RefreshKeyAction();
            }
            ResetTestButtons();
        }

        private static void RefreshFieldError()
        {
            bool address = InvalidAddresses.ContainsKey(Preset.Code);
            if (!address && !InvalidModels.ContainsKey(Preset.Code)) { _fieldError.text = ""; return; }
            var field = address ? _baseUrlInput : _modelInput;
            string key = address ? "OptAddressHint" : "OptAudioModel";
            _fieldError.transform.SetParent(field.transform.parent, false);
            _fieldError.text = UiLocalizationHelper.L(key);
            _fieldError.enableAutoSizing = true;
            _fieldError.fontSizeMin = ValueSize * .68f;
            _fieldError.fontSizeMax = ValueSize * .85f;
        }

        private static void RefreshModelButton()
        {
            if (_localBtnTxt == null || !_offline) return;
            bool busy = _installation != null;
            bool selected = _operationModel == _localModel;
            string key = selected ? _modelResultKey : null;
            if (busy) key = _verifyOnly || _progress >= .99f ? "OptVerifying" : "OptDownloading";
            else if (key == null || key == "OptVerified" && !LocalSenseVoiceRecognizer.Instance.IsOfflineReady(_localModel))
                key = LocalSenseVoiceRecognizer.Instance.IsOfflineReady(_localModel) ? "OptReadyVerify" : "OptMissingDownload";
            string status = key == "OptDownloading" ? UiLocalizationHelper.L(key, Mathf.FloorToInt(100 * _progress)) : UiLocalizationHelper.L(key);
            _localBtnTxt.text = busy && !selected ? _operationModel + " · " + status : status;
            SetActionEnabled(_localDownloadBtn, !busy || selected && !_verifyOnly);
            _progressFill.gameObject.SetActive(busy && !_verifyOnly);
            _progressFill.rectTransform.sizeDelta = new Vector2(((RectTransform)_localDownloadBtn.transform).rect.width * _progress, 3);
        }

        private static void CycleMode(int delta)
        {
            int next = (_modeIdx + delta + 3) % 3;
            string mode = next == 1 ? "direct" : next == 2 ? "asr" : "auto";
            if (!Store(settings => settings.For(Preset.Code).Mode = mode, _speedResult)) return;
            _modeIdx = next;
            ResetTestButtons();
            RefreshFieldTexts();
        }

        private static void ToggleLanguage()
        {
            if (Game.VoiceModeState.EnglishOnly) return;
            bool curZh = UiLocalizationHelper.SpokenChinese;
            Game.VoiceModeState.SetRadioLanguage(curZh ? "en-US" : "zh-CN");
            ResetTestButtons();
            RefreshFieldTexts();

        }

        private static void CycleMic(int delta)
        {
            var devices = AudioRecorder.GetDevices();
            var list = new List<string> { "" };
            list.AddRange(devices);

            string cur = Plugin.ModConfig.MicrophoneDevice.Value ?? "";
            int idx = list.IndexOf(cur);
            if (idx < 0) idx = 0;
            idx = (idx + delta + list.Count) % list.Count;

            Plugin.ModConfig.MicrophoneDevice.Value = list[idx];
            ResetTestButtons();
            if (VoiceModController.Instance != null)
                VoiceModController.Instance.SetPreferredMicrophone(list[idx]);
            RefreshFieldTexts();
        }

        private static void RefreshFieldTexts()
        {
            if (_serviceTxt != null) _serviceTxt.text = UiLocalizationHelper.L(_offline ? "OptOffline" : "OptOnline");
            if (_localModelTxt != null) _localModelTxt.text = _localModel;

            if (_modeValTxt != null)
            {
                _modeValTxt.text = _modeIdx == 1
                    ? UiLocalizationHelper.L("OptModeDirect")
                    : _modeIdx == 2
                        ? UiLocalizationHelper.L("OptModeAsr")
                        : UiLocalizationHelper.L("OptModeAuto");
            }

            if (_langValTxt != null)
            {
                _langValTxt.text = UiLocalizationHelper.SpokenChinese
                    ? UiLocalizationHelper.L("OptLangZh")
                    : UiLocalizationHelper.L("OptLangEn");
                foreach (var arrow in _langValTxt.transform.parent.GetComponentsInChildren<Button>(true))
                    arrow.interactable = !Game.VoiceModeState.EnglishOnly;
            }

            if (_micValTxt != null)
            {
                string dev = Plugin.ModConfig.MicrophoneDevice.Value;
                _micValTxt.text = string.IsNullOrEmpty(dev)
                    ? UiLocalizationHelper.L("OptSysDefault")
                    : (dev.Length > 20 ? dev.Substring(0, 18) + "..." : dev);
            }

            if (_pttValTxt != null)
            {
                _pttValTxt.text = _capturingKey
                    ? UiLocalizationHelper.L("OptPressKey")
                    : Plugin.ModConfig.PttKey.Value.ToString();
            }
        }

        private static void RefreshToggleSprites()
        {
            if (_preventClippingBtn != null && _onSprite != null && _offSprite != null)
                _preventClippingBtn.GetComponent<Image>().sprite = Plugin.ModConfig.PreventClipping.Value ? _onSprite : _offSprite;
            if (_beginnerBtn != null)
            {
                var img = _beginnerBtn.GetComponent<Image>();
                if (img != null && _onSprite != null && _offSprite != null)
                    img.sprite = Plugin.ModConfig.BeginnerMode.Value ? _onSprite : _offSprite;
            }
            if (_pauseBtn != null)
            {
                var img = _pauseBtn.GetComponent<Image>();
                if (img != null && _onSprite != null && _offSprite != null)
                    img.sprite = Plugin.ModConfig.PauseWhileTalking.Value ? _onSprite : _offSprite;
            }
            if (_denoiseBtn != null)
            {
                var img = _denoiseBtn.GetComponent<Image>();
                if (img != null && _onSprite != null && _offSprite != null)
                    img.sprite = Plugin.ModConfig.NoiseSuppression.Value ? _onSprite : _offSprite;
            }
        }

        private static void OnLocalActionClick()
        {
            if (_installation != null)
            {
                if (!_verifyOnly && _localModel == _operationModel) _downloadCancel.Cancel();
                return;
            }
            _downloadCancel = new CancellationTokenSource();
            _operationModel = _localModel;
            _modelResultKey = null;
            _progress = 0;
            _verifyOnly = _repairModel != _localModel && LocalSenseVoiceRecognizer.Instance.IsOfflineReady(_localModel);
            _installation = LocalSenseVoiceRecognizer.Instance.DownloadModelAsync((p, _) => _progress = p,
                _downloadCancel.Token, _localModel, _verifyOnly);
            RefreshModelButton();
        }

        private static VoiceProfile BuildCurrentFormProfile() => Entry.Profile(Preset);

        private static void BeginTest(bool mic, Func<(bool, long)> run)
        {
            _micTestActive = mic;
            _testVersion = _formVersion;
            SetActionEnabled(_testBtn, false);
            SetActionEnabled(_micTestBtn, false);
            (mic ? _micResult : _speedResult).text = UiLocalizationHelper.L("OptTesting");
            _testTimer = System.Diagnostics.Stopwatch.StartNew();
            _testTask = Task.Run(() =>
            {
                try { return run(); }
                finally { _testTimer.Stop(); }
            });
        }

        private static bool TestProfile(TMP_Text label, out VoiceProfile profile)
        {
            profile = null;
            try { profile = BuildCurrentFormProfile(); }
            catch (ArgumentException) { label.text = UiLocalizationHelper.L("OptCheckFields"); return false; }
            if (_offline && !LocalSenseVoiceRecognizer.Instance.IsOfflineReady(profile.Model))
            {
                label.text = UiLocalizationHelper.L("OptInstallFirst");
                return false;
            }
            return true;
        }

        private static void OnTestClicked()
        {
            if (Testing || _sandboxRecorder?.IsRecording == true || !TestProfile(_speedResult, out var profile)) return;
            string lang = Game.VoiceModeState.RadioLanguage;
            BeginTest(false, () =>
            {
                var client = new VoiceApiClient();
                var result = client.CheckProfile(profile, speechLanguage: lang);
                return (result.ok, client.LastElapsedMs);
            });
        }

        private static void OnMicTestClicked()
        {
            if (Testing) return;
            _sandboxRecorder ??= new AudioRecorder();
            if (_sandboxRecorder.IsRecording)
            {
                _sandboxRecorder.Stop(deliverResult: true);
                return;
            }
            if (!TestProfile(_micResult, out var profile)) return;
            var permission = MicrophoneAccess.Check(request: true);
            if (permission != MicPermission.Authorized)
            {
                _waitingForMic = permission == MicPermission.Waiting;
                _micResult.text = UiLocalizationHelper.ShapeIfArabic(MicrophoneAccess.Message(permission, UiLocalizationHelper.Locale));
                return;
            }

            string lang = Game.VoiceModeState.RadioLanguage;
            bool beginner = Plugin.ModConfig.BeginnerMode.Value;
            var prompts = MapVocabulary.GetSandboxPrompts(lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase), false);
            int exercise = _sandboxPromptIdx % prompts.Length;
            _sandboxRecorder.PreferredDevice = Plugin.ModConfig.MicrophoneDevice.Value ?? "";
            if (!_sandboxRecorder.Start((wav, err) =>
            {
                if (wav == null || wav.Length == 0)
                {
                    _micResult.text = err ?? UiLocalizationHelper.L("OptNoSpeech");
                    RefreshTestAvailability();
                    return;
                }
                float peak = _sandboxRecorder.LastSpeechPeak01;
                BeginTest(true, () =>
                {
                    var client = new VoiceApiClient();
                    var result = client.EvaluateLiveSample(profile, wav, lang, beginner, peak, exercise);
                    if (result.ok) Interlocked.Exchange(ref _sandboxPromptIdx, (exercise + 1) % prompts.Length);
                    return (result.ok, client.LastElapsedMs);
                });
            }, out var startError))
            {
                _micResult.text = startError ?? UiLocalizationHelper.L("RecStartFailed");
                return;
            }
            _micResult.text = UiLocalizationHelper.L("OptReadPrompt", prompts[exercise]);
            RefreshTestAvailability();
        }

        private static void StopSandboxRecording()
        {
            _waitingForMic = false;
            if (_sandboxRecorder != null && _sandboxRecorder.IsRecording)
                _sandboxRecorder.Stop(deliverResult: false);
            if (_micResult != null)
                _micResult.text = "";
        }

        private static void SetActionEnabled(Button button, bool value)
        {
            if (BaseModOptionsBridge.PaintButton(button, value)) return;
            button.interactable = value;
            button.image.color = value ? new Color32(90,90,90,255) : new Color32(45,45,45,255);
            SetGrayTint(button, value);
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label != null) label.color = value ? Color.white : new Color32(184,184,184,255);
        }

        private static void SetGrayTint(Button button, bool darkenOnPress)
        {
            var colors = button.colors;
            colors.colorMultiplier = 1f;
            colors.normalColor = colors.disabledColor = colors.selectedColor = colors.highlightedColor = Color.white;
            colors.pressedColor = darkenOnPress ? new Color(.5f,.5f,.5f,1f) : Color.white;
            button.colors = colors;
        }

        private static void ApplyThemeColors()
        {
            UpdateTabButtonColors();
            bool dark = UiLocalizationHelper.IsDarkMode();
            if (!_hostedByBaseMod && _standalonePlate != null)
                _standalonePlate.color = new Color(0, 0, 0, dark ? .84f : .24f);
            if (_voiceRootGo == null) return;
            if (_progressFill != null) _progressFill.color = UiLocalizationHelper.PanelTextColor();
            if (_sharedFrame != null)
            {
                _sharedFrame.RefreshStyle();
                var feedbackInk = UiLocalizationHelper.PanelTextColor();
                if (_speedResult != null) _speedResult.color = feedbackInk;
                if (_micResult != null) _micResult.color = feedbackInk;
                if (_fieldError != null) _fieldError.color = feedbackInk;
                return;
            }
            if (_hostStyle != null) _hostStyle.Dirty = true;
            var controlColor = BaseModOptionsBridge.FieldFace(dark);
            if (_settingsScroll != null && _settingsScroll.verticalScrollbar != null)
            {
                var bar = _settingsScroll.verticalScrollbar;
                bar.GetComponent<Image>().color = dark ? new Color(1, 1, 1, .14f) : new Color(0, 0, 0, .12f);
                ((Image)bar.targetGraphic).color = dark ? new Color(1, 1, 1, .62f) : new Color(.2f, .22f, .26f, .65f);
            }
            foreach (var field in _voiceRootGo.GetComponentsInChildren<TMP_InputField>(true))
                field.GetComponent<Image>().color = controlColor;
            Color ink = _stockTitle != null ? _stockTitle.color : UiLocalizationHelper.PanelTextColor();
            foreach (var tmp in _voiceRootGo.GetComponentsInChildren<TMP_Text>(true))
            {
                if (tmp == null) continue;
                if (tmp.name == "Placeholder")
                    tmp.color = UiLocalizationHelper.MutedTextColor();
                else
                    tmp.color = ink;
            }
            foreach (var button in _voiceRootGo.GetComponentsInChildren<Button>(true))
                if (button.image != null && button.image.sprite == null) SetActionEnabled(button, button.interactable);
            foreach (var img in _voiceRootGo.GetComponentsInChildren<Image>(true))
                if (img.name == "Divider") img.color = dark ? new Color(1, 1, 1, .45f) : new Color(.12f, .14f, .18f, .35f);

        }
    }
}
