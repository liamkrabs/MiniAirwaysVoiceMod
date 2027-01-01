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

        // These sounds also occur in runway sides (中), turns or ordinary words.
        // Require a matching full, actionable flight. Never feed them to headings.
        internal static readonly Dictionary<string, string> FlightSounds = new Dictionary<string, string>(Fragments)
        {
            ["zzhong/"]="0", ["zsong/"]="0", ["ztong/"]="0", ["zdun/"]="0", ["zlin/"]="0",
            ["zya/"]="1", ["zniang/"]="2", ["zshan/"]="3", ["zgui/"]="7", ["zwai/"]="7"
        };

        static readonly Regex RunwayLead = new Regex(
            @"(?:跑[照招造罩]|考[到道照造罩])(?=\s*[0-9零〇洞栋动幺腰一二两兩三四五六七拐八九]{2})");

        internal static string NormalizeRunwayLead(string text)
        {
            if (!text.Contains("起飞") && !text.Contains("降落") && !text.Contains("落地") && !text.Contains("着陆"))
                return text;
            return RunwayLead.Replace(text, "跑道");
        }

        internal static IEnumerable<string> Eligible(MapVocabulary map, VoiceCommandKind kind)
        {
            if (!map.HasTrafficState && map.ApronSlots.Count == 0 && map.AirborneAircraft.Count == 0)
                return map.ActiveAircraftCallsigns;
            if (kind == VoiceCommandKind.Takeoff)
                return map.ApronSlots.Where(a => a.CanTakeoff).Select(a => a.Callsign);
            if (kind == VoiceCommandKind.Status) return map.ActiveAircraftCallsigns;
            if (CommandChecks.IsStep(kind))
            {
                bool altitude = kind is VoiceCommandKind.Climb or VoiceCommandKind.Descend;
                return map.AirborneAircraft.Where(a =>
                    (altitude ? a.CanAdjustAltitude : a.CanAdjustSpeed) ?? a.CanReceiveCommand).Select(a => a.Callsign);
            }
            return map.AirborneAircraft.Where(a => a.CanReceiveCommand &&
                (kind != VoiceCommandKind.Land || a.IsInbound) &&
                (kind != VoiceCommandKind.Corridor || !a.Rolling)).Select(a => a.Callsign);
        }

        internal static bool Available(MapVocabulary map, string runway, bool takeoff, string callsign = null) =>
            !map.RunwaySpatials.Any(r => string.Equals(r.Designator, runway, StringComparison.OrdinalIgnoreCase)) ||
             map.RunwaySpatials.Any(r => string.Equals(r.Designator, runway, StringComparison.OrdinalIgnoreCase) &&
                map.CanUse(r, takeoff, callsign));

        internal static bool IsLing(string sound) => sound == "zling/";

        // Inspect the original syllables in the flight slot, before 七/拐
        // or 零/洞 collapse to the same digit. Keep 九 and 勾, as in the guide.
        internal static bool CasualFlightSound(string sound) =>
            sound is "zling/" or "zlin/" or "zyi/" or "zer/" or "zqi/";

        internal static bool NonRadioFlightSound(string sound) => CasualFlightSound(sound) ||
            sound.StartsWith("z", StringComparison.Ordinal) && PinyinPhonetics.UnitSyllables.ContainsKey(sound);

        internal static bool HasCasualFlightSound(string number) =>
            PinyinPhonetics.SplitSyllables(PinyinPhonetics.ToSyllableStream(number)).Any(CasualFlightSound);

        // Used only for a single syllable of a multi-syllable airline with
        // matching flight digits. Do not apply this fold to spoken numbers.
        internal static bool NearSyllable(string a, string b)
        {
            if (!a.StartsWith("z", StringComparison.Ordinal) || !b.StartsWith("z", StringComparison.Ordinal)) return false;
            string Fold(string s) => Regex.Replace(s.Substring(1), @"^([zcs])h", "$1")
                .Replace("uang/", "ang/").Replace("uan/", "an/").Replace("ng/", "n/");
            return Fold(a) == Fold(b);
        }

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
        // or an "or" between two nines remains ambiguous. Never repair an
        // instruction, runway or heading here.
        static readonly Regex SplitNiner = new Regex(
            @"^([a-z][a-z .-]{0,32}?)[ ]*([0-9]{0,2}9) *(?:or(?!9)|er|r)([0-9]{1,3})(?![0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // At the very end of a callsign a rhotic niner may leave an attached
        // "r". Only before an English instruction, never at a runway end or
        // in a heading. The caller still checks the exact flight in the scene.
        static readonly Regex FinalNiner = new Regex(
            @"^([a-z][a-z .-]{1,31}?\s*[0-9]{1,3}9)(?:e?r)(?=[ ,]+(?:run\s*way|cleared|clear|fly|turn|heading|direct|director|proceed|vector|report|say)\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string JoinNiner(string text)
        {
            string joined = SplitNiner.Replace(text, "$1 $2$3", 1);
            return FinalNiner.Replace(joined, "$1", 1);
        }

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
        // Exclude explicit sides, normal runway suffixes and number units.
        const string AmbiguousSide = @"(?![左右中号號侧邊边十百千万度])[0-9\u4e00-\u9fff]";
        static readonly Regex Slot = new Regex(
            @"跑[道到]\s*(?<number>" + Number + @"\s*" + Number + @")\s*(?<end>" + AmbiguousSide +
            @")(?=\s*(?:$|[。.!！,，、]|可以|允许|批准|准许|准予|许可|同意|起飞|降落|着陆|落地|完毕|谢谢))" +
            @"|(?:^|(?<=起飞|降落|落地|着陆|[，,、 ]))(?<number>"+Number+@"\s*"+Number+@")\s*(?<end>"+AmbiguousSide+@")\s*跑[道到](?!\s*"+Number+@")");

        // These are ASR substitutions only in the side slot of a two-digit
        // runway. Never register them as global aliases (幺 is still a digit).
        internal static string RunwaySideHint(string syllable) => syllable switch
        {
            "zyao/" => "R",                       // 右 -> 幺 / 腰 / 要
            "zwo/" or "zzou/" => "L",             // 左 -> 我 / 走
            "zzu/" or "zsuo/" => "L",             // 左 -> 组 / 所
            _ => null
        };

        internal static string ResolveSide(string text, RadioAudio audio)
        {
            var slots = Slot.Matches(text);
            if (slots.Count != 1) return text;
            var last = slots[0].Groups["end"];
            char word = last.Value[0];
            string syllable = PinyinPhonetics.ToSyllableStream(word.ToString());
            if (PinyinPhonetics.SideSyllables.ContainsKey(syllable)) return text;
            string hint = RunwaySideHint(syllable);
            // Pitch can disambiguate a known transcription error, but cannot
            // turn an arbitrary syllable into a runway side. A falling tone
            // on 桌, for example, is not evidence that the speaker said 右.
            string fallback = "零〇两兩五拐九伍玖吴无吾武午舞流留酒久".IndexOf(word) >= 0 ? "L" :
                "洞栋动一二三四六七八壹贰叁肆陆柒捌乌屋污误雾物务悟勾".IndexOf(word) >= 0 ? "R" : null;
            if (hint == null && fallback == null && !char.IsDigit(word)) return null;
            string prefix = text.Substring(0, last.Index);
            // A final pitch rise is not enough to flip a recognizable syllable.
            string side = hint ?? audio?.RunwaySide(prefix, word) ?? fallback;
            if (audio?.OpenEnding == true && RadioNormalizer.CompactAliasKey(text.Substring(last.Index + 1)).Length == 0)
            {
                // A clipped tone alone cannot override a contrary syllable.
                // In a live recording require a corroborating acoustic label.
                string heard = audio.ConfirmSide(prefix, word);
                if (heard == null || heard != side && heard != fallback) return null;
                side = heard;
            }
            return side == null ? text : text.Substring(0, last.Index) + (side == "L" ? "左" : "右") + text.Substring(last.Index + 1);
        }
    }
}
