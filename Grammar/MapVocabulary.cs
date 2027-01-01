using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniAirwaysVoiceMod.Grammar
{
    public sealed class ApronSlotInfo
    {
        public bool CanTakeoff { get; set; } = true;
        public int SlotNumber { get; set; }
        public string Callsign { get; set; }
        public string ColorName { get; set; }
    }

    public sealed class AirborneAircraftInfo
    {
        public string Callsign { get; set; }
        public string ColorName { get; set; }
        public bool CanReceiveCommand { get; set; } = true;
        public bool IsInbound { get; set; }
        internal bool Rolling { get; set; }
        internal bool? CanAdjustAltitude { get; set; }
        internal bool? CanAdjustSpeed { get; set; }
    }

    public sealed class RunwaySpatialInfo
    {
        public string Designator { get; set; }
        public float ScreenX { get; set; }
        public float ScreenY { get; set; }
        public bool CanTakeoff { get; set; }
        public bool CanLand { get; set; }
        internal bool RestrictedLanding { get; set; }
        internal bool RestrictedTakeoff { get; set; }
    }

    public class MapVocabulary
    {
        public string Language { get; set; } = "zh-CN";
        internal AirportRadio Airport { get; set; }
        // Snapshot the eligible subjects, not the entire live aircraft graph.
        internal readonly HashSet<string> LandingExceptions = new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> TakeoffExceptions = new(StringComparer.OrdinalIgnoreCase);

        internal bool CanUse(RunwaySpatialInfo end, bool takeoff, string callsign) => takeoff
            ? end.CanTakeoff && (!end.RestrictedTakeoff || TakeoffExceptions.Contains(callsign))
            : end.CanLand && (!end.RestrictedLanding || LandingExceptions.Contains(callsign));
        internal bool HasTrafficState { get; set; }
        // A recording may name a live supporter even outside this airport's
        // airline list. Never infer that exception from the shape of a callsign.
        internal readonly HashSet<string> SupporterCallsigns = new(StringComparer.OrdinalIgnoreCase);

        internal bool HasUniqueSupporter(string id) =>
            HasTrafficState && SupporterCallsigns.Contains(id) &&
            ActiveAircraftCallsigns.Count(c => string.Equals(c, id, StringComparison.OrdinalIgnoreCase)) == 1 &&
            !ApronSlots.Any(s => string.Equals(s.Callsign, id, StringComparison.OrdinalIgnoreCase));
        internal bool HasFlightAdjustments { get; set; }
        internal readonly List<int> CorridorIds = new();
        internal bool LockPracticeLanguage { get; set; }
        internal bool EnglishOnly => Airport?.EnglishOnly == true;
        internal bool SingleLanguage => EnglishOnly || LockPracticeLanguage;
        public bool BeginnerMode { get; set; } = false;
        public List<string> ActiveAircraftCallsigns { get; } = new List<string>();
        public List<AirborneAircraftInfo> AirborneAircraft { get; } = new List<AirborneAircraftInfo>();
        public List<ApronSlotInfo> ApronSlots { get; } = new List<ApronSlotInfo>();
        public List<string> RunwayNames { get; } = new List<string>();
        public List<RunwaySpatialInfo> RunwaySpatials { get; } = new List<RunwaySpatialInfo>();
        public List<string> NamedWaypoints { get; } = new List<string>();
        public List<string> ColorWaypoints { get; } = new List<string>();
        public List<(string Code, string Name)> MapAirlines { get; } = new List<(string, string)>();

        public static MapVocabulary CreateTestSample()
        {
            var v = new MapVocabulary { Language = "zh-CN", BeginnerMode = false };
            v.MapAirlines.Add(("CES", "东方"));
            v.MapAirlines.Add(("CQH", "春秋"));
            v.ActiveAircraftCallsigns.Add("CES2043");
            v.RunwayNames.AddRange(new[] { "34R", "34L", "16R", "16L" });
            v.NamedWaypoints.Add("Whiskey");
            return v;
        }

        public static MapVocabulary CreateSandboxSample(string language, bool beginnerMode)
        {
            var v = new MapVocabulary
            {
                Language = string.IsNullOrWhiteSpace(language) ? "zh-CN" : language,
                BeginnerMode = beginnerMode
            };
            bool chinese = v.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string departure = VoiceTutorial.Items[0].Callsign(chinese);
            string inbound = VoiceTutorial.Items[1].Callsign(chinese);
            string outbound = VoiceTutorial.Items[2].Callsign(chinese);
            string standby = chinese ? "DKH381" : "BAW381";
            v.ActiveAircraftCallsigns.AddRange(VoiceTutorial.Items.Select(item => item.Callsign(chinese)));
            v.ActiveAircraftCallsigns.Add(standby);
            foreach (var airline in VoiceAirlines.For(chinese))
                if (v.ActiveAircraftCallsigns.Any(cs => cs.StartsWith(airline.Code, StringComparison.Ordinal)))
                    v.MapAirlines.Add((airline.Code, airline.Spoken(chinese)));
            v.ApronSlots.Add(new ApronSlotInfo { SlotNumber = 1, Callsign = departure, ColorName = "Red" });
            v.ApronSlots.Add(new ApronSlotInfo { SlotNumber = 2, Callsign = standby, ColorName = "Yellow" });
            v.AirborneAircraft.Add(new AirborneAircraftInfo { Callsign = outbound, ColorName = "LightBlue", IsInbound = false });
            v.AirborneAircraft.Add(new AirborneAircraftInfo { Callsign = inbound, ColorName = "Green", IsInbound = true });

            var takeoffRunway = VoiceTutorial.Items[0].Target(chinese);
            var landingRunway = VoiceTutorial.Items[1].Target(chinese);
            v.RunwayNames.AddRange(new[] { takeoffRunway, landingRunway });
            v.RunwaySpatials.Add(new RunwaySpatialInfo { Designator = landingRunway, ScreenX = -220f, ScreenY = 0f, CanTakeoff = true, CanLand = true });
            v.RunwaySpatials.Add(new RunwaySpatialInfo { Designator = takeoffRunway, ScreenX = 220f, ScreenY = 0f, CanTakeoff = true, CanLand = true });
            v.NamedWaypoints.AddRange(new[] { VoiceTutorial.Items[3].Target(chinese), VoiceTutorial.Items[4].Target(chinese) });
            v.ColorWaypoints.AddRange(new[] { "LightBlue", "Yellow" });
            return v;
        }

        public static string[] GetSandboxPrompts(bool zh, bool beginnerMode)
        {
            var prompts = new[] { 0, 3, 1 }.Select(i => zh ? VoiceTutorial.Items[i].Chinese : VoiceTutorial.Items[i].English).ToArray();
            if (beginnerMode) prompts[0] += zh ? " / 红色飞机在右边起飞" : " / red aircraft take off on the right";
            return prompts;
        }

        public static readonly Dictionary<string, string[]> ColorAliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Yellow"] = new[] { "黄", "黄色", "yellow" },
            ["Red"] = new[] { "红", "红色", "red" },
            ["Orange"] = new[] { "橙", "橙色", "橘", "橘色", "orange" },
            ["LightBlue"] = new[] { "蓝", "蓝色", "浅蓝", "天蓝", "blue", "light blue", "lightblue" },
            ["Green"] = new[] { "绿", "绿色", "green" },
            ["Pink"] = new[] { "粉", "粉色", "粉红", "品红", "pink" }
        };

        public string NormalizeRunway(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                return null;

            string norm = candidate.Trim().ToUpperInvariant().Replace(" ", "");
            foreach (var r in RunwayNames)
            {
                if (string.Equals(r, norm, StringComparison.OrdinalIgnoreCase))
                    return r;
            }

            string numPart = "";
            string sidePart = "";
            foreach (char c in norm)
            {
                if (char.IsDigit(c)) numPart += c;
                else if (c == 'L' || c == 'R' || c == 'C') sidePart += c;
            }
            if (int.TryParse(numPart, out int n))
            {
                if (n == 0) n = 36;
                string padded = n.ToString("D2") + sidePart;
                string unpadded = n.ToString() + sidePart;
                foreach (var r in RunwayNames)
                {
                    if (string.Equals(r, padded, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(r, unpadded, StringComparison.OrdinalIgnoreCase))
                        return r;
                }
            }
            return null;
        }

        /// <summary>
        /// Resolves spatial runway descriptions in Beginner Mode (e.g. "left" / "左边" / "right" / "右边" / "top" / "bottom").
        /// </summary>
        public string ResolveSpatialRunway(string directionHint, bool forTakeoff) =>
            ResolveSpatialRunway(directionHint, forTakeoff, null);

        internal string ResolveSpatialRunway(string directionHint, bool forTakeoff, string callsign)
        {
            var candidates = RunwaySpatials
                .Where(r => CanUse(r, forTakeoff, callsign))
                .ToList();

            // Fallback to RunwayNames when spatial coordinates aren't populated (e.g. offline tests)
            if (RunwaySpatials.Count == 0 && RunwayNames.Count > 0)
            {
                if (directionHint == "L" || directionHint == "R")
                {
                    var sideMatches = RunwayNames.Where(r => r.EndsWith(directionHint, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (sideMatches.Count == 1)
                        return sideMatches[0];
                }
                else if (directionHint == "ANY" && RunwayNames.Count == 1)
                {
                    return RunwayNames[0];
                }
                return null;
            }

            if (candidates.Count == 0)
                return null;

            if (directionHint == "ANY")
                return candidates.Count == 1 ? candidates[0].Designator : null;

            if (directionHint == "L" || directionHint == "R")
            {
                // Prefer matching runway side designation if available (e.g. left parallel runway 16L/34L)
                var sideMatches = candidates.Where(c => c.Designator.EndsWith(directionHint, StringComparison.OrdinalIgnoreCase)).ToList();
                if (sideMatches.Count == 1)
                    return sideMatches[0].Designator;
                if (sideMatches.Count > 1)
                {
                    var orderedSide = (directionHint == "L"
                        ? sideMatches.OrderBy(c => c.ScreenX)
                        : sideMatches.OrderByDescending(c => c.ScreenX))
                        .ThenByDescending(c => c.ScreenY)
                        .ToList();
                    return orderedSide[0].Designator;
                }

                if (directionHint == "L")
                {
                    var ordered = candidates.OrderBy(c => c.ScreenX).ThenByDescending(c => c.ScreenY).ToList();
                    if (ordered.Count == 1 || ordered[0].ScreenX < ordered[1].ScreenX - 0.1f)
                        return ordered[0].Designator;
                }
                else
                {
                    var ordered = candidates.OrderByDescending(c => c.ScreenX).ThenByDescending(c => c.ScreenY).ToList();
                    if (ordered.Count == 1 || ordered[0].ScreenX > ordered[1].ScreenX + 0.1f)
                        return ordered[0].Designator;
                }
            }
            else if (directionHint == "U")
            {
                var ordered = candidates.OrderByDescending(c => c.ScreenY).ToList();
                if (ordered.Count == 1 || ordered[0].ScreenY > ordered[1].ScreenY + 0.1f)
                    return ordered[0].Designator;
            }
            else if (directionHint == "D")
            {
                var ordered = candidates.OrderBy(c => c.ScreenY).ToList();
                if (ordered.Count == 1 || ordered[0].ScreenY < ordered[1].ScreenY - 0.1f)
                    return ordered[0].Designator;
            }

            return null;
        }

        public string ResolveColorName(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                return null;
            string t = token.Trim();
            foreach (var kv in ColorAliases)
            {
                if (string.Equals(kv.Key, t, StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
                foreach (var alias in kv.Value)
                {
                    if (string.Equals(alias, t, StringComparison.OrdinalIgnoreCase))
                        return kv.Key;
                }
            }
            return null;
        }
    }

    // All target types share a single pool. Even crowded workshop maps use
    // complete spoken words, with a second word only once the pool is full.
    internal static class VoicePointNames
    {
        internal static IEnumerable<string> StandardNames => Names;

        static readonly string[] Names = {
            "Tango", "Victor", "Echo", "Lima", "Alpha", "Bravo", "Delta", "Oscar",
            "Kilo", "Mike", "Sierra", "Romeo", "Whiskey", "Charlie", "Hotel", "Zulu",
            "Golf", "India", "Papa", "November", "Yankee", "Uniform", "Foxtrot", "Quebec",
            "Juliet", "Xray", "Lindy", "Saber", "Vocal", "Nomad"
        };

        // A clearly named but absent standard fix must not be redirected to
        // a similarly spelled custom point on the current map.
        static readonly Lazy<PhoneticLexicon> Standard =
            new Lazy<PhoneticLexicon>(() => PinyinPhonetics.BuildWaypointLexicon(Names));
        internal static bool KnownAlias(string syllables) => Standard.Value.ContainsKeyOrAmbiguous(syllables);

        internal static string Allocate(HashSet<string> reserved)
        {
            for (int index = 0; ; index++)
            {
                string name = Names[index % Names.Length];
                for (int group = index / Names.Length; group > 0; group = (group - 1) / Names.Length)
                    name = Names[(group - 1) % Names.Length] + " " + name;
                if (reserved.Add(name)) return name;
            }
        }
    }
}
