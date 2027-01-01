using System.Collections.Generic;
using MiniAirwaysVoiceMod.Game;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MiniAirwaysVoiceMod.UI;

internal sealed class RunwayLabels
{
    readonly RectTransform reference;
    readonly RectTransform layer;
    readonly Canvas world;
    const float BadgeHeight = 30f;
    const float Gap = 6f;
    sealed class Badge
    {
        internal TMP_Text Text;
        internal RectTransform Rect;
        internal Runway Runway;
        internal bool Start;
        internal int Count;
        internal Vector2 Point;
        internal float Width;
    }
    readonly List<Badge> labels = new List<Badge>();
    readonly List<(Runway Strip, Vector3 Start, Vector3 End, int Heading, string Side)> endpoints = new();
    Camera lastCamera;
    Matrix4x4 lastView, lastProjection, lastCanvas;
    Rect lastPixels, lastRect;
    int runwayCount = -1;

    internal RunwayLabels(RectTransform canvas)
    {
        reference = canvas;
        // An overlay canvas always draws over aircraft, regardless of sibling
        // order. Use the runway's world layer for both the plate and the digits.
        world = new GameObject("VoiceRunwayLabels", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
        layer = (RectTransform)world.transform;
        world.renderMode = RenderMode.WorldSpace;
        layer.gameObject.SetActive(false);
    }

    internal void Dispose()
    {
        if (layer == null) return;
        layer.gameObject.SetActive(false);
        Object.Destroy(layer.gameObject);
    }

    void AlignToRunway(Camera camera, Runway strip)
    {
        var surface = strip.Square != null ? strip.Square.GetComponent<Renderer>() : null;
        if (surface == null) surface = strip.TakeoffStart;
        world.worldCamera = camera;
        world.sortingLayerID = surface != null ? surface.sortingLayerID : SortingLayer.NameToID("Runway");
        world.sortingOrder = surface != null ? surface.sortingOrder : 0;
        var center = new Vector3(Screen.width * .5f, Screen.height * .5f,
            camera.WorldToScreenPoint(surface != null ? surface.transform.position : strip.transform.position).z);
        var origin = camera.ScreenToWorldPoint(center);
        var top = camera.ScreenToWorldPoint(center + Vector3.up * (Screen.height * .5f));
        layer.SetPositionAndRotation(origin, camera.transform.rotation);
        layer.sizeDelta = reference.rect.size;
        layer.localScale = Vector3.one * (2f * Vector3.Distance(top, origin) / layer.sizeDelta.y);
    }

    internal void Update(bool visible)
    {
        if (layer == null) return;
        var camera = visible ? Camera.main : null;
        visible = camera != null && reference.rect.height > 0f;
        if (layer.gameObject.activeSelf != visible) layer.gameObject.SetActive(visible);
        if (!visible) { lastCamera = null; return; }
        int total = Runway.Runways?.Count ?? 0;
        bool dirty = camera == null || lastCamera != camera || total != runwayCount ||
            lastView != camera.worldToCameraMatrix || lastProjection != camera.projectionMatrix ||
            lastPixels != camera.pixelRect || lastCanvas != reference.worldToLocalMatrix || lastRect != reference.rect;
        int count = 0;
        if (camera != null && Runway.Runways != null)
        {
            foreach (var runway in Runway.Runways)
            {
                if (runway == null || !runway.isActiveAndEnabled) continue;
                var start = runway.TakeoffStart != null ? runway.TakeoffStart.transform : runway.PILSStart;
                var end = runway.TakeoffEnd != null ? runway.TakeoffEnd.transform : runway.PILSEnd;
                if (start == null || end == null) continue;
                var data = (runway, start.position, end.position, runway.nominalHeading, runway.LeftRright);
                if (count == endpoints.Count) { endpoints.Add(data); dirty = true; }
                else if (!endpoints[count].Equals(data)) { endpoints[count] = data; dirty = true; }
                count++;
            }
        }
        if (count != endpoints.Count) { endpoints.RemoveRange(count, endpoints.Count - count); dirty = true; }
        if (!dirty) return;
        lastCamera = camera;
        runwayCount = total;
        lastCanvas = reference.worldToLocalMatrix;
        lastRect = reference.rect;
        if (endpoints.Count > 0) AlignToRunway(camera, endpoints[0].Strip);
        if (camera != null)
        {
            lastView = camera.worldToCameraMatrix;
            lastProjection = camera.projectionMatrix;
            lastPixels = camera.pixelRect;
        }
        int index = 0;
        foreach (var ends in endpoints)
        {
            Place(ends.Strip, true, ends.Start, ends.End, camera, ref index);
            Place(ends.Strip, false, ends.End, ends.Start, camera, ref index);
        }
        if (index > 0) Arrange(index);
        for (int i = index; i < labels.Count; i++)
            if (labels[i].Rect.gameObject.activeSelf) labels[i].Rect.gameObject.SetActive(false);
    }

    void Place(Runway runway, bool start, Vector3 threshold, Vector3 opposite, Camera camera, ref int index)
    {
        Vector3 screen = camera.WorldToScreenPoint(threshold);
        if (screen.z < 0 || !camera.pixelRect.Contains(screen)) return;
        Vector2 direction = ((Vector2)(screen - camera.WorldToScreenPoint(opposite))).normalized;
        var area = layer.rect;
        var point = area.min + new Vector2(screen.x * area.width / Screen.width, screen.y * area.height / Screen.height);
        if (index == labels.Count)
        {
            var badge = new GameObject("RunwayEnd", typeof(RectTransform), typeof(Image));
            badge.transform.SetParent(layer, false);
            var rect = (RectTransform)badge.transform;
            var bg = badge.GetComponent<Image>();
            bg.color = new Color(.1f, .12f, .14f, .85f);
            bg.raycastTarget = false;
            var text = UiLocalizationHelper.CreateTmpLabel(rect, "Designator", "", 23, Color.white, TextAlignmentOptions.Center);
            text.rectTransform.anchorMin = Vector2.zero;
            text.rectTransform.anchorMax = Vector2.one;
            text.rectTransform.offsetMin = text.rectTransform.offsetMax = Vector2.zero;
            text.enableWordWrapping = false;
            labels.Add(new Badge { Text = text, Rect = rect });
        }
        var item = labels[index++];
        if (!item.Rect.gameObject.activeSelf) item.Rect.gameObject.SetActive(true);
        if (item.Runway != runway || item.Start != start || item.Count != Runway.Runways.Count)
        {
            item.Runway = runway;
            item.Start = start;
            item.Count = Runway.Runways.Count;
            string name = GameCommandExecutor.RunwayEndName(runway, start);
            item.Text.text = name;
            item.Width = name.Length == 2 ? 46f : 58f;
            item.Rect.sizeDelta = new Vector2(item.Width, BadgeHeight);
        }
        item.Point = point + direction * 35;
    }

    // Work in the original canvas's units so spacing follows the UI scaler.
    // Push close pairs equally apart along the axis requiring the least travel.
    // Rebuild from the thresholds on every geometry change so zooming never accumulates drift.
    void Arrange(int count)
    {
        var area = layer.rect;
        void Clamp(Badge item)
        {
            float x = item.Width * .5f + 2, y = BadgeHeight * .5f + 2;
            item.Point.x = Mathf.Clamp(item.Point.x, area.xMin + x, area.xMax - x);
            item.Point.y = Mathf.Clamp(item.Point.y, area.yMin + y, area.yMax - y);
        }
        for (int i = 0; i < count; i++) Clamp(labels[i]);
        for (int pass = 0; pass < 8; pass++)
        {
            bool changed = false;
            for (int i = 1; i < count; i++)
            for (int j = 0; j < i; j++)
            {
                var a = labels[j];
                var b = labels[i];
                Vector2 delta = b.Point - a.Point;
                float x = (a.Width + b.Width) * .5f + Gap - Mathf.Abs(delta.x);
                float y = BadgeHeight + Gap - Mathf.Abs(delta.y);
                if (x <= .01f || y <= .01f) continue;
                Vector2 push = x <= y ? new Vector2(Mathf.Sign(delta.x) * x * .5f, 0)
                                      : new Vector2(0, Mathf.Sign(delta.y) * y * .5f);
                a.Point -= push;
                b.Point += push;
                Clamp(a);
                Clamp(b);
                changed = true;
            }
            if (!changed) break;
        }
        for (int i = 0; i < count; i++)
        {
            var item = labels[i];
            if (item.Rect.anchoredPosition != item.Point) item.Rect.anchoredPosition = item.Point;
        }
    }
}
