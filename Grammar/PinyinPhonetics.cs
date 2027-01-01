using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TinyPinyin;

namespace MiniAirwaysVoiceMod.Grammar
{
    public sealed class PhoneticLexicon
    {
        private readonly Dictionary<string, string> _entries = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> _ambiguous = new HashSet<string>(StringComparer.Ordinal);

        public void Add(string alias, string canonicalValue)
        {
            if (string.IsNullOrWhiteSpace(alias) || string.IsNullOrEmpty(canonicalValue))
                return;

            AddKey(PinyinPhonetics.ToSyllableStream(alias), canonicalValue);
        }

        internal void AddKey(string key, string canonicalValue)
        {
            if (string.IsNullOrEmpty(key))
                return;

            if (_ambiguous.Contains(key))
                return;

            if (_entries.TryGetValue(key, out string existing))
            {
                if (!string.Equals(existing, canonicalValue, StringComparison.Ordinal))
                {
                    _entries.Remove(key);
                    _ambiguous.Add(key);
                }
            }
            else
            {
                _entries[key] = canonicalValue;
            }
        }

        public bool TryResolve(string syllableKey, out string canonical, out bool ambiguous)
        {
            if (string.IsNullOrEmpty(syllableKey))
            {
                canonical = null;
                ambiguous = false;
                return false;
            }
            if (_ambiguous.Contains(syllableKey))
            {
                canonical = null;
                ambiguous = true;
                return false;
            }
            ambiguous = false;
            return _entries.TryGetValue(syllableKey, out canonical);
        }

        public bool ContainsKeyOrAmbiguous(string syllableKey)
        {
            return _ambiguous.Contains(syllableKey) || _entries.ContainsKey(syllableKey);
        }

        public List<string> GetAllKeysSortedByLengthDesc()
        {
            var keys = new List<string>(_entries.Count + _ambiguous.Count);
            keys.AddRange(_entries.Keys);
            keys.AddRange(_ambiguous);
            keys.Sort((a, b) =>
            {
                int cmp = b.Length.CompareTo(a.Length);
                return cmp != 0 ? cmp : string.CompareOrdinal(a, b);
            });
            return keys;
        }

        public IEnumerable<(string key, string canonical)> GetUnambiguousEntries()
        {
            foreach (var kv in _entries)
                yield return (kv.Key, kv.Value);
        }
    }

    public static class PinyinPhonetics
    {
        private static readonly Regex ChunkRegex = new Regex(@"[\u3400-\u9fff〇]+|[a-z]+|[0-9]|[^\W\d_]+", RegexOptions.Compiled);
        private static readonly Regex DelimiterSplitRegex = new Regex(@"([\s,，;；:：、。.!?？！]+)", RegexOptions.Compiled);
        private static readonly Regex RunwayDigitCommaRegex = new Regex(
            @"((?:\brunway\b|\brwy\b|跑道|跑到)\s*[0-9])[,，]([0-9])(?![0-9])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ChineseRunRegex = new Regex(@"^[\u3400-\u9fff〇]+$", RegexOptions.Compiled);

        private static readonly (string word, string[] syllables)[] MultiPronunciationWords =
        {
            ("厦门", new[] { "xia", "men" }),
            ("长荣", new[] { "chang", "rong" }),
            ("西藏", new[] { "xi", "zang" }),
            ("调整", new[] { "tiao", "zheng" }),
            ("调到", new[] { "diao", "dao" }),
            ("重说", new[] { "chong", "shuo" }),
        };

        public static readonly Dictionary<string, string> DigitSyllables = BuildDigitSyllables();
        public static readonly Dictionary<string, string> UnitSyllables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["zshi-unit/"] = "十",
            ["zbai/"] = "百",
            ["zqian/"] = "千",
            ["whundred/"] = "百",
            ["wthousand/"] = "千"
        };

        public static readonly Dictionary<string, int> EnNumberSyllables = BuildEnNumberSyllables();
        public static readonly Dictionary<string, string> SideSyllables = BuildSideSyllables();
        public static readonly Dictionary<string, string> DirectionSyllables = BuildDirectionSyllables();

