using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI
{
    // A current Base Mod owns hosted buttons. Mirror its metrics only when that
    // service is absent, including when changing a key or downloading a model.
    internal sealed class StandaloneButtonSize : MonoBehaviour
    {
        private TMP_Text label;
        private bool tab;
        private TMP_FontAsset face;
        private string value;
        private FontStyles style;

        internal void Bind(TMP_Text text, bool isTab = false)
        {
            label = text;
            tab = isTab;
            // Measure in LateUpdate, after the form has attached its glyph coverage.
        }

        private void LateUpdate()
        {
            if (label == null) return;
            float size = tab ? 15 : 14;
            if (face == label.font && value == label.text && style == label.fontStyle &&
                !label.enableAutoSizing && label.fontSize == size) return;
            face = label.font;
            value = label.text;
            label.enableWordWrapping = label.enableAutoSizing = false;
            label.fontSizeMax = label.fontSize = size;
            label.alignment = TextAlignmentOptions.Midline;
            style = label.fontStyle;
            float text = label.GetPreferredValues(value, Mathf.Infinity, Mathf.Infinity).x;
            float height = tab ? 32 : 26;
            float width = Mathf.Max(height * 1.5f, Mathf.Ceil(text) + (tab ? 32 : 24));
            ((RectTransform)transform).sizeDelta = new Vector2(width, height);
            label.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                UiLocalizationHelper.Locale == "ar" ? 32 : height - 2);
        }
    }

    // Use the free space beside the next setting without changing either row's height.
    internal sealed class SettingsTestAction
    {
        internal readonly Button Button;
        internal readonly TMP_Text Result;
        private readonly RectTransform group;
        private Vector4? lastGeometry;

        internal SettingsTestAction(RectTransform parent, RectTransform feedbackRow, Button button, TMP_Text result)
        {
            Button = button;
            Result = result;
            group = (RectTransform)new GameObject("TestControls", typeof(RectTransform)).transform;
            group.pivot = new Vector2(0, .5f);
            button.transform.SetParent(group, false);
            var br = (RectTransform)button.transform;
            br.anchorMin = br.anchorMax = br.pivot = new Vector2(0, .5f);
            br.anchoredPosition = Vector2.zero;
            var rt = result.rectTransform;
            rt.anchorMin = new Vector2(.5f, 0);
            rt.anchorMax = new Vector2(.5f, 1);
            group.SetParent(parent, false);
            SetFeedbackRow(feedbackRow);
        }

        internal void SetFeedbackRow(RectTransform feedbackRow)
        {
            if (Result.transform.parent == feedbackRow) return;
            Result.rectTransform.SetParent(feedbackRow, false);
            lastGeometry = null;
        }

        internal void Fit(float left, float right, float feedbackStart, float rowHeight)
        {
            // The shared tab measures localized button labels after the form is mounted.
            // Read its actual width so feedback also follows later font/locale changes.
            float buttonWidth = ((RectTransform)Button.transform).rect.width;
            float center = left + buttonWidth / 2;
            float feedbackWidth = Mathf.Max(1, 2 * Mathf.Min(center - feedbackStart, right - center));
            var geometry = new Vector4(left, feedbackWidth, rowHeight, buttonWidth);
            if (lastGeometry.HasValue && geometry == lastGeometry.Value) return;
            lastGeometry = geometry;
            group.anchoredPosition = new Vector2(left, 0);
            group.sizeDelta = new Vector2(buttonWidth, rowHeight);
            var rect = Result.rectTransform;
            rect.offsetMin = new Vector2(center - feedbackWidth / 2, 1);
            rect.offsetMax = new Vector2(center + feedbackWidth / 2, -1);
        }
    }
}
