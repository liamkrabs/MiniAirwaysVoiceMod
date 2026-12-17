using TMPro;
using UnityEngine;

namespace MiniAirwaysVoiceMod.UI
{
    // A model ID or URL is the editable value. Fit it in the shared-width field;
    // longer values may wrap without modifying the string copied or sent to the service.
    internal sealed class ConnectionValueSize : MonoBehaviour
    {
        private TMP_InputField input;
        private float rowHeight, lastWidth, lastMax;
        private string lastText;
        private TMP_FontAsset lastFace;

        internal static void Attach(TMP_InputField field, float height)
        {
            var fit = field.gameObject.AddComponent<ConnectionValueSize>();
            fit.input = field;
            fit.rowHeight = height;
            field.lineType = TMP_InputField.LineType.MultiLineSubmit;
            field.textComponent.enableWordWrapping = true;
        }

        private void LateUpdate()
        {
            if (input == null) return;
            TMP_Text label = input.textComponent;
            float width = input.textViewport.rect.width - 2;
            if (width <= 2 || label.font == null) return;
            if (!label.enableAutoSizing && lastWidth == width && lastMax == label.fontSizeMax &&
                lastFace == label.font && lastText == input.text) return;
            lastWidth = width;
            lastText = input.text;
            lastFace = label.font;
            lastMax = label.fontSizeMax;
            label.enableAutoSizing = false;
            label.fontSize = lastMax;
            float height = rowHeight * .66f;
            if (!string.IsNullOrEmpty(lastText))
            {
                float fullWidth = label.GetPreferredValues(lastText, Mathf.Infinity, Mathf.Infinity).x;
                label.fontSize = lastMax * Mathf.Clamp(width / Mathf.Max(1, fullWidth), .78f, 1f);
                float textHeight = label.GetPreferredValues(lastText, width, Mathf.Infinity).y;
                height = Mathf.Clamp(Mathf.Ceil(textHeight) + 5, height, 2 * rowHeight);
            }
            ((RectTransform)transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            ((RectTransform)transform.parent).SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Max(rowHeight, height + 3));
            input.ForceLabelUpdate();
        }
    }
}
