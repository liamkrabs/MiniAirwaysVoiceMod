using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MiniAirwaysVoiceMod.Grammar;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MiniAirwaysVoiceMod.Core
{
    public sealed class VoiceApiClient
    {
        private const int MaxResponseBytes = 512 * 1024;
        private const int TimeoutMs = 12000;

        private readonly ConcurrentDictionary<string, string> _routeCache = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        public string LastRoute { get; private set; } = "";
        public long LastElapsedMs { get; private set; }

        static VoiceApiClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                ServicePointManager.DefaultConnectionLimit = 8;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.UseNagleAlgorithm = false;
            }
            catch { }
        }

        public static void PrewarmConnectionAsync(VoiceProfile profile)
        {
            if (profile == null || profile.Protocol == "local" || string.IsNullOrEmpty(profile.BaseUrl))
                return;

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(profile.BaseUrl);
                    req.Method = "HEAD";
                    req.Timeout = 4000;
                    req.AllowAutoRedirect = false;
                    req.Proxy = null;
                    using var resp = (HttpWebResponse)req.GetResponse();
                }
                catch { }
            });
        }

        public VoiceCommandResult Recognize(VoiceProfile profile, byte[] wavBytes, string language, MapVocabulary vocab)
        {
            if (profile?.Protocol != "local" || wavBytes == null || wavBytes.Length <= 44)
                return RecognizeCore(profile, wavBytes, null, 0, language, vocab);
            LocalSenseVoiceRecognizer.DecodeWavPcm16(wavBytes, out int rate, out var samples);
            return RecognizePcm(profile, samples, rate, language, vocab);
        }

        internal VoiceCommandResult RecognizePcm(VoiceProfile profile, float[] speech, int sampleRate, string language, MapVocabulary vocab)
        {
            if (speech == null || speech.Length == 0 || sampleRate <= 0)
                throw new VoiceException("录音为空 / Empty audio");
            var decoder = LocalSenseVoiceRecognizer.Instance;
            if (decoder.EnableNoiseSuppression)
                speech = decoder.DenoiseSamplesIfReady(speech, ref sampleRate);
            // Local decoding (including a bilingual retry) uses the same PCM.
            byte[] wav = profile.Protocol == "local" ? null : AudioRecorder.EncodeWavPcm16(speech, sampleRate, 1);
            return RecognizeCore(profile, wav, speech, sampleRate, language, vocab);
        }

        private VoiceCommandResult RecognizeCore(VoiceProfile profile, byte[] wavBytes, float[] speech,
            int sampleRate, string language, MapVocabulary vocab)
        {
            string activeLang = vocab?.EnglishOnly == true ? "en-US" : string.IsNullOrWhiteSpace(language) ? (vocab?.Language ?? "zh-CN") : language;
            var first = RecognizeOnce(profile, wavBytes, speech, sampleRate, activeLang, vocab, null);
            if (first.Accepted) return first;
            if (first.RejectionReason != VoiceRejectionReason.Unrecognized &&
                first.RejectionReason != VoiceRejectionReason.Callsign &&
                first.RejectionReason != VoiceRejectionReason.NoWords &&
                first.RejectionReason != VoiceRejectionReason.Runway &&
                first.RejectionReason != VoiceRejectionReason.RadioLanguage) return first;
            if (RadioNormalizer.IsBlocked(first.Message, isStatus: true)) return first;

            if (profile != null && profile.Protocol == "local")
            {
                if (profile.Model == OfflineFile.Whisper && vocab != null && activeLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) &&
                    first.RejectionReason == VoiceRejectionReason.Callsign && CommandParser.ConfirmFlightSound(first.Message, vocab))
                {
                    try
                    {
                        // A single slower pass, only for a doubtful callsign.
                        var replay = RecognizeOnce(profile, null, speech, sampleRate * 95 / 100, activeLang, vocab, null);
                        if (replay.Accepted && !CommandParser.ConfirmFlightSound(first.Message, vocab, replay.Message))
                            return VoiceCommandResult.RepeatFlight(first.Message);
                        if (replay.Accepted && CommandParser.ExactSceneSubject(replay.Message, replay.Aircraft, vocab))
                        {
                            replay.Message = first.Message;
                            return replay;
                        }
                    }
                    catch (VoiceException) { }
                    return first;
                }
                if (profile.Model == OfflineFile.SenseVoice && vocab != null &&
                    activeLang.StartsWith("en", StringComparison.OrdinalIgnoreCase) && first.RejectionReason == VoiceRejectionReason.Callsign &&
                    !RadioNormalizer.IsBlocked(first.Message, isStatus: false) && !CommandParser.HasRecognizedFlight(first.Message, vocab))
                {
                    try
                    {
                        var replay = RecognizeOnce(profile, null, speech, sampleRate * 96 / 100, activeLang, vocab, null);
                        if (replay.Accepted || CommandParser.HasRecognizedFlight(replay.Message, vocab))
                            return CheckEnglishRetry(first, replay, vocab);
                    }
                    catch (VoiceException) { }
                    // On a bilingual map the other radio language is still available.
                }
                if (profile.Model == OfflineFile.SenseVoice && activeLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) &&
                    !RadioNormalizer.IsBlocked(first.Message, isStatus: false))
                {
                    if (first.RejectionReason == VoiceRejectionReason.Runway && RunwayRetry.IsMatch(first.Message))
                    {
                        try
                        {
                            var second = RecognizeOnce(profile, null, speech, sampleRate * 92 / 100, activeLang, vocab, null);
                            if (ConsistentRetry(first, second)) return second;
                        }
                        catch (VoiceException) { }
                        return first;
                    }
                }
                // Never replace a recognized Chinese instruction with a different
                // full-sentence interpretation after the target failed validation.
                if (vocab?.SingleLanguage == true || first.WaypointSlot.HasValue ||
                    first.RejectionReason == VoiceRejectionReason.Runway ||
                    first.RejectionReason == VoiceRejectionReason.Unrecognized && CommandParser.HasHeadingCue(first.Message) ||
                    activeLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && HasMandarinInstruction(first.Message))
                    return first;
                if (activeLang.StartsWith("en", StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(first.Message ?? "", @"\b(?:runway|flyheading|heading|cleared|direct|proceed|takeoff)\b",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return first;
                string altLang = activeLang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US";
                try
                {
                    var second = RecognizeOnce(profile, wavBytes, speech, sampleRate, activeLang, vocab, altLang);
                    if (second.Accepted) return CheckLanguageRetry(first, second, vocab);
                }
                catch (VoiceException) { /* Keep the original rejection when the supplementary check is unavailable. */ }
            }
            return first;
        }

        // Preserve bilingual English commands even on a Chinese map. Once
        // Mandarin action words are clear, changing language cannot repair the
        // missing part without risking a completely different command.
        internal static bool HasMandarinInstruction(string text) => !string.IsNullOrEmpty(text) &&
            Regex.IsMatch(text, @"(?:航向|横向|行向|航巷|航项|可以起飞|可以降落|可以着陆|跑[道到]|直飞|飞航点|飞往|报告状态)");

        static readonly Regex SpokenDigit = new Regex(
            @"(?<![a-z])(?:zero|oh|one|two|three|four|five|six|seven|eight|niner?)(?![a-z])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // The carrier can be clipped and attached to the number ("Flye274").
        // Isolate the number before comparing the rest. A heading or a runway
        // must never supply a missing flight digit. Keep leading zeroes.
        static readonly Regex RetryFlight = new Regex(
            @"^(?<air>[a-z][a-z.-]{1,31})(?<qualifier>(?:\s+[a-z.-]+){0,3})[\s-]*" +
            @"(?<number>[0-9](?:[\s-]*[0-9]){2,3})(?<body>[\s,.-]*[a-z].*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static Match EnglishFields(string text)
        {
            // Do not normalize prepositions ("to"/"for") or alternatives ("or").
            string normalized = SpokenDigit.Replace(text.Trim(), word =>
                PinyinPhonetics.DigitSyllables["w" + word.Value.ToLowerInvariant() + "/"]);
            return RetryFlight.Match(normalized);
        }

        internal static bool SameEnglishInstruction(string original, string replay)
        {
            if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(replay) ||
                original.Length > 500 || replay.Length > 500) return false;
            var a = EnglishFields(original);
            var b = EnglishFields(replay);
            if (!a.Success || !b.Success) return false;
            string Field(Match m, string name) => PinyinPhonetics.BuildUtterance(m.Groups[name].Value);
            return char.ToUpperInvariant(a.Value[0]) == char.ToUpperInvariant(b.Value[0]) &&
                Field(a,"qualifier") == Field(b,"qualifier") &&
                Regex.Replace(a.Groups["number"].Value, @"\D", "") == Regex.Replace(b.Groups["number"].Value, @"\D", "") &&
                Field(a,"body") == Field(b,"body");
        }

        internal static VoiceCommandResult CheckEnglishRetry(VoiceCommandResult first, VoiceCommandResult replay, MapVocabulary map)
        {
            // A disagreement is terminal, even on a bilingual map. Do not give
            // another decoder a chance to replace a rejected flight.
            if (!replay.Accepted || !SameEnglishInstruction(first.Message, replay.Message) ||
                !CommandParser.ExactSceneSubject(replay.Message, replay.Aircraft, map))
                return VoiceCommandResult.RepeatFlight(first.Message);
            replay.Message = first.Message;
            return replay;
        }

        internal static VoiceCommandResult CheckLanguageRetry(VoiceCommandResult first, VoiceCommandResult second, MapVocabulary map)
        {
            // Changing decoder language can clarify a command, not its subject.
            if (map == null || !second.Accepted ||
                !CommandParser.ExactSceneSubject(first.Message, second.Aircraft, map) ||
                !CommandParser.ExactSceneSubject(second.Message, second.Aircraft, map))
                return VoiceCommandResult.RepeatFlight(first.Message);
            return second;
        }

        static readonly Regex RunwayRetry = new Regex(@"^(?<prefix>.+跑[道到][零洞幺一二两三四五六七拐八九0-9]{2})(?<end>[六幺腰一我走61])[。.]?$");
        internal static bool ConsistentRetry(VoiceCommandResult first, VoiceCommandResult second)
        {
            var retry = RunwayRetry.Match(first.Message);
            if (!retry.Success || !second.Accepted || first.RejectionReason != VoiceRejectionReason.Runway) return false;
            string prefix = retry.Groups["prefix"].Value;
            if (!second.Message.StartsWith(prefix, StringComparison.Ordinal) ||
                (second.Kind != VoiceCommandKind.Takeoff && second.Kind != VoiceCommandKind.Land) ||
                !Regex.IsMatch(second.Message.Substring(prefix.Length), @"^[左右][。.]?$")) return false;
            // A slower decode may confirm a clipped ending, never send it to
            // the opposite strip (including when the original side is closed).
            string hint = MapSpeech.RunwaySideHint(PinyinPhonetics.ToSyllableStream(retry.Groups["end"].Value));
            string side = second.Message[prefix.Length] == '左' ? "L" : "R";
            return (hint == null || side == hint) && second.Runway?.EndsWith(side, StringComparison.OrdinalIgnoreCase) == true;
        }

        // Align the recognized prefix with the original SenseVoice tokens. This
        // also works when the decoder emitted no tokens at all for the final fix.
        internal static double? TargetTime(string prefix, string[] tokens, float[] times)
            => LocateCue(prefix, "", tokens, times, out _);

        // Pass exactly the recognized action pieces to the acoustic aligner.
        // Neither a flight digit nor a piece crossing the name boundary is an anchor.
        private static double? LocateCue(string prefix, string action, string[] tokens, float[] times, out string[] pieces)
        {
            pieces = null;
            if (tokens == null || times == null || tokens.Length != times.Length) return null;
            string wanted = RadioNormalizer.CompactAliasKey(prefix);
            int cut = wanted.Length - RadioNormalizer.CompactAliasKey(action).Length;
            var anchor = new List<string>();
            int matched = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = RadioNormalizer.CompactAliasKey(tokens[i]);
                if (token.Length == 0) continue;
                if (string.CompareOrdinal(wanted, matched, token, 0, token.Length) != 0) return null;
                if (matched == cut || anchor.Count > 0) anchor.Add(tokens[i]);
                matched += token.Length;
                if (matched != wanted.Length) continue;
                if (anchor.Count > 0 && anchor.Count <= 10) pieces = anchor.ToArray();
                return times[i];
            }
            return null;
        }

        internal static float[] CutTarget(float[] samples, int rate, string prefix, string[] tokens, float[] times, double offset = .12)
        {
            double cue = TargetTime(prefix, tokens, times) ?? -1;
            if (rate <= 0 || !(cue >= 0 && cue < samples.Length / (double)rate)) return null;
            int start = (int)((cue + offset) * rate);
            int length = samples.Length - start;
            if (start < 0 || length < rate / 5 || length > 3 * rate) return null;
            var tail = new float[length + rate / 5];
            Array.Copy(samples, start, tail, rate / 8, length);
            return tail;
        }

        // The last token may still contain the final Mandarin vowel. Require
        // additional voiced audio well beyond it, even when ASR emitted no name.
        internal static bool HasSpokenTail(float[] speech, int rate, double cue)
        {
            if (rate < 8000 || rate > 96000 || !(cue >= 0 && cue < speech.Length / (double)rate)) return false;
            int start = (int)((cue + .30) * rate), step = rate / 50;
            if (speech.Length - start < step * 5 || speech.Length - start > 3 * rate) return false;
            int voiced = 0;
            for (int i = start; i + step <= speech.Length; i += step)
                if (AudioSignalProcessor.ChannelRms(speech, i, step, 1) >= AudioSignalProcessor.QuietSpeechRms &&
                    ++voiced >= 5) return true;
            return false;
        }

        private static VoiceCommandResult ReadFix(VoiceCommandResult first, MapVocabulary vocab, float[] speech,
            int rate, string[] tokens, float[] times)
        {
            var slot = first.WaypointSlot.Value;
            string originalName = first.Message.StartsWith(slot.prefix, StringComparison.OrdinalIgnoreCase)
                ? first.Message.Substring(slot.prefix.Length).Trim() : "";
            if (first.Accepted && first.Message.StartsWith(slot.prefix, StringComparison.OrdinalIgnoreCase) &&
                RadioNormalizer.CompactAliasKey(originalName) ==
                RadioNormalizer.CompactAliasKey(first.Waypoint)) return first;

            double cue = LocateCue(slot.prefix, CommandParser.ChineseDirect.Match(slot.prefix).Value,
                tokens, times, out var action) ?? -1;
            bool voiced = HasSpokenTail(speech, rate, cue);
            if (!first.Accepted && !voiced && originalName.Length == 0) return first;
            bool usedContext = false;
            bool clippedOnset = false;
            string pending = null;
            if (!first.Accepted && first.RejectionReason == VoiceRejectionReason.Unrecognized &&
                !vocab.LockPracticeLanguage && vocab.HasTrafficState &&
                !RadioNormalizer.IsBlocked(first.Message, false) && voiced &&
                MapSpeech.Eligible(vocab, slot.kind).Contains(slot.aircraft, StringComparer.OrdinalIgnoreCase))
            {
                // Keep the complete utterance as context. The first decoder
                // supplies a timing prior, not a fixed start for the name.
                int start = (int)Math.Round(cue / SenseVoiceFeatures.SecondsPerFrame) + 2;
                string name = LocalSenseVoiceRecognizer.Instance.VerifyFix(speech, rate, start, vocab, out var replay, out pending, action);
                usedContext = replay.Length > 0;
                if (replay.Length > 0 && RadioNormalizer.IsBlocked(replay, false)) return first;
                if (name != null && usedContext)
                {
                    if (CommandParser.ConsistentFix(originalName, name, replay))
                    {
                        var resolved = CommandParser.CompleteWaypoint(first, name, vocab);
                        if (resolved.Accepted) return resolved;
                    }
                    else if (Regex.IsMatch(originalName, @"^[a-zA-Z]{2}$"))
                    {
                        // A very short fragment may be missing the start.
                        // Require both a second score and a recognizable name.
                        pending = name;
                        clippedOnset = true;
                    }
                }
            }
            string latin = Regex.Replace(originalName.ToLowerInvariant(), "[^a-z]", "");
            bool mixed = latin.Length > 0 && originalName.Any(c => c >= '\u3400' && c <= '\u9fff');
            // At most two supplementary inferences. A contextual replay
            // replaces one of the two historical English cuts.
            VoiceCommandResult Listen(double offset)
            {
                var tail = CutTarget(speech, rate, slot.prefix, tokens, times, offset);
                if (tail == null) return first;
                try
                {
                    string heard, confirmed = null;
                    if (usedContext && (pending != null || mixed))
                    {
                        string name = LocalSenseVoiceRecognizer.Instance.VerifyFix(tail, rate, 0, vocab, out heard, out var weak);
                        if (pending != null && pending == (name ?? weak)) confirmed = pending;
                        // A Mandarin syllable can absorb the first English
                        // consonant. Keep the earlier cut only with independent
                        // letter evidence from both readings.
                        else if (pending == null && name != null && latin.Length >= 2 &&
                            name.IndexOf(latin, StringComparison.OrdinalIgnoreCase) >= 0 && heard.Length >= 3 &&
                            char.ToLowerInvariant(name[0]) == char.ToLowerInvariant(heard[0])) confirmed = name;
                    }
                    else heard = LocalSenseVoiceRecognizer.Instance.DecodeEnglishWaypoint(tail, rate);
                    if (heard.Length > 0 && RadioNormalizer.IsBlocked(heard, false)) return first;
                    var candidate = CommandParser.CompleteWaypoint(first, clippedOnset ? heard : (confirmed ?? heard), vocab);
                    if (pending != null && candidate.Accepted && !string.Equals(candidate.Waypoint, pending,
                        StringComparison.OrdinalIgnoreCase)) return first;
                    if (clippedOnset) return confirmed != null ? candidate : first;
                    return !candidate.Accepted || CommandParser.ConsistentFix(originalName, candidate.Waypoint, heard)
                        ? candidate : first;
                }
                catch (VoiceException) { return first; }
            }
            double later = mixed ? .24 : .20;
            if (usedContext) return Listen(originalName.Length == 0 || clippedOnset || mixed && latin.Length < 3 ? .08 : later);
            var result = Listen(.08);
            // A failed English pass may return the already accepted phonetic
            // match. Use identity, not Accepted, to decide whether to retry.
            return ReferenceEquals(result, first) ? Listen(later) : result;
        }

        // Restrict a local second pass to a complete flight and one English
        // route word. No missing subject, choice, multiple fixes or digit guess.
        static readonly Regex EnglishFix = new Regex(
            @"^(?<call>[a-z][a-z .-]{1,28}?\s*[0-9]{2,4})(?:(?<=9)e?r)?\s+(?<verb>director(?:\s+to)?|direct(?:\s+to)?|proceed\s+to|vector(?:ctor)?\s+to)(?:\s+(?<via>way\s*point|destination))?\s+(?<word>[a-z]{2,14})[.!]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static VoiceCommandResult ReadEnglishFix(VoiceCommandResult first, MapVocabulary map,
            float[] speech, int rate, string[] tokens, float[] times)
        {
            if (first.Accepted || first.RejectionReason != VoiceRejectionReason.Unrecognized ||
                map == null || map.LockPracticeLanguage || !map.HasTrafficState || map.NamedWaypoints.Count == 0 ||
                RadioNormalizer.IsBlocked(first.Message, false)) return first;
            var m = EnglishFix.Match(first.Message);
            if (!m.Success) return first;
            string word = m.Groups["word"].Value;
            if (Regex.IsMatch(word, @"^(to|waypoint|destination|runway|please|over)$", RegexOptions.IgnoreCase))
                return first;
            string prefix = first.Message.Substring(0, m.Groups["word"].Index).TrimEnd();
            double cue = LocateCue(prefix, prefix.Substring(m.Groups["verb"].Index), tokens, times, out var action) ?? -1;
            if (!HasSpokenTail(speech, rate, cue)) return first;
            bool waypoint = m.Groups["via"].Value.StartsWith("way", StringComparison.OrdinalIgnoreCase);
            var kind = waypoint ? VoiceCommandKind.Waypoint : VoiceCommandKind.Destination;
            string call = m.Groups["call"].Value;
            string verb = m.Groups["verb"].Value;
            if (verb.StartsWith("director", StringComparison.OrdinalIgnoreCase)) verb = "direct to";
            if (verb.StartsWith("vectorctor", StringComparison.OrdinalIgnoreCase)) verb = "vector to";
            string command = call + " " + verb + (waypoint ? " waypoint" : m.Groups["via"].Success ? " destination" : "");
            var exact = map.NamedWaypoints.FirstOrDefault(n => string.Equals(n, word, StringComparison.OrdinalIgnoreCase));
            if (exact == null && VoicePointNames.KnownAlias(PinyinPhonetics.ToSyllableStream(word))) return first;
            int start = (int)Math.Round(cue / SenseVoiceFeatures.SecondsPerFrame) + 2;
            string name = LocalSenseVoiceRecognizer.Instance.VerifyFix(speech, rate, start, map, out var replay, out _, action);
            if (name == null || RadioNormalizer.IsBlocked(replay, false) ||
                (exact != null && name != exact) || char.ToLowerInvariant(word[0]) != char.ToLowerInvariant(name[0])) return first;
            var result = CommandParser.ParseTranscript(command + " " + name, map);
            if (!result.Accepted || result.Kind != kind || result.Waypoint != name ||
                !CommandParser.ExactSceneSubject(first.Message, result.Aircraft, map) ||
                !MapSpeech.Eligible(map, kind).Contains(result.Aircraft, StringComparer.OrdinalIgnoreCase)) return first;
            result.Message = first.Message;
            result.WaypointSlot = (result.Aircraft, kind, command);
            return result;
        }

        private VoiceCommandResult RecognizeOnce(VoiceProfile profile, byte[] wavBytes, float[] speech, int sampleRate, string language, MapVocabulary vocab, string alternateLanguageOverride)
        {
            if (profile == null)
                throw new VoiceException("请打开游戏内「语音设置」配置 API Key");
            if (speech == null && (wavBytes == null || wavBytes.Length == 0 || profile.Protocol == "local"))
                throw new VoiceException("录音为空 / Empty audio");

            if (profile.Protocol == "local")
            {
                string localText = LocalSenseVoiceRecognizer.Instance.DecodePcm(speech, sampleRate, language,
                    alternateLanguageOverride, keepSpokenWords: true, profile.Model, out var tokens, out var times);
                LastRoute = "local";
                var rejected = CommandParser.CheckSpokenFlight(localText, vocab);
                if (rejected != null) return rejected;
                bool chinese = alternateLanguageOverride == null && profile.Model == OfflineFile.SenseVoice &&
                    language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && vocab?.EnglishOnly == false;
                MandarinEvidence evidence = null;
                bool checkedEvidence = false;
                MandarinEvidence Listen()
                {
                    if (!checkedEvidence)
                    {
                        checkedEvidence = true;
                        evidence = LocalSenseVoiceRecognizer.Instance.VerifyMandarin(speech, sampleRate);
                    }
                    return evidence;
                }
                RadioAudio audio = null;
                if (alternateLanguageOverride == null && profile.Model == OfflineFile.SenseVoice)
                    audio = new RadioAudio(speech, sampleRate, tokens, times,
                        clip => LocalSenseVoiceRecognizer.Instance.DecodePcm(clip, sampleRate, language, null, true, profile.Model),
                        clip => LocalSenseVoiceRecognizer.Instance.DecodePcm(clip, sampleRate * 92 / 100, language, null, true, profile.Model),
                        chinese ? Listen : null);
                // In the Mandarin pass a missing English name can legitimately
                // follow the last token. Its own verifier handles that case.
                if (audio != null && language.StartsWith("en", StringComparison.OrdinalIgnoreCase) &&
                    audio.HasUntranscribedEnding())
                    return new VoiceCommandResult { Message = localText, RejectionReason = VoiceRejectionReason.Unsupported };
                var parsed = CommandParser.ParseLocalTranscript(localText, vocab, alternateLanguageOverride ?? language, audio);
                if (chinese && !parsed.Accepted)
                    parsed = MandarinRepair.Recover(parsed, vocab, Listen);
                // Retain the spoken bearing through recognition and replay.
                // The game snaps the pointer only when it receives the command.
                if (parsed.Accepted && parsed.Kind == VoiceCommandKind.Heading &&
                    (!int.TryParse(parsed.Heading, out int degrees) || !CommandChecks.IsAllowedHeading(degrees)))
                    return new VoiceCommandResult { Message = localText, RejectionReason = VoiceRejectionReason.HeadingStep };
                if (parsed.WaypointSlot.HasValue && alternateLanguageOverride == null && profile.Model == OfflineFile.SenseVoice &&
                    language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !vocab.EnglishOnly)
                    return ReadFix(parsed, vocab, speech, sampleRate, tokens, times);
                if (alternateLanguageOverride == null && profile.Model == OfflineFile.SenseVoice &&
                    language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                {
                    return ReadEnglishFix(parsed, vocab, speech, sampleRate, tokens, times);
                }
                return parsed;
            }

            if (speech == null && LocalSenseVoiceRecognizer.Instance.EnableNoiseSuppression)
                wavBytes = LocalSenseVoiceRecognizer.Instance.TryDenoiseWav(wavBytes);

            string cacheKey = BuildCacheKey(profile);
            _routeCache.TryGetValue(cacheKey, out string route);
            Queue<string> alternatives = null;
            if (ProviderCatalog.CanonicalCode(profile.Provider) == ProviderCatalog.Custom)
            {
                var candidates = CustomRoutes(profile);
                alternatives = new Queue<string>(candidates.Where(candidate => candidate != route));
                if (route == null) route = alternatives.Dequeue();
            }
            else if (route == null)
            {
                bool isAsrOnly = ProviderCatalog.AsrOnlyModels.Contains(profile.Model);
                // Compatible endpoints in auto mode prefer fast /audio/transcriptions + local phonetic parser
                if (profile.Mode == "asr" || (profile.Mode == "auto" && (isAsrOnly || profile.Protocol == "compatible")))
                    route = "asr";
                else if (profile.Protocol == "omni")
                    route = "prompt";
                else
                    route = "schema";
            }

            while (true)
            {
                bool fallback = route == "fallback" || route == "stream_fallback";
                string model = fallback && !string.IsNullOrWhiteSpace(profile.FallbackModel)
                    ? profile.FallbackModel : profile.Model;
                try
                {
                    VoiceCommandResult result;
                    bool streamingAsr = route == "stream_asr" || route == "stream_fallback";
                    if (route == "asr" || fallback || route == "chat_asr" || streamingAsr)
                    {
                        string text;
                        if (profile.Protocol == "compatible" && route != "chat_asr" && !streamingAsr)
                        {
                            text = FileTranscription(profile, model, wavBytes, language, vocab);
                        }
                        else
                        {
                            string langScope = vocab?.SingleLanguage == true
                                ? $"Airport language: {language}."
                                : "Spoken language may be Chinese or English.";
                            string prompt = $"Transcribe radio audio verbatim in its spoken language without translation. {langScope} Preserve flight numbers. " +
                                            "Return only spoken words, not unspoken hints. " +
                                            CommandParser.BuildRadioHint(vocab, language);
                            text = RequireText(AudioPrompt(profile, model, wavBytes, prompt, useSchema: false, stream: streamingAsr), 500);
                        }
                        result = CommandParser.CheckSpokenFlight(text, vocab) ?? CommandParser.ParseTranscript(text, vocab);
                    }
                    else
                    {
                        string instruction = CommandParser.BuildDirectPrompt(vocab, language);
                        string text = AudioPrompt(profile, model, wavBytes, instruction, useSchema: route == "schema", stream: route == "stream_prompt");
                        JObject obj = ParseExactJson(text);
                        result = CommandParser.InterpretModelJson(obj, vocab);
                    }

                    if (_routeCache.Count >= 16)
                        _routeCache.Clear();
                    _routeCache[cacheKey] = route;
                    LastRoute = route;
                    return result;
                }
                catch (CapabilityException ex)
                {
                    if (alternatives != null)
                    {
                        if (alternatives.Count == 0)
                            throw new VoiceException($"接口不支持此音频模型 / Unsupported audio model (HTTP {ex.StatusCode})");
                        route = alternatives.Dequeue();
                    }
                    else if (route == "schema" && ex.Feature == "schema")
                    {
                        route = "prompt";
                    }
                    else if (route == "asr" && (profile.Mode == "auto" || profile.Mode == "asr") && profile.Protocol == "compatible")
                    {
                        route = "chat_asr";
                    }
                    else if ((route == "schema" || route == "prompt") && profile.Mode == "auto" &&
                             (profile.Protocol == "compatible" || (!string.IsNullOrWhiteSpace(profile.FallbackModel) && profile.FallbackModel != model)))
                    {
                        route = "fallback";
                    }
                    else
                    {
                        throw new VoiceException($"当前模型「{model}」或接口不支持音频输入 (HTTP {ex.StatusCode})。请勿使用纯文本聊天模型，改用支持语音转写或音频输入的模型。");
                    }
                }
            }
        }

        private static IEnumerable<string> CustomRoutes(VoiceProfile profile)
        {
            bool streamFirst = profile.PreferStreaming || profile.Provider == ProviderCatalog.LegacyStreaming ||
                profile.Model?.IndexOf("omni", StringComparison.OrdinalIgnoreCase) >= 0;
            if (profile.Mode == "direct")
                return streamFirst ? new[] { "stream_prompt", "schema", "prompt" } : new[] { "schema", "prompt", "stream_prompt" };

            string[] routes = streamFirst
                ? new[] { profile.Mode == "asr" ? "stream_asr" : "stream_prompt", "asr", "chat_asr" }
                : new[] { "asr", "chat_asr", "stream_asr" };
            return profile.Mode == "auto" && !string.IsNullOrWhiteSpace(profile.FallbackModel) && profile.FallbackModel != profile.Model
                ? routes.Concat(new[] { streamFirst ? "stream_fallback" : "fallback" }) : routes;
        }

        public static string FormatLatencyBadge(long elapsedMs, bool zh = true)
        {
            if (elapsedMs < 800)
                return zh ? $"🟢 极佳 {elapsedMs}ms" : $"🟢 Great {elapsedMs}ms";
            if (elapsedMs <= 1800)
                return zh ? $"🟡 可玩 {elapsedMs}ms（高峰建议开说话暂停）" : $"🟡 OK {elapsedMs}ms (use Pause on Talk)";
            return zh ? $"🔴 偏慢 {elapsedMs}ms（建议换ASR/离线版或开说话暂停）" : $"🔴 Slow {elapsedMs}ms (use ASR/Offline or Pause)";
        }

        public static string FormatVolumeDiagnosis(float peak01, bool zh = true)
        {
            int pct = (int)Math.Round(Math.Max(0f, Math.Min(1f, peak01)) * 100f);
            if (peak01 < 0.08f)
                return zh ? $"⚠ 麦音量过低({pct}%，建议调高系统麦克风增益)" : $"⚠ Mic very low ({pct}%)";
            if (peak01 > 0.96f)
                return zh ? $"⚠ 音量偏大近爆音({pct}%)" : $"⚠ Near clipping ({pct}%)";
            return zh ? $"收音正常({pct}%)" : $"Mic OK ({pct}%)";
        }

        public (bool ok, string message) CheckProfile(VoiceProfile profile, string sampleWavPath = null, bool displayChinese = true, string speechLanguage = "zh-CN")
        {
            bool chineseSample = !speechLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);
            byte[] wav = EmbeddedAssemblyLoader.GetSampleWavBytes(sampleWavPath, chineseSample, guide: true);
            var vocab = VoiceTutorial.Vocabulary(speechLanguage, false);
            var example = VoiceTutorial.Items[0];
            string sampleCallsign = example.Callsign(chineseSample);
            string runway = example.Target(chineseSample);

            WarmBeforeBenchmark(profile, speechLanguage);
            var sw = Stopwatch.StartNew();
            var result = Recognize(profile, wav, speechLanguage, vocab);
            sw.Stop();
            LastElapsedMs = sw.ElapsedMilliseconds;

            string routeLabel = displayChinese ? GetRouteLabel(LastRoute) : LastRoute;
            string badge = FormatLatencyBadge(LastElapsedMs, displayChinese);
            string msgPreview = TruncatePreview(result.Message);
            bool ok = example.Matches(result, chineseSample);
            if (ok)
                return (true, !displayChinese ? $"Sample matched {sampleCallsign} / takeoff / {runway} · {badge} · {routeLabel}\nHeard: {msgPreview}" : $"✓ 基准通过 · {badge} · {routeLabel} · 命中 {sampleCallsign}/起飞/{runway}\n识别原话：{msgPreview}");

            return (false, !displayChinese ? $"Sample mismatch · {badge} · {routeLabel}\nHeard: {msgPreview}" : $"⚠ 接口已响应 ({badge} · {routeLabel})，但未匹配示例 {sampleCallsign}/起飞/{runway}。\n结果：{msgPreview}");
        }

        internal static bool MatchesExercise(int exercise, VoiceCommandResult command, bool chinese = true)
        {
            switch (exercise)
            {
                case 0: return VoiceTutorial.Items[0].Matches(command, chinese);
                case 1: return VoiceTutorial.Items[3].Matches(command, chinese, allowWaypoint: true);
                case 2: return VoiceTutorial.Items[1].Matches(command, chinese);
                default: return false;
            }
        }

        public (bool ok, string message) EvaluateLiveSample(VoiceProfile profile, byte[] wavBytes, string language, bool beginnerMode, float peak01, int? exercise = null, bool? displayChinese = null)
        {
            bool zh = displayChinese ?? (string.IsNullOrEmpty(language) || language.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
            var vocab = VoiceTutorial.Vocabulary(language, beginnerMode);

            var sw = Stopwatch.StartNew();
            var result = Recognize(profile, wavBytes, language, vocab);
            sw.Stop();
            LastElapsedMs = sw.ElapsedMilliseconds;

            string lat = FormatLatencyBadge(LastElapsedMs, zh);
            string vol = FormatVolumeDiagnosis(peak01, zh);
            string msgPreview = TruncatePreview(result.Message);

            if (!result.Accepted)
            {
                string feedback = TruncatePreview(result.Feedback(zh));
                return (false, zh
                    ? $"✗ 未识别为有效指令 · {lat} · {vol}\n{feedback}"
                    : $"✗ Not a valid command · {lat} · {vol}\n{feedback}");
            }

            string actionDesc = FormatCommandSummary(result, zh);
            if (exercise.HasValue && !MatchesExercise(exercise.Value, result, vocab.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)))
                return (false, zh ? $"与试读口令不符：{actionDesc} · {vol}\n识别内容：{msgPreview}" : $"Prompt mismatch: {actionDesc} · {vol}\nHeard: {msgPreview}");
            return (true, zh
                ? $"✓ 实测命中 [{actionDesc}] · {lat} · {vol}\n识别原话：{msgPreview}"
                : $"✓ Matched [{actionDesc}] · {lat} · {vol}\nHeard: {msgPreview}");
        }

        private static void WarmBeforeBenchmark(VoiceProfile profile, string language)
        {
            if (profile == null) return;
            if (profile.Protocol == "local")
            {
                LocalSenseVoiceRecognizer.Instance.EnsureWarmed(language, keepSpokenWords: true, model: profile.Model);
                return;
            }
            if (!string.IsNullOrEmpty(profile.BaseUrl) &&
                Uri.TryCreate(profile.BaseUrl, UriKind.Absolute, out Uri u) &&
                !u.IsLoopback)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(profile.BaseUrl);
                    req.Method = "HEAD";
                    req.Timeout = 2500;
                    req.AllowAutoRedirect = false;
                    req.Proxy = null;
                    using var resp = (HttpWebResponse)req.GetResponse();
                }
                catch { }
            }
        }

        private static string GetRouteLabel(string route)
        {
            switch (route)
            {
                case "local": return "本机离线";
                case "schema": return "Schema结构化";
                case "prompt": return "JSON结构化";
                case "asr": return "ASR转写";
                case "chat_asr": return "音频聊天转写";
                case "stream_asr":
                case "stream_fallback": return "流式音频转写";
                case "stream_prompt": return "流式指令识别";
                case "fallback": return "回退转写";
                default: return route ?? "";
            }
        }

        private static string FormatCommandSummary(VoiceCommandResult r, bool zh)
        {
            switch (r.Kind)
            {
                case VoiceCommandKind.Takeoff:
                    return zh ? $"{r.Aircraft} 起飞 {r.Runway}" : $"{r.Aircraft} T/O {r.Runway}";
                case VoiceCommandKind.Land:
                    return zh ? $"{r.Aircraft} 着陆 {r.Runway}" : $"{r.Aircraft} Land {r.Runway}";
                case VoiceCommandKind.Heading:
                    return zh ? $"{r.Aircraft} 航向 {r.Heading}" : $"{r.Aircraft} HDG {r.Heading}";
                case VoiceCommandKind.Climb: return r.Aircraft + (zh ? " 爬升" : " climb");
                case VoiceCommandKind.Descend: return r.Aircraft + (zh ? " 下降" : " descend");
                case VoiceCommandKind.SpeedUp: return r.Aircraft + (zh ? " 加速" : " speed up");
                case VoiceCommandKind.SlowDown: return r.Aircraft + (zh ? " 减速" : " slow down");
                case VoiceCommandKind.Corridor: return r.Aircraft + (zh ? " 走廊 " : " corridor ") + r.CorridorId;
                case VoiceCommandKind.Waypoint:
                case VoiceCommandKind.Destination:
                    return zh ? $"{r.Aircraft} 飞往 {r.Waypoint}" : $"{r.Aircraft} DCT {r.Waypoint}";
                default:
                    return r.Aircraft ?? r.Kind.ToString();
            }
        }

        private static string TruncatePreview(string text)
        {
            string clean = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return clean.Length > 72 ? clean.Substring(0, 72) + "..." : clean;
        }

        // The current UI stores even the official services as "custom".
        // Limit additional context to the exact endpoints/models that support
        // the field. A proxy using a similar model ID must not gain scene data.
        static bool SupportsRadioPrompt(VoiceProfile profile, string model)
        {
            if (profile.Provider == "openai" || profile.Provider == "groq") return true;
            if (profile.Provider != ProviderCatalog.Custom || string.IsNullOrWhiteSpace(model)) return false;
            string endpoint = profile.BaseUrl?.TrimEnd('/');
            if (string.Equals(endpoint, "https://api.groq.com/openai/v1", StringComparison.OrdinalIgnoreCase))
                return model.Equals("whisper-large-v3", StringComparison.OrdinalIgnoreCase) ||
                    model.Equals("whisper-large-v3-turbo", StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(endpoint, "https://api.openai.com/v1", StringComparison.OrdinalIgnoreCase)) return false;
            return model.Equals("whisper-1", StringComparison.OrdinalIgnoreCase) ||
                model.Equals("gpt-transcribe", StringComparison.OrdinalIgnoreCase) ||
                model.Equals("gpt-4o-transcribe", StringComparison.OrdinalIgnoreCase) ||
                model.Equals("gpt-4o-mini-transcribe", StringComparison.OrdinalIgnoreCase) ||
                model.Equals("gpt-4o-mini-transcribe-2025-12-15", StringComparison.OrdinalIgnoreCase);
        }

        internal static byte[] TranscriptionBody(VoiceProfile profile, string model, byte[] wav, string language,
            MapVocabulary vocab, string boundary)
        {
            using var body = new MemoryStream();
            void WriteField(string name, string value)
            {
                byte[] header = Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n");
                body.Write(header, 0, header.Length);
            }

            WriteField("model", model);
            if (SupportsRadioPrompt(profile, model))
            {
                if (vocab?.SingleLanguage == true && !string.IsNullOrEmpty(language))
                    WriteField("language", language.Split('-')[0]);
                if (vocab != null && !vocab.LockPracticeLanguage && ProviderCatalog.AsrOnlyModels.Contains(model))
                    WriteField("prompt", CommandParser.BuildRadioHint(vocab, language));
            }

            byte[] fileHeader = Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"ptt.wav\"\r\nContent-Type: audio/wav\r\n\r\n");
            body.Write(fileHeader, 0, fileHeader.Length);
            body.Write(wav, 0, wav.Length);
            byte[] footer = Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n");
            body.Write(footer, 0, footer.Length);
            return body.ToArray();
        }

        private string FileTranscription(VoiceProfile profile, string model, byte[] wav, string language, MapVocabulary vocab)
        {
            string url = profile.BaseUrl + "/audio/transcriptions";
            string boundary = "----MiniAirwaysVoiceBoundary" + Guid.NewGuid().ToString("N");
            var body = TranscriptionBody(profile, model, wav, language, vocab, boundary);
            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(profile.Key))
                headers["Authorization"] = "Bearer " + profile.Key;

            byte[] raw = PostRaw(url, "multipart/form-data; boundary=" + boundary, body, headers);
            JObject obj = DecodeJsonObject(raw);
            return RequireText(obj?["text"]?.Value<string>(), 500);
        }

        private string AudioPrompt(VoiceProfile profile, string model, byte[] wav, string instruction, bool useSchema, bool stream = false)
        {
            string b64 = Convert.ToBase64String(wav);

            if (profile.Protocol == "gemini")
            {
                var genCfg = new JObject { ["temperature"] = 0 };
                if (useSchema)
                {
                    genCfg["responseMimeType"] = "application/json";
                    genCfg["responseJsonSchema"] = CommandParser.GetModelJsonSchema();
                }

                var payload = new JObject
                {
                    ["contents"] = new JArray
                    {
                        new JObject
                        {
                            ["role"] = "user",
                            ["parts"] = new JArray
                            {
                                new JObject { ["text"] = instruction },
                                new JObject
                                {
                                    ["inlineData"] = new JObject
                                    {
                                        ["mimeType"] = "audio/wav",
                                        ["data"] = b64
                                    }
                                }
                            }
                        }
                    },
                    ["generationConfig"] = genCfg
                };

                string url = profile.BaseUrl + "/models/" + Uri.EscapeDataString(model) + ":generateContent";
                var headers = new Dictionary<string, string>();
                if (!string.IsNullOrEmpty(profile.Key))
                    headers["x-goog-api-key"] = profile.Key;

                byte[] raw = PostRaw(url, "application/json", Encoding.UTF8.GetBytes(payload.ToString(Formatting.None)), headers);
                var obj = DecodeJsonObject(raw);
                var candidates = obj["candidates"] as JArray;
                if (candidates == null || candidates.Count == 0 ||
                    !string.Equals(candidates[0]["finishReason"]?.Value<string>(), "STOP", StringComparison.Ordinal))
                {
                    throw new VoiceException("模型未返回完整结果 / Incomplete response");
                }

                var sb = new StringBuilder();
                if (candidates[0]["content"]?["parts"] is JArray parts)
                {
                    foreach (var part in parts)
                    {
                        if (part["thought"]?.Value<bool>() == true) continue;
                        string t = part["text"]?.Value<string>();
                        if (!string.IsNullOrEmpty(t)) sb.Append(t);
                    }
                }
                return RequireText(sb.ToString(), 5000);
            }

            bool isOmni = stream || profile.Protocol == "omni";
            var audioPart = new JObject
            {
                ["type"] = "input_audio",
                ["input_audio"] = new JObject
                {
                    ["data"] = (isOmni ? "data:audio/wav;base64," : "") + b64,
                    ["format"] = "wav"
                }
            };

            var chatPayload = new JObject
            {
                ["model"] = model,
                ["messages"] = new JArray
                {
                    new JObject
                    {
                        ["role"] = "user",
                        ["content"] = new JArray
                        {
                            new JObject { ["type"] = "text", ["text"] = instruction },
                            audioPart
                        }
                    }
                }
            };

            if (isOmni)
            {
                chatPayload["stream"] = true;
                chatPayload["modalities"] = new JArray("text");
            }

            if (useSchema)
            {
                chatPayload["response_format"] = new JObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JObject
                    {
                        ["name"] = "game_command",
                        ["strict"] = true,
                        ["schema"] = CommandParser.GetModelJsonSchema()
                    }
                };
            }

            var authHeaders = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(profile.Key))
                authHeaders["Authorization"] = "Bearer " + profile.Key;

            byte[] chatRaw = PostRaw(profile.BaseUrl + "/chat/completions", "application/json",
                Encoding.UTF8.GetBytes(chatPayload.ToString(Formatting.None)), authHeaders);

            string rawTrimmed = Encoding.UTF8.GetString(chatRaw).TrimStart();
            if ((isOmni || profile.Provider == ProviderCatalog.Custom) && (rawTrimmed.StartsWith("data:", StringComparison.Ordinal) || rawTrimmed.StartsWith(":", StringComparison.Ordinal)))
                return ParseSseStream(rawTrimmed);

            return ExtractChatText(DecodeJsonObject(chatRaw));
        }

        private static string ExtractChatText(JObject obj)
        {
            var choices = obj["choices"] as JArray;
            if (choices == null || choices.Count == 0 ||
                !string.Equals(choices[0]["finish_reason"]?.Value<string>(), "stop", StringComparison.Ordinal))
            {
                throw new VoiceException("模型未返回完整结果 / Incomplete response");
            }

            var message = choices[0]["message"] as JObject;
            if (message == null)
                throw new VoiceException("模型未返回消息 / Empty message");

            if (!string.IsNullOrEmpty(message["refusal"]?.Value<string>()))
                throw new VoiceException("模型未接受指令 / No command");

            return RequireText(message["content"]?.Value<string>(), 5000);
        }

        private static string ParseSseStream(string sseText)
        {
            var sb = new StringBuilder();
            bool stopped = false;

            using (var reader = new StringReader(sseText))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal))
                        continue;

                    string evt = line.Substring(5).Trim();
                    if (evt == "[DONE]")
                        break;

                    JObject data;
                    try
                    {
                        data = JObject.Parse(evt);
                    }
                    catch
                    {
                        throw new VoiceException("返回格式错误 / Invalid stream chunk");
                    }

                    if (data["error"] != null && data["error"].Type != JTokenType.Null)
                        throw new VoiceException("语音流返回错误 / Invalid stream");

                    if (data["choices"] is JArray choices)
                    {
                        foreach (var c in choices)
                        {
                            if ((c["index"]?.Value<int>() ?? 0) != 0)
                                continue;
                            string finishReason = c["finish_reason"]?.Value<string>();
                            if (finishReason != null && finishReason != "stop")
                                throw new VoiceException("语音流未完成 / Incomplete stream");

                            var delta = c["delta"] as JObject;
                            if (delta != null)
                            {
                                if (!string.IsNullOrEmpty(delta["refusal"]?.Value<string>()))
                                    throw new VoiceException("模型未接受指令 / No command");
                                string content = delta["content"]?.Value<string>();
                                if (!string.IsNullOrEmpty(content))
                                    sb.Append(content);
                            }

                            if (finishReason == "stop")
                                stopped = true;
                        }
                    }
                }
            }

            if (!stopped)
                throw new VoiceException("语音流未完成 / Incomplete stream");

            return RequireText(sb.ToString(), 5000);
        }

        private static JObject ParseExactJson(string text)
        {
            string s = (text ?? "").Trim();
            if (s.StartsWith("```json", StringComparison.OrdinalIgnoreCase) && s.EndsWith("```", StringComparison.Ordinal))
            {
                int firstNl = s.IndexOf('\n');
                if (firstNl >= 0)
                    s = s.Substring(firstNl + 1, s.Length - firstNl - 4).Trim();
            }
            else if (s.StartsWith("```", StringComparison.Ordinal) && s.EndsWith("```", StringComparison.Ordinal))
            {
                int firstNl = s.IndexOf('\n');
                if (firstNl >= 0)
                    s = s.Substring(firstNl + 1, s.Length - firstNl - 4).Trim();
            }

            try
            {
                using var sr = new StringReader(s);
                using var jr = new JsonTextReader(sr);
                var settings = new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error };
                return JObject.Load(jr, settings);
            }
            catch
            {
                throw new VoiceException("指令格式错误 / Invalid command");
            }
        }

        private static JObject DecodeJsonObject(byte[] raw)
        {
            try
            {
                string s = Encoding.UTF8.GetString(raw);
                return JObject.Parse(s);
            }
            catch
            {
                throw new VoiceException("返回格式错误 / Invalid model response");
            }
        }

        private static string RequireText(string value, int limit)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new VoiceException("请重说 / No usable model output");
            string trimmed = value.Trim();
            if (trimmed.Length > limit)
                throw new VoiceException("服务返回过长 / Output too long");
            return trimmed;
        }

        private static byte[] PostRaw(string url, string contentType, byte[] payload, Dictionary<string, string> headers)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = contentType;
            req.AllowAutoRedirect = false;
            req.Timeout = TimeoutMs;
            req.ReadWriteTimeout = TimeoutMs;
            req.ContentLength = payload.Length;
            req.Proxy = null;

            foreach (var kv in headers)
                req.Headers[kv.Key] = kv.Value;

            try
            {
                using (var reqStream = req.GetRequestStream())
                    reqStream.Write(payload, 0, payload.Length);

                using (var resp = (HttpWebResponse)req.GetResponse())
                    return ReadBounded(resp.GetResponseStream());
            }
            catch (WebException ex)
            {
                if (ex.Response is HttpWebResponse errResp)
                {
                    int status = (int)errResp.StatusCode;
                    byte[] body = Array.Empty<byte>();
                    try { body = ReadBounded(errResp.GetResponseStream()); } catch { }
                    errResp.Close();

                    string feature = DetectCapabilityMismatch(status, body);
                    if (feature != null)
                        throw new CapabilityException(feature, status);

                    if (status == 401 || status == 403)
                        throw new VoiceException($"API Key 无效或无该模型访问权限 (HTTP {status})");
                    if (status == 402)
                        throw new VoiceException("API 账户余额不足或需充值 (HTTP 402)");
                    if (status == 429)
                        throw new VoiceException("API 请求频率受限或免费额度已用尽 (HTTP 429)");

                    throw new VoiceException($"ASR HTTP {status}");
                }
                throw new VoiceException("识别服务连接失败 / Check network");
            }
            catch (VoiceException)
            {
                throw;
            }
            catch
            {
                throw new VoiceException("识别服务连接失败 / Check network");
            }
        }

        private static byte[] ReadBounded(Stream stream)
        {
            if (stream == null) return Array.Empty<byte>();
            using var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            int read;
            while ((read = stream.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length + read > MaxResponseBytes)
                    throw new VoiceException("服务返回内容过长 / Response too large");
                ms.Write(buf, 0, read);
            }
            return ms.ToArray();
        }

        private static string DetectCapabilityMismatch(int status, byte[] body)
        {
            if (status == 401 || status == 402 || status == 403 || status == 408 || status == 429 || status >= 500)
                return null;
            if (status == 404 || status == 405)
                return "endpoint";
            if (status != 400 && status != 415 && status != 422)
                return null;

            string text = Encoding.UTF8.GetString(body ?? Array.Empty<byte>()).ToLowerInvariant();
            try
            {
                var obj = JObject.Parse(text);
                if (obj["error"] is JObject errObj)
                {
                    text = string.Join(" ",
                        errObj["message"]?.Value<string>() ?? "",
                        errObj["param"]?.Value<string>() ?? "",
                        errObj["code"]?.Value<string>() ?? "",
                        errObj["status"]?.Value<string>() ?? "").ToLowerInvariant();
                }
            }
            catch { }

            if (text.Contains("stream") && new[] { "must", "required", "only", "not support", "unsupported", "not allowed", "必须", "仅支持" }.Any(text.Contains))
                return "stream";
            if ((text.Contains("data uri") || text.Contains("data:audio/")) &&
                (text.Contains("expect") || text.Contains("require") || text.Contains("must")))
                return "audio endpoint";

            string[] deniedTerms =
            {
                "not support", "unsupported", "not supported", "unknown", "unrecognized",
                "not allowed", "only support", "supported values are", "not enabled",
                "not available", "not found", "不支持", "不允许"
            };
            bool denied = false;
            foreach (var term in deniedTerms)
            {
                if (text.Contains(term)) { denied = true; break; }
            }
            if (!denied) return null;

            string[] schemaTerms =
            {
                "response_format", "responsejsonschema", "response_schema", "responseschema",
                "responsemimetype", "json_schema", "structured output", "json mode"
            };
            foreach (var term in schemaTerms)
            {
                if (text.Contains(term)) return "schema";
            }

            string[] audioTerms = { "audio", "modality", "modalities", "chat completion", "endpoint", "音频", "model" };
            foreach (var term in audioTerms)
            {
                if (text.Contains(term)) return "audio endpoint";
            }

            return null;
        }

        private static string BuildCacheKey(VoiceProfile p)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(p.Key ?? ""));
            return $"{p.Provider}|{p.PreferStreaming}|{p.BaseUrl}|{p.Model}|{p.Mode}|{p.FallbackModel}|{Convert.ToBase64String(hash)}";
        }
    }
}