        public static readonly string[] NatoZhAliases =
        {
            "阿尔法",
            "布拉沃|布拉佛|布拉波",
            "查理",
            "德尔塔|达尔塔",
            "埃科|艾可|艾蔻|回声",
            "福克斯特罗特|福克斯",
            "高尔夫",
            "酒店|霍特尔",
            "印度",
            "朱丽叶",
            "基洛|基罗|奇洛",
            "利马",
            "麦克|迈克|麦可",
            "十一月|诺文伯",
            "奥斯卡",
            "帕帕",
            "魁北克",
            "罗密欧",
            "塞拉|西拉",
            "探戈|坦戈|天狗",
            "制服|优尼弗",
            "维克托|维克多",
            "威士忌|维士忌",
            "艾克斯雷|艾克斯",
            "扬基|洋基",
            "祖鲁|朱鲁"
        };

        public static readonly Dictionary<string, string[]> KnownWaypointAliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["vocal"] = new[] { "voco", "vogel", "voggel", "vo cal", "vo可", "vo狗", "vocal狗", "沃克尔", "沃可", "沃口" },
            ["lindy"] = new[] { "林迪", "林地", "领地", "灵迪", "林 D", "Lin 迪", "Lin D", "Lin Di", "Lindi", "Lindie", "Lindey" },
            ["saber"] = new[] { "塞伯", "赛伯", "萨伯" },
            // Mixed Chinese / English speech can split an English fix across scripts.
            // These aliases are only registered when the fix exists on this map.
            ["tango"] = new[] { "团购", "团 go", "唐狗", "探狗", "糖果", "滩沟", "tan go", "tang go", "tang狗", "tan狗", "探 go", "坦 go", "tangle", "tangangle", "tanangle", "tingo" },
            ["charlie"] = new[] { "叉二零", "叉20", "叉尔零", "查尔里", "查利", "查丽", "查莉", "char ley", "char lie", "charley", "chalie", "chaley", "查 li" },
            ["alpha"] = new[] { "阿法", "阿尔发", "al fa", "alpha法" },
            ["bravo"] = new[] { "布拉窝", "布拉乌", "bra vo", "bavvo" },
            ["echo"] = new[] { "爱可", "艾口", "埃扣", "eco" },
            ["foxtrot"] = new[] { "fox trot", "福克斯特若特", "福克斯特洛特", "fox street" },
            ["kilo"] = new[] { "披楼", "基楼", "k 楼", "killo", "kiillo" },
            ["lima"] = new[] { "里马", "李马", "leema", "lema", "limer", "limmer", "lee ma" },
            ["papa"] = new[] { "帕巴", "pa爸", "pa pa" },
            ["sierra"] = new[] { "西耶拉", "塞耶拉", "sira", "c era", "see era" },
            ["xray"] = new[] { "x ray", "艾克斯瑞", "X 瑞" },
            ["yankee"] = new[] { "杨基", "洋奇", "yan kee", "yanee", "yannkee", "yangee", "yanki" },
            ["zulu"] = new[] { "祖路", "祖鹿", "朱露", "苏鲁", "su lu" },
            ["nomad"] = new[] { "诺马德", "诺玛德", "诺麦德" },
            ["whiskey"] = new[] { "威士忌", "维士忌", "whisky", "whis key", "威斯基", "威斯 key" },
            ["victor"] = new[] { "维克多", "维克托", "维克特", "威克塔", "vic 多", "viktor", "vic tor" },
            ["delta"] = new[] { "得尔塔", "戴尔塔", "德尔他", "德塔", "del 塔", "del ta" },
            ["golf"] = new[] { "高夫", "高尔弗", "高尔富", "gulf" },
            ["hotel"] = new[] { "侯泰尔", "霍泰尔", "荷特尔", "ho tel" },
            ["india"] = new[] { "因迪亚", "英地亚", "印第亚", "in 迪亚", "in dia" },
            ["juliet"] = new[] { "朱丽耶", "朱莉叶", "juliett", "juli et" },
            ["mike"] = new[] { "麦可", "micke", "mikee", "myke", "mic" },
            ["november"] = new[] { "诺温伯", "诺万博", "诺文波", "nov ember" },
            ["oscar"] = new[] { "奥斯咖", "奥斯卡尔", "oskar", "os car" },
            ["quebec"] = new[] { "奎贝克", "魁贝克", "克贝克", "kebec", "que bec" },
            ["romeo"] = new[] { "罗密奥", "罗米欧", "罗米奥", "rome o", "romeer", "romere", "ro me oh" },
            ["uniform"] = new[] { "尤尼福", "优尼佛", "优尼福姆", "优尼佛姆", "uni form" },
        };

