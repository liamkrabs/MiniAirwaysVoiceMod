using System;
using System.Collections.Generic;

namespace MiniAirwaysVoiceMod.Grammar
{
    public sealed class AirlineEntry
    {
        public string IcaoCode { get; }
        public string[] Aliases { get; }

        public AirlineEntry(string icaoCode, params string[] aliases)
        {
            IcaoCode = icaoCode;
            Aliases = aliases;
        }
    }

    public static class AirlineCatalog
    {
        // Full 100 ICAO airlines + common Chinese/English ASR aliases + vanilla full-word callsigns
        public static readonly AirlineEntry[] Entries =
        {
            new AirlineEntry("AAL", "美国航空", "美国", "美航", "American Airlines", "American", "american"),
            new AirlineEntry("AAR", "韩亚航空", "韩亚", "Asiana Airlines", "Asiana", "asiana"),
            new AirlineEntry("AAY", "忠实航空", "忠实", "Allegiant Air", "Allegiant", "allegiant"),
            new AirlineEntry("ABY", "阿拉伯航空", "阿拉伯", "Air Arabia", "Arabia", "arabia"),
            new AirlineEntry("ACA", "加拿大航空", "加航", "Air Canada", "air canada", "air-canada"),
            new AirlineEntry("ADO", "北海道国际航空", "北海道", "Air Do", "airdo", "air-do"),
            new AirlineEntry("AFL", "俄罗斯航空", "俄航", "Aeroflot", "aeroflot"),
            new AirlineEntry("AFR", "法国航空", "法航", "Air France", "airfrans", "air-france"),
            new AirlineEntry("AHK", "香港华民航空", "华民", "Air Hong Kong", "air-hong-kong"),
            new AirlineEntry("AMU", "澳门航空", "澳门", "澳航", "Air Macau", "air-macau"),
            new AirlineEntry("ANA", "全日本空输", "全日空", "All Nippon Airways", "All Nippon", "all-nipon"),
            new AirlineEntry("ANZ", "新西兰航空", "新西兰", "Air New Zealand", "New Zealand", "new-zealand"),
            new AirlineEntry("ASA", "阿拉斯加航空", "阿拉斯加", "Alaska Airlines", "Alaska", "alaska"),
            new AirlineEntry("AUA", "奥地利航空", "奥航", "Austrian Airlines", "Austrian", "austrian"),
            new AirlineEntry("BAW", "英亚航空", "英亚航", "英航", "英国航空", "British Airways", "British Asia Airways", "Speedbird", "speed-bird"),
            new AirlineEntry("BEL", "布鲁塞尔航空", "布航", "Brussels Airlines", "Beeline", "beeline"),
            new AirlineEntry("CAL", "中华航空", "华航", "China Airlines", "Dynasty", "dynasty"),
            new AirlineEntry("CCA", "中国国际航空", "国航", "Air China", "air-china"),
            new AirlineEntry("CDG", "山东航空", "山东", "山航", "Shandong Airlines", "Shandong", "shan-dong"),
            new AirlineEntry("CES", "中国东方航空", "东方", "东航", "东方航空", "China Eastern", "china-eastern"),
            new AirlineEntry("CFE", "英航城市飞行者", "城市", "BA CityFlyer", "Flyer", "Flier"),
            new AirlineEntry("CFG", "神鹰航空", "神鹰", "Condor Flugdienst", "Condor", "condor"),
            new AirlineEntry("CHH", "海南航空", "海南", "海航", "Hainan Airlines", "Hainan", "high-nam"),
            new AirlineEntry("CLH", "汉莎城际", "城际", "Lufthansa CityLine", "CityLine", "cityline"),
            new AirlineEntry("CNF", "加那利航空", "加那利", "Canaryfly", "Canary", "canary"),
            new AirlineEntry("CPA", "国泰航空", "国泰", "Cathay Pacific", "Cathay", "cathay"),
            new AirlineEntry("CQH", "春秋航空", "春秋", "Spring Airlines", "Air Spring", "air-spring"),
            new AirlineEntry("CSC", "四川航空", "四川", "川航", "Sichuan Airlines", "Sichuan", "si-chuan"),
            new AirlineEntry("CSH", "上海航空", "上航", "上海", "上行", "Shanghai Airlines", "Shanghai Air", "shang-high-air"),
            new AirlineEntry("CSN", "中国南方航空", "南方", "南航", "南方航空", "China Southern", "China Southern Airlines", "china-southern"),
            new AirlineEntry("CSZ", "深圳航空", "深航", "深圳", "Shenzhen Airlines", "Shenzhen Air", "shenzhen-air"),
            new AirlineEntry("CXA", "厦门航空", "厦航", "白鹭", "Xiamen Air", "sha-men-air"),
            new AirlineEntry("DAL", "达美航空", "达美", "Delta Airlines", "Delta", "delta"),
            new AirlineEntry("DKH", "吉祥航空", "吉祥", "Juneyao Airlines", "Air Junyao", "air-junyao"),
            new AirlineEntry("DLA", "多洛米蒂航空", "多洛米蒂", "Air Dolomiti", "Dolomiti", "dolomiti"),
            new AirlineEntry("DLH", "汉莎航空", "汉莎", "Lufthansa", "lufthansa"),
            new AirlineEntry("EDW", "雪绒花航空", "雪绒花", "Edelweiss Air", "Edelweiss", "edelweiss"),
            new AirlineEntry("EIN", "爱尔兰航空", "爱航", "Aer Lingus", "Shamrock", "shamrock"),
            new AirlineEntry("EOK", "可依航空", "可依", "Aero K", "Aerohanguk", "aero-han-gu"),
            new AirlineEntry("ETD", "阿提哈德航空", "阿提哈德", "Etihad Airways", "Etihad", "etihad"),
            new AirlineEntry("ETH", "埃塞俄比亚航空", "埃航", "Ethiopian Airlines", "Ethiopian", "ethiopian"),
            new AirlineEntry("EVA", "长荣航空", "长荣", "EVA Air", "EVA", "E-V-A"),
            new AirlineEntry("EWG", "欧洲之翼", "欧翼", "Eurowings", "eurowings"),
            new AirlineEntry("EZY", "易捷航空", "易捷", "easyJet", "Easy", "easy-jet"),
            new AirlineEntry("FDB", "迪拜航空", "迪拜", "Dubai Aviation Corporation", "Skydubai", "sky-dubai"),
            new AirlineEntry("FFT", "边疆航空", "边疆", "Frontier Airlines", "Frontier Flight", "frontier-flight"),
            new AirlineEntry("FIN", "芬兰航空", "芬航", "Finnair", "finnair"),
            new AirlineEntry("FLE", "天赋航空", "天赋", "Flair Airlines", "Flair", "flair"),
            new AirlineEntry("GIA", "印度尼西亚鹰航空", "印尼鹰航", "Garuda Indonesia", "Indonesia", "indonesia"),
            new AirlineEntry("HDA", "港龙航空", "港龙", "Dragonair", "Dragon", "dragon"),
            new AirlineEntry("IBB", "滨特加那利航空", "滨特", "Binter Canarias", "Binter", "binter"),
            new AirlineEntry("IBE", "西班牙国家航空", "西班牙", "Iberia", "iberia"),
            new AirlineEntry("IBS", "西班牙快运航空", "西班牙快运", "Iberia Express", "Iberexpres", "iber-express"),
            new AirlineEntry("ITY", "意大利航空", "意大利", "ITA Airways", "Itarrow", "Itarro", "Itaro", "It Arrow", "It Arro", "Ita Row", "Etarro", "ee-tah-row"),
            new AirlineEntry("JAL", "日本航空", "日航", "Japan Airlines", "Japan Air", "japan-air"),
            new AirlineEntry("JBU", "捷蓝航空", "捷蓝", "JetBlue", "Jetblue Airways", "jet-blue"),
            new AirlineEntry("JJA", "济州航空", "济州", "Jeju Air", "jeju-air"),
            new AirlineEntry("JNA", "真航空", "Jin Air", "jin-air"),
            new AirlineEntry("JST", "捷星航空", "捷星", "Jetstar", "jet-star"),
            new AirlineEntry("KAC", "科威特航空", "科威特", "Kuwait Airways", "Kuwaiti", "kuwaiti"),
            new AirlineEntry("KAL", "大韩航空", "大韩", "Korean Air", "Koreanair", "korean-air"),
            new AirlineEntry("KLC", "荷航城际航空", "荷航城际", "KLM Cityhopper", "City", "city"),
            new AirlineEntry("KLM", "荷兰皇家航空", "荷航", "荷兰航空", "k-l-m", "Royal Dutch Airlines", "KLM"),
            new AirlineEntry("KZR", "阿斯塔纳航空", "阿斯塔纳", "Air Astana", "Astana", "astana"),
            new AirlineEntry("LGL", "卢森堡航空", "卢森堡", "Luxair", "Lux Air", "Luxe Air", "lucks-air"),
            new AirlineEntry("LKE", "祥鹏航空", "祥鹏", "Lucky Air", "lucky-air"),
            new AirlineEntry("LOG", "洛根航空", "洛根", "Loganair", "Logan", "logan"),
            new AirlineEntry("LOT", "波兰航空", "波航", "LOT Polish Airlines", "LOT", "lot"),
            new AirlineEntry("MAS", "马来西亚航空", "马航", "Malaysia Airlines", "Malaysian", "malaysian"),
            new AirlineEntry("MEA", "中东航空", "中东", "Middle East Airlines", "Cedar Jet", "cedar-jet"),
            new AirlineEntry("MGL", "蒙古航空", "蒙航", "MIAT Mongolian Airlines", "Mongolia", "mongolia"),
            new AirlineEntry("MSR", "埃及航空", "埃及", "EgyptAir", "egyptair"),
            new AirlineEntry("NKS", "精神航空", "精神", "Spirit Airlines", "Spirit Wings", "spirit-wings"),
            new AirlineEntry("OAW", "赫尔维蒂航空", "赫尔维蒂", "Helvetic Airways", "Helvetic", "helvetic"),
            new AirlineEntry("PCO", "太平洋海岸航空", "太平洋海岸", "Pacific Coastal Airlines", "Pasco", "pasco"),
            new AirlineEntry("PGT", "飞马航空", "飞马", "Pegasus Airlines", "Suntail", "sun-tail"),
            new AirlineEntry("QFA", "澳洲航空", "澳航", "Qantas Airways", "Qantas", "qantas"),
            new AirlineEntry("QTR", "卡塔尔航空", "卡塔尔", "Qatar Airways", "Qatari", "qatari"),
            new AirlineEntry("SAS", "北欧航空", "北欧", "Scandinavian Airlines", "SAS", "sas"),
            new AirlineEntry("SBI", "西伯利亚航空", "西伯利亚", "S7 Airlines", "Siberian Airlines", "siberian"),
            new AirlineEntry("SFJ", "星悦航空", "星悦", "StarFlyer", "star-flyer"),
            new AirlineEntry("SHU", "奥罗拉航空", "奥罗拉", "Aurora", "aurora"),
            new AirlineEntry("SIA", "新加坡航空", "新加坡", "新航", "Singapore Airlines", "Singapore", "singapore"),
            new AirlineEntry("SKY", "天马航空", "天马", "Skymark Airlines", "Skymark", "sky-mark"),
            new AirlineEntry("SNJ", "空之子航空", "空之子", "Solaseed Air", "Newsky", "new-sky"),
            new AirlineEntry("SVA", "沙特阿拉伯航空", "沙特", "Saudia", "saudia"),
            new AirlineEntry("SVR", "乌拉尔航空", "乌拉尔", "Ural Airlines", "Sverdlovsk Air", "sverdlovsk-air"),
            new AirlineEntry("SWA", "西南航空", "西南", "Southwest Airlines", "Southwest", "southwest"),
            new AirlineEntry("SWR", "瑞士国际航空", "瑞士", "Swiss International Air Lines", "Swiss", "Swis"),
            new AirlineEntry("TBA", "西藏航空", "西藏", "Tibet Airlines", "Tibet", "tibet"),
            new AirlineEntry("THA", "泰国国际航空", "泰航", "Thai Airways International", "Thai", "thai"),
            new AirlineEntry("THY", "土耳其航空", "土航", "Turkish Airlines", "Turkish", "turkish"),
            new AirlineEntry("TKJ", "阿杰特航空", "阿杰特", "AJet", "Anatolia", "anatolia"),
            new AirlineEntry("TRA", "泛航航空", "泛航", "Transavia", "transavia"),
            new AirlineEntry("TVF", "泛航法国", "泛法", "Transavia France", "French", "french"),
            new AirlineEntry("TWB", "德威航空", "德威", "T'way Airlines", "Teeway", "t-way"),
            new AirlineEntry("UAE", "阿联酋航空", "阿联酋", "Emirates", "emirates"),
            new AirlineEntry("UAL", "联合航空", "联合", "美联航", "United Airlines", "United", "united"),
            new AirlineEntry("UEA", "成都航空", "锦绣", "成都", "Chengdu Airlines", "United Eagle", "united-eagle"),
            new AirlineEntry("VOZ", "维珍澳大利亚航空", "维珍澳洲", "Virgin Australia", "Velocity", "velocity"),
            new AirlineEntry("WJA", "西捷航空", "西捷", "West Jet", "WestJet", "west-jet"),
            new AirlineEntry("XFL", "途易飞", "途易", "TUIfly", "TUI Jet", "tui-jet"),
        };

