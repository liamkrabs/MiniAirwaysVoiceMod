using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using MiniAirwaysVoiceMod.Grammar;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI;

internal sealed class VoiceReferenceInput : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler, IScrollHandler
{
    public Action Enter, Exit, Click;
    public Action<float> Scroll;
    public void OnPointerEnter(PointerEventData e) => Enter?.Invoke();
    public void OnPointerExit(PointerEventData e) => Exit?.Invoke();
    public void OnPointerClick(PointerEventData e) => Click?.Invoke();
    public void OnScroll(PointerEventData e) => Scroll?.Invoke(e.scrollDelta.y);
}

internal sealed class VoiceReference
{
    const int PageSize = 12;
    readonly OfficialVoiceUi ui;
    readonly CanvasGroup popup;
    readonly RectTransform bounds, table;
    readonly TMP_Text grammar;
    readonly TMP_Text[][] rows;
    VoiceAirline[] airlines;
    bool spokenChinese;
    string uiLocale = "en";
    int page;
    public bool IsOpen => popup.alpha > 0;

    internal VoiceReference(OfficialVoiceUi ui, JObject fields)
    {
        this.ui = ui;
        popup = ui.Field<CanvasGroup>(fields, "HintCanvasGroup");
        bounds = (RectTransform)popup.transform;
        bounds.localScale = Vector3.one * 1.08f; // 80% of the previous 1.35 scale.
        bounds.anchorMin = bounds.anchorMax = Vector2.zero;
        bounds.pivot = new Vector2(1, 0);
        bounds.anchoredPosition = new Vector2(-10, 0);
        var paper = bounds.GetComponent<Image>();
        if (paper != null) paper.color = new Color(.13f, .14f, .15f, .80f);
        table = ui.Field<RectTransform>(fields, "CallSignHintRoot");
        grammar = ui.Field<TMP_Text>(fields, "GrammarHintText");
        var group = ui.Field<CanvasGroup>(fields, "CallSignHintCg");
        group.alpha = 1;
        group.blocksRaycasts = false;
        popup.blocksRaycasts = false;
        var template = table.GetChild(0).gameObject;
        rows = new TMP_Text[PageSize + 1][];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = i == 0 ? template : UnityEngine.Object.Instantiate(template, table, false);
            rows[i] = row.GetComponentsInChildren<TMP_Text>(true);
            foreach (var label in rows[i])
            {
                // Size the cell to the authored text, keeping the type size stable across pages.
                label.enableAutoSizing = false;
                label.enableWordWrapping = false;
            }
        }
        var code = ui.Field<Image>(fields, "CallSignHintImg");
        var syntax = ui.Field<Image>(fields, "GrammarHintImg");
        DrawReferenceButton(code, true);
        DrawReferenceButton(syntax, false);
        var codesInput = code.gameObject.AddComponent<VoiceReferenceInput>();
        codesInput.Enter = OpenAirlines;
        codesInput.Exit = Hide;
        codesInput.Click = () => ChangePage(1);
        codesInput.Scroll = delta => { if (delta != 0) ChangePage(delta < 0 ? 1 : -1); };
        var syntaxInput = syntax.gameObject.AddComponent<VoiceReferenceInput>();
        syntaxInput.Enter = () => Show(false);
        syntaxInput.Exit = Hide;
        syntaxInput.Click = () => Show(false);
        Hide();
    }

    static void DrawReferenceButton(Image button, bool tableIcon)
    {
        var rect = button.rectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
        rect.sizeDelta = new Vector2(50, 50);
        rect.anchoredPosition = new Vector2(tableIcon ? 0 : 58, 0);
        button.sprite = null;
        button.type = Image.Type.Simple;
        var charcoal = new Color(.18f, .19f, .20f, .96f);
        button.color = charcoal;
        button.raycastTarget = true;

        Image Mark(string name, float x, float y, float w, float h, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(rect, false);
            var image = go.GetComponent<Image>();
            image.rectTransform.anchoredPosition = new Vector2(x, y);
            image.rectTransform.sizeDelta = new Vector2(w, h);
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        if (tableIcon)
        {
            Mark("Table", 0, 0, 30, 24, Color.white);
            Mark("Cells", 0, -2, 26, 16, charcoal);
            Mark("Columns", -4, -2, 2, 16, Color.white);
            Mark("Rows", 0, -2, 26, 2, Color.white);
        }
        else
        {
            Mark("Tail", -7, -8, 9, 9, Color.white).rectTransform.localRotation = Quaternion.Euler(0, 0, 45);
            Mark("Speech", 0, 2, 30, 21, Color.white);
            Mark("Line1", 0, 5, 20, 2, charcoal);
            Mark("Line2", -3, -1, 14, 2, charcoal);
        }
    }

    internal void SetLanguage(string locale, bool speechZh)
    {
        uiLocale = VoiceModLocalization.NormalizeLocale(locale);
        spokenChinese = speechZh;
        airlines = Game.VoiceModeState.Airport.Airlines;
        page = 0;
        var keys = new[] { "HT_AirlineName", "HT_Code", "HT_Telephony", "HT_Pronounce" };
        for (int i = 0; i < keys.Length; i++) rows[0][i].text = ui.Localized(keys[i], uiLocale);
        FitAirlineColumns();
        // Display the grammar shipped with the original voice mode, including alternative word orders.
        string file = "grammar/MiniAirwaysVoiceControlGrammar" + (speechZh ? "CN" : "EN") + ".csr";
        using var reader = new StreamReader(OfficialVoiceUi.OpenAsset(file));
        var patterns = reader.ReadToEnd().Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("{AIRCRAFT}", StringComparison.Ordinal)).ToArray();
        string text = string.Join("\n", patterns);
        foreach (var field in new[] { ("AIRCRAFT", "HT_FlightNumber"), ("RUNWAY", "HT_Runway"), ("HEADING", "HT_Heading"), ("WAYPOINT_N", "HT_WaypointN"), ("WAYPOINT_D", "HT_WaypointD") })
            text = text.Replace("{" + field.Item1 + "}", "[" + ui.Localized(field.Item2, uiLocale) + "]");
        grammar.text = text;
        grammar.enableWordWrapping = true;
        grammar.alpha = 1f;
        grammar.enableAutoSizing = false;
        grammar.fontSize = rows[1][0].fontSize;
        grammar.alignment = TextAlignmentOptions.MidlineLeft;
        // TMP measures the localized placeholders and alternative phrases in the actual font.
        float width = Mathf.Clamp(Mathf.Ceil(grammar.GetPreferredValues(text, Mathf.Infinity, Mathf.Infinity).x) + 12, 100, 800);
        float height = Mathf.Ceil(grammar.GetPreferredValues(text, width, Mathf.Infinity).y) + 12;
        grammar.rectTransform.sizeDelta = new Vector2(width, height);
        FillRows();
    }

    void OpenAirlines()
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Include(string callsign)
        {
            if (callsign != null && callsign.Length >= 4) active.Add(VoiceAirlines.CarrierCode(callsign));
        }
        if (AircraftManager.Instance != null)
            foreach (var flight in AircraftManager.GetAircraft())
                if (flight != null) Include(flight.callsign);
        foreach (var departure in Plugin.Aprons.CurrentEntries) Include(departure.Callsign);

        // Keep pagination stable while the player reads. Refresh on the next hover.
        airlines = Game.VoiceModeState.Airport.Airlines.OrderByDescending(a => active.Contains(a.Code))
            .ThenBy(a => a.Code, StringComparer.Ordinal).ToArray();
        page = 0;
        FillRows();
        Show(true);
    }

    void ChangePage(int delta)
    {
        int count = (airlines.Length + PageSize - 1) / PageSize;
        page = (page + count + delta) % count;
        FillRows();
        Show(true);
    }

    void FillRows()
    {
        for (int i = 0; i < PageSize; i++)
        {
            int index = page * PageSize + i;
            var fields = rows[i + 1];
            fields[0].transform.parent.gameObject.SetActive(index < airlines.Length);
            if (index >= airlines.Length) continue;
            var cells = AirlineCells(airlines[index]);
            for (int column = 0; column < cells.Length; column++)
                fields[column].text = cells[column];
        }
    }

    string[] AirlineCells(VoiceAirline airline)
    {
        string spoken = airline.Spoken(spokenChinese);
        string pronunciation = spokenChinese
            ? string.Join(" ", PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(spoken)).Select(s => s.Substring(1, s.Length - 2)))
            : airline.EnglishPronunciation;
        string displayName = UiLocalizationHelper.ShapeIfArabic(
            VoiceModLocalization.GetAirlineDisplayName(airline, uiLocale), uiLocale);
        return new[] { displayName, airline.Code, spoken, pronunciation };
    }

    void FitAirlineColumns()
    {
        float Measure(TMP_Text label, string text) =>
            Mathf.Ceil(label.GetPreferredValues(text, Mathf.Infinity, Mathf.Infinity).x) + 8f;

        var widths = rows[0].Select(label => Measure(label, label.text)).ToArray();
        foreach (var airline in airlines)
        {
            var cells = AirlineCells(airline);
            for (int i = 0; i < cells.Length; i++)
                widths[i] = Mathf.Max(widths[i], Measure(rows[1][i], cells[i]));
        }

        table.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, widths.Sum());
        foreach (var row in rows)
        {
            var dividers = row[0].transform.parent.GetComponentsInChildren<Image>(true);
            float left = 0f;
            for (int i = 0; i < widths.Length; i++)
            {
                row[i].rectTransform.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Left, left, widths[i]);
                left += widths[i];
                if (i < dividers.Length)
                {
                    var line = dividers[i].rectTransform;
                    float thickness = line.rect.width;
                    line.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Left, left - thickness * .5f, thickness);
                }
            }
        }
    }

    void Show(bool codes)
    {
        table.gameObject.SetActive(codes);
        grammar.gameObject.SetActive(!codes);
        int visibleRows = Math.Min(PageSize, airlines.Length - page * PageSize);
        bounds.sizeDelta = codes ? new Vector2(table.rect.width + 10, (visibleRows + 1) * 24 + 14)
            : grammar.rectTransform.sizeDelta + new Vector2(10, 10);
        popup.alpha = 1;
    }

    // Long English grammar lists can reach the center HUD on short windows.
    internal void PositionBelow(Vector2 hudCorner)
    {
        if (!IsOpen) return;
        var dock = (RectTransform)bounds.parent;
        float scale = dock.lossyScale.y;
        if (scale <= 0) return;
        float desiredTop = dock.position.y + bounds.rect.height * bounds.lossyScale.y;
        float left = dock.position.x - (dock.rect.width + 10) * scale - bounds.rect.width * bounds.lossyScale.x;
        float drop = left > hudCorner.x ? 0 : Mathf.Clamp((desiredTop - hudCorner.y) / scale + 10, 0, 232);
        // Below the dock, use the column beside the compass so the rose remains visible.
        bounds.anchoredPosition = new Vector2(drop > 0 ? -142 : -10, -drop);
    }

    internal void Hide() => popup.alpha = 0;
}
