using MiniAirways.Presentation;
using System;
using System.Collections.Generic;
using System.Linq;
using MiniAirwaysVoiceMod.Grammar;
using UnityEngine;

namespace MiniAirwaysVoiceMod.Game
{
    public sealed class ApronEntry
    {
        public int SlotNumber { get; set; }
        public Apron Apron { get; set; }
        public TakeoffTask Task { get; set; }
        public string Callsign { get; set; }
        public string ColorName { get; set; }
        public string ShapeName { get; set; }
    }

    /// <summary>
    /// Assigns stable spoken callsigns to waiting TakeoffTasks on Aprons so players can
    /// clear departures by callsign ("东航2043 可以起飞 跑道16R") as well as by apron slot.
    /// </summary>
    public sealed class ApronCallsignRegistry
    {
        private readonly Dictionary<int, string> _taskCallsigns = new Dictionary<int, string>();
        private readonly HashSet<int> aliveIds = new HashSet<int>();
        private readonly List<int> stale = new List<int>();
        private readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly System.Random _rng = new System.Random();

        internal TakeoffTask TestFlightTask { get; set; }

        public IReadOnlyList<ApronEntry> CurrentEntries { get; private set; } = Array.Empty<ApronEntry>();

        public void Clear()
        {
            _taskCallsigns.Clear();
            TestFlightTask = null;
            CurrentEntries = Array.Empty<ApronEntry>();
        }

        public void Sync(string language, IEnumerable<string> activeAircraftCallsigns)
        {
            var ttm = TakeoffTaskManager.Instance;
            if (ttm == null || ttm.Aprons == null)
            {
                CurrentEntries = Array.Empty<ApronEntry>();
                if (_taskCallsigns.Count > 0) _taskCallsigns.Clear();
                return;
            }

            var roster = VoiceModeState.Airport?.Airlines;
            if (roster == null) { Clear(); return; }
            used.Clear();
            if (activeAircraftCallsigns != null) used.UnionWith(activeAircraftCallsigns);
            aliveIds.Clear();
            List<ApronEntry> changed = null;
            int index = 0;

            foreach (var ap in ttm.Aprons)
            {
                if (ap != null && ap.isOccupied && ap.takeoffTask != null)
                {
                    int id = ap.takeoffTask.GetInstanceID();
                    aliveIds.Add(id);
                    // The base mod learns a stopover's inbound callsign just after
                    // creating its apron task. Recheck even already-known slots.
                    if (ap.takeoffTask == TestFlightTask)
                    {
                        _taskCallsigns[id] = VoiceAirlines.ShanghaiTestFlight;
                        used.Add(VoiceAirlines.ShanghaiTestFlight);
                        continue;
                    }
                    string inherited = ModCompatibilityController.StopoverCallsign(ap.takeoffTask);
                    if (VoiceAirlines.Contains(roster, inherited)) _taskCallsigns[id] = inherited;
                    if (_taskCallsigns.TryGetValue(id, out string existing) && VoiceAirlines.Contains(roster, existing))
                        used.Add(existing);
                    else _taskCallsigns.Remove(id);
                }
            }

            // Prune departed / destroyed tasks
            stale.Clear();
            foreach (int id in _taskCallsigns.Keys)
                if (!aliveIds.Contains(id)) stale.Add(id);
            foreach (var k in stale)
                _taskCallsigns.Remove(k);

            for (int i = 0; i < ttm.Aprons.Count; i++)
            {
                var ap = ttm.Aprons[i];
                if (ap == null || !ap.isOccupied || ap.takeoffTask == null)
                    continue;

                var task = ap.takeoffTask;
                int id = task.GetInstanceID();
                if (!_taskCallsigns.TryGetValue(id, out string callsign))
                {
                    callsign = GenerateUniqueCallsign(roster, used);
                    _taskCallsigns[id] = callsign;
                    used.Add(callsign);
                }

                // Published entries can still belong to an older PTT snapshot.
                // Never mutate them when a waiting stopover inherits a callsign.
                var previous = index < CurrentEntries.Count ? CurrentEntries[index] : null;
                string color = task.colorCode.ToString(), shape = task.shapeCode.ToString();
                if (previous != null && previous.SlotNumber == i + 1 && previous.Apron == ap &&
                    previous.Task == task && previous.Callsign == callsign &&
                    previous.ColorName == color && previous.ShapeName == shape)
                {
                    changed?.Add(previous);
                }
                else
                {
                    changed ??= CurrentEntries.Take(index).ToList();
                    changed.Add(new ApronEntry
                    {
                        SlotNumber = i + 1, Apron = ap, Task = task,
                        Callsign = callsign, ColorName = color, ShapeName = shape
                    });
                }
                index++;
            }

            if (index == 0) CurrentEntries = Array.Empty<ApronEntry>();
            else if (changed != null) CurrentEntries = changed;
            else if (index != CurrentEntries.Count) CurrentEntries = CurrentEntries.Take(index).ToArray();
        }

        public string GetCallsign(TakeoffTask task)
        {
            if (task == null) return null;
            return _taskCallsigns.TryGetValue(task.GetInstanceID(), out string cs) ? cs : null;
        }

        internal void AssignAircraft(Aircraft aircraft)
        {
            var roster = VoiceModeState.Airport?.Airlines;
            if (roster == null || aircraft == null) return;
            // Scenario controllers own the identity, even outside the local roster.
            if (AircraftLabels.HasFixedCallsign(aircraft)) return;
            if (VoiceAirlines.Contains(roster, aircraft.callsign)) return;
            var used = new HashSet<string>(_taskCallsigns.Values, StringComparer.OrdinalIgnoreCase);
            if (AircraftManager.Instance != null)
                foreach (var other in AircraftManager.GetAircraft())
                    if (other != null) used.Add(other.callsign);
            GameCommandExecutor.ApplyCallsignToAircraft(aircraft, GenerateUniqueCallsign(roster, used));
        }

        private string GenerateUniqueCallsign(VoiceAirline[] roster, HashSet<string> used)
        {
            int firstAirline = _rng.Next(roster.Length);
            for (int i = 0; i < roster.Length; i++)
            {
                var airline = roster[(firstAirline + i) % roster.Length];
                int start = _rng.Next(airline.FirstNumber, airline.LastNumber + 1);
                int number = start;
                do
                {
                    string suffix = number.ToString();
                    string candidate = airline.Code + suffix;
                    if (!airline.ExcludedNumbers.Contains(suffix) && !used.Contains(candidate)) return candidate;
                    number = number == airline.LastNumber ? airline.FirstNumber : number + 1;
                } while (number != start);
            }
            throw new InvalidOperationException("All callsigns in this roster are in use");
        }
    }
}
