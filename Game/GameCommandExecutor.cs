using MiniAirways.Presentation;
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
            internal readonly List<Fix> Fixes = new();
            internal readonly Dictionary<Aircraft, ShapeCode.Option> Shapes = new();
            internal readonly List<RunwayEnd> Ends = new();
            internal readonly List<CorridorInput.Entry> Entrances = new();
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
            if (ac == null || string.IsNullOrWhiteSpace(callsign) || AircraftLabels.HasFixedCallsign(ac))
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

            vocab.HasFlightAdjustments = RealisticFlightInput.Available;
            CorridorInput.Collect(vocab.Entrances);
            foreach (var entry in vocab.Entrances) vocab.CorridorIds.Add(entry.Id);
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
                if (!string.IsNullOrEmpty(cs))
                {
                    vocab.Flights.Add((cs, ac));
                    vocab.Shapes[ac] = ac.shapeCode;
                }
                if (!string.IsNullOrEmpty(cs))
                {
                    if (vocab.ActiveAircraftCallsigns.Contains(cs, StringComparer.OrdinalIgnoreCase))
                        vocab.SupporterCallsigns.Remove(cs);
                    else
                    {
                        vocab.ActiveAircraftCallsigns.Add(cs);
                        if (AircraftLabels.IsSupporter(ac)) vocab.SupporterCallsigns.Add(cs);
                    }
                }

                bool rolling = RealisticFlightInput.Rolling(ac);
                if ((!ac.OnTheGround || rolling) && !string.IsNullOrEmpty(cs))
                {
                    bool canLand = ac.direction == Aircraft.Direction.Inbound && !ModCompatibilityController.IsTransit(ac);
                    if (canLand && ModCompatibilityController.RestrictedLanding(ac)) vocab.LandingExceptions.Add(cs);
                    vocab.AirborneAircraft.Add(new AirborneAircraftInfo
                    {
                        Callsign = cs,
                        ColorName = ac.colorCode.ToString(),
                        CanReceiveCommand = ac.isActiveAndEnabled && ac.commandBehaviour == CommandBehaviour.ReceiveAndFollow,
                        Rolling = rolling,
                        CanAdjustAltitude = RealisticFlightInput.AllowsStep(ac, true),
                        CanAdjustSpeed = RealisticFlightInput.AllowsStep(ac, false),
                        IsInbound = canLand && !rolling
                    });
                }
            }

            vocab.Departures = apronRegistry.CurrentEntries.ToArray();
            foreach (var ap in vocab.Departures)
            {
                if (ModCompatibilityController.RestrictedTakeoff(ap.Task)) vocab.TakeoffExceptions.Add(ap.Callsign);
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
                if (rwy == null || !rwy.isActiveAndEnabled || ModCompatibilityController.IsRealisticRunwayClosed(rwy)) continue;
                string startDesig = RunwayEndName(rwy, true);
                bool startTakeoff = (!rwy.DisableTakeoffStart || vocab.TakeoffExceptions.Count != 0) && rwy.TakeoffStart != null;
                bool startLand = !rwy.DisablePILSStart || vocab.LandingExceptions.Count != 0;
                if (startTakeoff || startLand)
                {
                    vocab.Ends.Add(new RunwayEnd(rwy, true, startDesig));
                    AddRunwayName(vocab.RunwayNames, startDesig);
                    Vector3 pos = rwy.TakeoffStart != null ? rwy.TakeoffStart.transform.position :
                                  (rwy.PILSStart != null ? rwy.PILSStart.position : rwy.transform.position);
                    vocab.RunwaySpatials.Add(new RunwaySpatialInfo
                    {
                        Designator = startDesig,
                        ScreenX = pos.x,
                        ScreenY = pos.y,
                        CanTakeoff = startTakeoff,
                        CanLand = startLand,
                        RestrictedLanding = rwy.DisablePILSStart,
                        RestrictedTakeoff = rwy.DisableTakeoffStart
                    });
                }

                string endDesig = RunwayEndName(rwy, false);
                bool endTakeoff = (!rwy.DisableTakeoffEnd || vocab.TakeoffExceptions.Count != 0) && rwy.TakeoffEnd != null;
                bool endLand = !rwy.DisablePILSEnd || vocab.LandingExceptions.Count != 0;
                if (endTakeoff || endLand)
                {
                    vocab.Ends.Add(new RunwayEnd(rwy, false, endDesig));
                    AddRunwayName(vocab.RunwayNames, endDesig);
                    Vector3 pos = rwy.TakeoffEnd != null ? rwy.TakeoffEnd.transform.position :
                                  (rwy.PILSEnd != null ? rwy.PILSEnd.position : rwy.transform.position);
                    vocab.RunwaySpatials.Add(new RunwaySpatialInfo
                    {
                        Designator = endDesig,
                        ScreenX = pos.x,
                        ScreenY = pos.y,
                        CanTakeoff = endTakeoff,
                        CanLand = endLand,
                        RestrictedLanding = rwy.DisablePILSEnd,
                        RestrictedTakeoff = rwy.DisableTakeoffEnd
                    });
                }
            }

            // Freeze names, colours and shapes before asynchronous recognition.
            var colorSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fix in LiveFixes())
            {
                vocab.Fixes.Add(fix);
                if (!string.IsNullOrWhiteSpace(fix.Name) && names.Add(fix.Name)) vocab.NamedWaypoints.Add(fix.Name);
                if (colorSeen.Add(fix.Color)) vocab.ColorWaypoints.Add(fix.Color);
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
                    ac.state == Aircraft.State.TouchedDown || !SameLiveFlight(ac, cmd.Aircraft, cmd.SubjectColor))
                    return (false, Loc("ExecAircraftChanged"));
                if (cmd.Kind != VoiceCommandKind.Status &&
                    (!MapSpeech.Eligible(recorded, cmd.Kind).Contains(targets[0].callsign, StringComparer.OrdinalIgnoreCase) ||
                     !CommandChecks.IsStep(cmd.Kind) && ac.commandBehaviour != CommandBehaviour.ReceiveAndFollow ||
                     ac.OnTheGround && !RealisticFlightInput.Rolling(ac)))
                    return (false, Loc("ExecAircraftNoCmd"));
            }

            switch (cmd.Kind)
            {
                case VoiceCommandKind.Status:
                    return ExecuteStatus(cmd, ac, loc);
                case VoiceCommandKind.Takeoff:
                    return ExecuteTakeoff(cmd, recorded, apronRegistry, loc);
                case VoiceCommandKind.Land:
                    return ExecuteLand(cmd, recorded, ac, loc);
                case VoiceCommandKind.Climb:
                case VoiceCommandKind.Descend:
                case VoiceCommandKind.SpeedUp:
                case VoiceCommandKind.SlowDown:
                    int level = recorded.HasFlightAdjustments ? RealisticFlightInput.Adjust(ac, cmd.Kind) : 0;
                    if (level < 1 || level > 3) return (false, Loc("ExecAircraftNoCmd"));
                    string key = cmd.Kind is VoiceCommandKind.Climb or VoiceCommandKind.Descend ? "ExecAltitude" : "ExecSpeed";
                    return (true, Loc(key, ExtractCleanCallsign(ac), new string('>', level)));
                case VoiceCommandKind.Corridor:
                    if (!CorridorInput.Enter(ac, cmd.CorridorId, recorded.Entrances))
                        return (false, Loc("ExecCorridorRejected", cmd.CorridorId));
                    return (true, Loc("ExecCorridor", ExtractCleanCallsign(ac), cmd.CorridorId));
                case VoiceCommandKind.Heading:
                    return ExecuteHeading(cmd, ac, loc);
                case VoiceCommandKind.Destination:
                case VoiceCommandKind.Waypoint:
                    return ExecuteWaypoint(cmd, ac, loc);
                default:
                    return (false, Loc("ExecUnsupportedKind"));
            }
        }

        private static bool SameLiveFlight(Aircraft selected, string callsign, string color)
        {
            bool seen = false;
            bool byColor = !string.IsNullOrEmpty(color);
            if (byColor && !string.Equals(selected.colorCode.ToString(), color, StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var other in GetAllAircraftSafe())
            {
                if (other == null || other.state is Aircraft.State.Crashed or Aircraft.State.TouchedDown) continue;
                if (byColor && other != selected && (!other.OnTheGround || RealisticFlightInput.Rolling(other)) &&
                    string.Equals(other.colorCode.ToString(), color, StringComparison.OrdinalIgnoreCase)) return false;
                if (!CallsignMatches(ExtractCleanCallsign(other), callsign)) continue;
                if (seen || !ReferenceEquals(other, selected)) return false;
                seen = true;
            }
            return seen;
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

        private static bool UniqueDepartureColor(TakeoffTask expected, string color)
        {
            var list = TakeoffTaskManager.Instance?.Aprons;
            if (list == null) return false;
            bool seen = false;
            foreach (var apron in list)
            {
                if (apron == null || !apron.isOccupied || apron.takeoffTask == null ||
                    !string.Equals(apron.takeoffTask.colorCode.ToString(), color, StringComparison.OrdinalIgnoreCase)) continue;
                if (seen || apron.takeoffTask != expected) return false;
                seen = true;
            }
            return seen;
        }

        private static (bool ok, string feedback) ExecuteTakeoff(VoiceCommandResult cmd, RecordedMap recorded, ApronCallsignRegistry aprons, string loc)
        {
            var targets = recorded.Departures.Where(e =>
                (cmd.ApronIndex < 0 || e.SlotNumber == cmd.ApronIndex + 1) &&
                (string.IsNullOrEmpty(cmd.Aircraft) || CallsignMatches(e.Callsign, cmd.Aircraft)) &&
                (string.IsNullOrEmpty(cmd.ColorHint) || string.Equals(e.ColorName, cmd.ColorHint, StringComparison.OrdinalIgnoreCase)))
                .Take(2).ToArray();
            var entry = targets.Length == 1 ? targets[0] : null;
            if (entry?.Apron == null || entry.Task == null || !entry.Apron.Interactable ||
                !CommandChecks.SameDeparture(entry.Task, entry.Apron.takeoffTask, entry.Apron.isOccupied) ||
                !CallsignMatches(aprons?.GetCallsign(entry.Task), entry.Callsign) ||
                !recorded.ApronSlots.Any(slot => slot.CanTakeoff && slot.SlotNumber == entry.SlotNumber) ||
                !string.IsNullOrEmpty(cmd.SubjectColor) && !UniqueDepartureColor(entry.Task, cmd.SubjectColor))
                return (false, LocMsg(loc, "ExecApronUnavailable"));

            if (!SameRunwayEnd(recorded, cmd.Runway, cmd.Kind, out var runway, out bool isStartEnd))
                return (false, LocMsg(loc, "ExecRwyAmbiguous", cmd.Runway));

            if (ModCompatibilityController.IsBlockedByHarbinIce(entry.Task))
                return (false, LocMsg(loc, "ExecHarbinIce", entry.Callsign));

            bool disabled = isStartEnd ? runway.DisableTakeoffStart : runway.DisableTakeoffEnd;
            var takeoffRenderer = isStartEnd ? runway.TakeoffStart : runway.TakeoffEnd;
            if (takeoffRenderer == null || ModCompatibilityController.IsRealisticRunwayClosed(runway) ||
                (disabled && !ModCompatibilityController.RestrictedTakeoff(entry.Task)))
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
                    ModCompatibilityController.IsRealisticRunwayClosed(runway) ||
                    ((isStartEnd ? runway.DisableTakeoffStart : runway.DisableTakeoffEnd) &&
                     !ModCompatibilityController.RestrictedTakeoff(task)))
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

            if (!CommandChecks.IsAllowedHeading(hdgInt))
                return (false, LocMsg(loc, "ExecHeadingStep"));

            // Dragging selects a bearing. The game, including its 180 degree tie
            // handling, chooses the turn. Never inject an intermediate vector.
            int expected = CommandChecks.PointerHeading(hdgInt);
            bool rolling = RealisticFlightInput.Rolling(ac);
            if (!ApplyFlightCommand(ac, heading: hdgInt) ||
                !(rolling ? RealisticFlightInput.Queued(ac, null, expected) :
                    ac.manualTurn && Mathf.Abs(Mathf.DeltaAngle(ac.targetManualHeading, expected)) < .01f))
                return (false, LocMsg(loc, "ExecGameRejectedHeading"));

            return (true, LocMsg(loc, rolling ? "ExecPresetHeading" : "ExecHeadingCleared", ExtractCleanCallsign(ac), expected));
        }

        private static (bool ok, string feedback) ExecuteLand(VoiceCommandResult cmd, RecordedMap recorded, Aircraft ac, string loc)
        {
            if (ac == null)
                return (false, LocMsg(loc, "ExecAirborneNotFound", cmd.Aircraft));

            if (ModCompatibilityController.IsTransit(ac))
                return (false, LocMsg(loc, "ExecApproachRejected"));
            if (ac.direction != Aircraft.Direction.Inbound)
                return (false, LocMsg(loc, "ExecOutboundCantLand", ExtractCleanCallsign(ac)));

            if (!SameRunwayEnd(recorded, cmd.Runway, cmd.Kind, out var runway, out bool isStartEnd))
                return (false, LocMsg(loc, "ExecRwyAmbiguous", cmd.Runway));

            bool disabled = isStartEnd ? runway.DisablePILSStart : runway.DisablePILSEnd;
            if (ModCompatibilityController.IsRealisticRunwayClosed(runway) ||
                (disabled && !ModCompatibilityController.RestrictedLanding(ac)))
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
            // Query the same runway selection as a drag at this threshold.
            // A branch that allows either end must not get a second distance veto.
            Vector3 oldPointer = Pointer(ac);
            Vector2 native;
            try
            {
                Pointer(ac) = threshold;
                native = ac.GetClosestRunwayPoint(runway);
            }
            finally { Pointer(ac) = oldPointer; }
            if (native != threshold)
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
            if (wp == null || !(cmd.RecordedMap is RecordedMap snapshot) || !snapshot.Shapes.TryGetValue(ac, out var shape) ||
                !ReferenceEquals(wp, ResolveFix(snapshot.Fixes, cmd.Waypoint, cmd.ColorHint, shape)))
                return (false, LocMsg(loc, "ExecWaypointNotFound", cmd.Waypoint));

            bool rolling = RealisticFlightInput.Rolling(ac);
            if (!wp.Interactable || wp.Invisible || !ApplyFlightCommand(ac, waypoint: wp) ||
                !(rolling ? RealisticFlightInput.Queued(ac, wp, null) :
                    wp is PlaceableWaypoint placeable ? ac.HARWNxtWP == placeable : ac.NextWayPoint == wp.transform))
                return (false, LocMsg(loc, "ExecWaypointCrowded"));

            string cs = ExtractCleanCallsign(ac);
            string wpLabel = VoiceDestinationLabels.NameOf(wp);
            if (string.IsNullOrWhiteSpace(wpLabel)) wpLabel = cmd.Waypoint;
            return (true, LocMsg(loc, rolling ? "ExecPresetDirect" : "ExecDirectTo", cs, wpLabel));
        }

        internal static readonly AccessTools.FieldRef<Aircraft, Vector3> Pointer =
            AccessTools.FieldRefAccess<Aircraft, Vector3>("MousePos");

        private static bool ApplyFlightCommand(Aircraft ac, Runway runway = null, Waypoint waypoint = null,
            float? heading = null, Vector2? threshold = null)
        {
            if (waypoint != null ? !ac.tutorialAllowVectorTo : runway != null ? !ac.tutorialAllowLand : !ac.tutorialAllowFlyHeading)
                return false;
            Vector3 oldPointer = Pointer(ac);
            try
            {
                ac.OnPointDown();
                if (!ac.inCommand || Aircraft.CurrentCommandingAircraft != ac) return false;
                Aircraft.CurrentCommandingRunway = runway;
                Aircraft.CurrentCommandingWaypoint = waypoint;
                if (heading.HasValue) ac.Arrow.transform.rotation = Quaternion.Euler(0, 0, 90f - heading.Value);
                if (threshold.HasValue) Pointer(ac) = threshold.Value;
                VoiceLandingReadbackPatch.Owner = ac;
                VoiceLandingReadbackPatch.Target = runway;
                VoiceLandingReadbackPatch.Point = threshold;
                // The realism mod intercepts a visible arrow on release and
                // stores the order until liftoff. Do not change the aircraft state.
                if (RealisticFlightInput.Rolling(ac)) ac.Arrow.SetActive(true);
                ac.OnPointUp(true);
                return true;
            }
            finally
            {
                Pointer(ac) = oldPointer;
                VoiceLandingReadbackPatch.Owner = null;
                VoiceLandingReadbackPatch.Target = null;
                VoiceLandingReadbackPatch.Point = null;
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

        // Remember the physical strip and threshold, not just its spoken name.
        // During recognition a closure, rebuild or side renumbering can change it.
        private readonly struct RunwayEnd
        {
            internal readonly Runway Strip;
            internal readonly bool Start;
            internal readonly string Name;
            internal readonly Transform Landing, Departure;
            internal RunwayEnd(Runway strip, bool start, string name)
            {
                Strip = strip;
                Start = start;
                Name = name;
                Landing = start ? strip.PILSStart : strip.PILSEnd;
                var point = start ? strip.TakeoffStart : strip.TakeoffEnd;
                Departure = point == null ? null : point.transform;
            }
        }

        private static bool SameRunwayEnd(RecordedMap recorded, string name, VoiceCommandKind kind,
            out Runway runway, out bool start)
        {
            if (!FindMatchingRunway(name, out runway, out start) || !runway.isActiveAndEnabled) return false;
            var now = new RunwayEnd(runway, start, RunwayEndName(runway, start));
            bool takeoff = kind == VoiceCommandKind.Takeoff;
            var point = takeoff ? now.Departure : now.Landing;
            if (point == null) return false;
            bool found = false;
            foreach (var end in recorded.Ends)
            {
                if (end.Name != now.Name) continue;
                if (found || end.Start != start || !ReferenceEquals(end.Strip, runway) ||
                    !ReferenceEquals(takeoff ? end.Departure : end.Landing, point)) return false;
                found = true;
            }
            return found;
        }

        private readonly struct Fix
        {
            internal readonly Waypoint Point;
            internal readonly string Name, Color;
            internal readonly ShapeCode.Option Shape;

            internal Fix(Waypoint point)
            {
                Point = point;
                Name = VoiceDestinationLabels.NameOf(point);
                Color = point.colorCode.ToString();
                Shape = point.shapeCode;
            }
        }

        private static IEnumerable<Fix> LiveFixes()
        {
            foreach (var point in GetAllWaypointsSafe().Distinct())
                if (VoiceDestinationLabels.CanTarget(point)) yield return new Fix(point);
        }

        private static Waypoint ResolveFix(IEnumerable<Fix> fixes, string name, string color, ShapeCode.Option shape)
        {
            name = name?.Trim();
            int names = 0, colors = 0, shapes = 0;
            Waypoint named = null, colored = null, sameShape = null;
            foreach (var fix in fixes)
            {
                if (!string.IsNullOrEmpty(name) && string.Equals(fix.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    names++;
                    named = fix.Point;
                }
                if (string.IsNullOrEmpty(color) || !string.Equals(fix.Color, color, StringComparison.OrdinalIgnoreCase)) continue;
                colors++;
                colored = fix.Point;
                if (fix.Shape == shape) { shapes++; sameShape = fix.Point; }
            }
            if (names != 0) return names == 1 ? named : null;
            if (!string.IsNullOrEmpty(name) && !string.Equals(name, color, StringComparison.OrdinalIgnoreCase)) return null;
            return colors == 1 ? colored : shapes == 1 ? sameShape : null;
        }

        private static Waypoint FindMatchingWaypoint(string wpName, string colorHint, Aircraft ac)
        {
            if (ac == null) return null;
            // Match the pointer's navigation rules. The transit service checks
            // handoff eligibility on arrival, not when selecting a destination.
            return ResolveFix(LiveFixes(), wpName, colorHint, ac.shapeCode);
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
    // The original readback would otherwise repeat the duplicated side even
    // though the voice command has selected a distinct physical runway.
    [HarmonyPatch(typeof(AircraftVoiceAndSubtitlesController), nameof(AircraftVoiceAndSubtitlesController.PlayLandingProfileEstablished))]
    internal static class VoiceLandingReadbackPatch
    {
        internal static Aircraft Owner;
        internal static Runway Target;
        internal static Vector2? Point;

        private static void Prefix(AircraftVoiceAndSubtitlesController __instance, ref string leftRight)
        {
            var runway = Target;
            if (Owner == null || Owner.aircraftVoiceAndSubtitles != __instance || runway == null || !Point.HasValue) return;
            bool start = Point.Value == (Vector2)runway.PILSStart.position;
            leftRight = GameCommandExecutor.ReadbackSide(runway, start, leftRight);
        }
    }
}
