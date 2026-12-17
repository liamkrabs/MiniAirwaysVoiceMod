using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI
{
    public static class UiLocalizationHelper
    {
        private static TMP_FontAsset _cachedFont;
        private static Sprite _solidSprite;

        static UiLocalizationHelper()
        {
            VoiceModLocalization.CurrentLocaleProvider = () => Locale;
            VoiceModLocalization.ShapeProvider = ShapeIfArabic;
            SharedHost.SubscribeLocale?.Invoke(SetLocale);
        }

        public static string Locale { get; private set; } = "en";
        internal static void RefreshLocale()
        {
            if (SharedHost.SubscribeLocale == null)
                SetLocale(UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale?.Identifier.Code ?? Locale);
        }

        private static void SetLocale(string next)
        {
            if (!string.Equals(next, Locale, StringComparison.Ordinal))
            {
                Locale = next;
                _cachedFont = null;
            }
        }
        public static bool IsChinese() => Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        public static bool SpokenChinese => Game.VoiceModeState.RadioLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

        public static string Tr(string zh, string en) => IsChinese() ? zh : en;

        internal static string L(string key) => ShapeIfArabic(VoiceModLocalization.Get(key, Locale) ?? key, Locale);

        internal static string L(string key, params object[] args)
        {
            string pattern = VoiceModLocalization.Get(key, Locale) ?? key;
            return ShapeIfArabic(args != null && args.Length > 0 ? string.Format(pattern, args) : pattern, Locale);
        }

        internal static string ShapeIfArabic(string text, string locale = null)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (!string.Equals(VoiceModLocalization.NormalizeLocale(locale ?? Locale), "ar", StringComparison.Ordinal))
                return text;
            if (SharedHost.ShapeArabic != null) return SharedHost.ShapeArabic(text);
            bool hasStdArabic = false;
            bool hasPresForm = false;
            foreach (char c in text)
            {
                if (c >= '\u0600' && c <= '\u06FF') hasStdArabic = true;
                else if (c >= '\uFE70' && c <= '\uFEFF') hasPresForm = true;
            }
            if (!hasStdArabic || hasPresForm) return text;
            try
            {
                string[] lines = text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                    lines[i] = ArabicSupport.ArabicFixer.Fix(lines[i], false, false);
                return string.Join("\n", lines);
            }
            catch
            {
                return text;
            }
        }

        internal static string ResolveRuntimeAirportTitle()
        {
            try
            {
                string raw = LevelManager.Instance?.airportText?.text;
                if (string.IsNullOrWhiteSpace(raw)) return null;
                string stripped = System.Text.RegularExpressions.Regex.Replace(raw, "<[^>]+>", "").Trim();
                int cut = stripped.IndexOfAny(new[] { '\r', '\n', '，', ',' });
                string head = (cut > 0 ? stripped.Substring(0, cut) : stripped).Trim();
                return head.Length > 0 ? head : null;
            }
            catch
            {
                return null;
            }
        }

        public static bool IsDarkMode()
        {
            try
            {
                return OptionsManager.instance != null && OptionsManager.instance.UseDarkMode;
            }
            catch
            {
                return false;
            }
        }

        public static Color PanelTextColor() => IsDarkMode()
            ? new Color(0.91f, 0.94f, 0.96f, 1f)
            : new Color(0.16f, 0.21f, 0.25f, 1f);

        public static Color MutedTextColor() => IsDarkMode()
            ? new Color(0.64f, 0.72f, 0.78f, 1f)
            : new Color(0.39f, 0.46f, 0.52f, 1f);

        public static Color ControlBgColor() => IsDarkMode()
            ? new Color(0.16f, 0.22f, 0.28f, 0.95f)
            : new Color(0.87f, 0.90f, 0.93f, 0.95f);

        public static Color AccentBgColor() => IsDarkMode()
            ? new Color(0.20f, 0.45f, 0.48f, 1f)
            : new Color(0.22f, 0.49f, 0.53f, 1f);

        public static Color AccentTextColor() => Color.white;

        public static TMP_FontAsset FindStockFont(GameObject preferInside = null)
        {
            if (preferInside != null)
            {
                var inside = preferInside.GetComponentsInChildren<TMP_Text>(true)
                    .FirstOrDefault(t => t != null && t.font != null);
                if (inside != null)
                {
                    _cachedFont = inside.font;
                    return _cachedFont;
                }
            }

            if (_cachedFont != null)
                return _cachedFont;

            if (OptionsManager.instance != null)
            {
                var optTxt = OptionsManager.instance.GetComponentsInChildren<TMP_Text>(true)
                    .FirstOrDefault(t => t != null && t.font != null);
                if (optTxt != null)
                {
                    _cachedFont = optTxt.font;
                    return _cachedFont;
                }
            }

            if (LevelManager.Instance != null && LevelManager.Instance.airportText != null && LevelManager.Instance.airportText.font != null)
            {
                _cachedFont = LevelManager.Instance.airportText.font;
                return _cachedFont;
            }

            if (SubtitlesManager.Instance != null && SubtitlesManager.Instance.text != null && SubtitlesManager.Instance.text.font != null)
            {
                _cachedFont = SubtitlesManager.Instance.text.font;
                return _cachedFont;
            }

            var allFonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            if (allFonts != null && allFonts.Length > 0)
            {
                var cjk = allFonts.FirstOrDefault(f => f != null &&
                    (f.name.IndexOf("SC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     f.name.IndexOf("CN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     f.name.IndexOf("Noto", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     f.name.IndexOf("Alibaba", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     f.name.IndexOf("Source", StringComparison.OrdinalIgnoreCase) >= 0));
                _cachedFont = cjk ?? allFonts[0];
            }

            return _cachedFont;
        }

        public static void DetachLocalization(GameObject root)
        {
            if (root == null) return;
            var comps = root.GetComponentsInChildren<MonoBehaviour>(true);
            foreach (var c in comps)
            {
                if (c == null) continue;
                string fullName = c.GetType().FullName ?? "";
                if (fullName.StartsWith("UnityEngine.Localization.", StringComparison.Ordinal))
                {
                    c.enabled = false;
                    UnityEngine.Object.Destroy(c);
                }
            }
        }

        public static Sprite GetSolidSprite()
        {
            if (_solidSprite != null)
                return _solidSprite;

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            for (int y = 0; y < 2; y++)
                for (int x = 0; x < 2; x++)
                    tex.SetPixel(x, y, Color.white);
            tex.Apply();
            _solidSprite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f));
            _solidSprite.hideFlags = HideFlags.HideAndDontSave;
            return _solidSprite;
        }

        public static TMP_Text CreateTmpLabel(Transform parent, string name, string text, float fontSize, Color color,
            TextAlignmentOptions align = TextAlignmentOptions.Left, TMP_FontAsset font = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.font = font ?? FindStockFont();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.alignment = align;
            tmp.raycastTarget = false;
            return tmp;
        }

        internal static Button CreateRectButton(Transform parent, string name, string caption, Vector2 anchoredPos, Vector2 size,
            Action onClick, out TMP_Text labelTmp, TMP_FontAsset font = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.GetComponent<Image>();
            img.color = IsDarkMode() ? new Color(.26f, .26f, .27f) : new Color(.81f, .81f, .81f);

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick?.Invoke());

            labelTmp = CreateTmpLabel(go.transform, "Label", caption, 15f, PanelTextColor(), TextAlignmentOptions.Center, font);
            var lrt = labelTmp.rectTransform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = new Vector2(6f, 2f);
            lrt.offsetMax = new Vector2(-6f, -2f);
            return btn;
        }
    }
}
