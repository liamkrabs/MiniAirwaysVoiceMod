using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MapSelection;
using MiniAirwaysVoiceMod.Game;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI
{
    /// <summary>
    /// Injects a native-styled "语音模式 / Voice Mode" tab alongside Classic / Hardcore / SandBox
    /// in MapSelection, handling both LayoutGroup and manual RectTransform anchoring without clipping.
    /// </summary>
    public static class VoiceModeTabInjector
    {
        private const string TabObjectName = "VoiceModeSwitchTab";
        private static Sprite _stockPrimary;
        private static Sprite _stockSecondary;
        private static bool _needsReposition;
        private static string _lastTabLocale;
        private static Transform _tabParent;
        private static bool _pcTab, _lastShown, _lastVoice;
        private static GameMode _lastMode;
        public static void Install(Harmony harmony)
        {
            if (harmony == null) return;

            var pcType = typeof(MapSelectModeSwitchButtonPC);
            var mobType = typeof(MapSelectModeSwitchButton);

            harmony.Patch(AccessTools.Method(pcType, "Start"),
                postfix: new HarmonyMethod(typeof(VoiceModeTabInjector), nameof(OnPcTabStartPostfix)));
            harmony.Patch(AccessTools.Method(pcType, "OnClick"),
                postfix: new HarmonyMethod(typeof(VoiceModeTabInjector), nameof(OnStockTabClickPostfix)));

            harmony.Patch(AccessTools.Method(mobType, "Start"),
                postfix: new HarmonyMethod(typeof(VoiceModeTabInjector), nameof(OnMobileTabStartPostfix)));
            harmony.Patch(AccessTools.Method(mobType, "OnClick"),
                postfix: new HarmonyMethod(typeof(VoiceModeTabInjector), nameof(OnStockTabClickPostfix)));
        }

        public static void TickEnsure()
        {
            ManualVoiceDialog.Capture();
            try
            {
                // Start and OnClick handle normal changes. Only rediscover the
                // hierarchy if the menu was rebuilt or injected after Start.
                if (_pcTab && _tabParent != null && ModCompatibilityController.UsesStartupCard(_tabParent)) return;
                if (_tabParent != null && _tabParent.Find(TabObjectName) != null)
                {
                    bool shown = _tabParent.gameObject.activeInHierarchy;
                    if (_needsReposition) PositionVoiceTab(_tabParent, _pcTab);
                    if ((shown && !_lastShown) || _lastMode != MapManager.gameMode ||
                        _lastVoice != VoiceModeState.IsVoiceModeActive ||
                        !string.Equals(_lastTabLocale, UiLocalizationHelper.Locale, StringComparison.Ordinal))
                        RefreshVisualStates(_tabParent);
                    _lastShown = shown;
                    return;
                }

                var pc = UnityEngine.Object.FindObjectOfType<MapSelectModeSwitchButtonPC>(true);
                if (pc != null) OnPcTabStartPostfix(pc);
                else OnMobileTabStartPostfix(UnityEngine.Object.FindObjectOfType<MapSelectModeSwitchButton>(true));
            }
            catch { }
        }

        private static void OnPcTabStartPostfix(MapSelectModeSwitchButtonPC __instance)
        {
            if (__instance == null || __instance.transform.parent == null) return;
            var row = __instance.transform.parent;
            _tabParent = row;
            _pcTab = true;
            // The base menu owns mode selection here. Do not create a hidden
            // duplicate TMP label or keep updating it on every locale change.
            if (ModCompatibilityController.UsesStartupCard(row)) return;
            EnsureVoiceTab(row, __instance.gameObject, isPc: true);
            RefreshVisualStates(row);
        }

        private static void OnMobileTabStartPostfix(MapSelectModeSwitchButton __instance)
        {
            if (__instance == null || __instance.transform.parent == null) return;
            EnsureVoiceTab(__instance.transform.parent, __instance.gameObject, isPc: false);
            RefreshVisualStates(__instance.transform.parent);
        }

        private static void OnStockTabClickPostfix(Component __instance)
        {
            VoiceModeState.SetVoiceMode(false);
            if (__instance != null && __instance.transform.parent != null)
                RefreshVisualStates(__instance.transform.parent);
        }

        private static void EnsureVoiceTab(Transform parent, GameObject templateCandidate, bool isPc)
        {
            if (isPc || !_pcTab || _tabParent == null)
            {
                _tabParent = parent;
                _pcTab = isPc;
            }
            if (parent.Find(TabObjectName) != null)
                return;

            GameObject normalTemplate = templateCandidate;
            if (isPc)
            {
                foreach (var b in parent.GetComponentsInChildren<MapSelectModeSwitchButtonPC>(true))
                {
                    if (b == null) continue;
                    var tr = Traverse.Create(b);
                    if (_stockPrimary == null) _stockPrimary = tr.Field("primaryImage").GetValue<Sprite>();
                    if (_stockSecondary == null) _stockSecondary = tr.Field("secondaryImage").GetValue<Sprite>();
                    if (tr.Field("gameMode").GetValue<GameMode>() == GameMode.Normal)
                        normalTemplate = b.gameObject;
                }
            }
            else
            {
                foreach (var b in parent.GetComponentsInChildren<MapSelectModeSwitchButton>(true))
                {
                    if (b != null && b.gameMode == GameMode.Normal)
                        normalTemplate = b.gameObject;
                }
            }

            if (normalTemplate == null)
                return;

            // Start from the neighboring mode, including its locale-specific font, material and layout.
            var clone = UnityEngine.Object.Instantiate(normalTemplate, parent, false);
            foreach (var localize in clone.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true))
            {
                localize.enabled = false;
                UnityEngine.Object.Destroy(localize);
            }
            foreach (var c in clone.GetComponents<MapSelectModeSwitchButtonPC>())
                UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in clone.GetComponents<MapSelectModeSwitchButton>())
                UnityEngine.Object.DestroyImmediate(c);
            clone.name = TabObjectName;

            // Preserve original tab sprite/color look
            var img = clone.GetComponent<Image>();
            if (img != null)
            {
                if (_stockSecondary != null)
                    img.sprite = _stockSecondary;
                img.color = Color.white;
            }

            var existingTmp = clone.GetComponentInChildren<TMP_Text>(true);
            if (existingTmp == null)
            {
                var font = UiLocalizationHelper.FindStockFont(parent.parent != null ? parent.parent.gameObject : parent.gameObject);
                existingTmp = UiLocalizationHelper.CreateTmpLabel(clone.transform, "VoiceTabLabel",
                    UiLocalizationHelper.L("mm_VoiceControl"), 20f, UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.Center, font);
                var lrt = existingTmp.rectTransform;
                lrt.anchorMin = Vector2.zero;
                lrt.anchorMax = Vector2.one;
                lrt.offsetMin = new Vector2(8f, 2f);
                lrt.offsetMax = new Vector2(-8f, -2f);
            }
            else
            {
                existingTmp.isRightToLeftText = false;
                existingTmp.text = UiLocalizationHelper.L("mm_VoiceControl");
            }
            _lastTabLocale = UiLocalizationHelper.Locale;

            var btn = clone.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick = new Button.ButtonClickedEvent();
                btn.onClick.AddListener(() => OnVoiceTabClicked(parent));
            }

            VoiceFontCoverage.Attach(clone);
            if (isPc && parent.GetComponent<HorizontalLayoutGroup>() != null)
            {
                var split = parent.Cast<Transform>().FirstOrDefault(t => t.GetComponent<Image>()?.sprite?.name == "mode-btn-split");
                if (split != null && parent.Find("VoiceModeSeparator") == null)
                {
                    var separator = UnityEngine.Object.Instantiate(split.gameObject, parent, false);
                    separator.name = "VoiceModeSeparator";
                    separator.GetComponent<Image>().raycastTarget = false;
                    clone.transform.SetAsFirstSibling();
                    separator.transform.SetSiblingIndex(1);
                }
            }
            clone.SetActive(true);
            PositionVoiceTab(parent, isPc);
        }

        private static void PositionVoiceTab(Transform parent, bool isPc)
        {
            var voiceTab = parent.Find(TabObjectName) as RectTransform;
            if (voiceTab == null) return;

            var existingRects = new List<RectTransform>();
            if (isPc)
            {
                foreach (var b in parent.GetComponentsInChildren<MapSelectModeSwitchButtonPC>(true))
                    if (b != null) existingRects.Add(b.GetComponent<RectTransform>());
            }
            else
            {
                foreach (var b in parent.GetComponentsInChildren<MapSelectModeSwitchButton>(true))
                    if (b != null) existingRects.Add(b.GetComponent<RectTransform>());
            }

            if (existingRects.Count < 2)
            {
                _needsReposition = true;
                return;
            }

            // Check if parent has an active LayoutGroup
            var hlg = parent.GetComponent<HorizontalLayoutGroup>();
            var vlg = parent.GetComponent<VerticalLayoutGroup>();
            if ((hlg != null && hlg.enabled) || (vlg != null && vlg.enabled))
            {
                voiceTab.SetSiblingIndex(0);
                var prt = parent as RectTransform;
                if (prt != null && hlg != null && hlg.enabled)
                {
                    float oldW = prt.sizeDelta.x;
                    if (oldW > 0f)
                        prt.sizeDelta = new Vector2(oldW * (existingRects.Count + 1f) / existingRects.Count, prt.sizeDelta.y);
                }
                if (prt != null)
                    LayoutRebuilder.ForceRebuildLayoutImmediate(prt);
                _needsReposition = false;
                Plugin.Log?.LogInfo($"Injected VoiceModeSwitchTab inside LayoutGroup at sibling 0, pos={voiceTab.anchoredPosition}");
                return;
            }

            var orderedX = existingRects.OrderBy(r => r.anchoredPosition.x).ToList();
            var orderedY = existingRects.OrderByDescending(r => r.anchoredPosition.y).ToList();
            float spanX = Mathf.Abs(orderedX.Last().anchoredPosition.x - orderedX.First().anchoredPosition.x);
            float spanY = Mathf.Abs(orderedY.First().anchoredPosition.y - orderedY.Last().anchoredPosition.y);

            if (spanX < 10f && spanY < 10f)
            {
                _needsReposition = true;
                return;
            }

            _needsReposition = false;
            if (spanX >= spanY)
            {
                float step = (orderedX.Last().anchoredPosition.x - orderedX.First().anchoredPosition.x) / (orderedX.Count - 1);
                if (step < 10f) step = Mathf.Max(orderedX[0].rect.width + 12f, 160f);

                // Check screen X of rightmost stock tab to avoid placing off-screen right
                float rightmostScreenX = RectTransformUtility.WorldToScreenPoint(null, orderedX.Last().position).x;
                float leftmostScreenX = RectTransformUtility.WorldToScreenPoint(null, orderedX.First().position).x;
                float scale = Screen.width / 1920f;

                Vector2 targetPos;
                if (rightmostScreenX > Screen.width * 0.72f)
                {
                    // Group is right-docked: try placing to the left of the first tab
                    float candLeftScreenX = leftmostScreenX - (step * scale);
                    if (candLeftScreenX < 640f * scale)
                    {
                        // Avoid overlapping BaseMod's All Maps / DLC Maps bar on top-left: place on second row right-aligned
                        float rowH = Mathf.Max(voiceTab.rect.height, 44f);
                        targetPos = new Vector2(orderedX.Last().anchoredPosition.x, orderedX.Last().anchoredPosition.y - (rowH + 10f));
                    }
                    else
                    {
                        targetPos = new Vector2(orderedX.First().anchoredPosition.x - step, orderedX.First().anchoredPosition.y);
                    }
                }
                else
                {
                    targetPos = new Vector2(orderedX.Last().anchoredPosition.x + step, orderedX.Last().anchoredPosition.y);
                }

                voiceTab.anchoredPosition = targetPos;
            }
            else
            {
                float step = (orderedY.Last().anchoredPosition.y - orderedY.First().anchoredPosition.y) / (orderedY.Count - 1);
                var lastPos = orderedY.Last().anchoredPosition;
                voiceTab.anchoredPosition = new Vector2(lastPos.x, lastPos.y + step);
            }

            Vector2 screenPos = RectTransformUtility.WorldToScreenPoint(null, voiceTab.position);
            Plugin.Log?.LogInfo($"Injected VoiceModeSwitchTab anchored={voiceTab.anchoredPosition}, screen={screenPos}");
        }

        private static void OnVoiceTabClicked(Transform parent)
        {
            VoiceModeState.SetVoiceMode(true);
            MapManager.gameMode = GameMode.Normal;
            try { MapManager.OnGameModeChange?.Invoke(GameMode.Normal); } catch { }
            RefreshVisualStates(parent);
        }

        private static void RefreshVisualStates(Transform parent)
        {
            if (parent == null) return;
            bool voiceActive = VoiceModeState.IsVoiceModeActive;

            foreach (var pc in parent.GetComponentsInChildren<MapSelectModeSwitchButtonPC>(true))
            {
                if (pc == null) continue;
                var btn = pc._button;
                var img = pc.GetComponent<Image>();
                var tr = Traverse.Create(pc);
                var pri = tr.Field("primaryImage").GetValue<Sprite>();
                var sec = tr.Field("secondaryImage").GetValue<Sprite>();

                if (voiceActive)
                {
                    if (btn != null) btn.interactable = true;
                    if (img != null && sec != null) img.sprite = sec;
                }
                else
                {
                    var gm = tr.Field("gameMode").GetValue<GameMode>();
                    bool isSelected = MapManager.gameMode == gm;
                    if (btn != null) btn.interactable = !isSelected;
                    if (img != null) img.sprite = isSelected ? (pri ?? img.sprite) : (sec ?? img.sprite);
                }
            }

            foreach (var mob in parent.GetComponentsInChildren<MapSelectModeSwitchButton>(true))
            {
                if (mob == null) continue;
                var btn = mob._button;
                if (btn != null)
                    btn.interactable = voiceActive || MapManager.gameMode != mob.gameMode;
            }

            var voiceTab = parent.Find(TabObjectName);
            if (voiceTab != null)
            {
                var vBtn = voiceTab.GetComponent<Button>();
                var vImg = voiceTab.GetComponent<Image>();
                var vTxt = voiceTab.GetComponentInChildren<TMP_Text>(true);

                if (vBtn != null)
                    vBtn.interactable = !voiceActive;
                if (vImg != null)
                {
                    if (_stockPrimary != null && _stockSecondary != null)
                    {
                        vImg.sprite = voiceActive ? _stockPrimary : _stockSecondary;
                        vImg.color = Color.white;
                    }
                    else
                    {
                        vImg.color = voiceActive ? UiLocalizationHelper.AccentBgColor() : UiLocalizationHelper.ControlBgColor();
                    }
                }
                if (vTxt != null)
                {
                    vTxt.isRightToLeftText = false;
                    vTxt.text = UiLocalizationHelper.L("mm_VoiceControl");
                }
                _lastTabLocale = UiLocalizationHelper.Locale;
                _lastMode = MapManager.gameMode;
                _lastVoice = voiceActive;
            }
        }
    }
}
