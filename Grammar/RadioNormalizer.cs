using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MiniAirwaysVoiceMod.Grammar
{
    public static class RadioNormalizer
    {
        private static readonly Regex SenseVoiceTagRegex = new Regex(
            @"<\|(?:zh|en|yue|ja|ko|neutral|happy|sad|angry|fearful|disgusted|surprised|emo_unknown|speech|withitn|woitn)\|>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BlockedCnRegex = new Regex(
            @"不|别|別|勿|取消|撤销|撤銷|等待|等一下|等等|稍等|如果|暂缓|暫緩|禁止|尚未|暂停|暫停|还没|没有|沒有|没获|未获|未准|未批准|未允许|申请|申請|可能|复飞|復飛|或者|还是|還是|改为|改成|然后|然後|接着|绝非|" +
            @"改口|更正|[纠糾]正|[说說][错錯]|重新?[来來]|我是[说說]|我[说說]的是|改為",
            RegexOptions.Compiled);

        private static readonly Regex BlockedEnRegex = new Regex(
            @"\b(no|not|never|negative|unclear(?:ed)?|notclear\w*|hold|wait|cancel\w*|unable|unless|if|cannot|(?:do|does|did|is|are|was|were|can|could|should|would|wo|has|have)n'?t|request(?:ing)?|disregard|stand\s*by|go\s*around|or|then|correction|incorrect|" +
            @"sorry|i\s*meant?|scratch(?:ed|ing)?(?:\s*that)?|stretch(?:ed)?\s+(?:that|it)|make\s*that|instead|rather|actually|start\s*over|my\s*mistake|" +
            // "not" can be transcribed as "knot" in front of a clearance.
            // Keep it contextual so a custom fix named Knot stays usable.
            @"nor|knott?(?=[\s,.-]+(?:clear\w*|approved|authori[sz]ed|permitted|fly|land|take\s*off|turn|direct|proceed)\b)|knotclear\w*)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Apply the same phonetic tolerance to *vetoes* before any positive
        // map match or acoustic retry. Never infer a clearance from these words.
        // Use complete, multi-syllable phrases only; a lone bu / qu may be part
        // of a legitimate call or waypoint.
        private static readonly Lazy<Regex> SpokenVeto = new Lazy<Regex>(() =>
            new Regex(PinyinPhonetics.BuildAlternativesPattern(new[] {
                "暂缓", "但缓", "暂停", "取消", "撤销", "等待", "稍等", "等一下", "禁止",
                "不要", "不许", "不可", "不准", "不航向", "不飞航向", "别飞", "未批准", "未允许", "复飞", "申请",
                // A sh/zh confusion in 申请 can produce 真情. Veto the complete
                // two-syllable request; never merge those initials globally.
                "真请",
                "改口", "更正", "纠正", "说错", "重来", "重新来", "我说的是", "我是说"
            }.Select(VetoSounds))));

        private static string VetoSounds(string words) => PinyinPhonetics.ToSyllableStream(words)
            .Replace("zzh","zz").Replace("zch","zc").Replace("zsh","zs");

        private static readonly Regex QuestionRegex = new Regex(
            @"[?？]|吗|嘛|能否|是否|可否|\b(can|could|may|should)\s+(we|i|you)\b|\bma\s+we\b|\b(?:is|are|am|was|were)\b.{0,48}\bclear(?:ed)?\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Dictionary<char, char> ZhDigitChars = new Dictionary<char, char>
        {
            ['零'] = '0', ['〇'] = '0', ['洞'] = '0',
            ['一'] = '1', ['幺'] = '1', ['么'] = '1', ['壹'] = '1',
            ['二'] = '2', ['两'] = '2', ['兩'] = '2', ['俩'] = '2', ['贰'] = '2',
            ['三'] = '3', ['叁'] = '3',
            ['四'] = '4', ['肆'] = '4',
            ['五'] = '5', ['伍'] = '5',
            ['六'] = '6', ['陆'] = '6',
            ['七'] = '7', ['柒'] = '7', ['拐'] = '7',
            ['八'] = '8', ['捌'] = '8',
            ['九'] = '9', ['玖'] = '9', ['勾'] = '9'
        };

        private static readonly Dictionary<string, string> EnDigitWords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["zero"] = "0", ["oh"] = "0", ["o"] = "0",
            ["one"] = "1", ["won"] = "1",
            ["two"] = "2", ["too"] = "2", ["to"] = "2",
            ["three"] = "3", ["tree"] = "3",
            ["four"] = "4", ["fower"] = "4", ["fore"] = "4",
            ["five"] = "5", ["fife"] = "5",
            ["six"] = "6",
            ["seven"] = "7",
            ["eight"] = "8", ["ate"] = "8",
            ["nine"] = "9", ["niner"] = "9"
        };

        private static readonly Dictionary<string, int> EnTeens = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14,
            ["fifteen"] = 15, ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19
        };

        private static readonly Dictionary<string, int> EnTens = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50,
            ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90
        };

        public static readonly Dictionary<string, string> NatoLetters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["alfa"] = "A", ["alpha"] = "A", ["阿尔法"] = "A",
            ["bravo"] = "B", ["布拉沃"] = "B", ["勃拉沃"] = "B",
            ["charlie"] = "C", ["查理"] = "C",
            ["delta"] = "D", ["德尔塔"] = "D", ["达尔塔"] = "D",
            ["echo"] = "E", ["艾克"] = "E", ["回声"] = "E",
            ["foxtrot"] = "F", ["福克斯"] = "F", ["狐步"] = "F",
            ["golf"] = "G", ["高尔夫"] = "G",
            ["hotel"] = "H", ["豪泰尔"] = "H", ["旅馆"] = "H",
            ["india"] = "I", ["印第安"] = "I", ["印度"] = "I",
            ["juliett"] = "J", ["juliet"] = "J", ["朱丽叶"] = "J",
            ["kilo"] = "K", ["基洛"] = "K", ["公斤"] = "K",
            ["lima"] = "L", ["利马"] = "L", ["里马"] = "L",
            ["mike"] = "M", ["迈克"] = "M",
            ["november"] = "N", ["诺文伯"] = "N", ["十一月"] = "N",
            ["oscar"] = "O", ["奥斯卡"] = "O",
            ["papa"] = "P", ["帕帕"] = "P", ["爸爸"] = "P",
            ["quebec"] = "Q", ["魁北克"] = "Q",
            ["romeo"] = "R", ["罗密欧"] = "R",
            ["sierra"] = "S", ["西拉"] = "S", ["塞拉"] = "S",
            ["tango"] = "T", ["探戈"] = "T",
            ["uniform"] = "U", ["优尼弗"] = "U", ["制服"] = "U",
            ["victor"] = "V", ["维克多"] = "V", ["维克托"] = "V",
            ["whiskey"] = "W", ["whisky"] = "W", ["威士忌"] = "W",
            ["xray"] = "X", ["x-ray"] = "X", ["艾克斯"] = "X",
            ["yankee"] = "Y", ["洋基"] = "Y", ["扬基"] = "Y",
            ["zulu"] = "Z", ["祖鲁"] = "Z"
        };

        public static readonly Dictionary<string, string> NamedFixAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["林迪"] = "lindy", ["林地"] = "lindy", ["领地"] = "lindy", ["灵迪"] = "lindy", ["林d"] = "lindy", ["lind"] = "lindy", ["lindi"] = "lindy", ["lindie"] = "lindy", ["lindey"] = "lindy",
            ["voco"] = "vocal", ["沃克尔"] = "vocal",
            ["塞伯"] = "saber", ["赛伯"] = "saber",
            ["天狗"] = "tango"
        };

        public static string CleanTranscript(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";
            return SenseVoiceTagRegex.Replace(text, "").Trim();
        }

        public static bool IsBlocked(string text, bool isStatus)
        {
            if (string.IsNullOrWhiteSpace(text))
                return true;

            string raw = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace('’', '\'');
            // ASR can join the flight digits to "cancel", "not" or "can we".
            // Restore that word boundary for vetoes only, never for recognition.
            raw = Regex.Replace(raw, @"(?<=[0-9])(?=[a-z])", " ");
            if (raw.Contains("[unk]") || raw.Contains("[inaudible]") || raw.Contains("<|nospeech|>") || raw.Contains("听不清"))
                return true;
            if (BlockedCnRegex.IsMatch(raw))
                return true;
            if (raw.Length <= 500 && raw.Any(c => c >= '\u3400' && c <= '\u9fff') &&
                SpokenVeto.Value.IsMatch(VetoSounds(raw)))
                return true;
            if (BlockedEnRegex.IsMatch(raw))
                return true;
            if (!isStatus && QuestionRegex.IsMatch(raw))
                return true;
            return false;
        }

        public static string CompactAliasKey(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            string norm = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            var sb = new StringBuilder(norm.Length);
            foreach (char c in norm)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Normalizes common ASR homophones inside flight/runway/heading number contexts.
        /// Keeps '栋'/'纵' -> '0' only when surrounded by digits or number characters to avoid altering words.
        /// </summary>
        public static string NormalizeRadioText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";

            string s = text.Normalize(NormalizationForm.FormKC);
            // Replace common SenseVoice homophone for zero inside digit sequences: 两栋四三 -> 两洞四三, 两纵43 -> 两洞43
            s = Regex.Replace(s, @"(?<=[零〇洞一幺么二两俩三四五六拐七八九勾0-9])[栋纵](?=[零〇洞一幺么二两俩三四五六拐七八九勾0-9])", "0");
            s = Regex.Replace(s, @"(?<=[跑道0-9])有\b|(?<=[0-9零〇洞一幺么二两三四五六七八九])有(?=$|[\s，,。.!！]|跑道)", "右");
            s = Regex.Replace(s, @"跑道([0-9零〇洞一幺么二两三四五六拐七八九勾十]{1,3})有", "跑道$1右");
            s = Regex.Replace(s, @"([0-9零〇洞一幺么二两三四五六拐七八九勾十]{1,3})有跑道", "$1右跑道");
            return s;
        }

        /// <summary>
        /// Converts a Chinese/English spoken number phrase into a digit string.
        /// Supports digit-by-digit ("两洞四三" -> "2043", "two zero four three" -> "2043")
        /// as well as cardinals ("三百六十" -> "360", "thirty four" -> "34", "two seventy" -> "270").
        /// </summary>
        public static string ParseSpokenDigits(string raw, int maxDigits, bool allowCardinal = true)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            string s = NormalizeRadioText(raw).Trim();

            // Pure digit chars or Chinese single-digit chars
            var direct = new StringBuilder();
            bool allSingleDigits = true;
            foreach (char ch in s)
            {
                if (char.IsWhiteSpace(ch) || ch == '-' || ch == ',')
                    continue;
                if (ch >= '0' && ch <= '9')
                {
                    direct.Append(ch);
                }
                else if (ZhDigitChars.TryGetValue(ch, out char d))
                {
                    direct.Append(d);
                }
                else
                {
                    allSingleDigits = false;
                    break;
                }
            }

            if (allSingleDigits && direct.Length > 0)
            {
                string val = direct.ToString();
                return val.Length <= maxDigits ? val : null;
            }

            if (allowCardinal)
            {
                // Chinese cardinal e.g. 三百六十, 三十四, 二百七, 九十
                string cnMapped = MapZhDigitsOnly(s.Replace(" ", ""));
                if (Regex.IsMatch(cnMapped, @"^[0-9十百千]+$"))
                {
                    string cardinal = ParseChineseCardinal(cnMapped);
                    if (cardinal != null && cardinal.Length <= maxDigits)
                        return cardinal;
                }
            }

            // English tokens: "two zero four three", "thirty four", "two seventy"
            var tokens = Regex.Split(s.ToLowerInvariant(), @"[\s,\-]+");
            var enDigits = new StringBuilder();
            for (int i = 0; i < tokens.Length; i++)
            {
                string t = tokens[i];
                if (string.IsNullOrEmpty(t)) continue;
                if (Regex.IsMatch(t, @"^\d+$"))
                {
                    enDigits.Append(t);
                }
                else if (EnDigitWords.TryGetValue(t, out string d))
                {
                    enDigits.Append(d);
                }
                else if (allowCardinal && EnTeens.TryGetValue(t, out int teen))
                {
                    enDigits.Append(teen);
                }
                else if (allowCardinal && EnTens.TryGetValue(t, out int ten))
                {
                    // "thirty four" -> "34", "two seventy" -> "270"
                    if (i + 1 < tokens.Length && EnDigitWords.TryGetValue(tokens[i + 1], out string unit))
                    {
                        enDigits.Append((ten / 10).ToString()).Append(unit);
                        i++;
                    }
                    else
                    {
                        enDigits.Append(ten);
                    }
                }
                else if (allowCardinal && t == "hundred")
                {
                    // e.g. "two hundred" -> "200"
                    if (i + 1 < tokens.Length) continue;
                    enDigits.Append("00");
                }
                else
                {
                    return null;
                }
            }

            if (enDigits.Length > 0 && enDigits.Length <= maxDigits)
                return enDigits.ToString();

            return null;
        }

        private static string MapZhDigitsOnly(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (ZhDigitChars.TryGetValue(c, out char d))
                    sb.Append(d);
                else
                    sb.Append(c);
            }
            return sb.ToString();
        }

        private static string ParseChineseCardinal(string mapped)
        {
            if (Regex.IsMatch(mapped, @"^\d+$"))
                return mapped;

            // Reject ambiguous forms like "二百三" unless standard; handle "二百七" -> 270? Actually in aviation "二百七" or "两百七" means 270
            var mShort = Regex.Match(mapped, @"^([1-9])百([1-9])$");
            if (mShort.Success)
                return ((mShort.Groups[1].Value[0] - '0') * 100 + (mShort.Groups[2].Value[0] - '0') * 10).ToString();

            if (mapped.EndsWith("百") && mapped.Length == 2 && char.IsDigit(mapped[0]))
                return ((mapped[0] - '0') * 100).ToString();

            var m = Regex.Match(mapped, @"^(?:([1-9])千)?0?(?:([1-9])百)?0?(?:([1-9]?)十)?(\d{0,2})$");
            if (!m.Success)
                return null;

            int total = 0;
            if (m.Groups[1].Success) total += int.Parse(m.Groups[1].Value) * 1000;
            if (m.Groups[2].Success) total += int.Parse(m.Groups[2].Value) * 100;
            if (m.Groups[3].Success)
            {
                string tens = m.Groups[3].Value;
                total += (string.IsNullOrEmpty(tens) ? 1 : int.Parse(tens)) * 10;
            }
            if (m.Groups[4].Success && !string.IsNullOrEmpty(m.Groups[4].Value))
            {
                if (m.Groups[3].Success && m.Groups[4].Value.Length > 1)
                    return null;
                total += int.Parse(m.Groups[4].Value);
            }
            return total.ToString();
        }
    }
}
