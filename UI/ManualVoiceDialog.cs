using System;
using System.Linq;
using ArabicSupport;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ManualModal = UIComponents.Modals.TutorialModal;
using Object = UnityEngine.Object;

namespace MiniAirwaysVoiceMod.UI;

// The PC manual's modal lives in the menu scene. Keep a private, inactive copy for flights.
internal sealed class ManualVoiceDialog
{
    static GameObject template;
    readonly Transform buttons;
    readonly TMP_Text title;
    readonly float titleSize;
    internal readonly float BodyWidth;
    internal readonly float TitleHeight;
    internal static Vector2 ReferenceSize { get; private set; }
    internal static Vector2 VideoSlotSize { get; private set; }
    public readonly GameObject Root;
    public readonly RectTransform Card;
    public readonly TMP_Text Heading, Description;

    internal static void Capture()
    {
        if (template != null) return;
        var source = Object.FindObjectsOfType<ManualModal>(true)
            .FirstOrDefault(m => m.transform.parent?.parent?.name == "Manual_PC");
        if (source == null) return;

        var holder = new GameObject("MiniAirwaysVoiceMod.ManualTemplate");
        holder.SetActive(false);
        Object.DontDestroyOnLoad(holder);
        try
        {
            ReferenceSize = source.GetComponentInParent<Canvas>(true).rootCanvas.GetComponent<CanvasScaler>().referenceResolution;
            var copy = Object.Instantiate(source.gameObject, holder.transform, false);
            copy.SetActive(false);
            // Never enable the manual's video player or its navigation callbacks in a flight.
            Object.DestroyImmediate(copy.GetComponent<ManualModal>());
            var card = copy.transform.Find("Background");
            VideoSlotSize = ((RectTransform)card.Find("Video")).sizeDelta;
            foreach (var name in new[] { "Video", "ButtonGroup/CloseButton" })
                Object.DestroyImmediate(card.Find(name).gameObject);
            foreach (var button in card.GetComponentsInChildren<UIComponents.Modals.ModalButton>(true))
            {
                var go = button.gameObject;
                var colors = button.colors;
                var transition = button.transition;
                Object.DestroyImmediate(button);
                var action = go.AddComponent<Button>();
                action.targetGraphic = go.GetComponent<Image>();
                action.colors = colors;
                action.transition = transition;
            }
            // The manual localizes these as navigation commands. Voice pages provide their own labels.
            foreach (var localize in card.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true))
                Object.DestroyImmediate(localize);
            template = copy;
        }
        catch
        {
            Object.Destroy(holder);
            throw;
        }
    }

    internal ManualVoiceDialog(Transform parent)
    {
        if (template == null) throw new InvalidOperationException("The PC manual dialog was not found in the menu.");
        Root = Object.Instantiate(template, parent, false);
        Root.name = "VoiceGuide.ManualDialog";
        var mask = Root.GetComponent<Image>();
        mask.color = Color.clear;
        mask.raycastTarget = true;
        mask.canvasRenderer.cullTransparentMesh = false;
        var group = Root.GetComponent<CanvasGroup>();
        group.alpha = 1;
        group.interactable = group.blocksRaycasts = true;
        Card = (RectTransform)Root.transform.Find("Background");
        Card.localScale = Vector3.one;
        var plaque = (RectTransform)Card.Find("Title");
        BodyWidth = plaque.rect.width;
        TitleHeight = plaque.rect.height;
        title = plaque.GetComponentInChildren<TMP_Text>(true);
        // Tell the shared font service this is a title. A standalone manual
        // may already use a physical bold face; don't embolden it twice.
        if (title.font == null || title.font.name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) < 0)
            title.fontStyle |= FontStyles.Bold;
        title.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, TitleHeight);
        title.alignment = TextAlignmentOptions.Center;
        titleSize = title.fontSize;
        title.enableAutoSizing = false;
        title.enableWordWrapping = false;
        Heading = Card.Find("Heading").GetComponent<TMP_Text>();
        Description = Card.Find("Description").GetComponent<TMP_Text>();
        buttons = Card.Find("ButtonGroup");
        buttons.gameObject.SetActive(false);
    }

    internal void SetTitle(string text)
    {
        title.text = text.Trim();
        title.isRightToLeftText = false;
        title.fontSize = titleSize;
        float textWidth = title.GetPreferredValues(title.text, Mathf.Infinity, Mathf.Infinity).x;
        float available = BodyWidth - 32;
        if (textWidth > available) title.fontSize = titleSize * available / textWidth;
    }

    internal Transform AddFooter(Transform page, bool secondary)
    {
        var footer = Object.Instantiate(buttons, page, false);
        footer.name = "ButtonGroup";
        footer.Find("Prev").gameObject.SetActive(secondary);
        footer.gameObject.SetActive(true);
        return footer;
    }
}
