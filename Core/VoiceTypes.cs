using System;
using System.Collections.Generic;

namespace MiniAirwaysVoiceMod.Core
{
    public enum VoicePhase
    {
        Idle = 0,
        Recording = 1,
        Processing = 2,
        WaitingApi = 3,
        WaitingOrder = 4,
        Sent = 5,
        Rejected = 6,
        Error = 7,
        ConfigNeeded = 8,
        QueueFull = 9,
        LocalRecognizing = 10
    }

    public enum VoiceCommandKind
    {
        None = 0,
        Status = 1,
        Takeoff = 2,
        Land = 3,
        Heading = 4,
        Destination = 5,
        Waypoint = 6,
        Climb = 7,
        Descend = 8,
        SpeedUp = 9,
        SlowDown = 10,
        Corridor = 11
    }

    public sealed class ProviderPreset
    {
        public string Code { get; }
        public string LabelZh { get; }
        public string LabelEn { get; }
        public string BaseUrl { get; }
        public string DefaultModel { get; }
        public string Protocol { get; } // "compatible", "gemini", "omni", "local"
        public string KeyPortalUrl { get; }
        public string GuideZh { get; }
        public string GuideEn { get; }

        public ProviderPreset(
            string code,
            string labelZh,
            string labelEn,
            string baseUrl,
            string defaultModel,
            string protocol = "compatible",
            string keyPortalUrl = "",
            string guideZh = "",
            string guideEn = "")
        {
            Code = code;
            LabelZh = labelZh;
            LabelEn = labelEn;
            BaseUrl = baseUrl;
            DefaultModel = defaultModel;
            Protocol = protocol;
            KeyPortalUrl = keyPortalUrl ?? "";
            GuideZh = guideZh ?? "";
            GuideEn = guideEn ?? "";
        }
    }

    public sealed class VoiceProfile
    {
        public string Provider { get; set; } = ProviderCatalog.Custom;
        public string Key { get; set; } = "";
        public string BaseUrl { get; set; } = "";
        public string Model { get; set; } = "";
        public string Mode { get; set; } = "auto"; // "auto", "direct", "asr"
        public string FallbackModel { get; set; } = "";

        internal bool PreferStreaming { get; set; }
        public string Protocol => ProviderCatalog.GetPreset(Provider).Protocol;
    }

    public sealed class VoiceCommandResult
    {
        internal Grammar.MapVocabulary RecordedMap { get; set; }
        internal (string aircraft, VoiceCommandKind kind, string prefix)? WaypointSlot { get; set; }
        internal VoiceRejectionReason RejectionReason { get; set; }
        public bool Accepted { get; set; }
        public VoiceCommandKind Kind { get; set; } = VoiceCommandKind.None;
        public string Message { get; set; } = "";
        public string Aircraft { get; set; } = "";
        public string Runway { get; set; } = "";
        public string Heading { get; set; } = "";
        public string Waypoint { get; set; } = "";
        public string TurnDirection { get; set; } = ""; // "", "L", "R"
        // The aircraft colour and destination colour are independent.
        internal string SubjectColor { get; set; }
        public int CorridorId { get; set; }
        public int ApronIndex { get; set; } = -1;       // 0-based apron index for Mod-branch takeoff
        public string ColorHint { get; set; } = "";     // Optional color hint (Yellow/Red/Orange/LightBlue/Green/Pink)

        public static VoiceCommandResult Rejected(string message) => new VoiceCommandResult
        {
            Accepted = false,
            Kind = VoiceCommandKind.None,
            Message = message ?? ""
        };

        internal static VoiceCommandResult RepeatFlight(string heard) => new VoiceCommandResult
        {
            Message = heard ?? "",
            RejectionReason = VoiceRejectionReason.RetryFlight
        };

        internal string Feedback(bool chinese) => Feedback(chinese ? "zh-Hans" : "en");

        internal string Feedback(string locale)
        {
            // Keep the actual transcript in Message, but display the validated
            // map name in the readout instead of a Mandarin phonetic rendering.
            if (Accepted && WaypointSlot.HasValue)
                return WaypointSlot.Value.prefix.TrimEnd() + " " + Waypoint;
            string key;
            switch (RejectionReason)
            {
                case VoiceRejectionReason.EnglishOnly:
                    key = "RejEnglishOnly";
                    break;
                case VoiceRejectionReason.RadioLanguage:
                    key = "RejRadioLang";
                    break;
                case VoiceRejectionReason.NoWords:
                    return UI.VoiceModLocalization.Get("RejNoWords", locale);
                case VoiceRejectionReason.RetryFlight:
                    key = "RejRetryFlight";
                    break;
                case VoiceRejectionReason.UnresolvedFlight:
                case VoiceRejectionReason.Callsign:
                    key = "RejCallsign";
                    break;
                case VoiceRejectionReason.Runway:
                    key = "RejRunway";
                    break;
                case VoiceRejectionReason.HeadingStep:
                    key = "ExecHeadingStep";
                    break;
                case VoiceRejectionReason.Unsupported:
                    key = "RejUnsupported";
                    break;
                case VoiceRejectionReason.Unrecognized:
                    key = "RejUnrecognized";
                    break;
                default:
                    return Message;
            }
            return UI.VoiceModLocalization.Get(key, locale) + UI.VoiceModLocalization.Get("HeardLabel", locale) + Message;
        }
    }

