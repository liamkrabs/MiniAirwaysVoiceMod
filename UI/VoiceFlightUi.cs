using System;
using System.Linq;
using MiniAirwaysVoiceMod.Core;
using MiniAirwaysVoiceMod.Grammar;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace MiniAirwaysVoiceMod.UI;

internal sealed class VoiceFlightUi : IDisposable
{
    enum Page { Language, System, Confirm, Info, Tutorial, Flight }
    readonly VoiceSession session;
    readonly InGameVoiceBar readout;
    readonly GameObject canvas;
    readonly OfficialVoiceUi ui;
    readonly GameObject panel, hint, guideBackdrop;
    readonly ManualVoiceDialog manual;
    VoiceInfoVideo infoVideo;
    readonly CanvasGroup[] pages;
    readonly RectTransform guideCard, confirmBody, tutorialBody;
    internal const float ReadoutTop = 150f;
    float CardWidth => guideCard.rect.width;
    float BodyWidth => manual.BodyWidth;
    float GuideInset => (CardWidth - BodyWidth) * .5f;
    readonly TMP_Text airportLanguage;
    TMP_Text speechSupportHint;
    readonly JObject settings, checklist, hud;
    readonly GuideAudio audio;
    readonly VoiceReference reference;
    readonly RunwayLabels runwayLabels;
    CanvasGroup upgradePanel;
    internal readonly VoiceDestinationLabels Destinations;
    readonly GameObject[] ticks = new GameObject[VoiceTutorial.Items.Length];
    readonly TMP_Text[] examples = new TMP_Text[VoiceTutorial.Items.Length];
    readonly TMP_Text[] readings = new TMP_Text[VoiceTutorial.Items.Length];
    readonly Button finish;
    TMP_Text connectionLabel, trainingHint;
    string defaultTrainingHint, lastInputHint, lastAirportTitleHint;

    readonly TMP_Text heard, aircraft, action, target;
    readonly Image mic, confirmMic;
    readonly Sprite listening, idle;
    readonly GameObject quickBar, compass, details, quickTip;
    float tipUntil;
    Page page;
    float checkAt;
    int checkIndex;
    bool[] checkResults;
    MicPermission micPermission;
    const int MicRow = 3;
    bool chinese => UiLocalizationHelper.IsChinese();
    string locale => UiLocalizationHelper.Locale;
    bool speechZh => UiLocalizationHelper.SpokenChinese;
    string displayedLocale;
    bool displayedSpeech;
    internal bool IsGuide => page != Page.Flight;
    internal bool CanPractice => page == Page.Confirm || page == Page.Tutorial;
    internal bool WaitForRelease { get; set; }

