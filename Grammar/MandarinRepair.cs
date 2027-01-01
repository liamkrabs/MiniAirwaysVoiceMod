using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MiniAirwaysVoiceMod.Core;

namespace MiniAirwaysVoiceMod.Grammar
{
    // Strict local second pass. Only complete, single-instruction shapes may
    // enter. Never infer a clearance, direction, runway side or aircraft state.
    internal static class MandarinRepair
    {
        const string Permit = @"(?<permit>可以|允许|批准|准许|准予)(?<action>起飞|降落|着陆|落地)";
        const string Runway = @"(?<runway>跑[道到])(?<number>[\u3400-\u9fff0-9]{2})(?<side>[左右中座作坐有油又佑组所]?)";
        static readonly Regex Instruction = new Regex(
            @"^(?<call>[\u3400-\u9fff0-9]{4,11}?)(?<rest>(?<turn>左转|右转)?(?<cue>航向|横向|行向|含向|好像|航巷|航项|航|向)(?<angle>[\u3400-\u9fff0-9]{2,3})" +
            "|" + Permit + Runway + "|" + Runway + Permit + ")$");
        static readonly Regex Flight = new Regex(@"^([A-Z]+)([0-9]{3,4})$");
        static readonly Regex Carrier = new Regex(@"^[\u3400-\u9fff]{2,7}$");
        static readonly Regex Separators = new Regex(@"[\s,，。.]");
        static readonly Regex NonDigits = new Regex("[度号吗嘛呢吧啊呀哦左右中飞向道等]");

        // Weighted in syllables, not spelling edits. Never globally fold
        // initials in numbers, negatives, clearances or place names.
        internal static double Distance(string a, string b)
        {
            if (a == b) return 0;
            if (!a.StartsWith("z", StringComparison.Ordinal) || !b.StartsWith("z", StringComparison.Ordinal))
                return double.PositiveInfinity;
            string Fold(string s) => Regex.Replace(s.Substring(1), @"^([zcs])h", "$1")
                .Replace("ang/", "an/").Replace("eng/", "en/").Replace("ing/", "in/");
            string l = Fold(a), r = Fold(b);
            if (l == r) return .2;
            if (l.Replace("an/", "en/") == r.Replace("an/", "en/")) return .35;
            if (l.Length > 1 && r.Length > 1 && l.Substring(1) == r.Substring(1))
            {
                string pair = string.Concat(l[0],r[0]);
                if (pair == "nl" || pair == "ln" || pair == "fh" || pair == "hf") return .45;
                if (pair == "dz" || pair == "zd" || pair == "dt" || pair == "td" ||
                    pair == "pb" || pair == "bp" || pair == "gk" || pair == "kg" ||
                    pair == "qj" || pair == "jq") return .6;
            }
            return double.PositiveInfinity;
        }

