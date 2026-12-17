using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using MiniAirwaysVoiceMod.Core;
using MiniAirwaysVoiceMod.Grammar;
using MiniAirwaysVoiceMod.UI;
using UnityEngine;

namespace MiniAirwaysVoiceMod.Game
{
    public static class GameCommandExecutor
    {
        private sealed class RecordedMap : MapVocabulary
        {
            internal readonly List<(string callsign, Aircraft aircraft)> Flights = new List<(string, Aircraft)>();
            internal readonly Dictionary<string, Waypoint> Fixes = new(StringComparer.OrdinalIgnoreCase);
            internal ApronEntry[] Departures;
        }

        public static bool IsInGameplayScene()
        {
            return LevelManager.Instance != null && AircraftManager.Instance != null;
        }

        public static void EnsureCallsignsVisible()
        {
            if (!IsInGameplayScene())
                return;

            // DispCallSign is a process-wide default. Touch only the aircraft
            // in this voice flight so the next ordinary game retains its own UI.
            var list = GetAllAircraftSafe();
            foreach (var ac in list)
            {
                if (ac == null || ac.state == Aircraft.State.Crashed)
                    continue;
                if (ac.callsignText != null && !ac.callsignText.gameObject.activeSelf)
                {
                    try { ac.ShowCallSign(true); } catch { }
                }
            }
        }