    internal VoiceFlightUi(VoiceSession session, InGameVoiceBar readout)
    {
        this.session = session;
        this.readout = readout;
        ui = new OfficialVoiceUi();
        canvas = new GameObject("MiniAirwaysVoiceMod.OfficialVoiceCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        try
        {
            var overlay = canvas.GetComponent<Canvas>();
            overlay.renderMode = RenderMode.ScreenSpaceOverlay;
            overlay.sortingOrder = 80;
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(2560, 1440);
            scaler.matchWidthOrHeight = .5f;

            // VoiceController stores references to the original pages and HUD.
            // Managed behavior belongs to this adapter on the Mono Mod branch.
            ui.Build("VoiceController", canvas.transform);
            manual = new ManualVoiceDialog(canvas.transform);
            guideBackdrop = manual.Root;
            guideCard = manual.Card;
            panel = guideCard.gameObject;
            var importedPages = ui.Build("VOPanel", canvas.transform);
            hint = ui.Build("VOHint", canvas.transform);
            var swap = Script("VOPageSwap");
            pages = new[] { "Language", "System", "Confirm", "Info", "Tutorial" }
                .Select(name => ui.Field<CanvasGroup>(swap, name)).ToArray();
            foreach (var group in pages)
            {
                group.transform.SetParent(guideCard, false);
                group.transform.Find("Title").gameObject.SetActive(false);
            }
            Object.Destroy(importedPages);
            UseManualFooter(Page.Language, ui.Script("VOLanguage"), "EnButton", "ChButton");
            UseManualFooter(Page.System, Script("VOCheckList"), "extLinkButton");
            UseManualFooter(Page.Confirm, Script("VOSettings"), "playBtn", "nextPageBtn");
            UseManualFooter(Page.Info, Script("VOInfo"), "nextPageButton");
            UseManualFooter(Page.Tutorial, Script("VOTutorial"), "nextPageBtn", "openSpeechTrainingBtn");
            var lang = ui.Script("VOLanguage");
            var chineseButton = Bind(lang, "ChButton", () => SelectLanguage(true));
            chineseButton.interactable = !Game.VoiceModeState.EnglishOnly;
            if (!chineseButton.interactable)
            {
                var disabled = chineseButton.GetComponent<CanvasGroup>() ?? chineseButton.gameObject.AddComponent<CanvasGroup>();
                disabled.alpha = .42f;
                disabled.interactable = disabled.blocksRaycasts = false;
            }
            Bind(lang, "EnButton", () => SelectLanguage(false)).interactable = true;
            airportLanguage = ui.Field<GameObject>(lang, "cnOnlyHintObj").GetComponentInChildren<TMP_Text>(true);
            airportLanguage.gameObject.SetActive(true);
            speechSupportHint = Object.Instantiate(airportLanguage, pages[(int)Page.Language].transform, false);
            speechSupportHint.name = "SpeechSupportHint";
            speechSupportHint.gameObject.SetActive(true);
            checklist = Script("VOCheckList");
            Bind(checklist, "extLinkButton", () => Show(Page.Confirm));
            settings = Script("VOSettings");
            ui.Field<TMP_Text>(settings, "TargetText").richText = false;
            Bind(settings, "nextPageBtn", () => Show(Page.Info));
            Bind(settings, "playBtn", () => Show(Page.Flight)).interactable = true;
            var link = pages[(int)Page.Confirm].transform.Find("Content/Text2").GetComponent<TMP_Text>();
            link.raycastTarget = true;
            link.gameObject.AddComponent<Button>().onClick.AddListener(NativeOptionsInjector.OpenDuringFlight);
            if (Application.platform == RuntimePlatform.OSXPlayer)
            {
                var source = ui.Field<Button>(settings, "nextPageBtn");
                var toggle = Object.Instantiate(source, pages[(int)Page.Confirm].transform);
                toggle.name = "BluetoothMicrophone";
                toggle.onClick = new Button.ButtonClickedEvent();
                var rect = (RectTransform)toggle.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(.5f, 0);
                rect.pivot = new Vector2(.5f, 0);
                rect.anchoredPosition = new Vector2(0, 100);
                rect.sizeDelta = new Vector2(700, 60);
                connectionLabel = toggle.GetComponentInChildren<TMP_Text>(true);
                toggle.onClick.AddListener(() => {
                    session.Recorder.SetKeepInputOpen(!session.Recorder.KeepInputOpen);
                    RefreshConnectionLabel();
                });
            }
            Bind(Script("VOInfo"), "nextPageButton", () => Show(Page.Tutorial));
            var tutorial = Script("VOTutorial");
            finish = Bind(tutorial, "nextPageBtn", () => Show(Page.Flight));
            Bind(tutorial, "openSpeechTrainingBtn", NativeOptionsInjector.OpenDuringFlight);
            var fields = new[] { "aircraftTakeoffItem", "aircraftLandingItem", "aircraftFlyHeadingItem", "aircraftToDestinationItem", "aircraftToWaypointItem" };
            for (int i = 0; i < fields.Length; i++)
            {
                int index = i;
                var item = ui.Values(tutorial[fields[i]]);
                ticks[i] = ui.Field<GameObject>(item, "Panel");
                examples[i] = ui.Field<TMP_Text>(item, "Text");
                var sampleButton = Bind(item, "HintButton", () => audio.Play(speechZh, index));
                sampleButton.image.preserveAspect = true;
            }
            hud = Script("VOHint");
            heard = ui.Field<TMP_Text>(hud, "RecogResultText");
            aircraft = ui.Field<TMP_Text>(hud, "AircraftText");
            action = ui.Field<TMP_Text>(hud, "ActionText");
            target = ui.Field<TMP_Text>(hud, "TargetText");
            heard.richText = false;
            foreach (var label in new[] { heard, aircraft, action, target }) label.alpha = 1f;
            quickBar = hint.transform.Find("Hint").gameObject;
            quickTip = ui.Field<GameObject>(hud, "HIntEmphasisier");
            var barRect = (RectTransform)quickBar.transform;
            barRect.anchorMin = barRect.anchorMax = barRect.pivot = new Vector2(1, 0);
            barRect.sizeDelta = new Vector2(108, 50);
            barRect.anchoredPosition = new Vector2(-18, 268);
            var tipRect = (RectTransform)quickTip.transform;
            tipRect.anchorMin = tipRect.anchorMax = new Vector2(0, .5f);
            tipRect.pivot = new Vector2(1, .5f);
            tipRect.anchoredPosition = new Vector2(-12, 0);
            compass = hint.transform.Find("Compass").gameObject;
            var rose = compass.GetComponent<Image>();
            rose.type = Image.Type.Simple;
            rose.preserveAspect = true;
            rose.rectTransform.sizeDelta = new Vector2(240, 240 * rose.sprite.rect.height / rose.sprite.rect.width);
            rose.rectTransform.anchoredPosition = new Vector2(-30, 36);
            details = hint.transform.Find("Det").gameObject;
            mic = ui.Field<Image>(hud, "VoStatusImg");
            confirmMic = ui.Field<Image>(settings, "VoStatusImg");
            listening = ui.Get<Sprite>(hud["T"]);
            idle = ui.Get<Sprite>(hud["F"]);
            mic.preserveAspect = confirmMic.preserveAspect = true;
            var guideSource = ui.Field<AudioSource>(hud, "HintAudioSource");
            guideSource.transform.SetParent(canvas.transform, false);
            audio = new GuideAudio(guideSource);
            // Only the two quick-access icons may intercept the flight map.
            foreach (var g in hint.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
            reference = new VoiceReference(ui, hud);
            // The guide and readout are foreground UI. Map labels belong below
            // stock menus, even when those menus are fading in or out.
            var map = new GameObject("VoiceMapLabels", typeof(RectTransform), typeof(Canvas));
            var mapRect = (RectTransform)map.transform;
            mapRect.SetParent(canvas.transform, false);
            mapRect.anchorMin = Vector2.zero;
            mapRect.anchorMax = Vector2.one;
            mapRect.offsetMin = mapRect.offsetMax = Vector2.zero;
            var mapCanvas = map.GetComponent<Canvas>();
            mapCanvas.overrideSorting = true;
            mapCanvas.sortingOrder = 0;
            runwayLabels = new RunwayLabels(mapRect);
            Destinations = new VoiceDestinationLabels(mapRect);
            confirmBody = (RectTransform)pages[(int)Page.Confirm].transform.Find("Content");
            tutorialBody = new GameObject("PracticeContent", typeof(RectTransform)).GetComponent<RectTransform>();
            tutorialBody.SetParent(pages[(int)Page.Tutorial].transform, false);
            ArrangeGuide();
            VoiceFontCoverage.Attach(canvas);
            SetLanguageText();
            Show(Page.Language);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static void Place(Transform item, float x, float y, float width, float height)
    {
        var rect = (RectTransform)item;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }

    void UseManualFooter(Page page, JObject fields, string primary, string secondary = null)
    {
        var footer = manual.AddFooter(pages[(int)page].transform, secondary != null);
        ui.UseButton(fields, primary, footer.Find("Next").GetComponent<Button>());
        if (secondary != null) ui.UseButton(fields, secondary, footer.Find("Prev").GetComponent<Button>());
    }

    void RefreshTitle() => manual.SetTitle(pages[(int)page].transform.Find("Title").GetComponent<TMP_Text>().text);

    void ArrangeGuide()
    {
        var language = ui.Script("VOLanguage");
        float middle = guideCard.rect.height * .5f;
        Place(airportLanguage.transform, GuideInset, middle - 108, BodyWidth, 68);
        airportLanguage.fontSize = 36;
        airportLanguage.enableAutoSizing = true;
        airportLanguage.fontSizeMin = 22;
        airportLanguage.fontSizeMax = 36;
        airportLanguage.alignment = TextAlignmentOptions.Center;
        Place(ui.Field<Button>(language, "ChButton").transform.parent, 0, middle - 12, CardWidth, 90);
        Place(ui.Field<Button>(language, "ChButton").transform, CardWidth * .5f - 336, 0, 320, 62);
        Place(ui.Field<Button>(language, "EnButton").transform, CardWidth * .5f + 16, 0, 320, 62);
        Place(speechSupportHint.transform, GuideInset, middle + 92, BodyWidth, 44);
        speechSupportHint.fontSize = 24;
        speechSupportHint.enableAutoSizing = true;
        speechSupportHint.fontSizeMin = 18;
        speechSupportHint.fontSizeMax = 24;
        speechSupportHint.color = new Color(0.80f, 0.82f, 0.85f, 1f);
        speechSupportHint.alignment = TextAlignmentOptions.Center;

        var system = pages[(int)Page.System].transform;
        var checks = system.Find("List");
        Place(checks, GuideInset, middle - 288, BodyWidth, 0);
        checks.GetComponent<VerticalLayoutGroup>().spacing = 14;
        Place(system.Find("Error"), GuideInset, middle + 235, BodyWidth, 90);

        Place(confirmBody, GuideInset, 300, BodyWidth, 280);
        Place(confirmBody.Find("Text2"), 0, 84, BodyWidth, 62);
        Place(confirmBody.Find("Text3"), 0, 168, BodyWidth, 100);
        foreach (var label in confirmBody.GetComponentsInChildren<TMP_Text>(true))
            label.alignment = TextAlignmentOptions.Center;
        CenterConfirmDeviceRow();
        if (connectionLabel != null)
        {
            var toggle = (RectTransform)connectionLabel.GetComponentInParent<Button>(true).transform;
            toggle.anchorMin = toggle.anchorMax = toggle.pivot = Vector2.zero;
            toggle.anchoredPosition = new Vector2(GuideInset, 34);
            toggle.sizeDelta = new Vector2(BodyWidth - 416, 44);
        }

        var info = pages[(int)Page.Info].transform;
        var description = manual.Description;
        description.transform.SetParent(info, false);
        ui.UseText(Script("VOInfo"), "infoText", description);
        description.alignment = TextAlignmentOptions.MidlineLeft;
        description.enableAutoSizing = true;
        description.fontSizeMin = 21;
        description.fontSizeMax = 28;
        description.lineSpacing = 4;
        description.paragraphSpacing = 14f;
        var intro = Object.Instantiate(manual.Heading, info, false);
        intro.name = "InfoIntroduction";
        intro.alignment = TextAlignmentOptions.Center;
        intro.enableAutoSizing = true;
        intro.fontSizeMin = 21;
        intro.fontSizeMax = 28;
        infoVideo = info.gameObject.AddComponent<VoiceInfoVideo>();
        infoVideo.Initialize(intro, description, ManualVoiceDialog.VideoSlotSize);

        var tutorial = pages[(int)Page.Tutorial].transform;
        tutorial.Find("ReadHint").gameObject.SetActive(false);
        trainingHint = manual.Heading;
        var list = tutorial.Find("List");
        trainingHint.transform.SetParent(tutorialBody, false);
        list.SetParent(tutorialBody, false);
        Place(tutorialBody, GuideInset, 228, BodyWidth, 384);
        Place(trainingHint.transform, 0, 0, BodyWidth, 64);
        trainingHint.alignment = TextAlignmentOptions.Center;
        trainingHint.fontSizeMax = 25;
        list.GetComponent<VerticalLayoutGroup>().spacing = 16;
        for (int i = 0; i < examples.Length; i++)
        {
            var example = examples[i];
            var row = example.transform.parent;
            // The original row put the icons to the left of its bounds.
            Place(row.Find("VOButton"), 0, 5, 40, 40);
            Place(row.Find("CheckBoarder"), 55, 8, 34, 34);
            Place(example.transform, 108, 0, BodyWidth - 108, 40);
            example.alignment = TextAlignmentOptions.MidlineLeft;
            example.fontSizeMax = 32;
            example.fontSize = 32;
            var reading = readings[i] = Object.Instantiate(example, row, false);
            reading.name = "SpokenExample";
            reading.enableAutoSizing = false;
            reading.enableWordWrapping = true;
            reading.fontSize = 25;
            reading.color = new Color(.86f, .87f, .89f);
            reading.raycastTarget = false;
            Place(reading.transform, 108, 40, BodyWidth - 108, 34);
        }
        tutorial.Find("TrainHint").gameObject.SetActive(false);
    }

    void FitGuide()
    {
        var available = ((RectTransform)canvas.transform).rect.size;
        if (available.x <= 0 || available.y <= 0) return;
        var reference = ManualVoiceDialog.ReferenceSize;
        float scale = Mathf.Min(available.x / reference.x, available.y / reference.y);
        if (scale > 0 && !Mathf.Approximately(guideCard.localScale.x, scale))
            guideCard.localScale = Vector3.one * scale;
        if (CanPractice)
        {
            bool confirm = page == Page.Confirm;
            var body = confirm ? confirmBody : tutorialBody;
            float gap = confirm ? 96 : 64;
            float top = ReadoutTop;
            if (confirm)
            {
                float bottom = guideCard.rect.height - (connectionLabel != null ? 100f : 0f);
                float groupHeight = readout.Height + gap + body.rect.height;
                top = Mathf.Max(manual.TitleHeight + 24f, (manual.TitleHeight + bottom - groupHeight) * .5f);
            }
            readout.PositionInPractice(top);
            body.anchoredPosition = new Vector2(GuideInset, -(top + readout.Height + gap));
        }
    }

    JObject Script(string type) => ui.Script("VoiceControl." + type);
    string L(string key) => ui.Localized(key, locale);
    string Tr(string zh, string en) => chinese ? zh : en;
    static void SetGroup(CanvasGroup group, bool on)
    {
        group.alpha = on ? 1 : 0;
        group.interactable = on;
        group.blocksRaycasts = on;
    }
    Button Bind(JObject script, string field, Action callback)
    {
        var button = ui.Field<Button>(script, field);
        button.onClick.AddListener(() => callback());
        return button;
    }
    void Set(JObject script, string field, string value) => ui.Field<TMP_Text>(script, field).text = value;
    void Label(JObject script, string field, string value) => ui.Field<Button>(script, field).GetComponentInChildren<TMP_Text>(true).text = value;

    void CenterConfirmDeviceRow()
    {
        var labelTf = confirmBody.Find("Text1");
        var deviceTf = confirmBody.Find("IpText");
        if (labelTf == null || deviceTf == null) return;
        var labelTxt = labelTf.GetComponent<TMP_Text>();
        var deviceTxt = deviceTf.GetComponent<TMP_Text>();
        labelTxt.enableWordWrapping = false;
        deviceTxt.enableWordWrapping = false;
        deviceTxt.overflowMode = TextOverflowModes.Ellipsis;
        float w1 = Mathf.Min(Mathf.Ceil(labelTxt.GetPreferredValues(labelTxt.text ?? "", Mathf.Infinity, 56f).x) + 4f, BodyWidth * 0.62f);
        bool cjk = locale == "zh-Hans" || locale == "zh-Hant" || locale == "ja";
        float gap = cjk ? 6f : 12f;
        float w2 = Mathf.Min(Mathf.Ceil(deviceTxt.GetPreferredValues(deviceTxt.text ?? "", Mathf.Infinity, 56f).x) + 4f, Mathf.Max(80f, BodyWidth - 24f - gap - w1));
        float left = Mathf.Max(12f, (BodyWidth - (w1 + gap + w2)) * 0.5f);
        if (locale == "ar")
        {
            Place(deviceTf, left, 0, w2, 56);
            Place(labelTf, left + w2 + gap, 0, w1, 56);
            deviceTxt.alignment = TextAlignmentOptions.MidlineRight;
            labelTxt.alignment = TextAlignmentOptions.MidlineLeft;
        }
        else
        {
            Place(labelTf, left, 0, w1, 56);
            Place(deviceTf, left + w1 + gap, 0, w2, 56);
            labelTxt.alignment = TextAlignmentOptions.MidlineLeft;
            deviceTxt.alignment = TextAlignmentOptions.MidlineLeft;
        }
    }

    void SetLanguageText()
    {
        displayedLocale = locale;
        displayedSpeech = speechZh;
        ui.ApplyLocalization(locale);
        var airport = Game.VoiceModeState.Airport;
        var title = pages[(int)Page.Language].transform.Find("Title").GetComponent<TMP_Text>();
        title.text = UiLocalizationHelper.L("TT_SelectLanguage");
        lastAirportTitleHint = UiLocalizationHelper.ResolveRuntimeAirportTitle();
        airportLanguage.text = VoiceModLocalization.FormatAirportRecommendation(airport, locale, lastAirportTitleHint);
        if (locale == "ar") airportLanguage.text = UiLocalizationHelper.ShapeIfArabic(airportLanguage.text, locale);
        speechSupportHint.text = airport.EnglishOnly ? "" : UiLocalizationHelper.L("SpeechSupportHint");
        string ptt = Plugin.ModConfig.PttKey.Value.ToString();
        var confirm = pages[(int)Page.Confirm].transform;
        confirm.Find("Content/Text2").GetComponent<TMP_Text>().text = UiLocalizationHelper.L("ConfirmSettingsLink");
        Set(settings, "LinkText", L("DES_TestVoiceInput").Replace("{KC}", ptt));
        var example = airport.Airlines[0];
        infoVideo.SetLocale(chinese);
        string infoText = L("HT_InfoDesc").Replace("\r\n", "\n").Replace('\r', '\n')
            .Replace("\n\n\n", "\n").Replace("\n\n", "\n").Replace("识别你你希望", "识别你希望");
        string exampleName = VoiceModLocalization.GetAirlineDisplayName(example, locale);
        infoVideo.SetText(infoText.Replace("{Code}", example.Code)
            .Replace("{Name}", UiLocalizationHelper.ShapeIfArabic(exampleName, locale))
            .Replace("{Telephony}", example.Spoken(speechZh)));
        defaultTrainingHint = UiLocalizationHelper.L("TutorialHint", ptt);
        trainingHint.text = defaultTrainingHint;
        RefreshConnectionLabel();
        Label(Script("VOTutorial"), "openSpeechTrainingBtn", UiLocalizationHelper.L("BtnVoiceSettings"));
        Label(settings, "nextPageBtn", UiLocalizationHelper.L("BtnViewTutorial"));
        Label(settings, "playBtn", UiLocalizationHelper.L("BtnStartFlight"));
        for (int i = 0; i < examples.Length; i++)
        {
            var exercise = VoiceTutorial.Items[i];
            examples[i].text = speechZh ? exercise.Chinese : exercise.English;
            var reading = speechZh ? exercise.SpokenChinese : exercise.SpokenEnglish;
            readings[i].text = UiLocalizationHelper.L("ReadAsFmt", reading);
        }
        var list = (RectTransform)examples[0].transform.parent.parent;
        float longest = examples.Concat(readings).Max(label => label.GetPreferredValues(label.text, Mathf.Infinity, Mathf.Infinity).x);
        float listWidth = Mathf.Min(Mathf.Ceil(longest) + 120, BodyWidth);
        Place(list, (BodyWidth - listWidth) * .5f, 94, listWidth, 0);
        for (int i = 0; i < examples.Length; i++)
        {
            float width = listWidth - 108;
            examples[i].rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            float height = Mathf.Max(34, Mathf.Ceil(readings[i].GetPreferredValues(readings[i].text, width, Mathf.Infinity).y) + 3);
            readings[i].rectTransform.sizeDelta = new Vector2(width, height);
            ((RectTransform)examples[i].transform.parent).SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 40 + height);
        }
        quickTip.GetComponentInChildren<TMP_Text>(true).text = L("WS_IcoHint");
        reference.SetLanguage(locale, speechZh);
        CenterConfirmDeviceRow();
        if (IsGuide) RefreshTitle();
    }

    void RefreshConnectionLabel()
    {
        if (connectionLabel != null)
            connectionLabel.text = session.Recorder.KeepInputOpen
                ? UiLocalizationHelper.L("KeepMicOn")
                : UiLocalizationHelper.L("KeepMicOff");
    }

    void SelectLanguage(bool zh)
    {
        if (zh && Game.VoiceModeState.EnglishOnly) return;
        Game.VoiceModeState.SetRadioLanguage(zh ? "zh-CN" : "en-US");
        SetLanguageText();
        Show(Page.System);
        micPermission = MicrophoneAccess.Check(request: true);
        bool configured = VoiceCredentials.TryReadSessionProfile(out var profile);
        bool ready = configured && (profile.Protocol == "local" ? LocalSenseVoiceRecognizer.Instance.IsOfflineReady(profile.Model) : !string.IsNullOrWhiteSpace(profile.Key));
        string[] labels =
        {
            UiLocalizationHelper.L("ChkProfile"),
            UiLocalizationHelper.L("ChkCred"),
            UiLocalizationHelper.L("ChkLang"),
            UiLocalizationHelper.L("ChkMic"),
            UiLocalizationHelper.L("ChkCmd"),
            UiLocalizationHelper.L("ChkCall"),
            UiLocalizationHelper.L("ChkMap"),
            UiLocalizationHelper.L("ChkPrac")
        };
        checkResults = new[] { configured, ready, true, false,
            VoiceTutorial.Items.Length == 5, AirlineCatalog.Entries.Length > 0, LevelManager.Instance != null, examples.All(e => !string.IsNullOrEmpty(e.text)) };
        checkIndex = 0;
        for (int i = 0; i < labels.Length; i++)
        {
            var row = CheckRow(i);
            Set(row, "NameText", labels[i]);
            Set(row, "StateText", L("CL_Pending"));
            ui.Field<Image>(row, "ToggleInner").enabled = false;
        }
        ui.Field<TMP_Text>(checklist, "errorText").gameObject.SetActive(false);
        ui.Field<Button>(checklist, "extLinkButton").gameObject.SetActive(false);
        checkAt = Time.unscaledTime;
    }

    static readonly string[] CheckFields = { "SubProc","TcpLink","Lang","Ip","GsLoad","GsSet","Map","Grammar" };
    JObject CheckRow(int i) => ui.Values(checklist[CheckFields[i]]);

    void Show(Page next)
    {
        session.InvalidateAll(releaseInput: false);
        WaitForRelease = true;
        page = next;
        lastInputHint = null;
        audio.Stop();
        guideBackdrop.SetActive(IsGuide);
        panel.SetActive(IsGuide);
        for (int i = 0; i < pages.Length; i++)
        {
            bool active = i == (int)page;
            pages[i].gameObject.SetActive(active);
            SetGroup(pages[i], active);
        }
        reference.Hide();
        hint.SetActive(!IsGuide);
        quickBar.SetActive(!IsGuide);
        tipUntil = page == Page.Flight ? Time.unscaledTime + 5f : 0f;
        quickTip.SetActive(!IsGuide);
        compass.SetActive(!IsGuide);
        if (CanPractice || !IsGuide)
        {
            readout.Attach(details, heard, mic);
            readout.SetPracticePage(CanPractice ? (RectTransform)pages[(int)page].transform : null);
        }
        // The shared readout shows the mic and recognition result on both practice pages.
        confirmMic.gameObject.SetActive(false);
        heard.text = aircraft.text = action.text = target.text = "";
        finish.interactable = ticks.All(t => t.activeSelf);
        if (IsGuide)
        {
            RefreshTitle();
            FitGuide();
        }
        if (page == Page.Confirm) RefreshDevice();
    }

    void RefreshDevice()
    {
        micPermission = MicrophoneAccess.Check();
        if (micPermission != MicPermission.Authorized)
        {
            Set(settings, "TargetText", MicrophoneAccess.Message(micPermission, locale));
            CenterConfirmDeviceRow();
            return;
        }
        if (AudioRecorder.GetDevices().Length == 0)
        {
            Set(settings, "TargetText", UiLocalizationHelper.L("NoInputListed"));
            CenterConfirmDeviceRow();
            return;
        }
        string device = session.Recorder.ResolveDevice();
        Set(settings, "TargetText", device == null ? UiLocalizationHelper.L("MicDisconnected")
            : device.Length > 0 ? device : UiLocalizationHelper.L("SysDefaultMic"));
        CenterConfirmDeviceRow();
    }

    internal void Tick(bool visible)
    {
        if (canvas.activeSelf != visible)
        {
            canvas.SetActive(visible);
            if (!visible) { reference.Hide(); audio.Stop(); }
            else { SetLanguageText(); if (page == Page.Confirm) RefreshDevice(); }
        }
        var sprite = session.Recorder.IsRecording && session.Recorder.HasFrames ? listening : idle;
        if (mic.sprite != sprite || confirmMic.sprite != sprite || mic.color.a < .4f)
        {
            mic.sprite = confirmMic.sprite = sprite;
            mic.color = confirmMic.color = new Color(1, 1, 1, session.Recorder.IsRecording ? 1f : .55f);
        }
        if (!visible) return;
        if (IsGuide) FitGuide();
        var upgrades = UpgradeManager.Instance;
        if (upgrades != null && upgrades.HasShowingUpgradePanel && upgradePanel == null)
            upgradePanel = HarmonyLib.Traverse.Create(upgrades).Field("canvasgroup").GetValue<CanvasGroup>();
        bool mapVisible = !IsGuide && (upgrades == null || !upgrades.HasShowingUpgradePanel) &&
            (upgradePanel == null || !upgradePanel.gameObject.activeInHierarchy || upgradePanel.alpha <= .001f);
        runwayLabels.Update(mapVisible);
        Destinations.Update(mapVisible);
        if (!IsGuide && Camera.main != null)
        {
            var viewport = Camera.main.rect;
            var corner = new Vector2(viewport.xMax, viewport.yMin);
            var dock = (RectTransform)quickBar.transform;
            var rose = (RectTransform)compass.transform;
            if (dock.anchorMax != corner) dock.anchorMin = dock.anchorMax = corner;
            if (rose.anchorMax != corner) rose.anchorMin = rose.anchorMax = corner;
            if (reference.IsOpen) reference.PositionBelow(readout.BottomRightOnScreen);
        }
        if (displayedLocale != locale || displayedSpeech != speechZh) SetLanguageText();
        else if (page == Page.Language)
        {
            string titleHint = UiLocalizationHelper.ResolveRuntimeAirportTitle();
            if (!string.Equals(titleHint, lastAirportTitleHint, StringComparison.Ordinal))
            {
                lastAirportTitleHint = titleHint;
                string rec = VoiceModLocalization.FormatAirportRecommendation(Game.VoiceModeState.Airport, locale, lastAirportTitleHint);
                airportLanguage.text = locale == "ar" ? UiLocalizationHelper.ShapeIfArabic(rec, locale) : rec;
            }
        }
        if (!IsGuide && quickTip.activeSelf && (Time.unscaledTime >= tipUntil || reference.IsOpen)) quickTip.SetActive(false);
        if (CanPractice && session.Recorder.IsRecording) audio.Stop();
        if (CanPractice)
        {
            string inputHint = null;
            if (session.Recorder.IsRecording)
                inputHint = session.Recorder.HasFrames
                    ? UiLocalizationHelper.L("SpeakNowInput") + Mathf.RoundToInt(session.Recorder.CurrentLevel01 * 100f) + "%"
                    : UiLocalizationHelper.L("ConnectingMic");
            if (lastInputHint != inputHint)
            {
                string key = Plugin.ModConfig.PttKey.Value.ToString();
                Set(settings, "LinkText", inputHint ?? L("DES_TestVoiceInput").Replace("{KC}", key));
                trainingHint.text = inputHint ?? defaultTrainingHint;
                lastInputHint = inputHint;
            }
        }
        if (page == Page.Confirm && micPermission != MicPermission.Authorized && Time.unscaledTime >= checkAt)
        {
            RefreshDevice();
            checkAt = Time.unscaledTime + .5f;
        }
        if (page != Page.System || checkIndex >= CheckFields.Length || Time.unscaledTime < checkAt) return;
        var row = CheckRow(checkIndex);
        if (checkIndex == MicRow)
        {
            micPermission = MicrophoneAccess.Check();
            if (micPermission == MicPermission.Waiting)
            {
                Set(row, "StateText", UiLocalizationHelper.L("MicAwait"));
                var notice = ui.Field<TMP_Text>(checklist, "errorText");
                notice.text = MicrophoneAccess.Message(micPermission, locale);
                notice.gameObject.SetActive(true);
                ui.Field<Button>(checklist, "extLinkButton").gameObject.SetActive(true);
                Label(checklist, "extLinkButton", UiLocalizationHelper.L("BtnContinue"));
                checkAt = Time.unscaledTime + .25f;
                return;
            }
            ui.Field<TMP_Text>(checklist, "errorText").gameObject.SetActive(false);
            ui.Field<Button>(checklist, "extLinkButton").gameObject.SetActive(false);
            checkResults[MicRow] = micPermission == MicPermission.Authorized &&
                AudioRecorder.GetDevices().Length > 0 && session.Recorder.ResolveDevice() != null;
        }
        bool passed = checkResults[checkIndex++];
        Set(row, "StateText", L(passed ? "CL_Succeed" : "CL_Failed"));
        ui.Field<Image>(row, "ToggleInner").enabled = passed;
        checkAt = Time.unscaledTime + .12f;
        if (checkIndex != CheckFields.Length) return;
        if (checkResults.All(ok => ok)) { Show(Page.Confirm); return; }
        var error = ui.Field<TMP_Text>(checklist, "errorText");
        error.text = micPermission != MicPermission.Authorized ? MicrophoneAccess.Message(micPermission, locale) : UiLocalizationHelper.L("CheckAttention");
        error.gameObject.SetActive(true);
        var next = ui.Field<Button>(checklist, "extLinkButton");
        next.gameObject.SetActive(true);
        Label(checklist, "extLinkButton", UiLocalizationHelper.L("BtnContinue"));
    }

    internal void Display(VoiceCommandResult result)
    {
        string feedback = result.Feedback(locale);
        heard.text = feedback;
        aircraft.text = result.Aircraft;
        target.text = !string.IsNullOrEmpty(result.Runway) ? result.Runway : !string.IsNullOrEmpty(result.Heading) ? result.Heading : result.Waypoint;
        switch (result.Kind)
        {
            case VoiceCommandKind.Takeoff: action.text = L("ACT_TakeOff"); break;
            case VoiceCommandKind.Land: action.text = L("ACT_Land"); break;
            case VoiceCommandKind.Heading: action.text = L("ACT_FlyHeading"); break;
            case VoiceCommandKind.Status: action.text = L("ACT_Status"); break;
            case VoiceCommandKind.Waypoint: action.text = L("ACT_ToWaypoint"); break;
            case VoiceCommandKind.Destination: action.text = L("ACT_ToDestination"); break;
            default: action.text = ""; break;
        }
        if (page != Page.Tutorial || !result.Accepted) return;
        int i = Array.FindIndex(VoiceTutorial.Items, example => example.Matches(result, speechZh));
        if (i >= 0) ticks[i].SetActive(true);
        else heard.text = UiLocalizationHelper.L("PromptMismatch") + result.Message;
        finish.interactable = ticks.All(t => t.activeSelf);
    }

    public void Dispose()
    {
        audio?.Dispose();
        ui?.Dispose();
        if (canvas != null) { canvas.SetActive(false); Object.Destroy(canvas); }
    }
}
