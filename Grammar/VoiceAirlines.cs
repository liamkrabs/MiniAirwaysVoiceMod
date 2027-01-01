using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniAirwaysVoiceMod.Grammar
{
    internal sealed class VoiceAirline
    {
        internal readonly string Code, ChineseName, EnglishName, Telephony, EnglishPronunciation, ChinesePronunciation;
        internal readonly int FirstNumber, LastNumber;
        internal readonly HashSet<string> ExcludedNumbers;

        internal VoiceAirline(string code, string chineseName, string englishName, string telephony,
            string englishPronunciation, string chinesePronunciation, int first, int last, params string[] excluded)
        {
            Code = code;
            ChineseName = chineseName;
            EnglishName = englishName;
            Telephony = telephony;
            EnglishPronunciation = englishPronunciation;
            ChinesePronunciation = chinesePronunciation;
            FirstNumber = first;
            LastNumber = last;
            ExcludedNumbers = new HashSet<string>(excluded);
        }

        internal string Spoken(bool chinese) => chinese ? ChinesePronunciation : Telephony;
    }

    internal static class VoiceAirlines
    {
        // The Mono Shanghai event uses its own flight number, not the usual ICAO prefix.
        internal const string ShanghaiTestFlight = "MU919";
        internal static string CarrierCode(string flight) =>
            flight == ShanghaiTestFlight ? "CES" : flight.Substring(0, 3).ToUpperInvariant();

        internal static readonly VoiceAirline[] Domestic =
        {
            new VoiceAirline("AMU", "澳门航空", "Air Macau", "AIR MACAU", "air-macau", "澳门", 100, 999),
            new VoiceAirline("CAL", "中华航空", "China Airlines", "DYNASTY", "dynasty", "华航", 100, 999),
            new VoiceAirline("CPA", "国泰航空", "Cathay Pacific", "CATHAY", "cathay", "国泰", 100, 999),
            new VoiceAirline("EVA", "长荣航空", "EVA Air", "EVA", "eva", "长荣", 100, 999),
            new VoiceAirline("CCA", "中国国际航空", "Air China", "AIR CHINA", "air-china", "国航", 1000, 9999, "905", "129", "941", "936", "106", "183", "1704", "8228", "1524", "3115"),
            new VoiceAirline("CDG", "山东航空", "Shandong Airlines", "SHANDONG", "shan-dong", "山东", 1000, 9999),
            new VoiceAirline("CES", "中国东方航空", "China Eastern", "CHINA EASTERN", "china-eastern", "东方", 1000, 9999, "5510", "583", "5210", "5735", "586", "515", "561", "5318", "501", "5008", "2005", "782", "5443", "5935", "5643", "765", "736", "774", "5762", "2809"),
            new VoiceAirline("CHH", "海南航空", "Hainan Airlines", "HAINAN", "high-nam", "海南", 1000, 9999),
            new VoiceAirline("CQH", "春秋航空", "Spring Airlines", "AIR SPRING", "air-spring", "春秋", 1000, 9999),
            new VoiceAirline("CSC", "四川航空", "Sichuan Airlines", "SICHUAN", "si-chuan", "四川", 1000, 9999),
            new VoiceAirline("CSH", "上海航空", "Shanghai Airlines", "SHANGHAI AIR", "shang-high-air", "上航", 1000, 9999, "105", "106"),
            new VoiceAirline("CSN", "中国南方航空", "China Southern Airlines", "CHINA SOUTHERN", "china-southern", "南方", 1000, 9999, "301", "3523", "3943", "3456", "8877", "3157", "3572"),
            new VoiceAirline("CSZ", "深圳航空", "Shenzhen Airlines", "SHENZHEN AIR", "shenzhen-air", "深航", 1000, 9999),
            new VoiceAirline("CXA", "厦门航空", "Xiamen Air", "XIAMEN AIR", "sha-men-air", "白鹭", 1000, 9999, "8397", "8301", "8514", "8606", "8336"),
            new VoiceAirline("DKH", "吉祥航空", "Juneyao Airlines", "AIR JUNYAO", "air-junyao", "吉祥", 1000, 9999),
            new VoiceAirline("LKE", "祥鹏航空", "Lucky Air", "LUCKY AIR", "lucky-air", "祥鹏", 1000, 9999),
            new VoiceAirline("TBA", "西藏航空", "Tibet Airlines", "TIBET", "tibet", "西藏", 1000, 9999),
            new VoiceAirline("UEA", "成都航空", "Chengdu Airlines", "UNITED EAGLE", "united-eagle", "锦绣", 1000, 9999),
            new VoiceAirline("CBJ", "首都航空", "Beijing Capital Airlines", "CAPITAL JET", "capital-jet", "首都", 1000, 9999),
            new VoiceAirline("KNA", "昆明航空", "Kunming Airlines", "KUNMING AIR", "kunming-air", "昆明", 1000, 9999),
            new VoiceAirline("HDA", "港龙航空", "Dragonair", "DRAGONAIR", "dragon-air", "港龙", 100, 999),
        };

        internal static readonly VoiceAirline[] International =
        {
            new VoiceAirline("AAL", "美国航空", "American Airlines", "AMERICAN", "american", "美国", 100, 999, "320", "96", "625", "191", "965", "1420", "77", "11", "587", "331", "383"),
            new VoiceAirline("AAR", "韩亚航空", "Asiana Airlines", "ASIANA", "asiana", "韩亚", 100, 999, "733", "991", "214"),
            new VoiceAirline("AAY", "忠实航空", "Allegiant Air", "ALLEGIANT", "allegiant", "忠实", 100, 999),
            new VoiceAirline("ABY", "阿拉伯航空", "Air Arabia", "ARABIA", "arabia", "阿拉伯", 100, 999),
            new VoiceAirline("ACA", "加拿大航空", "Air Canada", "AIR CANADA", "air-canada", "加航", 100, 999),
            new VoiceAirline("ADO", "北海道国际航空", "Air Do", "AIRDO", "air-do", "北海道", 100, 999),
            new VoiceAirline("AFR", "法国航空", "Air France", "AIRFRANS", "air-france", "法航", 100, 999),
            new VoiceAirline("ANA", "全日本空输", "All Nippon Airways", "ALL NIPPON", "all-nipon", "全日空", 100, 999, "25", "60", "58"),
            new VoiceAirline("ANZ", "新西兰航空", "Air New Zealand", "NEW ZEALAND", "new-zealand", "新西兰", 100, 999, "901"),
            new VoiceAirline("ASA", "阿拉斯加航空", "Alaska Airlines", "ALASKA", "alaska", "阿拉斯加", 100, 999, "261"),
            new VoiceAirline("BAW", "英国航空", "British Airways", "SPEEDBIRD", "speed-bird", "英航", 100, 999, "476"),
            new VoiceAirline("DLA", "多洛米蒂航空", "Air Dolomiti", "DOLOMITI", "dolomiti", "多洛米蒂", 100, 999),
            new VoiceAirline("KLC", "荷航城际航空", "KLM Cityhopper", "CITY", "city", "荷航城际", 100, 999),
            new VoiceAirline("LOG", "洛根航空", "Loganair", "LOGAN", "logan", "洛根", 100, 999),
            new VoiceAirline("THY", "土耳其航空", "Turkish Airlines", "TURKISH", "turkish", "土耳其", 100, 999),
            new VoiceAirline("CFE", "英航城市飞行者", "BA CityFlyer", "FLYER", "flyer", "城市", 100, 999, "476", "911", "548", "706"),
            new VoiceAirline("CFG", "神鹰航空", "Condor Flugdienst", "CONDOR", "condor", "神鹰", 100, 999),
            new VoiceAirline("CNF", "加那利航空", "Canaryfly", "CANARY", "canary", "加那利", 100, 999),
            new VoiceAirline("DAL", "达美航空", "Delta Airlines", "DELTA", "delta", "达美", 100, 999, "1141", "318", "9877", "191", "1903", "9570", "954", "723", "516"),
            new VoiceAirline("DLH", "汉莎航空", "Lufthansa", "LUFTHANSA", "lufthansa", "汉莎", 100, 999, "502", "5", "540"),
            new VoiceAirline("EDW", "雪绒花航空", "Edelweiss Air", "EDELWEISS", "edelweiss", "雪绒花", 100, 999),
            new VoiceAirline("EOK", "可依航空", "Aero K", "AEROHANGUK", "aero-han-gu", "可依", 100, 999),
            new VoiceAirline("ETD", "阿提哈德航空", "Etihad Airways", "ETIHAD", "etihad", "阿提哈德", 100, 999),
            new VoiceAirline("EZY", "易捷航空", "easyJet", "EASY", "easy-jet", "易捷", 100, 999),
            new VoiceAirline("FDB", "迪拜航空", "Dubai Aviation Corporation", "SKYDUBAI", "sky-dubai", "迪拜", 100, 999, "981"),
            new VoiceAirline("FFT", "边疆航空", "Frontier Airlines", "FRONTIER FLIGHT", "frontier-flight", "边疆", 100, 999),
            new VoiceAirline("FLE", "天赋航空", "Flair Airlines", "FLAIR", "flair", "天赋", 100, 999),
            new VoiceAirline("GIA", "印度尼西亚鹰航空", "Garuda Indonesia", "INDONESIA", "indonesia", "印尼鹰航", 100, 999),
            new VoiceAirline("IBB", "滨特加那利航空", "Binter Canarias", "BINTER", "binter", "滨特", 100, 999),
            new VoiceAirline("IBE", "西班牙国家航空", "Iberia", "IBERIA", "iberia", "西班牙", 100, 999),
            new VoiceAirline("IBS", "西班牙快运航空", "Iberia Express", "IBEREXPRES", "iber-express", "西班牙快运", 100, 999),
            new VoiceAirline("ITY", "意大利航空", "ITA Airways", "ITARROW", "ee-tah-row", "意大利", 100, 999, "112", "4128", "771"),
            new VoiceAirline("JAL", "日本航空", "Japan Airlines", "JAPAN AIR", "japan-air", "日航", 100, 999, "471", "446", "715", "115", "350", "123"),
            new VoiceAirline("JBU", "捷蓝航空", "Jetblue Airways", "JETBLUE", "jet-blue", "捷蓝", 100, 999),
            new VoiceAirline("JNA", "真航空", "Jin Air", "JIN AIR", "jin-air", "真航空", 100, 999),
            new VoiceAirline("JST", "捷星航空", "Jetstar", "JETSTAR", "jet-star", "捷星", 100, 999),
            new VoiceAirline("KAC", "科威特航空", "Kuwait Airways", "KUWAITI", "kuwaiti", "科威特", 100, 999),
            new VoiceAirline("KAL", "大韩航空", "Korean Air", "KOREANAIR", "korean-air", "大韩", 100, 999, "642", "015", "858", "803", "801"),
            new VoiceAirline("KLM", "荷兰皇家航空", "Royal Dutch Airlines", "KLM", "k-l-m", "k-l-m", 100, 999, "4805", "607", "844"),
            new VoiceAirline("LGL", "卢森堡航空", "Luxair", "LUXAIR", "lucks-air", "卢森堡", 100, 999, "9642"),
            new VoiceAirline("MEA", "中东航空", "Middle East Airlines", "CEDAR JET", "cedar-jet", "中东", 100, 999),
            new VoiceAirline("NKS", "精神航空", "Spirit Airlines", "SPIRIT WINGS", "spirit-wings", "精神", 100, 999),
            new VoiceAirline("OAW", "赫尔维蒂航空", "Helvetic Airways", "HELVETIC", "helvetic", "赫尔维蒂", 100, 999),
            new VoiceAirline("PCO", "太平洋海岸航空", "Pacific Coastal Airlines", "PASCO", "pasco", "太平洋海岸", 100, 999),
            new VoiceAirline("QFA", "澳洲航空", "Qantas Airways", "QANTAS", "qantas", "澳航", 100, 999),
            new VoiceAirline("QTR", "卡塔尔航空", "Qatar Airways", "QATARI", "qatari", "卡塔尔", 100, 999),
            new VoiceAirline("SFJ", "星悦航空", "StarFlyer", "STARFLYER", "star-flyer", "星悦", 100, 999),
            new VoiceAirline("SIA", "新加坡航空", "Singapore Airlines", "SINGAPORE", "singapore", "新加坡", 100, 999, "006"),
            new VoiceAirline("SKY", "天马航空", "Skymark Airlines", "SKYMARK", "sky-mark", "天马", 100, 999),
            new VoiceAirline("SNJ", "空之子航空", "Solaseed Air", "NEWSKY", "new-sky", "空之子", 100, 999),
            new VoiceAirline("SWA", "西南航空", "Southwest Airlines", "SOUTHWEST", "southwest", "西南", 100, 999, "1455", "1763", "1248", "1380"),
            new VoiceAirline("SWR", "瑞士国际航空", "Swiss International Air Lines", "SWISS", "swiss", "瑞士", 100, 999, "850", "111", "306"),
            new VoiceAirline("TRA", "泛航航空", "Transavia", "TRANSAVIA", "transavia", "泛航", 100, 999),
            new VoiceAirline("TWB", "Trinity 航空", "Trinity Airways", "TEEWAY", "t-way", "德威", 100, 999),
            new VoiceAirline("UAL", "联合航空", "United Airlines", "UNITED", "united", "联合", 100, 999, "718", "826", "811", "232", "173", "2885", "585", "826", "175", "93", "328"),
            new VoiceAirline("VOZ", "维珍澳大利亚航空", "Virgin Australia", "VELOCITY", "velocity", "维珍澳洲", 100, 999),
            new VoiceAirline("WJA", "西捷航空", "West Jet", "WESTJET", "west-jet", "西捷", 100, 999),
            new VoiceAirline("SCX", "太阳城航空", "Sun Country Airlines", "SUN COUNTRY", "sun-country", "太阳城", 100, 999),
            new VoiceAirline("MXY", "微风航空", "Breeze Airways", "MOXY", "moxy", "微风", 100, 999),
            new VoiceAirline("HES", "港湾航空", "Harbour Air", "HARBOUR EXPRESS", "harbour-express", "港湾", 100, 999),
            new VoiceAirline("AUA", "奥地利航空", "Austrian Airlines", "AUSTRIAN", "austrian", "奥地利", 100, 999),
            new VoiceAirline("RXA", "澳洲区域快线", "Regional Express", "REX", "rex", "区域快线", 100, 999),
            new VoiceAirline("ESR", "易斯达航空", "Eastar Jet", "EASTARJET", "eastar-jet", "易斯达", 100, 999),
            new VoiceAirline("EWG", "欧洲之翼", "Eurowings", "EUROWINGS", "euro-wings", "欧洲之翼", 100, 999),
            new VoiceAirline("IGO", "靛蓝航空", "IndiGo", "IFLY", "i-fly", "靛蓝", 100, 999),
            new VoiceAirline("SVA", "沙特阿拉伯航空", "Saudia", "SAUDIA", "saudia", "沙特", 100, 999),
            new VoiceAirline("AFL", "俄罗斯航空", "Aeroflot", "AEROFLOT", "aeroflot", "俄航", 100, 999),
            new VoiceAirline("PBD", "胜利航空", "Pobeda", "POBEDA", "pobeda", "胜利", 100, 999),
            new VoiceAirline("IRB", "伊朗旅游航空", "Iran Airtour", "AIRTOUR", "air-tour", "伊朗旅游", 100, 999),
            new VoiceAirline("DAH", "阿尔及利亚航空", "Air Algerie", "AIR ALGERIE", "air-algerie", "阿尔及利亚", 100, 999),
            new VoiceAirline("LHX", "汉莎城市航空", "Lufthansa City Airlines", "CITYAIR", "city-air", "汉莎城市", 100, 999),
            new VoiceAirline("OCN", "探索航空", "Discover Airlines", "OCEAN", "ocean", "探索", 100, 999),
        };

        internal static readonly VoiceAirline[] All = Domestic.Concat(International).ToArray();

        internal static VoiceAirline[] For(bool chinese) => chinese ? Domestic : International;

        internal static bool Contains(VoiceAirline[] roster, string callsign)
        {
            if (string.IsNullOrEmpty(callsign) || callsign.Length < 4) return false;
            for (int i = 3; i < callsign.Length; ++i)
                if (callsign[i] < '0' || callsign[i] > '9') return false;
            foreach (var airline in roster)
                if (callsign.StartsWith(airline.Code, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