        public static void ApplyCallsignToAircraft(Aircraft ac, string callsign)
        {
            if (ac == null || string.IsNullOrWhiteSpace(callsign))
                return;

            string oldCallsign = ac.callsign ?? "";
            ac.callsign = callsign;
            if (Aircraft.DispCallSign || Plugin.ModConfig?.AlwaysShowCallsigns?.Value == true)
            {
                try { ac.ShowCallSign(true); } catch { }
            }

            if (ac.callsignText != null)
            {
                string currentText = ac.callsignText.text ?? "";
                if (string.IsNullOrWhiteSpace(currentText) ||
                    string.Equals(currentText.Trim(), oldCallsign.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    ac.callsignText.text = callsign;
                }
                else
                {
                    // Preserve any extra lines added by MiniRealisticAirways (e.g. altitude/speed)
                    int nl = currentText.IndexOf('\n');
                    if (nl >= 0)
                        ac.callsignText.text = callsign + currentText.Substring(nl);
                    else
                        ac.callsignText.text = callsign;
                }
            }
        }

        internal static List<Aircraft> SyncVoiceTraffic(ApronCallsignRegistry aprons, string language)
        {
            var flights = GetAllAircraftSafe();
            foreach (var flight in flights) aprons.AssignAircraft(flight);
            aprons.Sync(language, flights.Select(ExtractCleanCallsign));
            return flights;
        }

        public static MapVocabulary CaptureVocabulary(ApronCallsignRegistry apronRegistry, string language, bool beginnerMode)
        {
            var vocab = new RecordedMap
            {
                Language = language ?? "zh-CN",
                HasTrafficState = true,
                BeginnerMode = beginnerMode
            };

            vocab.Airport = VoiceModeState.Airport;
            if (vocab.Airport != null)
            {
                bool preferZh = vocab.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                foreach (var airline in vocab.Airport.Airlines)
                    vocab.MapAirlines.Add((airline.Code, airline.Spoken(preferZh)));
            }
            var aircraftList = SyncVoiceTraffic(apronRegistry, vocab.Language);
            foreach (var ac in aircraftList)
            {
                if (ac == null || ac.state == Aircraft.State.Crashed || ac.state == Aircraft.State.TouchedDown)
                    continue;

                string cs = ExtractCleanCallsign(ac);
                if (!string.IsNullOrEmpty(cs)) vocab.Flights.Add((cs, ac));
                if (!string.IsNullOrEmpty(cs) && !vocab.ActiveAircraftCallsigns.Contains(cs))
                    vocab.ActiveAircraftCallsigns.Add(cs);

                if (!ac.OnTheGround && !string.IsNullOrEmpty(cs))
                {
                    vocab.AirborneAircraft.Add(new AirborneAircraftInfo
                    {
                        Callsign = cs,
                        ColorName = ac.colorCode.ToString(),
                        CanReceiveCommand = ac.isActiveAndEnabled && ac.state != Aircraft.State.TakingOff &&
                            ac.commandBehaviour == CommandBehaviour.ReceiveAndFollow,
                        IsInbound = ac.direction == Aircraft.Direction.Inbound
                    });
                }
            }

            vocab.Departures = apronRegistry.CurrentEntries.ToArray();
            foreach (var ap in vocab.Departures)
            {
                vocab.ApronSlots.Add(new ApronSlotInfo
                {
                    CanTakeoff = ap.Apron != null && ap.Apron.Interactable && ap.Task != null &&
                        !ModCompatibilityController.IsBlockedByHarbinIce(ap.Task),
                    SlotNumber = ap.SlotNumber,
                    Callsign = ap.Callsign,
                    ColorName = ap.ColorName
                });
            }

            // Collect runways + spatial positions
            foreach (var rwy in GetAllRunwaysSafe())
            {
                if (rwy == null) continue;
                if (ModCompatibilityController.IsRealisticRunwayClosed(rwy)) continue;
                string startDesig = RunwayEndName(rwy, true);
                bool startTakeoff = !rwy.DisableTakeoffStart && rwy.TakeoffStart != null;
                bool startLand = !rwy.DisablePILSStart;
                if (startTakeoff || startLand)
                {
                    AddRunwayName(vocab.RunwayNames, startDesig);
                    Vector3 pos = rwy.TakeoffStart != null ? rwy.TakeoffStart.transform.position :
                                  (rwy.PILSStart != null ? rwy.PILSStart.position : rwy.transform.position);
                    vocab.RunwaySpatials.Add(new RunwaySpatialInfo
                    {
                        Designator = startDesig,
                        ScreenX = pos.x,
                        ScreenY = pos.y,
                        CanTakeoff = startTakeoff,
                        CanLand = startLand
                    });
                }

                string endDesig = RunwayEndName(rwy, false);
                bool endTakeoff = !rwy.DisableTakeoffEnd && rwy.TakeoffEnd != null;
                bool endLand = !rwy.DisablePILSEnd;
                if (endTakeoff || endLand)
                {
                    AddRunwayName(vocab.RunwayNames, endDesig);
                    Vector3 pos = rwy.TakeoffEnd != null ? rwy.TakeoffEnd.transform.position :
                                  (rwy.PILSEnd != null ? rwy.PILSEnd.position : rwy.transform.position);
                    vocab.RunwaySpatials.Add(new RunwaySpatialInfo
                    {
                        Designator = endDesig,
                        ScreenX = pos.x,
                        ScreenY = pos.y,
                        CanTakeoff = endTakeoff,
                        CanLand = endLand
                    });
                }
            }

            // Collect waypoints (named + color)
            var colorSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wp in GetAllWaypointsSafe())
            {
                if (!VoiceDestinationLabels.CanTarget(wp)) continue;
                string name = VoiceDestinationLabels.NameOf(wp);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    if (!vocab.Fixes.TryGetValue(name, out var previous))
                    {
                        vocab.Fixes.Add(name, wp);
                        vocab.NamedWaypoints.Add(name);
                    }
                    else if (previous != wp) vocab.Fixes[name] = null;
                }

                string colorName = wp.colorCode.ToString();
                if (colorSeen.Add(colorName))
                    vocab.ColorWaypoints.Add(colorName);
            }

            return vocab;
        }

