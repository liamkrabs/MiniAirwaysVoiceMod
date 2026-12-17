using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MiniAirwaysVoiceMod.Core;

namespace MiniAirwaysVoiceMod.Grammar
{
    internal static class MapSpeech
    {
        // Only legal inside a number, never global substitutions in radio text.
        internal static readonly Dictionary<string, string> Fragments = new Dictionary<string, string>
        {
            ["zweng/"]="0", ["zao/"]="1", ["zyang/"]="2", ["zang/"]="2", ["zlian/"]="2",
            ["zan/"]="3", ["zci/"]="4", ["zai/"]="7", ["za/"]="8"
        };

        internal static IEnumerable<string> Eligible(MapVocabulary map, VoiceCommandKind kind)
        {
            if (!map.HasTrafficState && map.ApronSlots.Count == 0 && map.AirborneAircraft.Count == 0)
                return map.ActiveAircraftCallsigns;
            if (kind == VoiceCommandKind.Takeoff)
                return map.ApronSlots.Where(a => a.CanTakeoff).Select(a => a.Callsign);
            if (kind == VoiceCommandKind.Status) return map.ActiveAircraftCallsigns;
            return map.AirborneAircraft.Where(a => a.CanReceiveCommand &&
                (kind != VoiceCommandKind.Land || a.IsInbound)).Select(a => a.Callsign);
        }

        internal static bool Available(MapVocabulary map, string runway, bool takeoff) =>
            !map.RunwaySpatials.Any(r => string.Equals(r.Designator, runway, StringComparison.OrdinalIgnoreCase)) ||
             map.RunwaySpatials.Any(r => string.Equals(r.Designator, runway, StringComparison.OrdinalIgnoreCase) &&
                (takeoff ? r.CanTakeoff : r.CanLand));

        internal static bool IsLing(string sound) => sound == "zling/";

        // A swallowed medial in liang can produce ling. A clearly heard dong
        // remains zero. Never change an arbitrary digit just because it is close.
        internal static bool Confusable(List<string> sounds, string digits, string candidate)
        {
            if (sounds.Count != digits.Length || candidate.Length != digits.Length) return false;
            int changed = 0;
            for (int i = 0; i < sounds.Count; i++)
            {
                if (digits[i] == candidate[i]) continue;
                if (!IsLing(sounds[i]) || candidate[i] != '2') return false;
                changed++;
            }
            return changed == 1;
        }

        // "Nine-r" is sometimes split as "9 or06". A separate "or 06"
        // remains a choice, and no repair is allowed in a runway or heading.
        static readonly Regex SplitNiner = new Regex(
            @"^([a-z][a-z .-]{0,32}?)[ ]*([0-9]{0,2}9) *(?:or|er|r)([0-9]{1,3})(?![0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string JoinNiner(string text) => SplitNiner.Replace(text, "$1 $2$3", 1);

        static readonly Regex PossibleNiner = new Regex(
            @"(?<![a-z])run[\s-]*way\s*(?<number>(?:zero|oh|one|two|three|[0-3])?\s*9)r[.!]?\s*$",
            RegexOptions.CultureInvariant);
        static readonly Regex SpokenNiner = new Regex(
            @"^(?:(?:run\s*)?way\s*)?(?<number>(?:zero|oh|one|two|three|[0-3])?\s*niner)[.!]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string VerifyRunwayNiner(string text, MapVocabulary map, RadioAudio audio)
        {
            if (audio == null || !text.Contains("9r")) return text;
            var match = PossibleNiner.Match(text);
            if (!match.Success) return text;

            string Digits(Match m) => PinyinPhonetics.ParseSyllableNumber(
                PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(m.Groups["number"].Value)), 2, false);
            string original = Digits(match);
            if (string.IsNullOrEmpty(original)) return text;
            var id = original.PadLeft(2, '0');
            if (map.NormalizeRunway(id) == null || map.NormalizeRunway(id + "L") != null ||
                map.NormalizeRunway(id + "R") != null || map.NormalizeRunway(id + "C") != null) return text;

            string prefix = text.Substring(0, match.Groups["number"].Index);
            var heard = SpokenNiner.Match(audio.ReplayRunway(prefix)?.Trim() ?? "");
            if (!heard.Success || Digits(heard) != original) return text;
            return prefix + " " + id;
        }

        const string Number = @"[零〇洞栋动幺腰一二两兩三四五六七拐八九0-9]";
        // Unknown single Chinese words may still carry usable pitch. Exclude
        // explicit sides, normal runway suffixes and number units.
        const string AmbiguousSide = @"(?![左右中号號侧邊边十百千万度])[0-9\u4e00-\u9fff]";
        static readonly Regex Slot = new Regex(
            @"跑[道到]\s*(?<number>" + Number + @"\s*" + Number + @")\s*(?<end>" + AmbiguousSide +
            @")(?=\s*(?:$|[。.!！,，、]|可以|允许|批准|准许|起飞|降落|着陆|落地|完毕|谢谢))" +
            @"|(?:^|(?<=起飞|降落|落地|着陆|[，,、 ]))(?<number>"+Number+@"\s*"+Number+@")\s*(?<end>"+AmbiguousSide+@")\s*跑[道到](?!\s*"+Number+@")");

        internal static string ResolveSide(string text, RadioAudio audio)
        {
            var slots = Slot.Matches(text);
            if (slots.Count != 1) return text;
            var last = slots[0].Groups["end"];
            char word = last.Value[0];
            if (PinyinPhonetics.SideSyllables.ContainsKey(PinyinPhonetics.ToSyllableStream(word.ToString()))) return text;
            string side = audio?.RunwaySide(text.Substring(0, last.Index), word);
            // A numeral normalized to ASCII has lost the spoken tone.
            if (side == null)
            {
                if ("零〇两兩五拐九伍玖吴无吾武午舞流留酒久".IndexOf(word) >= 0) side = "L";
                else if ("洞栋动幺腰一二三四六七八壹贰叁肆陆柒捌乌屋污误雾物务悟勾".IndexOf(word) >= 0) side = "R";
            }
            return side == null ? text : text.Substring(0, last.Index) + (side == "L" ? "左" : "右") + text.Substring(last.Index + 1);
        }
    }
}