        internal static double AirlineCost(string spoken, string alias)
        {
            var a = PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(spoken));
            var b = PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(alias));
            if (a.Count != b.Count || b.Count < 2) return double.PositiveInfinity;
            double cost = 0;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] == b[i]) continue;
                if (cost > 0) return double.PositiveInfinity;
                cost = Distance(a[i], b[i]);
            }
            return cost;
        }

        // A known spoken digit is binding. Permit a single unclear syllable
        // OR a deletion. The CTC path must still contain the missing sound.
        internal static string NumberMask(string heard, int expected)
        {
            if (heard.Length < expected - 1 || heard.Length > expected || NonDigits.IsMatch(heard)) return null;
            var mask = new char[heard.Length];
            int unclear = expected - heard.Length;
            for (int i = 0; i < heard.Length; i++)
            {
                if ("百千万十".IndexOf(heard[i]) >= 0 && (i == 0 || i == heard.Length - 1)) return null;
                var key = PinyinPhonetics.ToSyllableStream(heard[i].ToString());
                if (PinyinPhonetics.DigitSyllables.TryGetValue(key, out var d)) mask[i] = d[0];
                else if (++unclear == 1) mask[i] = '?';
                else return null;
            }
            return new string(mask);
        }

        internal static bool Fits(string mask, string number)
        {
            if (mask == null || mask.Length != number.Length) return false;
            for (int i = 0; i < number.Length; i++)
                if (mask[i] != '?' && mask[i] != number[i]) return false;
            return true;
        }

        static IEnumerable<string> Targets(string mask, int length)
        {
            // Invalid angles compete too. A 5-degree grid must not generate
            // evidence for a trailing 0 or 5 that was never spoken.
            int pos = mask.IndexOf('?');
            if (mask.Length == length && pos < 0) { yield return mask; yield break; }
            for (char d = '0'; d <= '9'; d++)
            {
                if (pos >= 0) yield return mask.Replace('?', d);
                else for (int i = 0; i <= mask.Length; i++) yield return mask.Insert(i, d.ToString());
            }
        }

        internal static VoiceCommandResult Recover(VoiceCommandResult first, MapVocabulary scene,
            Func<MandarinEvidence> listen)
        {
            if (first.Accepted || first.WaypointSlot.HasValue || scene == null || !scene.HasTrafficState ||
                scene.EnglishOnly || scene.LockPracticeLanguage || first.Message.Length > 80 ||
                (first.RejectionReason != VoiceRejectionReason.Callsign &&
                 first.RejectionReason != VoiceRejectionReason.Unrecognized &&
                 first.RejectionReason != VoiceRejectionReason.UnresolvedFlight &&
                 first.RejectionReason != VoiceRejectionReason.Runway) ||
                RadioNormalizer.IsBlocked(first.Message, false)) return first;
            if (RadioFields.SplitIdentity(first.Message, scene)) return first;
            string raw = Separators.Replace(first.Message, "");
            var m = Instruction.Match(raw);
            if (!m.Success) return first;
            string call = m.Groups["call"].Value;
            string cue = m.Groups["cue"].Value;
            bool heading = cue.Length != 0;
            var kind = heading ? VoiceCommandKind.Heading :
                m.Groups["action"].Value == "起飞" ? VoiceCommandKind.Takeoff : VoiceCommandKind.Land;
            string side = m.Groups["side"].Value;
            // Don't reinterpret the third digit of a runway as a side. For a
            // damaged runway number demand an explicit side and both syllables.
            var mask = heading ? NumberMask(m.Groups["angle"].Value, 3) : NumberMask(m.Groups["number"].Value, 2);
            if (mask == null || heading && cue.Length == 1 && (mask.Length < 3 || mask.Contains("?")) ||
                !heading && mask.Contains("?") && side.Length == 0) return first;
            string turn = m.Groups["turn"].Value;
            string permit = m.Groups["permit"].Value + m.Groups["action"].Value;
            bool runwayFirst = !heading && m.Groups["runway"].Index < m.Groups["permit"].Index;
            string action = heading ? turn + (cue.Length == 1 ? "航向" : cue)
                : (runwayFirst ? "" : permit) + m.Groups["runway"].Value;
            string ending = side + (runwayFirst ? permit : "");
            var tails = Targets(mask, heading ? 3 : 2).Distinct().ToArray();
            var eligible = new HashSet<string>(MapSpeech.Eligible(scene, kind), StringComparer.OrdinalIgnoreCase);
            // Keep similar, temporarily unavailable flights as competitors.
            // A clearance cannot reassign one of them to an eligible neighbor.
            var candidates = eligible.Concat(scene.ActiveAircraftCallsigns)
                .Concat(scene.ApronSlots.Select(a => a.Callsign)).Distinct(StringComparer.OrdinalIgnoreCase);
            bool recognized = CommandParser.HasRecognizedFlight(raw, scene);
            var ranked = new Dictionary<string, double>();
            MandarinEvidence evidence = null;
            string bestPhrase = null, bestFlight = null, bestTarget = null;
            double best = double.NegativeInfinity;
            foreach (string aircraft in candidates)
            {
                var id = Flight.Match(aircraft ?? "");
                if (!id.Success) continue;
                string code = id.Groups[1].Value, number = id.Groups[2].Value;
                var aliases = scene.MapAirlines.Where(x => x.Code == code).Select(x => x.Name)
                    .Concat(AirlineCatalog.Entries.Where(x => x.IcaoCode == code).SelectMany(x => x.Aliases));
                foreach (string alias in aliases.Distinct())
                {
                    if (string.IsNullOrEmpty(alias) || !Carrier.IsMatch(alias) || call.Length < alias.Length + 2) continue;
                    string prefix = call.Substring(0, alias.Length);
                    double distance = AirlineCost(prefix, alias);
                    if (distance > .65 || recognized && distance > 0) continue;
                    string spokenNumber = call.Substring(alias.Length);
                    if (!scene.BeginnerMode && MapSpeech.HasCasualFlightSound(spokenNumber)) continue;
                    string digits = NumberMask(spokenNumber, number.Length);
                    // A second acoustic pass may repair the instruction or carrier,
                    // but must not complete or change the spoken flight number.
                    if (digits != number) continue;
                    if (evidence == null && (evidence = listen()) == null) return first;
                    // A homophone can differ between the first transcript
                    // and the acoustic path (春求 / 春秋).
                    string carrier = distance == 0 && scene.BeginnerMode ? prefix : alias;
                    string subject = carrier + number;
                    double Score(string words, int length) => evidence.Score(words, scene.BeginnerMode ? 0 : length);
                    foreach (string target in tails)
                    {
                        string body = action + target + ending;
                        string phrase = subject + body;
                        double acoustic = Score(phrase, subject.Length);
                        if (!(acoustic >= -5.5)) continue;
                        // In a heading a numeral unit may be genuine. Compare
                        // its own audio independently of any flight correction.
                        if (heading && mask.Contains("?") && RadioFields.HasUnit(m.Groups["angle"].Value) &&
                            acoustic < Score(subject + action + m.Groups["angle"].Value, subject.Length) - 2) continue;
                        if (heading && mask.Length == 2 && acoustic < Score(subject + turn + cue + mask, subject.Length) + .8) continue;
                        if (cue.Length == 1 && acoustic < Score(subject + turn + cue + target, subject.Length) + .8) continue;
                        double score = acoustic - distance;
                        string key = aircraft + "/" + target;
                        if (ranked.TryGetValue(key, out double old) && old >= score) continue;
                        ranked[key] = score;
                        if (score <= best) continue;
                        best = score;
                        bestFlight = aircraft;
                        bestTarget = target;
                        bestPhrase = phrase;
                    }
                }
            }
            if (bestPhrase == null || !eligible.Contains(bestFlight) || ranked.Values.Count(x => best - x < 2.5) != 1) return first;
            var result = CommandParser.ParseTranscript(bestPhrase, scene, false);
            if (!result.Accepted || result.Kind != kind || result.Aircraft != bestFlight ||
                !CommandParser.ExactSceneSubject(bestPhrase, bestFlight, scene) ||
                heading && (!int.TryParse(result.Heading, out int degrees) || !CommandChecks.IsExactHeading(degrees)))
                return first;
            if (!heading)
            {
                string requested = bestTarget + RadioFields.SideCode(side);
                if (!string.Equals(scene.NormalizeRunway(requested), result.Runway, StringComparison.OrdinalIgnoreCase))
                    return first;
            }
            result.Message = first.Message;
            return result;
        }
    }
}