        public static (bool ok, string feedback) Execute(VoiceCommandResult cmd, ApronCallsignRegistry apronRegistry, string language)
        {
            string loc = VoiceModLocalization.NormalizeLocale(language);
            string Loc(string key, params object[] args)
            {
                string p = VoiceModLocalization.Get(key, loc) ?? key;
                return UiLocalizationHelper.ShapeIfArabic(args != null && args.Length > 0 ? string.Format(p, args) : p, loc);
            }

            if (cmd == null || !cmd.Accepted)
                return (false, cmd?.Message ?? Loc("ExecCmdFailed"));

            if (!IsInGameplayScene())
                return (false, Loc("ExecBusy"));

            if (!(cmd.RecordedMap is RecordedMap recorded) || !VoiceModeState.IsVoiceModeActive ||
                Aircraft.CurrentCommandingAircraft != null || TakeoffTask.CurrentCommandingTakeoffTask != null)
                return (false, Loc("ExecBusy"));

            Aircraft ac = null;
            if (cmd.Kind != VoiceCommandKind.Takeoff)
            {
                var targets = recorded.Flights.Where(f => CallsignMatches(f.callsign, cmd.Aircraft)).Take(2).ToArray();
                if (targets.Length == 1) ac = targets[0].aircraft;
                if (ac == null || !ac.isActiveAndEnabled || ac.state == Aircraft.State.Crashed ||
                    ac.state == Aircraft.State.TouchedDown || !CallsignMatches(ExtractCleanCallsign(ac), cmd.Aircraft))
                    return (false, Loc("ExecAircraftChanged"));
                if (cmd.Kind != VoiceCommandKind.Status && (ac.OnTheGround || ac.state == Aircraft.State.TakingOff ||
                    ac.commandBehaviour != CommandBehaviour.ReceiveAndFollow))
                    return (false, Loc("ExecAircraftNoCmd"));
            }

            switch (cmd.Kind)
            {
                case VoiceCommandKind.Status:
                    return ExecuteStatus(cmd, ac, loc);
                case VoiceCommandKind.Takeoff:
                    return ExecuteTakeoff(cmd, recorded, loc);
                case VoiceCommandKind.Land:
                    return ExecuteLand(cmd, ac, loc);
                case VoiceCommandKind.Heading:
                    return ExecuteHeading(cmd, ac, loc);
                case VoiceCommandKind.Destination:
                case VoiceCommandKind.Waypoint:
                    return ExecuteWaypoint(cmd, ac, loc);
                default:
                    return (false, Loc("ExecUnsupportedKind"));
            }
        }

        private static string LocMsg(string loc, string key, params object[] args)
        {
            string p = VoiceModLocalization.Get(key, loc) ?? key;
            return UiLocalizationHelper.ShapeIfArabic(args != null && args.Length > 0 ? string.Format(p, args) : p, loc);
        }

        private static (bool ok, string feedback) ExecuteStatus(VoiceCommandResult cmd, Aircraft ac, string loc)
        {
            if (ac == null)
                return (false, LocMsg(loc, "ExecNotFound", cmd.Aircraft));

            int hdg = Mathf.RoundToInt(ac.heading) % 360;
            if (hdg <= 0) hdg += 360;
            string detail = ac.LandingRunway != null
                ? LocMsg(loc, "ExecStatusLanding", LandingRunwayName(ac))
                : ac.NextWayPoint != null
                    ? LocMsg(loc, "ExecStatusWaypoint", hdg)
                    : LocMsg(loc, "ExecStatusHeading", hdg);

            return (true, $"{ExtractCleanCallsign(ac)}：{detail}");
        }

