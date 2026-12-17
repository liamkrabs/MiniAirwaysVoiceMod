using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI
{
    // The coordinator mounts custom tabs before its own sections have been built.
    // Sample the finished, localized controls when available, including after a host rebuild.
    internal sealed class BaseModPageStyle
    {
        private readonly RectTransform page;
        private readonly ScrollRect scroll;
        private TMP_Text heading, body;
        private Image divider;
        private TMP_FontAsset headingFace, bodyFace;
        private Color ink, bodyInk;
        private Vector4 dimensions;
        internal bool Dirty = true;

        internal BaseModPageStyle(RectTransform page, ScrollRect scroll)
        {
            this.page = page;
            this.scroll = scroll;
        }

        internal void Refresh(RectTransform stockControl)
        {
            var content = stockControl.parent.parent as RectTransform;
            if (content == null || content.name != BaseModOptionsBridge.UiPrefix + "OptionsContent") return;
            if (heading == null || body == null)
            {
                var header = content.Find(BaseModOptionsBridge.UiPrefix + "Section_Native") ?? content.Find(BaseModOptionsBridge.UiPrefix + "Section_all_map_mechanics");
                if (header == null) return;
                heading = header.Find("Title")?.GetComponent<TMP_Text>();
                divider = header.Find("Divider")?.GetComponent<Image>();
                foreach (Transform row in content)
                {
                    if (!row.name.StartsWith(BaseModOptionsBridge.UiPrefix + "ModRow_", System.StringComparison.Ordinal)) continue;
                    body = row.Find("Label")?.GetComponent<TMP_Text>();
                    if (body != null) break;
                }
                Dirty = true;
            }
            if (heading == null || body == null || divider == null || heading.font == null || body.font == null) return;
            var block = (RectTransform)heading.transform.parent;
            Vector2 unit = Units(block);
            var size = new Vector4(block.rect.width * unit.x, block.rect.height * unit.y, scroll.viewport.rect.width, unit.y);
            if (!Dirty && size == dimensions && headingFace == heading.font && bodyFace == body.font &&
                ink == heading.color && bodyInk == body.color) return;
            Dirty = false;
            dimensions = size;
            headingFace = heading.font;
            bodyFace = body.font;
            ink = heading.color;
            bodyInk = body.color;
            var layout = scroll.content.GetComponent<VerticalLayoutGroup>();
            layout.padding.top = Mathf.RoundToInt(8f * unit.y);
            bool first = true;
            foreach (Transform child in scroll.content)
            {
                if (child.name != "VoiceMod_SectionHeader") continue;
                float gap = first ? 0 : 28f * unit.y;
                first = false;
                var header = (RectTransform)child;
                header.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, size.y + gap);
                var target = child.Find("SectionTitle").GetComponent<TMP_Text>();
                CopyType(target, heading, 1);
                CopyBox(target.rectTransform, heading.rectTransform, block, gap);
                var line = child.Find("Divider").GetComponent<Image>();
                CopyBox(line.rectTransform, divider.rectTransform, block, gap);
                line.color = divider.color;
            }
            foreach (var label in scroll.content.GetComponentsInChildren<TMP_Text>(true))
            {
                if (label.name == "SectionTitle" || label.name == "i" || label.name == "TestResult" || label.name == "FieldError") continue;
                bool caption = label.name == "Title" || label.name == "Value";
                CopyType(label, body, caption ? 1f : .9f);
                if (label.font?.faceInfo.styleName?.IndexOf("Bold", System.StringComparison.OrdinalIgnoreCase) < 0)
                    label.fontStyle |= FontStyles.Bold;
                var button = label.GetComponentInParent<Button>(true);
                if (button != null) label.color = button.interactable ? Color.white : new Color32(184,184,184,255);
                if (label.name == "Placeholder") label.color = UiLocalizationHelper.MutedTextColor();
            }
        }

        private Vector2 Units(Transform t) => new Vector2(
            page.InverseTransformVector(t.TransformVector(Vector3.right)).magnitude,
            page.InverseTransformVector(t.TransformVector(Vector3.up)).magnitude);

        private void CopyType(TMP_Text target, TMP_Text source, float factor)
        {
            float scale = Units(source.transform).y * factor;
            target.font = source.font;
            target.fontSharedMaterial = source.fontSharedMaterial;
            target.fontStyle = source.fontStyle;
            target.fontWeight = source.fontWeight;
            target.characterSpacing = source.characterSpacing;
            target.wordSpacing = source.wordSpacing;
            target.lineSpacing = source.lineSpacing;
            target.fontSize = source.fontSize * scale;
            target.fontSizeMax = source.fontSizeMax * scale;
            target.fontSizeMin = source.fontSizeMin * scale;
            target.enableAutoSizing = source.enableAutoSizing;
            target.color = source.color;
        }

        private void CopyBox(RectTransform target, RectTransform source, RectTransform block, float gap)
        {
            Vector2 unit = Units(source);
            Vector2 offset = page.InverseTransformVector(source.TransformPoint(source.rect.center) - block.TransformPoint(block.rect.center));
            target.anchorMin = target.anchorMax = target.pivot = new Vector2(.5f, .5f);
            target.localScale = new Vector3(unit.x / unit.y, 1, 1);
            target.sizeDelta = source.rect.size * unit.y;
            target.anchoredPosition = offset - new Vector2(0, gap / 2);
        }
    }
}
