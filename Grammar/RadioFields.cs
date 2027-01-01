using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MiniAirwaysVoiceMod.Core;

namespace MiniAirwaysVoiceMod.Grammar
{
    // Fallback only. Parse one complete instruction, then compare each weak
    // field to the alternatives for that field. No whole-sentence edit distance.
    internal sealed class RadioFields
    {
        const string Subject = @"^(?<call>[\u3400-\u9fff0-9A-Za-z]{3,11}?)";
        const string Word = @"[\u3400-\u9fff]{2}";
        const string Number = @"[\u3400-\u9fff0-9]";
        const string Clearance = @"(?<permit>可以|准许|准予|批准|允许|同意)(?<verb>" + Word + ")";
        const string Strip = @"(?<strip>" + Word + ")(?<id>" + Number + @"{2})(?<side>[左右中座作坐有油又佑组所LRC]?)";
        static readonly Regex LandingOrTakeoff = new Regex(Subject + "(?:" + Clearance + Strip + "|" + Strip + Clearance + ")$");
        static readonly Regex Heading = new Regex(Subject + "(?<turn>左转|右转|向左|向右|左拐|右拐)?(?<cue>" +
            Word + ")(?<degrees>" + Number + "{3})度?$");
        static readonly Regex Route = new Regex(Subject +
            @"(?<route>(?:直飞|飞往|飞航点|前往)(?:航点|目的地)?[a-zA-Z0-9\u3400-\u9fff]{1,16}|报告状态|回报状态)$");
        static readonly Regex Id = new Regex(@"^([A-Za-z]+)([0-9]{3,4})$");
        static readonly Regex Chinese = new Regex(@"^[\u3400-\u9fff]{2,7}$");
        static readonly Regex Unit = new Regex(@"[百千万十]");
        static readonly Regex SpeechSpace = new Regex(@"[\s，,、]");
        static readonly string[] Verbs = { "起飞", "降落", "着陆", "落地" };

        internal readonly string Words;
        readonly string aircraft, target;
        readonly VoiceCommandKind kind;

        RadioFields(string words, string aircraft, VoiceCommandKind kind, string target)
        {
            Words = words;
            this.aircraft = aircraft;
            this.kind = kind;
            this.target = target;
        }

        internal static bool HasUnit(string text) => Unit.IsMatch(text);

        internal static string SideCode(string side)
        {
            if (side.Length == 0) return "";
            if (side == "组" || side == "所") return "L";
            return PinyinPhonetics.SideSyllables.TryGetValue(PinyinPhonetics.ToSyllableStream(side), out var value)
                ? value : null;
        }

        internal bool Agrees(VoiceCommandResult result, MapVocabulary map)
        {
            if (!result.Accepted || result.Kind != kind ||
                aircraft != null && !string.Equals(result.Aircraft, aircraft, StringComparison.OrdinalIgnoreCase) ||
                !CommandParser.ExactSceneSubject(Words, result.Aircraft, map) ||
                !MapSpeech.Eligible(map, kind).Contains(result.Aircraft, StringComparer.OrdinalIgnoreCase)) return false;
            if (kind == VoiceCommandKind.Heading)
                return int.TryParse(result.Heading, out int angle) && CommandChecks.IsExactHeading(angle) &&
                    (target == null || result.Heading == target);
            if (target != null) return string.Equals(map.NormalizeRunway(target), result.Runway, StringComparison.OrdinalIgnoreCase);
            return true;
        }