        private static (bool ok, string feedback) ExecuteTakeoff(VoiceCommandResult cmd, RecordedMap recorded, string loc)
        {
            var targets = recorded.Departures.Where(e =>
                (cmd.ApronIndex < 0 || e.SlotNumber == cmd.ApronIndex + 1) &&
                (string.IsNullOrEmpty(cmd.Aircraft) || CallsignMatches(e.Callsign, cmd.Aircraft)) &&
                (string.IsNullOrEmpty(cmd.ColorHint) || string.Equals(e.ColorName, cmd.ColorHint, StringComparison.OrdinalIgnoreCase)))
                .Take(2).ToArray();
            var entry = targets.Length == 1 ? targets[0] : null;
            if (entry?.Apron == null || entry.Task == null || !entry.Apron.Interactable ||
                !CommandChecks.SameDeparture(entry.Task, entry.Apron.takeoffTask, entry.Apron.isOccupied))
                return (false, LocMsg(loc, "ExecApronUnavailable"));

            if (!FindMatchingRunway(cmd.Runway, out var runway, out bool isStartEnd))
                return (false, LocMsg(loc, "ExecRwyAmbiguous", cmd.Runway));

            if (ModCompatibilityController.IsBlockedByHarbinIce(entry.Task))
                return (false, LocMsg(loc, "ExecHarbinIce", entry.Callsign));

            bool disabled = isStartEnd ? runway.DisableTakeoffStart : runway.DisableTakeoffEnd;
            var takeoffRenderer = isStartEnd ? runway.TakeoffStart : runway.TakeoffEnd;
            if (disabled || takeoffRenderer == null || ModCompatibilityController.IsRealisticRunwayClosed(runway))
            {
                if (ModCompatibilityController.IsBarraHighTideActive())
                    return (false, LocMsg(loc, "ExecBarraTideTakeoff"));
                return (false, LocMsg(loc, "ExecTakeoffUnavailable", cmd.Runway));
            }

            var task = entry.Task;
            try
            {
                task.OnPointDown();
                if (!task.inCommand || TakeoffTask.CurrentCommandingTakeoffTask != task || !entry.Apron.Interactable ||
                    (isStartEnd ? runway.DisableTakeoffStart : runway.DisableTakeoffEnd))
                    return (false, LocMsg(loc, "ExecTakeoffRejected"));
                TakeoffTask.CurrentCommandingRunway = runway;
                TakeoffTask.CurrentCommandingTakeoffPoint = takeoffRenderer.gameObject;
                task.OnPointUp();
            }
            finally
            {
                if (ReferenceEquals(TakeoffTask.CurrentCommandingTakeoffTask, task))
                {
                    if (task != null) task.inCommand = false;
                    TakeoffTask.CurrentCommandingTakeoffTask = null;
                    TakeoffTask.CurrentCommandingTakeoffPoint = null;
                    TakeoffTask.CurrentCommandingRunway = null;
                    Runway.HideAllTakeoffPoints();
                }
            }
            if (entry.Apron != null && entry.Apron.isOccupied && entry.Apron.takeoffTask == task)
                return (false, LocMsg(loc, "ExecGameRejectedTakeoff"));
            return (true, LocMsg(loc, "ExecTakeoffCleared", entry.Callsign, cmd.Runway));
        }

        private static (bool ok, string feedback) ExecuteHeading(VoiceCommandResult cmd, Aircraft ac, string loc)
        {
            if (ac == null)
                return (false, LocMsg(loc, "ExecAirborneNotFound", cmd.Aircraft));

            if (!int.TryParse(cmd.Heading, out int hdgInt))
                return (false, LocMsg(loc, "ExecInvalidHeading", cmd.Heading));

            float hdg = ((hdgInt % 360) + 360) % 360;
            if (hdgInt < 0 || hdgInt > 360 || hdgInt % 5 != 0)
                return (false, LocMsg(loc, "ExecHeadingStep"));
            if (!CommandChecks.TurnSupported(ac.heading, hdg, cmd.TurnDirection))
                return (false, LocMsg(loc, "ExecTurnIntermediate"));
            if (!ApplyFlightCommand(ac, heading: hdg) || Mathf.Abs(Mathf.DeltaAngle(ac.targetManualHeading, hdg)) > 0.01f)
                return (false, LocMsg(loc, "ExecGameRejectedHeading"));

            string cs = ExtractCleanCallsign(ac);
            return (true, LocMsg(loc, "ExecHeadingCleared", cs, hdgInt));
        }

