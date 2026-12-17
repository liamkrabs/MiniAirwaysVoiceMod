using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI
{
    internal sealed class OptionHelp : MaskableGraphic, IPointerEnterHandler, IPointerExitHandler
    {
        private RectTransform page, popup;
        private TMP_Text title, note;
        private float diameter;

        internal static void Attach(RectTransform row, RectTransform page, string explanation, float size)
        {
            var title = row.Find("Title").GetComponent<TMP_Text>();
            var icon = new GameObject("Info", typeof(RectTransform)).AddComponent<OptionHelp>();
            icon.rectTransform.SetParent(row, false);
            icon.page = page;
            icon.title = title;
            icon.diameter = size * .94f;
            icon.rectTransform.sizeDelta = Vector2.one * icon.diameter;
            icon.color = title.color;
            var letter = UiLocalizationHelper.CreateTmpLabel(icon.transform, "i", "i", size * .76f,
                title.color, TextAlignmentOptions.Midline, title.font);
            // The glyph stays centred in the circle. Allow the full font ascender
            // and descender without enlarging the pointer target.
            letter.rectTransform.sizeDelta = new Vector2(icon.diameter, icon.diameter * 1.8f);
            var background = new GameObject("Help", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            background.raycastTarget = false;
            icon.popup = background.rectTransform;
            icon.popup.SetParent(page, false);
            icon.note = UiLocalizationHelper.CreateTmpLabel(icon.popup, "Note", explanation, size * .75f,
                title.color, TextAlignmentOptions.MidlineLeft, VoiceFontCoverage.RegularFace(title.font));
            icon.note.fontStyle = FontStyles.Normal;
            icon.note.enableWordWrapping = true;
            icon.note.overflowMode = TextOverflowModes.Overflow;
            icon.note.rectTransform.anchorMin = Vector2.zero;
            icon.note.rectTransform.anchorMax = Vector2.one;
            icon.note.rectTransform.offsetMin = new Vector2(12, 6);
            icon.note.rectTransform.offsetMax = new Vector2(-12, -6);
            icon.popup.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            float width = Mathf.Min(title.preferredWidth, title.rectTransform.rect.width);
            rectTransform.anchoredPosition = title.rectTransform.anchoredPosition + Vector2.right * (width / 2 + diameter * .8f);
            color = title.color;
            if (popup.gameObject.activeSelf) PlacePopup();
        }

        public void OnPointerEnter(PointerEventData data)
        {
            popup.gameObject.SetActive(true);
            popup.SetAsLastSibling();
            popup.GetComponent<Image>().color = UiLocalizationHelper.IsDarkMode() ? new Color(.16f,.19f,.18f,.82f) : new Color(.95f,.96f,.94f,.82f);
            note.color = title.color;
            PlacePopup();
        }

        private void PlacePopup()
        {
            float width = Mathf.Min(340, page.rect.width - 20);
            float height = note.GetPreferredValues(note.text, width - 24, float.PositiveInfinity).y + 16;
            popup.sizeDelta = new Vector2(width, height);
            Vector2 at = page.InverseTransformPoint(rectTransform.position);
            float y = at.y + height / 2 + diameter;
            if (y + height / 2 > page.rect.yMax) y = at.y - height / 2 - diameter;
            popup.anchoredPosition = new Vector2(Mathf.Clamp(at.x + width / 2, page.rect.xMin + width / 2, page.rect.xMax - width / 2), y);
        }

        public void OnPointerExit(PointerEventData data) => popup.gameObject.SetActive(false);
        protected override void OnDisable()
        {
            if (popup != null) popup.gameObject.SetActive(false);
            base.OnDisable();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            float radius = rectTransform.rect.width * .48f;
            for (int i = 0; i < 32; i++)
            {
                float angle = i * Mathf.PI / 16;
                Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                mesh.AddVert(direction * radius, color, Vector2.zero);
                mesh.AddVert(direction * (radius * .84f), color, Vector2.zero);
                int j = i * 2, next = (j + 2) % 64;
                mesh.AddTriangle(j, next, j + 1);
                mesh.AddTriangle(next, next + 1, j + 1);
            }
        }
    }
}
