using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniAirwaysVoiceMod.Grammar
{
    // Scheduled passenger operators. Keep one roster for the whole flight, independent of display and speech language.
    internal sealed class AirportRadio
    {
        internal readonly string Map, Icao;
        internal readonly bool RecommendedChinese;
        internal bool EnglishOnly => !RecommendedChinese && Icao.Length != 0;
        internal readonly VoiceAirline[] Airlines;
        internal string Language => RecommendedChinese ? "zh-CN" : "en-US";

        static readonly Dictionary<string, VoiceAirline> carriers = VoiceAirlines.Domestic
            .Concat(VoiceAirlines.International).ToDictionary(a => a.Code);
        static readonly HashSet<string> domesticCodes = new HashSet<string>(VoiceAirlines.Domestic.Select(a => a.Code));

        // Ranked by scheduled departures. A historical airport uses period operators.
        internal static readonly AirportRadio[] Airports = {
            new AirportRadio("Shanghai", "ZSPD", "CES DKH CSH CSN CQH", true),
            new AirportRadio("Beijing", "ZBAA", "CCA CHH CES CDG CSZ", true),
            new AirportRadio("Chengdu", "ZUUU", "CCA CSC TBA UEA CES", true),
            new AirportRadio("Dali", "ZPDL", "CES LKE CBJ CCA TBA", true),
            new AirportRadio("Guangzhou", "ZGGG", "CSN CES CSZ CCA CHH", true),
            new AirportRadio("Harbin", "ZYHB", "CSN CES CSC CCA CSZ", true),
            new AirportRadio("HongKong", "VHHX", "CPA HDA CAL BAW JAL", true),
            new AirportRadio("Kunming", "ZPPP", "CES LKE KNA CSN CSC", true),
            new AirportRadio("London", "EGLC", "CFE KLM LGL ITY SWR"),
            new AirportRadio("Barra", "EGPR", "LOG"),
            new AirportRadio("NewYork", "KLGA", "DAL AAL UAL SWA ACA"),
            new AirportRadio("Washington", "KDCA", "AAL DAL SWA UAL JBU"),
            new AirportRadio("Syracuse", "KSYR", "AAL DAL UAL JBU MXY"),
            new AirportRadio("Indianapolis", "KIND", "AAL SWA DAL UAL FFT"),
            new AirportRadio("Oklahoma", "KOKC", "AAL SWA UAL DAL FFT"),
            new AirportRadio("Milwaukee", "KMKE", "SWA DAL AAL UAL SCX"),
            new AirportRadio("Chicago", "KORD", "UAL AAL DAL FFT ACA"),
            new AirportRadio("LaPalma", "GCLA", "IBB CNF IBE EWG CFG"),
            new AirportRadio("Tokyo", "RJTT", "ANA JAL SKY SNJ SFJ"),
            new AirportRadio("Vancouver", "CYVR", "ACA WJA PCO FLE HES"),
            new AirportRadio("Zurich", "LSZH", "SWR EDW DLH BAW AUA"),
            new AirportRadio("SanFrancisco", "KSFO", "UAL ASA AAL SWA DAL"),
            new AirportRadio("Sydney", "YSSY", "QFA JST VOZ RXA ANZ"),
            new AirportRadio("Amsterdam", "EHAM", "KLM TRA EZY DAL BAW"),
            new AirportRadio("Cheongju", "RKTU", "EOK TWB KAL ESR AAR"),
            new AirportRadio("Doha", "OTHH", "QTR IGO FDB ABY VOZ"),
            new AirportRadio("Istanbul", "LTFM", "THY SVA AFL PBD IRB"),
            new AirportRadio("Paris", "LFPG", "AFR EZY DAL DAH THY"),
            new AirportRadio("Munich", "EDDM", "DLH LHX DLA OCN CFG")
        };
        static readonly Dictionary<string, AirportRadio> byName = Airports
            .SelectMany(a => new[] { a.Map, a.Icao }.Select(key => (key, airport: a)))
            .ToDictionary(pair => pair.key, pair => pair.airport, StringComparer.OrdinalIgnoreCase);

        AirportRadio(string map, string icao, string operators, bool recommendedChinese = false)
        {
            Map = map;
            Icao = icao;
            RecommendedChinese = recommendedChinese;
            Airlines = operators.Split(' ').Distinct().Take(5).Select(c => carriers[c]).ToArray();
        }

        internal static AirportRadio Find(string map) =>
            map != null && byName.TryGetValue(map.Trim(), out var airport) ? airport : null;

        internal static AirportRadio Resolve(string mapName, string sceneName, bool uiChinese = true)
        {
            var found = Find(mapName) ?? Find(sceneName);
            if (found != null) return found;
            string name = !string.IsNullOrWhiteSpace(mapName) ? mapName.Trim() : (sceneName ?? "").Trim();
            return new AirportRadio(name, "", "CCA CES CSN DAL UAL", uiChinese);
        }

        internal static bool IsChineseCarrier(string code) => domesticCodes.Contains(code);
    }
}