        private static (bool ok, string feedback) ExecuteLand(VoiceCommandResult cmd, Aircraft ac, string loc)
        {
            if (ac == null)
                return (false, LocMsg(loc, "ExecAirborneNotFound", cmd.Aircraft));

            if (ac.direction != Aircraft.Direction.Inbound)
                return (false, LocMsg(loc, "ExecOutboundCantLand", ExtractCleanCallsign(ac)));

            if (!FindMatchingRunway(cmd.Runway, out var runway, out bool isStartEnd))
                return (false, LocMsg(loc, "ExecRwyAmbiguous", cmd.Runway));

            bool disabled = isStartEnd ? runway.DisablePILSStart : runway.DisablePILSEnd;
            if (disabled || ModCompatibilityController.IsRealisticRunwayClosed(runway))
            {
                if (ModCompatibilityController.IsBarraHighTideActive())
                    return (false, LocMsg(loc, "ExecBarraTideLand"));
                return (false, LocMsg(loc, "ExecLandDisabled", cmd.Runway));
            }

            if (runway.PILSStart == null || runway.PILSEnd == null)
                return (false, LocMsg(loc, "ExecRwyEndUnavailable"));
            Vector2 threshold = (isStartEnd ? runway.PILSStart : runway.PILSEnd).position;
            if (ac.state == Aircraft.State.Landing && ac.LandingRunway == runway)
            {
                if (ac.landingStartPoint == threshold) return (true, LocMsg(loc, "ExecAlreadyEstablished"));
                return (false, LocMsg(loc, "ExecGoAroundFirst"));
            }
            Vector2 pos = ac.transform.position;
            bool nativeStart = Vector2.Distance(pos, runway.PILSStart.position) < Vector2.Distance(pos, runway.PILSEnd.position);
            if (nativeStart != isStartEnd)
                return (false, LocMsg(loc, "ExecVectorTowardEnd"));
            if (!ApplyFlightCommand(ac, runway: runway, threshold: threshold))
                return (false, LocMsg(loc, "ExecApproachRejected"));

            string cs = ExtractCleanCallsign(ac);
            if (ac.state == Aircraft.State.Landing && ac.LandingRunway == runway && ac.landingStartPoint == threshold)
                return (true, LocMsg(loc, "ExecLandCleared", cs, cmd.Runway));

            return (false, LocMsg(loc, "ExecApproachFailed", cs, cmd.Runway));
        }

        private static (bool ok, string feedback) ExecuteWaypoint(VoiceCommandResult cmd, Aircraft ac, string loc)
        {
            if (ac == null)
                return (false, LocMsg(loc, "ExecAirborneNotFound", cmd.Aircraft));

            var wp = FindMatchingWaypoint(cmd.Waypoint, cmd.ColorHint, ac);
            // A destination can disappear or be replaced while speech is being decoded.
            if (wp == null || (cmd.RecordedMap is RecordedMap snapshot && !string.IsNullOrEmpty(cmd.Waypoint) &&
                snapshot.Fixes.TryGetValue(cmd.Waypoint, out var original) && original != wp))
                return (false, LocMsg(loc, "ExecWaypointNotFound", cmd.Waypoint));

            if (!wp.Interactable || wp.Invisible || !ApplyFlightCommand(ac, waypoint: wp) ||
                !(wp is PlaceableWaypoint placeable ? ac.HARWNxtWP == placeable : ac.NextWayPoint == wp.transform))
                return (false, LocMsg(loc, "ExecWaypointCrowded"));

            string cs = ExtractCleanCallsign(ac);
            string wpLabel = VoiceDestinationLabels.NameOf(wp);
            if (string.IsNullOrWhiteSpace(wpLabel)) wpLabel = cmd.Waypoint;
            return (true, LocMsg(loc, "ExecDirectTo", cs, wpLabel));
        }

