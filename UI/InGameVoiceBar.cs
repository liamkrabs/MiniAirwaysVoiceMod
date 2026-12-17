using System;
using System.Collections.Generic;
using MiniAirwaysVoiceMod.Core;
using MiniAirwaysVoiceMod.Game;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI
{
    public sealed class InGameVoiceBar
    {
        private readonly VoiceModConfig _config;
        private readonly VoiceSession _session;
        private readonly ApronCallsignRegistry _aprons;
        private Canvas _host;
        private RectTransform _root, _departureStrip;
        private readonly Vector3[] _corners = new Vector3[4];
        private RectTransform _panel;
        private Image _background;
        private bool _inPractice;
        private const float FlightOpacity = .78f;
        private TMP_Text _heard, _status, _departures;
        private Image _meter, _fill;
        private string _lastFeedback;
        private float _feedbackAt;
        private string _layoutTranscript, _apronLocale;
        private IReadOnlyList<ApronEntry> _lastAprons;
        private bool _layoutRecording;
        private string _idleLabel, _idleLocale;
        private bool _idleBeginner;
        private KeyCode _idleKey;

        public InGameVoiceBar(VoiceModConfig config, VoiceSession session, ApronCallsignRegistry aprons)
        {
            _config = config;
            _session = session;
            _aprons = aprons;
        }

        private static Camera UiCamera(Canvas canvas) => canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera ?? Camera.main;
        internal float Height => _panel != null ? _panel.rect.height * _panel.localScale.y : 92f;
        internal void PositionInPractice(float top)
        {
            _panel.anchoredPosition = new Vector2(0, -top);
        }
        internal Vector2 BottomRightOnScreen => _root == null ? Vector2.zero : RectTransformUtility.WorldToScreenPoint(
            UiCamera(_host), _panel.TransformPoint(new Vector3(_panel.rect.xMax, _panel.rect.yMin)));

        public void PushCommandFeedback(bool ok, string text)
        {
            _lastFeedback = text;
            _feedbackAt = Time.realtimeSinceStartup;
        }

        public void Dispose()
        {
            if (_root != null)
            {
                _root.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(_root.gameObject);
            }
            _root = null;
            _host = null;
            _lastFeedback = null;
            _layoutTranscript = null;
            _lastAprons = null;
        }

        // Move the same live controls between the practice page and the flight HUD.
        internal void Attach(GameObject details, TMP_Text heard, Image mic)
        {
            if (_root != null) return;
            _host = (LevelManager.Instance?.airportText?.canvas ?? details.GetComponentInParent<Canvas>(true)).rootCanvas;
            _root = new GameObject("MiniAirwaysVoiceMod.FlightReadout", typeof(RectTransform)).GetComponent<RectTransform>();
            _root.SetParent(_host.transform, false);
            _root.SetAsFirstSibling(); // Native dialogs and menus draw after the flight HUD.
            _root.anchorMin = _root.anchorMax = _root.pivot = new Vector2(.5f, .5f);
            FitToHost();

            _background = Box(_root, "Readout", new Color(.13f, .14f, .15f, FlightOpacity));
            _panel = _background.rectTransform;
            _panel.anchorMin = _panel.anchorMax = new Vector2(.5f, .74f);
            _panel.pivot = new Vector2(.5f, 1);
            _panel.sizeDelta = new Vector2(540, 86);

            mic.rectTransform.SetParent(_panel, false);
            TopLeft(mic.rectTransform, 12, 12, 30, 34);
            mic.preserveAspect = true;
            var detailRect = (RectTransform)details.transform;
            detailRect.SetParent(_panel, false);
            TopLeft(detailRect, 54, 4, 480, 52);
            foreach (Transform col in detailRect)
            {
                var cell = col.GetComponent<Image>();
                if (cell != null)
                {
                    cell.color = new Color(1, 1, 1, .065f);
                    cell.rectTransform.offsetMin = new Vector2(1, 0);
                    cell.rectTransform.offsetMax = new Vector2(-1, 0);
                }
                var labels = col.GetComponentsInChildren<TMP_Text>(true);
                for (int i = 0; i < labels.Length; ++i)
                {
                    labels[i].color = i == 0 ? new Color(.84f,.84f,.84f) : Color.white;
                    labels[i].alignment = TextAlignmentOptions.MidlineLeft;
                    labels[i].enableWordWrapping = false;
                    labels[i].rectTransform.anchorMin = new Vector2(0, i == 0 ? .54f : 0);
                    labels[i].rectTransform.anchorMax = new Vector2(1, i == 0 ? 1 : .54f);
                    labels[i].rectTransform.offsetMin = new Vector2(9, 0);
                    labels[i].rectTransform.offsetMax = new Vector2(-6, 0);
                    labels[i].fontSizeMax = i == 0 ? 16 : 22;
                    labels[i].raycastTarget = false;
                }
            }

            _heard = heard;
            _heard.rectTransform.SetParent(_panel, false);
            _heard.enableAutoSizing = false;
            _heard.fontSize = 16;
            _heard.color = Color.white;
            _heard.alignment = TextAlignmentOptions.MidlineLeft;
            _heard.overflowMode = TextOverflowModes.Ellipsis;
            TopLeft(_heard.rectTransform, 12, 59, 516, 39);
            var font = heard.font;
            _status = UiLocalizationHelper.CreateTmpLabel(_panel, "RadioStatus", "", 17, Color.white, TextAlignmentOptions.MidlineLeft, font);
            _status.enableWordWrapping = false;
            _status.overflowMode = TextOverflowModes.Ellipsis;
            _departureStrip = Box(_root, "ApronReadout", new Color(.13f, .14f, .15f, FlightOpacity)).rectTransform;
            _departureStrip.pivot = new Vector2(.5f, 1);
            _departures = UiLocalizationHelper.CreateTmpLabel(_departureStrip, "WaitingFlights", "", 16, new Color(.92f,.92f,.92f), TextAlignmentOptions.Center, font);
            var textRect = _departures.rectTransform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(8, 0);
            textRect.offsetMax = new Vector2(-8, 0);
            _departures.enableWordWrapping = false;
            _departures.overflowMode = TextOverflowModes.Ellipsis;
            _meter = Box(_panel, "InputLevel", new Color(.42f,.42f,.42f));
            _fill = Box(_meter.transform, "Level", Color.white);
            VoiceFontCoverage.Attach(_root.gameObject);
            foreach (var graphic in _root.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        }

        internal void SetPracticePage(RectTransform page)
        {
            _inPractice = page != null;
            _root.SetParent(_inPractice ? page : _host.transform, false);
            _root.anchorMin = _inPractice ? Vector2.zero : new Vector2(.5f, .5f);
            _root.anchorMax = _inPractice ? Vector2.one : _root.anchorMin;
            _root.anchoredPosition = Vector2.zero;
            _root.sizeDelta = Vector2.zero;
            _root.localScale = Vector3.one;
            _panel.localScale = _inPractice ? Vector3.one * 1.2f : Vector3.one;
            _panel.anchorMin = _panel.anchorMax = new Vector2(.5f, _inPractice ? 1f : .74f);
            _panel.pivot = new Vector2(.5f, 1);
            _panel.anchoredPosition = _inPractice ? new Vector2(0, -VoiceFlightUi.ReadoutTop) : Vector2.zero;
            _background.color = new Color(.13f, .14f, .15f, _inPractice ? 1f : FlightOpacity);
            if (_inPractice) _root.SetAsLastSibling();
            else { _root.SetAsFirstSibling(); FitToHost(); }
            _departureStrip.gameObject.SetActive(false);
        }

        private static Image Box(Transform parent, string name, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        private static void TopLeft(RectTransform rect, float x, float y, float width, float height)
        {
            rect.localScale = Vector3.one;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        public void Update(bool visible = true)
        {
            if (_root == null) return;
            if (_root.gameObject.activeSelf != visible) _root.gameObject.SetActive(visible);
            if (!visible) return;
            if (!_inPractice) FitToHost();
            var phase = _session.CurrentPhase;
            long now = (long)(System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            long elapsed = Math.Max(0, now - _session.PhaseStartedTickMs);
            if (phase >= VoicePhase.Sent && phase <= VoicePhase.Error && elapsed > 4500) phase = VoicePhase.Idle;
            bool recording = phase == VoicePhase.Recording;
            bool settled = phase == VoicePhase.Idle || phase == VoicePhase.Sent || phase == VoicePhase.Rejected || phase == VoicePhase.Error;
            string status = settled && !string.IsNullOrEmpty(_lastFeedback) && _lastFeedback != _heard.text && Time.realtimeSinceStartup - _feedbackAt < 4.5f
                ? _lastFeedback : FormatPhase(phase, elapsed);
            if (_session.ActiveJobCount > 1) status += "  ×" + _session.ActiveJobCount;
            if (_status.text != status) _status.text = status;

            var aprons = _aprons.CurrentEntries;
            bool occupied = aprons.Count > 0;
            if (occupied && (!ReferenceEquals(_lastAprons, aprons) || _apronLocale != UiLocalizationHelper.Locale))
            {
                var items = new List<string>();
                foreach (var entry in aprons)
                {
                    items.Add($"[{entry.SlotNumber}] {entry.Callsign}");
                    if (items.Count == 5) break;
                }
                _departures.text = UiLocalizationHelper.L("DepStrip") + string.Join("   ", items);
            }
            bool showDepartures = !_inPractice && occupied && PositionBelowAprons();
            if (_departureStrip.gameObject.activeSelf != showDepartures) _departureStrip.gameObject.SetActive(showDepartures);
            _lastAprons = aprons;
            _apronLocale = UiLocalizationHelper.Locale;

            string transcript = _heard.text ?? "";
            if (_layoutTranscript != transcript || _layoutRecording != recording)
            {
                _layoutTranscript = transcript;
                _layoutRecording = recording;
                bool hasHeard = transcript.Length > 0;
                _heard.gameObject.SetActive(hasHeard);
                float row = 59;
                if (hasHeard)
                {
                    float height = Mathf.Clamp(_heard.GetPreferredValues(transcript, 516, 0).y + 4, 26, 52);
                    TopLeft(_heard.rectTransform, 12, row, 516, height);
                    row += height;
                }
                TopLeft(_status.rectTransform, 12, row, recording ? 432 : 516, 30);
                _meter.gameObject.SetActive(recording);
                TopLeft(_meter.rectTransform, 451, row + 13, 76, 5);
                row += 30;
                _panel.sizeDelta = new Vector2(540, row + 3);
            }
            if (recording)
                TopLeft(_fill.rectTransform, 0, 0, 76 * Mathf.Clamp01(_session.Recorder.CurrentLevel01), 5);
            if (!_inPractice) PositionBelowAirportTitle();
        }

        private void FitToHost()
        {
            var size = ((RectTransform)_host.transform).rect.size;
            if (size.x <= 0 || size.y <= 0) return;
            float scale = Mathf.Sqrt(size.x / 1920f * size.y / 1080f);
            if (_root.localScale.x != scale) _root.localScale = Vector3.one * scale;
            if (_root.sizeDelta != size / scale) _root.sizeDelta = size / scale;
        }

        private bool PositionBelowAprons()
        {
            var manager = TakeoffTaskManager.Instance;
            if (manager == null || manager.Aprons == null) return false;
            float left = float.PositiveInfinity, right = float.NegativeInfinity, bottom = float.PositiveInfinity;
            foreach (var slot in manager.Aprons)
            {
                if (slot == null || !slot.gameObject.activeInHierarchy || !(slot.transform is RectTransform rect)) continue;
                rect.GetWorldCorners(_corners);
                // The tray and this readout share the native HUD coordinate space.
                foreach (var corner in _corners)
                {
                    Vector3 point = _root.InverseTransformPoint(corner);
                    left = Mathf.Min(left, point.x);
                    right = Mathf.Max(right, point.x);
                    bottom = Mathf.Min(bottom, point.y);
                }
            }
            if (float.IsInfinity(bottom)) return false;
            const float height = 30;
            float width = Mathf.Min(_departures.preferredWidth + 20, _root.rect.width - 12);
            var size = new Vector2(width, height);
            if (_departureStrip.sizeDelta != size) _departureStrip.sizeDelta = size;
            float x = Mathf.Clamp((left + right) * .5f, _root.rect.xMin + width * .5f + 4, _root.rect.xMax - width * .5f - 4);
            var at = new Vector2(x, Mathf.Max(bottom - 5, _root.rect.yMin + height + 3));
            if (_departureStrip.anchoredPosition != at) _departureStrip.anchoredPosition = at;
            return true;
        }

        private void PositionBelowAirportTitle()
        {
            float anchor = _root.rect.yMin + _root.rect.height * .74f;
            float top = anchor;
            var title = LevelManager.Instance?.airportText;
            if (title != null && title.isActiveAndEnabled && title.canvas != null && title.canvasRenderer.GetInheritedAlpha() > .02f && title.color.a > .02f)
            {
                Canvas titleCanvas = title.canvas.rootCanvas;
                Camera camera = titleCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : titleCanvas.worldCamera ?? Camera.main;
                Bounds ink = title.textBounds;
                if (ink.size.y > 0)
                {
                    var bottom = RectTransformUtility.WorldToScreenPoint(camera, title.transform.TransformPoint(ink.min));
                    if (bottom.y >= Screen.height * .5f && bottom.y <= Screen.height &&
                        RectTransformUtility.ScreenPointToLocalPointInRectangle(_root, bottom, UiCamera(_host), out Vector2 position))
                        top = Mathf.Min(top, position.y - 12);
                }
            }
            var at = new Vector2(0, Mathf.Min(0, top - anchor));
            if (_panel.anchoredPosition != at) _panel.anchoredPosition = at;
        }

        private string FormatPhase(VoicePhase phase, long phaseElapsedMs)
        {
            switch (phase)
            {
                case VoicePhase.Recording:
                    return UiLocalizationHelper.L("PhaseRecording");
                case VoicePhase.Processing:
                    return UiLocalizationHelper.L("PhaseProcessing");
                case VoicePhase.WaitingApi:
                    return UiLocalizationHelper.L("PhaseWaitingApi", phaseElapsedMs / 1000.0);
                case VoicePhase.LocalRecognizing:
                    return UiLocalizationHelper.L("PhaseLocalAsr", phaseElapsedMs / 1000.0);
                case VoicePhase.WaitingOrder:
                    return UiLocalizationHelper.L("PhaseWaitingOrder", phaseElapsedMs / 1000.0);
                case VoicePhase.Sent:
                    return UiLocalizationHelper.L("PhaseSent", _session.LastElapsedMs / 1000.0);
                case VoicePhase.Rejected:
                    return UiLocalizationHelper.L("PhaseRejected");
                case VoicePhase.Error:
                    return string.IsNullOrEmpty(_session.LastErrorDetail)
                        ? UiLocalizationHelper.L("PhaseError")
                        : _session.LastErrorDetail;
                case VoicePhase.ConfigNeeded:
                    return UiLocalizationHelper.L("PhaseConfigNeeded");
                case VoicePhase.QueueFull:
                    return UiLocalizationHelper.L("PhaseQueueFull");
                default:
                    var key = _config.PttKey.Value;
                    bool beginner = _config.BeginnerMode.Value;
                    string locale = UiLocalizationHelper.Locale;
                    if (_idleLabel == null || key != _idleKey || beginner != _idleBeginner || locale != _idleLocale)
                    {
                        _idleKey = key;
                        _idleBeginner = beginner;
                        _idleLocale = locale;
                        _idleLabel = UiLocalizationHelper.L("PhaseIdle", key,
                            UiLocalizationHelper.L(beginner ? "ModeBeginner" : "ModeStandard"));
                    }
                    return _idleLabel;
            }
        }
    }
}