        /// <summary>
        /// Vanilla Aircraft.InitCallSign() produces full-word callsigns like "Delta452".
        /// Map those full-word prefixes to their ICAO codes and vice versa.
        /// </summary>
        public static readonly Dictionary<string, string> FullWordToIcao = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Delta"] = "DAL",
            ["American"] = "AAL",
            ["United"] = "UAL",
            ["JetBlue"] = "JBU"
        };

        public static readonly Dictionary<string, string> IcaoToFullWord = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DAL"] = "Delta",
            ["AAL"] = "American",
            ["UAL"] = "United",
            ["JBU"] = "JetBlue"
        };

        public static Dictionary<string, List<string>> BuildAliasMap()
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            void Add(string key, string icao)
            {
                string norm = RadioNormalizer.CompactAliasKey(key);
                if (string.IsNullOrEmpty(norm)) return;
                if (!map.TryGetValue(norm, out var list))
                {
                    list = new List<string>();
                    map[norm] = list;
                }
                if (!list.Contains(icao))
                    list.Add(icao);
            }

            foreach (var e in Entries)
            {
                Add(e.IcaoCode, e.IcaoCode);
                // Spaced ICAO letters e.g. "C E S"
                Add(string.Join(" ", e.IcaoCode.ToCharArray()), e.IcaoCode);
                foreach (var a in e.Aliases)
                    Add(a, e.IcaoCode);
            }
            return map;
        }
    }
}