    internal enum VoiceRejectionReason { None, NoWords, Callsign, Runway, Unsupported, Unrecognized, RadioLanguage, EnglishOnly, UnresolvedFlight, HeadingStep, RetryFlight }

    public class VoiceException : Exception
    {
        public VoiceException(string message) : base(message) { }
    }

    public sealed class CapabilityException : VoiceException
    {
        public string Feature { get; }
        public int StatusCode { get; }

        public CapabilityException(string feature, int statusCode)
            : base($"模型或接口不支持此方式 / Unsupported {feature} (HTTP {statusCode})")
        {
            Feature = feature;
            StatusCode = statusCode;
        }
    }

    public static class ProviderCatalog
    {
        internal const string Custom = "custom";
        internal const string LegacyStreaming = "custom_omni";
        internal static string CanonicalCode(string code) => code == LegacyStreaming ? Custom : code;

        public static readonly IReadOnlyList<ProviderPreset> Presets = new List<ProviderPreset>
        {
            new ProviderPreset(
                Custom, "自定义 API", "Custom API", "", "", "compatible", "",
                "填写语音模型 ID 和服务地址。支持语音转写及流式音频对话。",
                "Enter the speech model ID and base URL. Supports transcription and streaming audio chat."),
            new ProviderPreset(
                "local", "本机离线 · SenseVoiceSmall", "Offline · SenseVoiceSmall", "", "SenseVoiceSmall", "local",
                "",
                "100% 断网本机 CPU 推理 · 无需 API Key，约 0.15~0.35 秒响应",
                "100% Offline local CPU inference · No API key needed (~0.15-0.35s)"),
        };

        public static readonly HashSet<string> AsrOnlyModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "funaudiollm/sensevoicesmall",
            "teleai/telespeechasr",
            "whisper-1",
            "whisper-large-v3",
            "whisper-large-v3-turbo",
            "gpt-transcribe",
            "qwen/qwen3-asr-1.7b",
            "qwen/qwen3-asr-0.6b",
            "gpt-4o-transcribe",
            "gpt-4o-mini-transcribe",
            "gpt-4o-mini-transcribe-2025-12-15"
        };

        public static readonly HashSet<string> ValidModes = new HashSet<string>(StringComparer.Ordinal)
        {
            "auto", "direct", "asr"
        };

        public static bool IsKnownTextOnlyModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            string m = model.Trim().ToLowerInvariant();
            if (m.Contains("audio") || m.Contains("omni") || m.Contains("asr") ||
                m.Contains("whisper") || m.Contains("transcribe") || m.Contains("sensevoice") ||
                m.Contains("speech") || m.Contains("voice") || m.Contains("realtime") ||
                m.Contains("gemini"))
                return false;

            string[] prefixes =
            {
                "deepseek-", "qwen-plus", "qwen-max", "qwen-turbo", "qwq",
                "glm-4", "yi-", "moonshot-", "kimi-", "claude-", "gpt-3.5",
                "gpt-4-turbo", "o1-", "o3-"
            };
            foreach (string prefix in prefixes)
            {
                if (m.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            }
            return m == "deepseek-chat" || m == "deepseek-reasoner" || m == "o1" || m == "o3";
        }

        // Historical connection defaults are only for decoding old profiles or
        // explicit environment overrides. They are never offered by the form.
        private static readonly ProviderPreset[] LegacyConnections =
        {
            new ProviderPreset("siliconflow", "", "", "https://api.siliconflow.cn/v1", "FunAudioLLM/SenseVoiceSmall"),
            new ProviderPreset("openai", "", "", "https://api.openai.com/v1", "gpt-transcribe"),
            new ProviderPreset("groq", "", "", "https://api.groq.com/openai/v1", "whisper-large-v3-turbo"),
            new ProviderPreset("gemini", "", "", "https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-flash-lite", "gemini"),
            new ProviderPreset("dashscope", "", "", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen3-omni-flash", "omni")
        };

        public static ProviderPreset GetPreset(string code) =>
            TryGetPreset(code, out var preset) ? preset : Presets[0];

        public static bool TryGetPreset(string code, out ProviderPreset preset)
        {
            code = CanonicalCode(code);
            foreach (var p in Presets)
            {
                if (string.Equals(p.Code, code, StringComparison.Ordinal))
                {
                    preset = p;
                    return true;
                }
            }
            foreach (var legacy in LegacyConnections)
                if (legacy.Code == code) { preset = legacy; return true; }
            preset = null;
            return false;
        }
    }
}