        static bool NearWord(string heard, string word)
        {
            if (heard == word) return true;
            var a = PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(heard));
            var b = PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(word));
            if (a.Count != 2 || b.Count != 2) return false;
            // Require at least one matching syllable. Never use this fold
            // outside the action/runway slots, especially not for negation.
            bool Near(string l, string r) => MandarinRepair.Distance(l, r) <= .65 ||
                MapSpeech.NearSyllable(l,r) ||
                l == "zhui/" && r == "zfei/" || l == "zdiao/" && r == "zdao/";
            return a[0] == b[0] && Near(a[1],b[1]) || a[1] == b[1] && Near(a[0],b[0]);
        }

        // A cut carrier is usable only with every digit present. Generic
        // suffixes on their own, e.g. 航, do not establish an airline.
        static bool CarrierFragment(string heard, string alias)
        {
            if (heard.Length + 1 != alias.Length || heard == "航" || heard == "航空") return false;
            string key = PinyinPhonetics.ToSyllableStream(heard);
            for (int i = 0; i < alias.Length; i++)
                if (key == PinyinPhonetics.ToSyllableStream(alias.Remove(i, 1))) return true;
            return false;
        }

        static bool UnitLike(char c)
        {
            string sound = PinyinPhonetics.ToSyllableStream(c.ToString());
            return sound == "zbai/" || sound == "zqian/" || sound == "zwan/" || sound == "zshi-unit/";
        }

        // Only a single misplaced numeral unit or a known ASR fragment may
        // act as an uncertain digit. A plainly spoken different number is final.
        static bool MatchNumber(string heard, string number, bool beginner, out bool weak)
        {
            weak = false;
            if (!beginner && MapSpeech.HasCasualFlightSound(heard)) return false;
            var mask = MandarinRepair.NumberMask(heard, number.Length);
            if (mask == null || mask.Length != number.Length || !MandarinRepair.Fits(mask, number)) return false;
            int slot = mask.IndexOf('?');
            if (slot < 0) return true;
            weak = true;
            if (slot > 0 && slot < mask.Length - 1 && UnitLike(heard[slot]))
            {
                // Explicit cardinal constructions retain their original
                // interpretation. Do not reinterpret e.g. 二百零五 or 二百七十.
                return beginner && !(heard.Length == 4 && slot == 1 && "零〇".IndexOf(heard[2]) >= 0);
            }
            string sound = PinyinPhonetics.ToSyllableStream(heard[slot].ToString());
            return MapSpeech.FlightSounds.TryGetValue(sound, out var d) && d[0] == number[slot];
        }

        internal static bool SplitIdentity(string text, MapVocabulary map)
        {
            var split = Regex.Match(text, @"^([^\s,，、]+)[\s,，、]+(?=[0-9零〇幺一二两三四五六七拐八九洞])");
            if (!split.Success) return false;
            string prefix = split.Groups[1].Value;
            return map.ActiveAircraftCallsigns.Concat(map.ApronSlots.Select(a => a.Callsign))
                .Any(flight => CommandParser.ExactSceneSubject(prefix,flight,map));
        }

        static string SubjectInScene(string call, MapVocabulary map, VoiceCommandKind kind, bool beginner)
        {
            var eligible = new HashSet<string>(MapSpeech.Eligible(map, kind), StringComparer.OrdinalIgnoreCase);
            var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var possible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool explicitCarrier = false;
            foreach (var flight in map.ActiveAircraftCallsigns.Concat(map.ApronSlots.Select(a => a.Callsign))
                .Concat(eligible).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var id = Id.Match(flight ?? "");
                if (!id.Success) continue;
                string code = id.Groups[1].Value.ToUpperInvariant(), digits = id.Groups[2].Value;
                if (AirlineCatalog.FullWordToIcao.TryGetValue(code, out var icao)) code = icao;
                int n = call.Length - digits.Length;
                if (n < 1 || n > 7) continue;
                string carrier = call.Substring(0,n);
                var aliases = map.MapAirlines.Where(x => x.Code == code).Select(x => x.Name)
                    .Concat(AirlineCatalog.Entries.Where(e => e.IcaoCode == code).SelectMany(e => e.Aliases))
                    .Where(a => a != null && Chinese.IsMatch(a)).Distinct().ToArray();
                bool same = string.Equals(code,carrier,StringComparison.OrdinalIgnoreCase) ||
                    aliases.Any(a => MandarinRepair.AirlineCost(carrier,a) == 0);
                explicitCarrier |= same;
                if (!MatchNumber(call.Substring(n), digits, beginner, out bool weak)) continue;
                if (same) exact.Add(flight);
                else if (!weak && aliases.Any(a => MandarinRepair.AirlineCost(carrier,a) <= .65 || CarrierFragment(carrier,a)))
                    possible.Add(flight);
            }
            // An unavailable exact match is a conflict, not permission to
            // substitute a similarly sounding flight. Assess ties before filtering.
            var pool = explicitCarrier ? exact : possible;
            if (pool.Count != 1 || !eligible.Contains(pool.First())) return null;
            return pool.First();
        }

        static string TargetDigits(string text, bool heading)
        {
            string digits = MandarinRepair.NumberMask(text, text.Length);
            if (digits == null || !digits.Contains("?")) return digits;
            // Units in headings stay unresolved here. The acoustic pass
            // compares all ten labels including invalid headings.
            int i = digits.IndexOf('?');
            string part = PinyinPhonetics.ToSyllableStream(text[i].ToString());
            if (UnitLike(text[i]) || !MapSpeech.FlightSounds.TryGetValue(part, out string d)) return null;
            if (heading && (part == "zzhong/" || part == "zlin/")) return null;
            return digits.Replace('?', d[0]);
        }

        internal static RadioFields Resolve(string original, MapVocabulary map, VoiceRejectionReason reason, bool beginner)
        {
            if (map == null || !map.HasTrafficState || original.Length < 5) return null;
            if (!original.Any(c => c >= '\u3400' && c <= '\u9fff'))
                return reason == VoiceRejectionReason.UnresolvedFlight ? null : English(original);
            if (map.EnglishOnly) return null;
            string raw = SpeechSpace.Replace(original.TrimEnd('。','.'), "");
            var match = LandingOrTakeoff.Match(raw);
            string body, target = null;
            VoiceCommandKind kind;
            if (match.Success)
            {
                string verb = match.Groups["verb"].Value;
                string action = Verbs.FirstOrDefault(v => NearWord(verb,v));
                if (action == null || !NearWord(match.Groups["strip"].Value,"跑道")) return null;
                kind = action == "起飞" ? VoiceCommandKind.Takeoff : VoiceCommandKind.Land;
                string digits = TargetDigits(match.Groups["id"].Value,false);
                string side = SideCode(match.Groups["side"].Value);
                if (digits == null || side == null) return null;
                target = digits + side;
                if (map.NormalizeRunway(target) == null) return null;
                body = match.Groups["permit"].Value + action + "跑道" + target;
            }
            else if ((match = Heading.Match(raw)).Success && NearWord(match.Groups["cue"].Value,"航向"))
            {
                kind = VoiceCommandKind.Heading;
                target = TargetDigits(match.Groups["degrees"].Value,true);
                if (target == null || !int.TryParse(target, out int angle) || !CommandChecks.IsExactHeading(angle)) return null;
                body = match.Groups["turn"].Value + "航向" + target;
            }
            else if ((match = Route.Match(raw)).Success)
            {
                body = match.Groups["route"].Value;
                kind = body.EndsWith("状态",StringComparison.Ordinal) ? VoiceCommandKind.Status :
                    body.Contains("航点") ? VoiceCommandKind.Waypoint : VoiceCommandKind.Destination;
            }
            else return null;

            string call = match.Groups["call"].Value;
            // Preserve the first pass's ambiguity verdict (including
            // ling vs liang and a real short flight before a separator).
            if (SplitIdentity(original, map)) return null;
            string flight = SubjectInScene(call, map, kind, beginner);
            if (flight == null) return null;
            if (reason == VoiceRejectionReason.UnresolvedFlight && !HasUnit(call) &&
                (!CommandParser.ExactSceneSubject(call,flight,map) ||
                 PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(call)).Any(MapSpeech.IsLing))) return null;
            string words = flight + " " + body;
            return new RadioFields(words, flight, kind, target);
        }

        // Retain the complete subject, clearance and target. Only replace a
        // short spelling error in an identified term at the expected position.
        static RadioFields English(string text)
        {
            string words = text.Trim().ToLowerInvariant();
            const string digit = @"(?:[0-9]|zero|one|two|three|four|five|six|seven|eight|niner?)";
            var m = Regex.Match(words, @"^(?<call>[a-z .-]{2,32}?(?:" + digit + @"\s*){3,4})\s+(?<body>.+)$");
            if (!m.Success) return null;
            string prefix = m.Groups["call"].Value + " ";
            string body = m.Groups["body"].Value;
            var heading = Regex.Match(body, @"^(?<turn>turn (?:left|right) )?(?:fly )?(?<cue>[a-z]{6,8}) (?<angle>(?:" + digit + @"\s*){3})$");
            if (heading.Success && CommandParser.EditDistance(heading.Groups["cue"].Value,"heading") == 1)
                return new RadioFields(prefix + heading.Groups["turn"].Value + "fly heading " + heading.Groups["angle"].Value,
                    null, VoiceCommandKind.Heading, null);
            var clearance = Regex.Match(body, @"^(?<permit>clear(?:ed)? (?:for|to) )(?<verb>[a-z]{3,8}) (?<strip>[a-z]{5,7}) (?<end>(?:" +
                digit + @"\s*){1,2}(?:left|right|center|[lrc])?)$");
            if (!clearance.Success || CommandParser.EditDistance(clearance.Groups["strip"].Value,"runway") > 1) return null;
            string verb = clearance.Groups["verb"].Value;
            bool departure = clearance.Groups["permit"].Value.EndsWith("for ",StringComparison.Ordinal);
            string action = departure ? "takeoff" : "land";
            if (departure ? CommandParser.EditDistance(verb,action) > 1 :
                verb != "land" && verb != "lan" && verb != "lnd" && verb != "landd") return null;
            return new RadioFields(prefix + clearance.Groups["permit"].Value + action + " runway " + clearance.Groups["end"].Value,
                null,departure ? VoiceCommandKind.Takeoff : VoiceCommandKind.Land,null);
        }
    }
}