        private static Dictionary<string, string> BuildDigitSyllables()
        {
            var groups = new[]
            {
                ("0", "0 零 〇 洞 栋 动 zero oh o"),
                ("1", "1 一 幺 么 壹 要 药 one won"),
                ("2", "2 二 两 兩 俩 倆 贰 量 two too to"),
                ("3", "3 三 叁 three tree"),
                ("4", "4 四 肆 丝 寺 four fower fore for"),
                ("5", "5 五 伍 武 five fife"),
                ("6", "6 六 陆 流 留 six"),
                ("7", "7 七 柒 拐 妻 欺 seven"),
                ("8", "8 八 捌 巴 吧 eight ate"),
                ("9", "9 九 玖 勾 酒 久 nine niner")
            };

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (digit, words) in groups)
            {
                foreach (var w in words.Split(' '))
                {
                    string syl = ToSyllableStream(w);
                    if (!string.IsNullOrEmpty(syl) && !map.ContainsKey(syl))
                        map[syl] = digit;
                }
            }
            return map;
        }

        private static Dictionary<string, int> BuildEnNumberSyllables()
        {
            var words = new (string w, int v)[]
            {
                ("ten", 10), ("eleven", 11), ("twelve", 12), ("thirteen", 13), ("fourteen", 14),
                ("fifteen", 15), ("sixteen", 16), ("seventeen", 17), ("eighteen", 18), ("nineteen", 19),
                ("twenty", 20), ("thirty", 30), ("forty", 40), ("fifty", 50),
                ("sixty", 60), ("seventy", 70), ("eighty", 80), ("ninety", 90)
            };
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (w, v) in words)
                map[ToSyllableStream(w)] = v;
            return map;
        }

        private static Dictionary<string, string> BuildSideSyllables()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            void AddGroup(string side, string words)
            {
                foreach (var w in words.Split(' '))
                {
                    string syl = ToSyllableStream(w);
                    if (!string.IsNullOrEmpty(syl) && !map.ContainsKey(syl))
                        map[syl] = side;
                }
            }
            AddGroup("L", "左 左侧 左边 作 坐 座 left l");
            AddGroup("R", "右 右侧 右边 有 油 友 佑 right write wright r");
            AddGroup("C", "中 中间 中心 钟 center centre c");
            return map;
        }

        private static Dictionary<string, string> BuildDirectionSyllables()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var w in "左转|向左转|向左|往左转|左拐|turn left|left".Split('|'))
                map[ToSyllableStream(w)] = "L";
            foreach (var w in "右转|向右转|向右|往右转|右拐|turn right|right".Split('|'))
                map[ToSyllableStream(w)] = "R";
            return map;
        }

        public static string GetCharPinyin(char ch)
        {
            if (ch == '〇') return "ling";
            if (ch == '俩' || ch == '倆') return "liang";
            if (ch == '幺') return "yao";
            string py = PinyinHelper.GetPinyin(ch);
            if (string.IsNullOrEmpty(py)) return "";
            py = py.ToLowerInvariant().Replace('ü', 'v');
            return py;
        }

        public static string ToSyllableStream(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";

            string norm = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            var sb = new StringBuilder(norm.Length * 4);

            foreach (Match m in ChunkRegex.Matches(norm))
            {
                string chunk = m.Value;
                if (ChineseRunRegex.IsMatch(chunk))
                {
                    int i = 0;
                    while (i < chunk.Length)
                    {
                        bool matchedMulti = false;
                        foreach (var (word, syls) in MultiPronunciationWords)
                        {
                            if (i + word.Length <= chunk.Length &&
                                string.CompareOrdinal(chunk, i, word, 0, word.Length) == 0)
                            {
                                foreach (var s in syls)
                                    sb.Append('z').Append(s).Append('/');
                                i += word.Length;
                                matchedMulti = true;
                                break;
                            }
                        }
                        if (!matchedMulti)
                        {
                            // A homophone such as 事 is not a tens multiplier.
                            string py = chunk[i] == '十' ? "shi-unit" : GetCharPinyin(chunk[i]);
                            if (!string.IsNullOrEmpty(py))
                                sb.Append('z').Append(py).Append('/');
                            i++;
                        }
                    }
                }
                else
                {
                    sb.Append('w').Append(chunk).Append('/');
                }
            }
            return sb.ToString();
        }

        // Repair boundaries in radio phrases, never fill in a flight number,
        // runway or fix. Both local and online transcripts enter here.
        private const RegexOptions English = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
        private const string EnglishDigit = @"(?:[0-9]|zero|oh|one|two|three|four|five|six|seven|eight|niner?)";
        private const string Gap = @"[\s-]*";
        private const string To = @"(?:to|too|two|2)";
        private const string For = @"(?:for|four|4)";
        private const string Runway = @"run[\s-]*way";
        private static readonly Regex FixPhrase = new Regex(
            $@"(?<![a-z])(?:(direct)(?:s|or|ed)?|(proceed|vector)s?){Gap}(?:{To}{Gap})?(?<target>destination|way[\s-]*point)", English);
        private static readonly Regex HeadingPhrase = new Regex(
            $@"(?<![a-z])fly{Gap}(?:head(?:ing(?:ing)?)?|hedding|h[eai]ding|adding)(?={Gap}{EnglishDigit})", English);
        private static readonly Regex RunwayWord = new Regex($@"(?<![a-z]){Runway}", English);
        // Keep both the clearance and action obligatory. An unstressed connector
        // can disappear or turn into a digit only between these two anchors.
        private static readonly Regex ClearancePhrase = new Regex(
            $@"(?<![a-z])clear(?:ed|d)?{Gap}(?:(?:(?:{For}|{To}|the){Gap})?take{Gap}off|(?<land>(?:(?:{To}|the){Gap})?(?:land|lend(?={Gap}{Runway}))))(?=$|[^a-z]|{Runway})", English);
        private static readonly Regex SpokenDigitList = new Regex(
            $@"(?<![a-z0-9]){EnglishDigit}(?:\s*[,，]\s*{EnglishDigit}){{1,3}}(?![a-z0-9])", English);
        private static readonly Regex JoinedDigits = new Regex(
            @"(?<![a-z])(?:(?<word>zero|one|two|three|four|five|six|seven|eight|niner?)){2,4}(?![a-z])", English);

        private static string EnglishWordBreaks(string text)
        {
            if (!text.Any(c => c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z')) return text;
            // Only join single-digit lists. Keep the separator in "153, 27 left".
            if (text.IndexOf(',') >= 0 || text.IndexOf('，') >= 0)
                text = SpokenDigitList.Replace(text, m => m.Value.Replace(',', ' ').Replace('，', ' '));
            text = ClearancePhrase.Replace(text, m => m.Groups["land"].Success ? "cleared to land " : "cleared for takeoff ");
            text = FixPhrase.Replace(text, m => m.Groups[1].Value + m.Groups[2].Value +
                (m.Groups["target"].Value.StartsWith("way", StringComparison.OrdinalIgnoreCase) ? " to waypoint " : " to destination "));
            text = HeadingPhrase.Replace(text, "fly heading ");
            text = RunwayWord.Replace(text, "runway ");
            return JoinedDigits.Replace(text, m => string.Join(" ", m.Groups["word"].Captures.Cast<Capture>().Select(c => c.Value)));
        }

        public static string BuildUtterance(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";

            text = EnglishWordBreaks(text);
            var line = new StringBuilder(text.Length * 4);
            string prevSep = "";

            // ASR can render a spoken runway as 1,6. Preserve commas that separate a callsign and target.
            foreach (var part in DelimiterSplitRegex.Split(RunwayDigitCommaRegex.Replace(text, "$1$2")))
            {
                if (string.IsNullOrEmpty(part)) continue;
                string tokens = ToSyllableStream(part);
                if (string.IsNullOrEmpty(tokens))
                {
                    prevSep = part;
                    continue;
                }

                if (line.Length > 0 && !string.IsNullOrEmpty(prevSep))
                {
                    string firstTok = GetFirstSyllable(tokens);
                    if (DigitSyllables.ContainsKey(firstTok))
                    {
                        var tail = GetLastNSyllables(line.ToString(), 2);
                        var head = GetFirstNSyllables(tokens, 2);
                        if (tail.Count > 0 && DigitSyllables.ContainsKey(tail[tail.Count - 1]))
                        {
                            bool hasNonSpaceSep = !string.IsNullOrWhiteSpace(prevSep);
                            bool twoDigitBlocks = tail.Count == 2 && head.Count == 2 &&
                                                  tail.All(t => DigitSyllables.ContainsKey(t)) &&
                                                  head.All(t => DigitSyllables.ContainsKey(t));
                            if (hasNonSpaceSep || twoDigitBlocks)
                                line.Append('~');
                        }
                    }
                }

                line.Append(tokens);
                prevSep = "";
            }

            return line.ToString();
        }

        public static List<string> SplitSyllables(string stream)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(stream)) return list;
            int start = 0;
            for (int i = 0; i < stream.Length; i++)
            {
                if (stream[i] == '/')
                {
                    if (i > start)
                        list.Add(stream.Substring(start, i - start + 1));
                    start = i + 1;
                }
                else if (stream[i] == '~')
                {
                    start = i + 1;
                }
            }
            return list;
        }

        public static string ParseSyllableNumber(List<string> tokens, int maxDigits, bool allowCardinal, bool allowZongInFlight = false)
        {
            if (tokens == null || tokens.Count == 0)
                return null;

            string zongSyl = "zzong/";
            if (allowZongInFlight && tokens.Contains(zongSyl))
            {
                if (tokens.Count >= 3 && tokens.Count <= 4 &&
                    tokens.Count(t => t == zongSyl) == 1 &&
                    tokens[0] != zongSyl && tokens[tokens.Count - 1] != zongSyl &&
                    tokens.All(t => t == zongSyl || DigitSyllables.ContainsKey(t)))
                {
                    tokens = tokens.Select(t => t == zongSyl ? "zling/" : t).ToList();
                }
                else
                {
                    return null;
                }
            }

            if (tokens.All(t => DigitSyllables.ContainsKey(t)))
            {
                var sb = new StringBuilder(tokens.Count);
                foreach (var t in tokens)
                    sb.Append(DigitSyllables[t]);
                return sb.Length <= maxDigits ? sb.ToString() : null;
            }

            if (!allowCardinal)
                return null;

            var count = new StringBuilder();
            for (int i = 0; i < tokens.Count; i++)
            {
                string tok = tokens[i];
                if (DigitSyllables.TryGetValue(tok, out string d))
                {
                    count.Append(d);
                }
                else if (UnitSyllables.TryGetValue(tok, out string u))
                {
                    count.Append(u);
                }
                else if (EnNumberSyllables.TryGetValue(tok, out int n))
                {
                    if (n >= 20 && i + 1 < tokens.Count && DigitSyllables.TryGetValue(tokens[i + 1], out string unitD))
                    {
                        count.Append(n / 10).Append(unitD);
                        i++;
                    }
                    else
                    {
                        count.Append(n);
                    }
                }
                else
                {
                    return null;
                }
            }

            string countStr = count.ToString();
            bool hasZhUnit = tokens.Any(t => t.StartsWith("z", StringComparison.Ordinal) && UnitSyllables.ContainsKey(t));
            if (hasZhUnit && Regex.IsMatch(countStr, @"[百千][1-9]$"))
                return null;

            if (countStr.All(c => c >= '0' && c <= '9'))
                return countStr.Length <= maxDigits ? countStr : null;

            if (countStr.EndsWith("百", StringComparison.Ordinal) && countStr.Length >= 2 &&
                countStr.Substring(0, countStr.Length - 1).All(c => c >= '0' && c <= '9'))
            {
                string res = (int.Parse(countStr.Substring(0, countStr.Length - 1)) * 100).ToString();
                return res.Length <= maxDigits ? res : null;
            }

            if (countStr.EndsWith("千", StringComparison.Ordinal) && countStr.Length >= 2 &&
                countStr.Substring(0, countStr.Length - 1).All(c => c >= '0' && c <= '9'))
            {
                string res = (int.Parse(countStr.Substring(0, countStr.Length - 1)) * 1000).ToString();
                return res.Length <= maxDigits ? res : null;
            }

            var m = Regex.Match(countStr, @"^(?:([1-9])千)?0?(?:([1-9])百)?0?(?:([1-9]?)十)?([0-9]{0,2})$");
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

            string final = total.ToString();
            return final.Length <= maxDigits ? final : null;
        }

        public static PhoneticLexicon BuildLetterLexicon()
        {
            var lex = new PhoneticLexicon();
            foreach (var kv in RadioNormalizer.NatoLetters)
                lex.Add(kv.Key, kv.Value);
            for (int i = 0; i < 26; i++)
            {
                string letter = ((char)('A' + i)).ToString();
                lex.Add(letter, letter);
                foreach (var alias in NatoZhAliases[i].Split('|'))
                    lex.Add(alias, letter);
            }
            return lex;
        }

        public static PhoneticLexicon BuildWaypointLexicon(IEnumerable<string> waypoints)
        {
            var lex = new PhoneticLexicon();
            if (waypoints == null) return lex;

            var list = waypoints.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var rawEntries = new List<(string alias, string canonical)>();

            foreach (var name in list)
            {
                rawEntries.Add((name, name));
                string key = name.ToLowerInvariant();

                // Dropped interior vowel tolerance for 5-16 letter English fix names
                if (Regex.IsMatch(key, @"^[a-z]{5,16}$"))
                {
                    for (int i = 1; i < key.Length - 1; i++)
                    {
                        if ("aeiou".IndexOf(key[i]) >= 0)
                            rawEntries.Add((key.Substring(0, i) + key.Substring(i + 1), name));
                    }
                }

                if (KnownWaypointAliases.TryGetValue(key, out var aliases))
                {
                    foreach (var a in aliases)
                        rawEntries.Add((a, name));
                }

                // If waypoint name is a NATO letter word (e.g. "Whiskey", "Victor"), bind its Chinese aliases
                if (RadioNormalizer.NatoLetters.TryGetValue(key, out string letter))
                {
                    int idx = letter[0] - 'A';
                    if (idx >= 0 && idx < 26)
                    {
                        foreach (var a in NatoZhAliases[idx].Split('|'))
                            rawEntries.Add((a, name));
                    }
                }
            }

            // Synthesize full pinyin, spaced pinyin, and mixed Chinese+pinyin splits for 2..6 char Chinese aliases
            foreach (var (alias, canonical) in rawEntries.ToArray())
            {
                if (!Regex.IsMatch(alias, @"^[\u3400-\u9fff]{2,6}$"))
                    continue;

                var sounds = new List<string>(alias.Length);
                foreach (char ch in alias)
                    sounds.Add(GetCharPinyin(ch));

                rawEntries.Add((string.Concat(sounds), canonical));
                rawEntries.Add((string.Join(" ", sounds), canonical));
                for (int split = 1; split < sounds.Count; split++)
                {
                    rawEntries.Add((alias.Substring(0, split) + " " + string.Join(" ", sounds.Skip(split)), canonical));
                    rawEntries.Add((string.Join(" ", sounds.Take(split)) + " " + alias.Substring(split), canonical));
                }
            }

            foreach (var (alias, canonical) in rawEntries)
                lex.Add(alias, canonical);

            return lex;
        }

        public static string BuildAlternativesPattern(IEnumerable<string> keys)
        {
            var list = keys?.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal).ToList();
            if (list == null || list.Count == 0)
                return "(?!)";
            list.Sort((a, b) =>
            {
                int cmp = b.Length.CompareTo(a.Length);
                return cmp != 0 ? cmp : string.CompareOrdinal(a, b);
            });
            return "(?:" + string.Join("|", list.Select(Regex.Escape)) + ")";
        }

        private static string GetFirstSyllable(string stream)
        {
            int idx = stream.IndexOf('/');
            return idx >= 0 ? stream.Substring(0, idx + 1) : stream;
        }

        private static List<string> GetLastNSyllables(string stream, int n)
        {
            var all = SplitSyllables(stream);
            return all.Count <= n ? all : all.Skip(all.Count - n).ToList();
        }

        private static List<string> GetFirstNSyllables(string stream, int n)
        {
            return SplitSyllables(stream).Take(n).ToList();
        }
    }
}
