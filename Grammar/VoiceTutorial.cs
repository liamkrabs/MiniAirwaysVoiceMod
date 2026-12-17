using System;
using MiniAirwaysVoiceMod.Core;

namespace MiniAirwaysVoiceMod.Grammar
{
    internal sealed class VoiceTutorial
    {
        internal readonly string Chinese, English, SpokenChinese, SpokenEnglish;
        internal readonly VoiceCommandKind Kind;
        private readonly string _chineseFlight, _englishFlight, _chineseTarget, _englishTarget;

        private VoiceTutorial(string chinese, string english, VoiceCommandKind kind, string chineseFlight, string englishFlight, string chineseTarget, string englishTarget, string spokenChinese, string spokenEnglish)
        {
            Chinese = chinese;
            English = english;
            SpokenChinese = spokenChinese;
            SpokenEnglish = spokenEnglish;
            Kind = kind;
            _chineseFlight = chineseFlight;
            _englishFlight = englishFlight;
            _chineseTarget = chineseTarget;
            _englishTarget = englishTarget;
        }

        internal static readonly VoiceTutorial[] Items =
        {
            new VoiceTutorial("CSH341 可以起飞 跑道16R", "LGL109 cleared for takeoff runway 27", VoiceCommandKind.Takeoff, "CSH341", "LGL109", "16R", "27", "上航三四幺，可以起飞，跑道幺六右", "Luxair one zero niner, cleared for takeoff, runway two seven"),
            new VoiceTutorial("CXA587 可以降落 跑道16L", "SWR294 cleared to land runway 09", VoiceCommandKind.Land, "CXA587", "SWR294", "16L", "09", "白鹭五八拐，可以降落，跑道幺六左", "Swiss two niner four, cleared to land, runway zero niner"),
            new VoiceTutorial("CES162 航向 360", "KLM906 fly heading 360", VoiceCommandKind.Heading, "CES162", "KLM906", "360", "360", "东方幺六两，航向三六洞", "K L M niner zero six, fly heading three six zero"),
            new VoiceTutorial("CCA261 直飞 Tango", "ITY153 direct to destination Lindy", VoiceCommandKind.Destination, "CCA261", "ITY153", "TANGO", "LINDY", "国航两六幺，直飞 Tango", "Itarrow one five three, direct to destination Lindy"),
            new VoiceTutorial("CQH306 飞航点 Charlie", "CFE605 proceed to waypoint Delta", VoiceCommandKind.Waypoint, "CQH306", "CFE605", "CHARLIE", "DELTA", "春秋三洞六，飞航点 Charlie", "Flyer six zero five, proceed to waypoint Delta"),
        };

        internal static MapVocabulary Vocabulary(string language, bool beginner)
        {
            var vocabulary = MapVocabulary.CreateSandboxSample(language, beginner);
            vocabulary.LockPracticeLanguage = true;
            return vocabulary;
        }

        internal string Callsign(bool chinese) => chinese ? _chineseFlight : _englishFlight;

        internal string Target(bool chinese) => chinese ? _chineseTarget : _englishTarget;

        internal bool Matches(VoiceCommandResult result, bool chinese, bool allowWaypoint = false)
        {
            if (!result.Accepted || (result.Kind != Kind && !(allowWaypoint && Kind == VoiceCommandKind.Destination && result.Kind == VoiceCommandKind.Waypoint)) || !string.Equals(result.Aircraft, Callsign(chinese), StringComparison.OrdinalIgnoreCase))
                return false;
            var target = Kind == VoiceCommandKind.Heading ? result.Heading :
                (Kind == VoiceCommandKind.Takeoff || Kind == VoiceCommandKind.Land ? result.Runway : result.Waypoint);
            return string.Equals(target, Target(chinese), StringComparison.OrdinalIgnoreCase);
        }
    }
}
