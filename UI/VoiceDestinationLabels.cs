using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace MiniAirwaysVoiceMod.UI;

// Keep spoken names local to the voice flight. Never mutate the stock save
// or take ownership of player names supplied by a companion mod.
internal sealed class VoiceDestinationLabels
{
    static readonly AccessTools.FieldRef<Waypoint, TMP_Text> NameText =
        AccessTools.FieldRefAccess<Waypoint, TMP_Text>("nameText");
    readonly Dictionary<Waypoint, TMP_Text> labels = new();
    readonly HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Waypoint> retired = new();
    readonly RectTransform layer;
    float refreshAt;
    int lastCount = -1;
    bool placing;
    readonly List<Rect> occupied = new();

    internal VoiceDestinationLabels(Transform canvas)
    {
        layer = (RectTransform)new GameObject("VoiceDestinations", typeof(RectTransform)).transform;
        layer.SetParent(canvas, false);
        layer.SetAsFirstSibling();
        layer.anchorMin = Vector2.zero;
        layer.anchorMax = Vector2.one;
        layer.offsetMin = layer.offsetMax = Vector2.zero;
        layer.gameObject.SetActive(false);
    }

    static readonly Type NameInput = AccessTools.TypeByName("MiniRealisticAirways.WaypointNameInput");
    static readonly System.Reflection.FieldInfo CustomName = NameInput?.GetField("text");

    static string PlayerName(Waypoint point)
    {
        if (!(point is PlaceableWaypoint) || CustomName == null) return null;
        var input = point.GetComponent(NameInput);
        return input != null ? (CustomName.GetValue(input) as string)?.Trim() : null;
    }

    static string NativeName(Waypoint point)
    {
        string player = PlayerName(point);
        if (!string.IsNullOrEmpty(player)) return player;
        if (!string.IsNullOrWhiteSpace(point.Name)) return point.Name.Trim();
        var text = NameText(point);
        return text != null ? text.text?.Trim() ?? "" : "";
    }

    internal static string NameOf(Waypoint point)
    {
        string name = NativeName(point);
        var current = VoiceModController.Destinations;
        return name.Length == 0 && current != null && current.labels.TryGetValue(point, out var label)
            ? label.text : name;
    }

    internal static bool CanTarget(Waypoint point)
    {
        if (point == null || !point.isActiveAndEnabled || point.Invisible || !point.Interactable) return false;
        var props = WaypointPropsManager.Instance;
        return props == null || !props.HasPlacingProps || props.currentPlacingWaypoint != point;
    }

    static bool NeedsLabel(Waypoint point)
    {
        if (!CanTarget(point) || !string.IsNullOrEmpty(PlayerName(point))) return false;
        var text = NameText(point);
        return text == null || !text.isActiveAndEnabled || string.IsNullOrWhiteSpace(text.text);
    }

    void Refresh(List<Waypoint> points)
    {
        reserved.Clear();
        foreach (var point in points)
            if (point != null) reserved.Add(NativeName(point));

        retired.Clear();
        foreach (var pair in labels)
        {
            var props = WaypointPropsManager.Instance;
            if (pair.Key != null && props != null && props.HasPlacingProps && props.currentPlacingWaypoint == pair.Key)
                reserved.Add(pair.Value.text);
            else if (!NeedsLabel(pair.Key) || !points.Contains(pair.Key)) retired.Add(pair.Key);
            else if (NativeName(pair.Key).Length == 0 && !reserved.Add(pair.Value.text))
                retired.Add(pair.Key);
        }
        foreach (var point in retired)
        {
            UnityEngine.Object.Destroy(labels[point].gameObject);
            labels.Remove(point);
        }
        foreach (var point in points)
        {
            if (!NeedsLabel(point)) continue;
            string name = NativeName(point);
            if (labels.TryGetValue(point, out var existing))
            {
                if (name.Length != 0 && existing.text != name) SetLabel(existing, name);
                continue;
            }
            if (name.Length == 0) name = Grammar.VoicePointNames.Allocate(reserved);
            var label = UiLocalizationHelper.CreateTmpLabel(layer, "Destination", name, 25,
                UiLocalizationHelper.PanelTextColor(), TextAlignmentOptions.Center);
            label.richText = label.enableWordWrapping = false;
            VoiceFontCoverage.Attach(label.gameObject);
            SetLabel(label, name);
            labels.Add(point, label);
        }
    }

    static void SetLabel(TMP_Text label, string name)
    {
        label.text = name;
        label.rectTransform.sizeDelta = new Vector2(Mathf.Max(80, label.preferredWidth + 8), 34);
    }

    internal void Update(bool visible)
    {
        var camera = visible ? Camera.main : null;
        var manager = WaypointManager.Instance;
        visible = camera != null && manager != null;
        if (layer.gameObject.activeSelf != visible) layer.gameObject.SetActive(visible);
        if (!visible) { refreshAt = 0; return; }
        bool moving = WaypointPropsManager.Instance != null && WaypointPropsManager.Instance.HasPlacingProps;
        if (lastCount != manager.Waypoints.Count || moving != placing || Time.unscaledTime >= refreshAt)
        {
            lastCount = manager.Waypoints.Count;
            placing = moving;
            Refresh(manager.Waypoints);
            refreshAt = Time.unscaledTime + .2f;
        }
        var area = layer.rect;
        float unitsPerWorld = camera.pixelHeight * area.height / (2f * camera.orthographicSize * Screen.height);
        occupied.Clear();
        var ink = UiLocalizationHelper.PanelTextColor();
        foreach (var pair in labels)
        {
            var point = pair.Key;
            var label = pair.Value;
            bool show = CanTarget(point);
            Vector3 screen = show ? camera.WorldToScreenPoint(point.transform.position) : Vector3.zero;
            show &= screen.z > 0 && camera.pixelRect.Contains(screen);
            if (label.gameObject.activeSelf != show) label.gameObject.SetActive(show);
            if (!show) continue;
            var at = area.min + new Vector2(screen.x * area.width / Screen.width, screen.y * area.height / Screen.height);
            float half = label.rectTransform.rect.width / 2;
            at.x = Mathf.Clamp(at.x, area.xMin + half, area.xMax - half);
            // The takeoff waypoint has a larger ring than the other symbols.
            float radius = point is WaypointTakingOff ? .85f : .5f;
            float gap = Mathf.Max(44, radius * point.transform.lossyScale.x * unitsPerWorld + 22);
            // Try the space above the point first. Stack nearby names rather
            // than letting an exit cover the label of a newly placed waypoint.
            var anchor = at;
            for (int row = 0; row <= occupied.Count; row++)
            {
                float offset = gap + 36 * row;
                at.y = anchor.y + (anchor.y + offset + 18 < area.yMax ? offset : -offset);
                var box = new Rect(at.x - half, at.y - 17, 2 * half, 34);
                bool overlap = false;
                foreach (var previous in occupied)
                    if (box.Overlaps(previous)) { overlap = true; break; }
                if (overlap && row < occupied.Count) continue;
                occupied.Add(box);
                break;
            }
            if (label.rectTransform.anchoredPosition != at) label.rectTransform.anchoredPosition = at;
            if (label.color != ink) label.color = ink;
        }
    }
}