        private static bool ApplyFlightCommand(Aircraft ac, Runway runway = null, Waypoint waypoint = null,
            float? heading = null, Vector2? threshold = null)
        {
            try
            {
                ac.OnPointDown();
                if (!ac.inCommand || Aircraft.CurrentCommandingAircraft != ac) return false;
                Aircraft.CurrentCommandingRunway = runway;
                Aircraft.CurrentCommandingWaypoint = waypoint;
                if (heading.HasValue) ac.Arrow.transform.rotation = Quaternion.Euler(0, 0, 90f - heading.Value);
                LandingEndPatch.Owner = ac;
                LandingEndPatch.Target = runway;
                LandingEndPatch.Point = threshold;
                ac.OnPointUp(true);
                return true;
            }
            finally
            {
                LandingEndPatch.Owner = null;
                LandingEndPatch.Target = null;
                LandingEndPatch.Point = null;
                if (Aircraft.CurrentCommandingAircraft == ac)
                {
                    ac.inCommand = false;
                    Aircraft.CurrentCommandingAircraft = null;
                    Aircraft.CurrentCommandingRunway = null;
                    Aircraft.CurrentCommandingWaypoint = null;
                }
            }
        }

        public static Aircraft FindMatchingAircraft(string queryCallsign, string colorHint = null, bool requireControllableAirborne = false)
        {
            var all = GetAllAircraftSafe();
            if (!string.IsNullOrWhiteSpace(queryCallsign))
            {
                foreach (var ac in all)
                {
                    if (ac == null || ac.state == Aircraft.State.Crashed || ac.state == Aircraft.State.TouchedDown)
                        continue;
                    if (requireControllableAirborne && ac.OnTheGround)
                        continue;

                    string cs = ExtractCleanCallsign(ac);
                    if (CallsignMatches(cs, queryCallsign))
                        return ac;
                }
            }
            else if (!string.IsNullOrWhiteSpace(colorHint))
            {
                var matches = all.Where(ac =>
                    ac != null &&
                    ac.state != Aircraft.State.Crashed &&
                    ac.state != Aircraft.State.TouchedDown &&
                    (!requireControllableAirborne || !ac.OnTheGround) &&
                    string.Equals(ac.colorCode.ToString(), colorHint, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 1)
                    return matches[0];
            }
            return null;
        }

        private static bool CallsignMatches(string sceneCallsign, string spokenCallsign)
        {
            if (string.IsNullOrEmpty(sceneCallsign) || string.IsNullOrEmpty(spokenCallsign))
                return false;
            if (string.Equals(sceneCallsign, spokenCallsign, StringComparison.OrdinalIgnoreCase))
                return true;

            var m1 = Regex.Match(sceneCallsign.Trim(), @"^([A-Za-z]+)\s*(\d+)$");
            var m2 = Regex.Match(spokenCallsign.Trim(), @"^([A-Za-z]+)\s*(\d+)$");
            if (!m1.Success || !m2.Success || m1.Groups[2].Value != m2.Groups[2].Value)
                return false;

            string p1 = m1.Groups[1].Value;
            string p2 = m2.Groups[1].Value;
            if (AirlineCatalog.FullWordToIcao.TryGetValue(p1, out var p1Icao) &&
                string.Equals(p1Icao, p2, StringComparison.OrdinalIgnoreCase))
                return true;
            if (AirlineCatalog.FullWordToIcao.TryGetValue(p2, out var p2Icao) &&
                string.Equals(p2Icao, p1, StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        public static bool FindMatchingRunway(string runwayName, out Runway matched, out bool isStartEnd)
        {
            matched = null;
            isStartEnd = true;
            if (string.IsNullOrWhiteSpace(runwayName))
                return false;

            string norm = runwayName.Trim().ToUpperInvariant().Replace(" ", "");
            var m = Regex.Match(norm, @"^(\d{1,2})([LRC]?)$");
            if (!m.Success) return false;

            int num = int.Parse(m.Groups[1].Value);
            if (num == 0) num = 36;
            string side = m.Groups[2].Value;

            foreach (var rwy in GetAllRunwaysSafe())
            {
                if (rwy == null) continue;
                string startSide = VoiceStartSide(rwy);
                bool start = HeadingToRunwayNumber(rwy.nominalHeading) == num && (side.Length == 0 || side == startSide);
                bool end = HeadingToRunwayNumber(rwy.nominalHeading + 180) == num && (side.Length == 0 || side == FlipSide(startSide));
                if (!start && !end) continue;
                if (matched != null) { matched = null; return false; }
                matched = rwy;
                isStartEnd = start;
            }
            return matched != null;
        }

        private static Waypoint FindMatchingWaypoint(string wpName, string colorHint, Aircraft ac)
        {
            var all = GetAllWaypointsSafe().Where(VoiceDestinationLabels.CanTarget).Distinct().ToArray();
            if (!string.IsNullOrWhiteSpace(wpName))
            {
                string name = wpName.Trim();
                var named = all.Where(w => string.Equals(VoiceDestinationLabels.NameOf(w), name,
                    StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (named.Length == 1) return named[0];
                if (named.Length > 1 || !string.Equals(name, colorHint, StringComparison.OrdinalIgnoreCase)) return null;
            }
            if (string.IsNullOrWhiteSpace(colorHint)) return null;
            var colored = all.Where(w => string.Equals(w.colorCode.ToString(), colorHint, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (colored.Length == 1) return colored[0];
            var sameShape = colored.Where(w => ac != null && w.shapeCode == ac.shapeCode).Take(2).ToArray();
            return sameShape.Length == 1 ? sameShape[0] : null;
        }

        public static string ExtractCleanCallsign(Aircraft ac)
        {
            if (ac == null) return "";
            if (!string.IsNullOrWhiteSpace(ac.callsign))
                return ac.callsign.Trim();

            if (ac.callsignText != null && !string.IsNullOrWhiteSpace(ac.callsignText.text))
            {
                string firstLine = ac.callsignText.text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                var m = Regex.Match(firstLine.Trim(), @"^[A-Za-z0-9]+");
                if (m.Success) return m.Value;
            }
            return "";
        }

        private static List<Aircraft> GetAllAircraftSafe()
        {
            try
            {
                if (AircraftManager.Instance != null)
                {
                    var arr = AircraftManager.GetAircraft();
                    if (arr != null)
                        return arr.Where(a => a != null).ToList();
                }
            }
            catch { }
            return UnityEngine.Object.FindObjectsOfType<Aircraft>().ToList();
        }

        private static List<Runway> GetAllRunwaysSafe()
        {
            if (Runway.Runways != null && Runway.Runways.Count > 0)
                return Runway.Runways;
            return UnityEngine.Object.FindObjectsOfType<Runway>().ToList();
        }

        private static List<Waypoint> GetAllWaypointsSafe()
        {
            var result = new List<Waypoint>();
            try
            {
                if (WaypointManager.Instance != null)
                {
                    var wps = WaypointManager.Instance.GetAllWaypoints();
                    if (wps != null) result.AddRange(wps.Where(w => w != null));
                }
            }
            catch { }

            if (result.Count == 0)
                result.AddRange(UnityEngine.Object.FindObjectsOfType<Waypoint>());

            return result;
        }

        private static int HeadingToRunwayNumber(int headingDeg)
        {
            int n = (int)Math.Round(((headingDeg % 360 + 360) % 360) / 10.0);
            return n == 0 ? 36 : n;
        }

        private static string NormalizeSide(string lr)
        {
            if (lr == "L" || lr == "R" || lr == "C") return lr;
            if (string.IsNullOrWhiteSpace(lr)) return "";
            string s = lr.Trim().ToUpperInvariant();
            return (s == "L" || s == "R" || s == "C") ? s : "";
        }

        private static string FlipSide(string side)
        {
            if (side == "L") return "R";
            if (side == "R") return "L";
            return side;
        }

        // Some imported pairs (notably Istanbul 35) have the same nominal
        // heading and side on both strips. Split only an unambiguous parallel
        // pair. Do not rename a valid side, a third strip or a crossing runway.
        private static string VoiceStartSide(Runway runway)
        {
            string side = NormalizeSide(runway.LeftRright);
            if ((side != "L" && side != "R") || Runway.Runways == null) return side;
            Runway peer = null;
            int number = HeadingToRunwayNumber(runway.nominalHeading);
            foreach (var other in Runway.Runways)
            {
                if (other == null || other == runway) continue;
                bool same = HeadingToRunwayNumber(other.nominalHeading) == number;
                if (!same && HeadingToRunwayNumber(other.nominalHeading + 180) != number) continue;
                if (!same || peer != null || NormalizeSide(other.LeftRright) != side) return side;
                peer = other;
            }
            if (peer == null || runway.PILSStart == null || runway.PILSEnd == null ||
                peer.PILSStart == null || peer.PILSEnd == null) return side;
            Vector2 from = runway.PILSStart.position, to = runway.PILSEnd.position;
            Vector2 otherFrom = peer.PILSStart.position, otherTo = peer.PILSEnd.position;
            Vector2 axis = (to - from).normalized, otherAxis = (otherTo - otherFrom).normalized;
            if (Vector2.Dot(axis, otherAxis) < .998f) return side;
            Vector2 midDelta = ((from + to) - (otherFrom + otherTo)) * .5f;
            Vector2 along = (axis + otherAxis).normalized;
            float right = midDelta.x * along.y - midDelta.y * along.x;
            return Mathf.Abs(right) < .001f ? side : right < 0 ? "L" : "R";
        }

        private static void AddRunwayName(List<string> list, string name)
        {
            if (!string.IsNullOrEmpty(name) && !list.Contains(name))
                list.Add(name);
        }

        internal static string RunwayEndName(Runway rwy, bool start)
        {
            string side = VoiceStartSide(rwy);
            return HeadingToRunwayNumber(rwy.nominalHeading + (start ? 0 : 180)).ToString("D2") + (start ? side : FlipSide(side));
        }

        internal static string ReadbackSide(Runway runway, bool start, string original)
        {
            string side = VoiceStartSide(runway);
            return side == NormalizeSide(runway.LeftRright) ? original : (start ? side : FlipSide(side));
        }

        private static string LandingRunwayName(Aircraft aircraft)
        {
            var rwy = aircraft.LandingRunway;
            bool start = rwy.PILSEnd == null || (rwy.PILSStart != null &&
                Vector2.Distance(aircraft.landingStartPoint, rwy.PILSStart.position) <=
                Vector2.Distance(aircraft.landingStartPoint, rwy.PILSEnd.position));
            return RunwayEndName(rwy, start);
        }
    }
    [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.GetClosestRunwayPoint))]
    internal static class LandingEndPatch
    {
        internal static Aircraft Owner;
        internal static Runway Target;
        internal static Vector2? Point;

        private static bool Prefix(Aircraft __instance, Runway runway, ref Vector2 __result)
        {
            if (!Point.HasValue || Owner != __instance || (runway ?? Aircraft.CurrentCommandingRunway) != Target) return true;
            __result = Point.Value;
            return false;
        }
    }

    // The original readback would otherwise repeat the duplicated side even
    // though the voice command has selected a distinct physical runway.
    [HarmonyPatch(typeof(AircraftVoiceAndSubtitlesController), nameof(AircraftVoiceAndSubtitlesController.PlayLandingProfileEstablished))]
    internal static class VoiceLandingReadbackPatch
    {
        private static void Prefix(AircraftVoiceAndSubtitlesController __instance, ref string leftRight)
        {
            var runway = LandingEndPatch.Target;
            var owner = LandingEndPatch.Owner;
            if (owner == null || owner.aircraftVoiceAndSubtitles != __instance ||
                runway == null || !LandingEndPatch.Point.HasValue) return;
            bool start = LandingEndPatch.Point.Value == (Vector2)runway.PILSStart.position;
            leftRight = GameCommandExecutor.ReadbackSide(runway, start, leftRight);
        }
    }
}
