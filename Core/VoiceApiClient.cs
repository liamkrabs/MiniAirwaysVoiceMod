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
                if (profile.Model == OfflineFile.SenseVoice && vocab != null &&
                    activeLang.StartsWith("en", StringComparison.OrdinalIgnoreCase) && first.RejectionReason == VoiceRejectionReason.Callsign &&
                    !RadioNormalizer.IsBlocked(first.Message, isStatus: false) && !CommandParser.HasRecognizedFlight(first.Message, vocab))
                {
                    try
                    {
                        var replay = RecognizeOnce(profile, null, speech, sampleRate * 96 / 100, activeLang, vocab, null);
                        if (replay.Accepted && SameEnglishInstruction(first.Message, replay.Message) &&
                            CommandParser.ExactSceneSubject(replay.Message, replay.Aircraft, vocab)) return replay;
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
                    first.RejectionReason == VoiceRejectionReason.Runway) return first;
                string altLang = activeLang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US";
                try
                {
                    var second = RecognizeOnce(profile, wavBytes, speech, sampleRate, activeLang, vocab, altLang);
                    if (second.Accepted) return second;
                }
                catch (VoiceException) { /* Keep the original rejection when the supplementary check is unavailable. */ }
            }
            return first;
        }

        // A second acoustic pass may clarify an unknown airline in either mode.
        // The remainder must agree word for word, including flight and target digits.
        internal static bool SameEnglishInstruction(string original, string replay)
        {
            string Tail(string text)
            {
                int space = text.IndexOf(' ');
                if (space < 2) return "";
                return Regex.Replace(text.Substring(space).Trim(), @"\bniner\b", "nine", RegexOptions.IgnoreCase);
            }
            if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(replay)) return false;
            // English "eight" can leave only its vowel attached to digits.
            // A fresh decode must supply the 8 and preserve the entire rest.
            var vowel = Regex.Match(original, @"^([a-z][a-z -]*?)\s+a([0-9]{2,4})(\s+.+)$", RegexOptions.IgnoreCase);
            if (vowel.Success)
            {
                string digits = vowel.Groups[2].Value;
                string expected = vowel.Groups[1].Value + " " + (digits.StartsWith("8") ? digits : "8" + digits) + vowel.Groups[3].Value;
                return PinyinPhonetics.BuildUtterance(expected) == PinyinPhonetics.BuildUtterance(replay);
            }
            string first = Tail(original);
            return first.Length > 0 && char.ToUpperInvariant(original[0]) == char.ToUpperInvariant(replay[0]) &&
                PinyinPhonetics.BuildUtterance(first) == PinyinPhonetics.BuildUtterance(Tail(replay));
        }

        static readonly Regex RunwayRetry = new Regex(@"^(?<prefix>.+跑[道到][零洞幺一二两三四五六七拐八九0-9]{2})[六幺一61][。.]?$");
        internal static bool ConsistentRetry(VoiceCommandResult first, VoiceCommandResult second)
        {
            var retry = RunwayRetry.Match(first.Message);
            if (!retry.Success || !second.Accepted || first.RejectionReason != VoiceRejectionReason.Runway) return false;
            string prefix = retry.Groups["prefix"].Value;
            return second.Message.StartsWith(prefix, StringComparison.Ordinal) &&
                (second.Kind == VoiceCommandKind.Takeoff || second.Kind == VoiceCommandKind.Land) &&
                Regex.IsMatch(second.Message.Substring(prefix.Length), @"^[左右][。.]?$");
        }

        // Align the recognized prefix with the original SenseVoice tokens. This
        // also works when the decoder emitted no tokens at all for the final fix.
        internal static float[] CutTarget(float[] samples, int rate, string prefix, string[] tokens, float[] times, double offset = .12)
        {
            if (tokens == null || times == null || tokens.Length != times.Length || rate <= 0) return null;
            string wanted = RadioNormalizer.CompactAliasKey(prefix);
            int matched = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = RadioNormalizer.CompactAliasKey(tokens[i]);
                if (token.Length == 0) continue;
                if (string.CompareOrdinal(wanted, matched, token, 0, token.Length) != 0) return null;
                matched += token.Length;
                if (matched != wanted.Length) continue;
                // Timestamps mark token starts. Keep a small amount of context
                // after the last Mandarin syllable and pad the isolated word.
                if (!(times[i] >= 0 && times[i] < samples.Length / (float)rate)) return null;
                int start = (int)((times[i] + offset) * rate);
                if (samples.Length - start < rate / 5 || samples.Length - start > 3 * rate) return null;
                int length = samples.Length - start;
                var tail = new float[length + rate / 5];
                Array.Copy(samples, start, tail, rate / 8, length);
                return tail;
            }
            return null;
        }

        private static VoiceCommandResult ReadFix(VoiceCommandResult first, MapVocabulary vocab, float[] speech,
            int rate, string[] tokens, float[] times)
        {
            var slot = first.WaypointSlot.Value;
            // The full utterance supplies the aircraft and action. Both cuts
            // of the isolated name go to English, never to the Mandarin decoder.
            VoiceCommandResult Listen(double offset)
            {
                var tail = CutTarget(speech, rate, slot.prefix, tokens, times, offset);
                if (tail == null) return first;
                try
                {
                    var heard = LocalSenseVoiceRecognizer.Instance.DecodeEnglishWaypoint(tail, rate);
                    return CommandParser.CompleteWaypoint(first, heard, vocab);
                }
                catch (VoiceException) { return first; }
            }
            var result = Listen(.08);
            // A failed English pass may return the already accepted phonetic
            // match. Use identity, not Accepted, to decide whether to retry.
            return ReferenceEquals(result, first) ? Listen(.20) : result;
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
                RadioAudio audio = null;
                if (alternateLanguageOverride == null && profile.Model == OfflineFile.SenseVoice)
                    audio = new RadioAudio(speech, sampleRate, tokens, times, clip =>
                        LocalSenseVoiceRecognizer.Instance.DecodePcm(clip, sampleRate, language, null, true, profile.Model));
                var parsed = CommandParser.ParseLocalTranscript(localText, vocab, alternateLanguageOverride ?? language, audio);
                if (parsed.WaypointSlot.HasValue && alternateLanguageOverride == null && profile.Model == OfflineFile.SenseVoice &&
                    language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !vocab.EnglishOnly)
                    return ReadFix(parsed, vocab, speech, sampleRate, tokens, times);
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
                        result = CommandParser.ParseTranscript(text, vocab);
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

        private string FileTranscription(VoiceProfile profile, string model, byte[] wav, string language, MapVocabulary vocab)
        {
            string url = profile.BaseUrl + "/audio/transcriptions";
            string boundary = "----MiniAirwaysVoiceBoundary" + Guid.NewGuid().ToString("N");

            using var body = new MemoryStream();
            void WriteField(string name, string value)
            {
                byte[] header = Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n");
                body.Write(header, 0, header.Length);
            }

            WriteField("model", model);
            if (profile.Provider == "openai" || profile.Provider == "groq")
            {
                if (vocab?.SingleLanguage == true && !string.IsNullOrEmpty(language))
                    WriteField("language", language.Split('-')[0]);
                if (vocab != null && ProviderCatalog.AsrOnlyModels.Contains(model))
                    WriteField("prompt", CommandParser.BuildRadioHint(vocab, language));
            }

            byte[] fileHeader = Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"ptt.wav\"\r\nContent-Type: audio/wav\r\n\r\n");
            body.Write(fileHeader, 0, fileHeader.Length);
            body.Write(wav, 0, wav.Length);
            byte[] footer = Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n");
            body.Write(footer, 0, footer.Length);

            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(profile.Key))
                headers["Authorization"] = "Bearer " + profile.Key;

            byte[] raw = PostRaw(url, "multipart/form-data; boundary=" + boundary, body.ToArray(), headers);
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
