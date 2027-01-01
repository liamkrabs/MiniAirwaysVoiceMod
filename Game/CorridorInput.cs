using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace MiniAirwaysVoiceMod.Game;

// Entrances are separate from WaypointManager. Keep the entry number and
// geometry frozen per PTT job. No Unity object is read by the recognizer.
internal static class CorridorInput
{
    const BindingFlags Member = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static PropertyInfo instance, id, start, end, next;
    static FieldInfo segments, relocating, highlighted;
    static MethodInfo drag, cancel;
    static bool ready;

    internal static void Bind(Assembly assembly)
    {
        var manager = assembly.GetType("MiniAirwaysBaseMod.AirCorridorManager");
        var segment = assembly.GetType("MiniAirwaysBaseMod.AirCorridorSegment");
        if (manager == null || segment == null) return;
        instance = manager.GetProperty("Instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        segments = manager.GetField("_segments", Member);
        relocating = manager.GetField("_relocating", Member);
        highlighted = manager.GetField("_commandHighlightedSegment", Member);
        drag = manager.GetMethod("HandleCommandDrag", Member, null, new[] { typeof(Aircraft), typeof(Vector2) }, null);
        cancel = manager.GetMethod("ClearEntryHighlight", Member, null, Type.EmptyTypes, null);
        id = segment.GetProperty("SegmentId", Member);
        start = segment.GetProperty("Start", Member);
        end = segment.GetProperty("End", Member);
        next = segment.GetProperty("NextSegmentId", Member);
        ready = instance != null && segments != null && relocating != null && highlighted != null &&
            drag != null && cancel != null && id != null && start != null && end != null && next != null;
    }

    internal readonly struct Entry
    {
        internal readonly MonoBehaviour Segment;
        internal readonly int Id;
        internal readonly Vector2 Start;
        readonly Vector2 finish;
        readonly int? successor;

        internal Entry(MonoBehaviour segment)
        {
            Segment = segment;
            Id = (int)id.GetValue(segment);
            Start = (Vector2)start.GetValue(segment);
            finish = (Vector2)end.GetValue(segment);
            successor = (int?)next.GetValue(segment);
        }

        internal bool Matches(Entry other) => ReferenceEquals(Segment, other.Segment) &&
            Start.Equals(other.Start) && finish.Equals(other.finish) && successor == other.successor;
    }

    internal static void Collect(List<Entry> output)
    {
        output.Clear();
        if (!ready || instance.GetValue(null) is not MonoBehaviour manager || manager == null || !manager.isActiveAndEnabled)
            return;
        object moving = relocating.GetValue(manager);
        if (segments.GetValue(manager) is not IList list) return;
        for (int i = 0; i < list.Count; ++i)
        {
            var segment = list[i] as MonoBehaviour;
            if (segment != null && segment.isActiveAndEnabled && !ReferenceEquals(segment, moving))
                output.Add(new Entry(segment));
        }
    }

    static bool Unique(List<Entry> entries, int number, out Entry found)
    {
        found = default;
        foreach (var entry in entries)
        {
            if (entry.Id != number) continue;
            if (!ReferenceEquals(found.Segment, null)) return false;
            found = entry;
        }
        return found.Segment != null;
    }

    internal static bool Enter(Aircraft ac, int number, List<Entry> recorded)
    {
        if (number <= 0 || ac.OnTheGround || !ac.tutorialAllowFlyHeading || !Unique(recorded, number, out var original))
            return false;
        var current = new List<Entry>();
        Collect(current);
        if (!Unique(current, number, out var target) || !original.Matches(target)) return false;
        var manager = instance.GetValue(null);
        int count = ac.statistics.Commands;
        ac.OnPointDown();
        if (!ac.inCommand || Aircraft.CurrentCommandingAircraft != ac) return false;
        try
        {
            // Only the Base Mod owns eligibility, approach geometry and commitment.
            // A refused release cannot fall through to a heading or nearby waypoint.
            ac.Arrow.SetActive(false);
            Aircraft.CurrentCommandingRunway = null;
            Aircraft.CurrentCommandingWaypoint = null;
            drag.Invoke(manager, new object[] { ac, target.Start });
            if (!ReferenceEquals(highlighted.GetValue(manager), target.Segment)) return false;
            ac.OnPointUp(false);
            return ac.statistics.Commands == count + 1;
        }
        finally
        {
            if (Aircraft.CurrentCommandingAircraft == ac)
            {
                cancel.Invoke(manager, null);
                ac.Arrow.SetActive(false);
                ac.OnPointUp(false);
            }
        }
    }
}
