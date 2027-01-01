using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SherpaOnnx;
using MiniAirwaysVoiceMod.Grammar;

namespace MiniAirwaysVoiceMod.Core
{
    /// <summary>
    /// Cross-platform (Windows / macOS / Linux) offline CPU SenseVoiceSmall speech recognizer
    /// using sherpa-onnx. Preloads platform-specific native libraries before managed P/Invoke.
    /// Supports one-click in-game download of both native runtime and model weights.
    /// </summary>
    public sealed class LocalSenseVoiceRecognizer
    {
        public static readonly LocalSenseVoiceRecognizer Instance = new LocalSenseVoiceRecognizer();

        public const string SherpaRuntimeVersion = "2.0.3";

        /// <summary>
        /// GitHub Releases 下载源占位符。后续将 YOUR_GITHUB_USERNAME/MiniAirwaysVoiceMod 替换为实际仓库即可启用备用下载源。
        /// 支持在 Release 中上传：
        ///   1) MiniAirwaysVoiceMod-OfflineAddon.zip（或 org.k2fsa.sherpa.onnx.runtime.{rid}.2.0.3.nupkg）
        ///   2) tokens.txt
        ///   3) model.int8.onnx
        /// </summary>
        public const string DefaultGitHubReleaseBaseUrl = "https://github.com/YOUR_GITHUB_USERNAME/MiniAirwaysVoiceMod/releases/download/v1.0";

        private const string TokensMirrorUrl = "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/tokens.txt";
        private const string ModelMirrorUrl = "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/model.int8.onnx";
        private const string TokensOfficialUrl = "https://huggingface.co/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/tokens.txt";
        private const string ModelOfficialUrl = "https://huggingface.co/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/model.int8.onnx";

        public string CustomReleaseBaseUrl { get; set; } = DefaultGitHubReleaseBaseUrl;

        private readonly object _lock = new object();
        private OfflineRecognizer _recognizer;
        private OfflineRecognizer _alternateVerifier;
        private IntPtr _ortLibrary;
        private SenseVoiceOnnx _secondary;
        private WaypointEvidence _evidence;
        private bool _verifierUnavailable;
        private string _alternateVerifierLang = "";
        private bool _alternateSpoken;
        private OfflineSpeechDenoiser _denoiser;
        private string _warmedModel;
        private string _warmedLanguage = "";
        private bool _keepSpokenWords;
        private bool _nativePreloaded;
        private volatile bool _inferenceVerified;
        public bool InferenceVerified => _inferenceVerified;
        private string _pluginDirectory = "";

        public string PreferredLanguage { get; set; } = "zh-CN";
        public bool EnableNoiseSuppression { get; set; } = false;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string lpFileName);

        [DllImport("libSystem.dylib", EntryPoint = "dlopen")]
        private static extern IntPtr MacDlOpen(string path, int mode);

        [DllImport("libdl.so.2", EntryPoint = "dlopen")]
        private static extern IntPtr LinuxDlOpen2(string path, int mode);

        [DllImport("libdl.so", EntryPoint = "dlopen")]
        private static extern IntPtr LinuxDlOpen(string path, int mode);

        public void InitializeDirectory(string pluginDir)
        {
            lock (_lock)
            {
                if (string.Equals(_pluginDirectory, pluginDir ?? "", StringComparison.Ordinal)) return;
                _recognizer?.Dispose();
                _recognizer = null;
                _alternateVerifier?.Dispose();
                _alternateVerifier = null;
                _alternateVerifierLang = "";
                _denoiser?.Dispose();
                _denoiser = null;
                _nativePreloaded = false;
                CloseVerifier();
                _ortLibrary = IntPtr.Zero;
                _verifierUnavailable = false;
                _inferenceVerified = false;
                _pluginDirectory = pluginDir ?? "";
            }
        }

        public string GetEffectiveGitHubReleaseBaseUrl()
        {
            string raw = string.IsNullOrWhiteSpace(CustomReleaseBaseUrl)
                ? DefaultGitHubReleaseBaseUrl
                : CustomReleaseBaseUrl;
            if (string.IsNullOrWhiteSpace(raw) ||
                raw.IndexOf("YOUR_GITHUB_USERNAME", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return null;
            }

            string trimmed = raw.Trim().TrimEnd('/');
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri))
                return null;
            if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
                return null;
            return trimmed;
        }

        public IReadOnlyList<string> BuildRuntimeCandidateUrls(string rid)
        {
            string pkg = $"org.k2fsa.sherpa.onnx.runtime.{rid}";
            var list = new List<string>
            {
                $"https://api.nuget.org/v3-flatcontainer/{pkg}/{SherpaRuntimeVersion}/{pkg}.{SherpaRuntimeVersion}.nupkg",
                $"https://globalcdn.nuget.org/packages/{pkg}.{SherpaRuntimeVersion}.nupkg"
            };
            string gh = GetEffectiveGitHubReleaseBaseUrl();
            if (gh != null)
            {
                list.Add($"{gh}/{pkg}.{SherpaRuntimeVersion}.nupkg");
                list.Add($"{gh}/MiniAirwaysVoiceMod-OfflineAddon.zip");
            }
            return list;
        }

        public IReadOnlyList<string> BuildTokensCandidateUrls()
        {
            var list = new List<string> { TokensMirrorUrl };
            string gh = GetEffectiveGitHubReleaseBaseUrl();
            if (gh != null) list.Add($"{gh}/tokens.txt");
            list.Add(TokensOfficialUrl);
            return list;
        }

        public IReadOnlyList<string> BuildModelCandidateUrls()
        {
            var list = new List<string> { ModelMirrorUrl };
            string gh = GetEffectiveGitHubReleaseBaseUrl();
            if (gh != null) list.Add($"{gh}/model.int8.onnx");
            list.Add(ModelOfficialUrl);
            return list;
        }

        public string OfflineRootDirectory
        {
            get
            {
                string baseDir = _pluginDirectory ?? "";
                string addonDir = Path.Combine(baseDir, "MiniAirwaysVoiceMod_Offline");
                if (Directory.Exists(addonDir))
                    return addonDir;

                // Backward compatibility for legacy folder-based plugin layout
                if (Directory.Exists(Path.Combine(baseDir, "native")) ||
                    Directory.Exists(Path.Combine(baseDir, "sensevoice")))
                    return baseDir;

                return addonDir;
            }
        }

        public string ModelDirectory => Path.Combine(OfflineRootDirectory, "sensevoice");
        public string ModelFilePath => Path.Combine(ModelDirectory, "model.int8.onnx");
        public string TokensFilePath => Path.Combine(ModelDirectory, "tokens.txt");
        public string GtcrnModelFilePath => Path.Combine(ModelDirectory, "gtcrn_simple.onnx");
        public string NativeDirectory => Path.Combine(OfflineRootDirectory, "native");

        public static string MapSenseVoiceLanguage(string language)
        {
            if (string.IsNullOrWhiteSpace(language))
                return "zh";
            string t = language.Trim();
            if (string.Equals(t, "auto", StringComparison.OrdinalIgnoreCase))
                return "auto";
            return t.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";
        }

        public string ResolveNativeRidDirectory()
        {
            string ridDir = Path.Combine(NativeDirectory, GetCurrentRid());
            if (Directory.Exists(ridDir))
                return ridDir;
            return Directory.Exists(NativeDirectory) ? NativeDirectory : null;
        }

        public bool IsNativeRuntimeInstalled()
        {
            try
            {
                string targetDir = ResolveNativeRidDirectory();
                if (string.IsNullOrEmpty(targetDir)) return false;

                return OfflineFile.ForRuntime(GetCurrentRid()).All(f => f.Present(Path.Combine(targetDir, f.Name)));
            }
            catch
            {
                return false;
            }
        }

        public bool IsOfflineReady(string model = OfflineFile.SenseVoice) => IsNativeRuntimeInstalled() && IsModelInstalled(model);

        private string ModelPath(string model, string file) => Path.Combine(OfflineRootDirectory,
            model == OfflineFile.Whisper ? "whisper-tiny" : "sensevoice", file);

        public static string GetCurrentRid()
        {
            var arch = RuntimeInformation.ProcessArchitecture;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                if (arch == Architecture.Arm64) return "win-arm64";
                if (arch == Architecture.X86) return "win-x86";
                return "win-x64";
            }
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return arch == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
            }
            return arch == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
        }

        public bool IsModelInstalled(string model = OfflineFile.SenseVoice)
        {
            try
            {
                return OfflineFile.ForModel(model).All(f => f.Present(ModelPath(model, f.Name)));
            }
            catch
            {
                return false;
            }
        }

        public bool IsWarmed
        {
            get { lock (_lock) return _recognizer != null; }
        }

        public void WarmAsync(string model = OfflineFile.SenseVoice)
        {
            if (!IsOfflineReady(model)) return;
            Task.Run(() =>
            {
                // Both practice and flight preserve spoken callsign and runway digits.
                try
                {
                    PrepareDecoder(null, true, model, warmVerifier: true);
                    // Prepare the second language off the game thread, before
                    // the first Chinese command ending in an English name.
                    lock (_lock)
                        if (_recognizer != null && _warmedModel == OfflineFile.SenseVoice && _warmedLanguage == "zh" &&
                            !VerifierReady())
                            AlternateDecoder("en", true);
                }
                catch { }
            });
        }

        public void EnsureWarmed(string language = null, bool keepSpokenWords = false, string model = OfflineFile.SenseVoice)
            => PrepareDecoder(language, keepSpokenWords, model, warmVerifier: false);

        private void PrepareDecoder(string language, bool keepSpokenWords, string model, bool warmVerifier)
        {
            string svLang = MapSenseVoiceLanguage(language ?? PreferredLanguage);
            // Whisper has no equivalent inverse text normalization switch.
            if (model == OfflineFile.Whisper) keepSpokenWords = false;
            lock (_lock)
            {
                if (_recognizer != null && _warmedModel == model && keepSpokenWords == _keepSpokenWords && string.Equals(_warmedLanguage, svLang, StringComparison.Ordinal))
                    return;

                if (!IsNativeRuntimeInstalled())
                    throw new VoiceException("本机离线推理引擎未安装，请在「设置 → 语音控制」中点击模型状态按钮下载");

                if (!IsModelInstalled(model))
                    throw new VoiceException("本机离线模型未安装，请在「设置 → 语音控制」中点击模型状态按钮下载");

                // Reuse a live decoder, not a hash inferred from file metadata.
                // Every new session still gets the original file verification.
                bool reuse = _warmedModel == model && _alternateSpoken == keepSpokenWords && _alternateVerifier != null
                    && string.Equals(_alternateVerifierLang, svLang, StringComparison.Ordinal);
                if (!reuse)
                    foreach (var file in OfflineFile.ForModel(model))
                        file.Verify(ModelPath(model, file.Name));
                PreloadNativeLibraries();
                if (model != OfflineFile.SenseVoice || !keepSpokenWords)
                    CloseVerifier();
                bool saveNormalized = !reuse && _recognizer != null && !_keepSpokenWords && keepSpokenWords
                    && _warmedModel == model && _warmedLanguage == svLang;
                if (_warmedModel != model || saveNormalized)
                {
                    _alternateVerifier?.Dispose();
                    _alternateVerifier = null;
                    _alternateVerifierLang = "";
                }
                if (saveNormalized)
                {
                    // Keep a normalized decoder available for other transcription callers.
                    _alternateVerifier = _recognizer;
                    _alternateVerifierLang = _warmedLanguage;
                    _alternateSpoken = _keepSpokenWords;
                }
                else
                {
                    _recognizer?.Dispose();
                }
                _recognizer = null;
                _warmedModel = model;
                if (reuse)
                {
                    _recognizer = _alternateVerifier;
                    _alternateVerifier = null;
                    _alternateVerifierLang = "";
                }
                else if (warmVerifier && model == OfflineFile.SenseVoice && svLang == "zh" &&
                         !_verifierUnavailable && _secondary == null && _alternateVerifier == null &&
                         RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && Environment.ProcessorCount >= 4)
                {
                    // Both sessions use the same verified files. This worker holds
                    // _lock throughout, so no session is published half-initialized.
                    // CreateRecognizer reads the selected model without taking _lock.
                    var primary = Task.Run(() => CreateRecognizer(svLang, keepSpokenWords));
                    CreateVerifier();
                    try { _recognizer = primary.GetAwaiter().GetResult(); }
                    catch { CloseVerifier(); throw; }
                }
                else _recognizer = CreateRecognizer(svLang, keepSpokenWords);
                _keepSpokenWords = keepSpokenWords;
                _warmedLanguage = svLang;
            }
        }

        private OfflineRecognizer CreateRecognizer(string svLang, bool keepSpokenWords = false)
        {
            var config = new OfflineRecognizerConfig();
            config.FeatConfig.SampleRate = 16000;
            config.FeatConfig.FeatureDim = 80;
            if (_warmedModel == OfflineFile.Whisper)
            {
                config.ModelConfig.Whisper.Encoder = ModelPath(_warmedModel, "tiny-encoder.int8.onnx");
                config.ModelConfig.Whisper.Decoder = ModelPath(_warmedModel, "tiny-decoder.int8.onnx");
                config.ModelConfig.Whisper.Language = svLang == "auto" ? "" : svLang;
                config.ModelConfig.Whisper.Task = "transcribe";
                config.ModelConfig.Tokens = ModelPath(_warmedModel, "tiny-tokens.txt");
            }
            else
            {
                config.ModelConfig.SenseVoice.Model = ModelFilePath;
                config.ModelConfig.SenseVoice.Language = svLang;
                config.ModelConfig.SenseVoice.UseInverseTextNormalization = keepSpokenWords ? 0 : 1;
                config.ModelConfig.Tokens = TokensFilePath;
            }
            config.ModelConfig.NumThreads = Math.Min(4, Math.Max(1, Environment.ProcessorCount / 2));
            config.ModelConfig.Provider = "cpu";

            return new OfflineRecognizer(config);
        }

        private OfflineSpeechDenoiser EnsureDenoiserLocked()
        {
            if (_denoiser != null)
                return _denoiser;

            PreloadNativeLibraries();
            if (!EmbeddedAssemblyLoader.EnsureGtcrnModelExtracted(GtcrnModelFilePath))
                return null;

            var cfg = new OfflineSpeechDenoiserConfig();
            cfg.Model.Gtcrn.Model = GtcrnModelFilePath;
            cfg.Model.NumThreads = Math.Min(2, Math.Max(1, Environment.ProcessorCount / 2));
            cfg.Model.Provider = "cpu";

            _denoiser = new OfflineSpeechDenoiser(cfg);
            return _denoiser;
        }

        public float[] DenoiseSamplesIfReady(float[] samples, ref int sampleRate)
        {
            if (samples == null || samples.Length == 0 || !IsNativeRuntimeInstalled())
                return samples;

            lock (_lock)
            {
                try
                {
                    var denoiser = EnsureDenoiserLocked();
                    if (denoiser == null) return samples;

                    DenoisedAudio denoised = denoiser.Run(samples, sampleRate);
                    try
                    {
                        float[] cleaned = denoised?.Samples;
                        if (cleaned != null && cleaned.Length > 0)
                        {
                            sampleRate = denoised.SampleRate > 0 ? denoised.SampleRate : sampleRate;
                            AudioSignalProcessor.NormalizeSpeechInPlace(cleaned, out _);
                            return cleaned;
                        }
                    }
                    finally
                    {
                        denoised?.Dispose();
                    }
                }
                catch { }
            }
            return samples;
        }

        public byte[] TryDenoiseWav(byte[] wavBytes)
        {
            if (wavBytes == null || wavBytes.Length <= 44 || !IsNativeRuntimeInstalled())
                return wavBytes;

            DecodeWavPcm16(wavBytes, out int sr, out float[] samples);
            if (samples.Length == 0)
                return wavBytes;

            float[] cleaned = DenoiseSamplesIfReady(samples, ref sr);
            return ReferenceEquals(cleaned, samples) ? wavBytes : EncodeWavPcm16Bytes(cleaned, sr);
        }

        public string TranscribeWav(byte[] wavBytes, string language = null, bool? enableDenoise = null, bool keepSpokenWords = false, string model = OfflineFile.SenseVoice)
        {
            if (wavBytes == null || wavBytes.Length <= 44)
                throw new VoiceException("录音过短，请重说");

            DecodeWavPcm16(wavBytes, out int sampleRate, out float[] samples);
            if (samples.Length == 0)
                throw new VoiceException("未听到完整口令，请重说");

            if (enableDenoise ?? EnableNoiseSuppression)
                samples = DenoiseSamplesIfReady(samples, ref sampleRate);

            return DecodePcm(samples, sampleRate, language, null, keepSpokenWords, model);
        }

        // The verifier replaces the English spare session, never the primary
        // decoder. All accesses (including model changes) hold _lock.
        private void CloseVerifier()
        {
            _secondary?.Dispose();
            _secondary = null;
            _evidence = null;
        }

        private bool VerifierReady()
        {
            if (_verifierUnavailable || _warmedModel != OfflineFile.SenseVoice ||
                !_keepSpokenWords || _recognizer == null) return false;
            if (_secondary != null) return true;
            _alternateVerifier?.Dispose();
            _alternateVerifier = null;
            _alternateVerifierLang = "";
            return CreateVerifier();
        }

        private bool CreateVerifier()
        {
            try
            {
                _secondary = new SenseVoiceOnnx(_ortLibrary, ModelFilePath, TokensFilePath);
                _evidence = new WaypointEvidence(_secondary.Tokens);
                return true;
            }
            catch (Exception) { DisableVerifier(); return false; }
        }

        private void DisableVerifier()
        {
            CloseVerifier();
            _verifierUnavailable = true;
            Plugin.Log?.LogInfo("Acoustic verifier unavailable, retaining standard decoding.");
        }

        // A different language/model may have been selected by a queued job.
        // Use the existing verifier session under the same lock, never a third model.
        internal MandarinEvidence VerifyMandarin(float[] speech, int rate)
        {
            lock (_lock)
            {
                if (_warmedLanguage != "zh" || !VerifierReady()) return null;
                try
                {
                    var evidence = new MandarinEvidence(_secondary.Tokens);
                    var free = _secondary.Decode(speech, rate, alternateLanguageToken: true, observe: evidence.Observe);
                    return RadioNormalizer.IsBlocked(free, false) ? null : evidence;
                }
                catch (Exception) { DisableVerifier(); return null; }
            }
        }

        private bool TryEnglish(float[] samples, int rate, out string text)
        {
            text = "";
            if (!VerifierReady()) return false;
            try { text = _secondary.Decode(samples, rate); return true; }
            catch (Exception) { DisableVerifier(); return false; }
        }

        internal string VerifyFix(float[] speech, int rate, int start, MapVocabulary map, out string transcript,
            out string needsConfirmation, string[] action = null)
        {
            transcript = "";
            needsConfirmation = null;
            lock (_lock)
            {
                if (!VerifierReady()) return null;
                try
                {
                    var attempt = new WaypointEvidence.Attempt(_evidence, start, action);
                    transcript = _secondary.Decode(speech, rate, attempt);
                    var strong = attempt.Match(map.NamedWaypoints);
                    if (strong == null) needsConfirmation = attempt.Match(map.NamedWaypoints, corroborating: true);
                    return strong;
                }
                catch (Exception) { DisableVerifier(); return null; }
            }
        }

        private OfflineRecognizer AlternateDecoder(string language, bool spoken)
        {
            CloseVerifier();
            if (_alternateVerifier != null && _alternateVerifierLang == language && _alternateSpoken == spoken)
                return _alternateVerifier;
            _alternateVerifier?.Dispose();
            _alternateVerifier = null;
            _alternateVerifier = CreateRecognizer(language, spoken);
            _alternateVerifierLang = language;
            _alternateSpoken = spoken;
            return _alternateVerifier;
        }

        internal string DecodeEnglishWaypoint(float[] samples, int sampleRate)
        {
            lock (_lock)
            {
                // The settings or scene might have changed since the first pass.
                if (_recognizer == null || _warmedModel != OfflineFile.SenseVoice) return "";
                if (_warmedLanguage != "en" && TryEnglish(samples, sampleRate, out var text)) return text;
                var decoder = _warmedLanguage == "en" && _keepSpokenWords ? _recognizer : AlternateDecoder("en", true);
                using var stream = decoder.CreateStream();
                stream.AcceptWaveform(sampleRate, samples);
                decoder.Decode(stream);
                return stream.Result?.Text?.Trim() ?? "";
            }
        }

        internal string DecodePcm(float[] samples, int sampleRate, string language, string alternateLanguage, bool keepSpokenWords, string model)
            => DecodePcm(samples, sampleRate, language, alternateLanguage, keepSpokenWords, model, out _, out _);

        internal string DecodePcm(float[] samples, int sampleRate, string language, string alternateLanguage, bool keepSpokenWords,
            string model, out string[] tokens, out float[] timestamps)
        {
            string text;
            lock (_lock)
            {
                EnsureWarmed(language, keepSpokenWords, model);
                string target = string.IsNullOrEmpty(alternateLanguage) ? _warmedLanguage : MapSenseVoiceLanguage(alternateLanguage);
                if (target == "en" && target != _warmedLanguage && TryEnglish(samples, sampleRate, out text))
                {
                    // Cross-language retries only parse text; they cannot initiate a second audio replay.
                    tokens = null;
                    timestamps = null;
                    if (string.IsNullOrWhiteSpace(text)) throw new VoiceException("未听到完整口令，请重说");
                    return text;
                }
                var decoder = target == _warmedLanguage ? _recognizer : AlternateDecoder(target, _keepSpokenWords);
                using var stream = decoder.CreateStream();
                stream.AcceptWaveform(sampleRate, samples);
                decoder.Decode(stream);
                var result = stream.Result;
                text = (result?.Text ?? "").Trim();
                tokens = result?.Tokens;
                timestamps = result?.Timestamps;
            }

            if (string.IsNullOrWhiteSpace(text))
                throw new VoiceException("未听到完整口令，请重说");

            _inferenceVerified = true;
            return text;
        }

        public Task DownloadModelAsync(Action<float, string> onProgress, CancellationToken ct, string model = OfflineFile.SenseVoice, bool verifyOnly = false)
        {
            return Task.Run(() =>
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

                string installedDir = ResolveNativeRidDirectory();
                if (installedDir == null || !OfflineFile.ForRuntime(GetCurrentRid()).All(f => f.Matches(Path.Combine(installedDir, f.Name))))
                {
                    if (verifyOnly) throw new InvalidDataException("Runtime");
                    string rid = GetCurrentRid();
                    string destRidDir = Path.Combine(NativeDirectory, rid);
                    Directory.CreateDirectory(NativeDirectory);
                    string tempZip = Path.Combine(NativeDirectory, $"runtime-{rid}-{Guid.NewGuid():N}.zip");
                    try
                    {
                        onProgress?.Invoke(0.01f, $"正在下载离线推理引擎 ({rid})...");
                        DownloadFromCandidates(BuildRuntimeCandidateUrls(rid), tempZip,
                            (received, total) =>
                            {
                                float p = total > 0 ? 0.01f + 0.07f * ((float)received / total) : 0.04f;
                                string mb = (received / (1024.0 * 1024.0)).ToString("F1");
                                string totalMb = total > 0 ? (total / (1024.0 * 1024.0)).ToString("F1") : "8.5";
                                onProgress?.Invoke(p, $"正在下载离线推理引擎 ({rid})... {mb} / {totalMb} MB");
                            }, ct, downloaded => ExtractNativeRuntimeArchive(downloaded, rid, destRidDir));

                        onProgress?.Invoke(0.085f, $"正在解压离线推理引擎 ({rid})...");

                    }
                    finally
                    {
                        if (File.Exists(tempZip))
                            try { File.Delete(tempZip); } catch { }
                    }

                    if (!IsNativeRuntimeInstalled())
                        throw new VoiceException($"离线推理引擎 ({rid}) 安装校验失败");
                }

                var files = OfflineFile.ForModel(model);
                long size = files.Sum(f => f.Length);
                long done = 0;
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    string path = ModelPath(model, file.Name);
                    if (!file.Matches(path))
                    {
                        if (verifyOnly) throw new InvalidDataException(file.Name);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        IReadOnlyList<string> urls;
                        if (model == OfflineFile.Whisper)
                        {
                            string asset = "/csukuangfj/sherpa-onnx-whisper-tiny/resolve/main/" + file.Name;
                            urls = new[] { "https://hf-mirror.com" + asset, "https://huggingface.co" + asset };
                        }
                        else urls = file == OfflineFile.Tokens ? BuildTokensCandidateUrls() : BuildModelCandidateUrls();
                        DownloadFromCandidates(urls, path, (received, _) =>
                            onProgress?.Invoke(.09f + .89f * (done + Math.Min(received, file.Length)) / size, file.Name), ct, file.Verify);
                    }
                    done += file.Length;
                }

                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke(.99f, model);
                string language = PreferredLanguage;
                bool chinese = !language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
                byte[] sample = EmbeddedAssemblyLoader.GetSampleWavBytes(null, chinese, guide: true);
                TranscribeWav(sample, language, enableDenoise: false, keepSpokenWords: true, model: model);
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke(1f, model);
            }, ct);
        }

        public static int ExtractNativeRuntimeArchive(string archivePath, string rid, string destRidDir)
        {
            var files = OfflineFile.ForRuntime(rid);
            Directory.CreateDirectory(destRidDir);
            string stage = Directory.CreateDirectory(Path.Combine(destRidDir, ".install-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                using var archive = new ZipArchive(File.OpenRead(archivePath), ZipArchiveMode.Read);
                foreach (var file in files)
                {
                    string nativePath = $"runtimes/{rid}/native/{file.Name}";
                    string addonPath = $"MiniAirwaysVoiceMod_Offline/native/{rid}/{file.Name}";
                    var entry = archive.GetEntry(nativePath) ?? archive.GetEntry(addonPath);
                    if (entry == null) throw new InvalidDataException("离线包缺少 " + file.Name);
                    string path = Path.Combine(stage, file.Name);
                    using (var input = entry.Open())
                    using (var output = File.Create(path)) input.CopyTo(output);
                    file.Verify(path);
                }
                foreach (var file in files)
                {
                    string path = Path.Combine(stage, file.Name);
                    string dest = Path.Combine(destRidDir, file.Name);
                    if (File.Exists(dest)) File.Replace(path, dest, null);
                    else File.Move(path, dest);
                }
                return files.Length;
            }
            finally { Directory.Delete(stage, true); }
        }

        private void PreloadNativeLibraries()
        {
            if (_nativePreloaded) return;
            string dir = ResolveNativeRidDirectory() ?? throw new VoiceException("缺少离线引擎");
            foreach (var file in OfflineFile.ForRuntime(GetCurrentRid()))
            {
                string path = Path.GetFullPath(Path.Combine(dir, file.Name));
                file.Verify(path);
                IntPtr handle;
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    handle = MacDlOpen(path, 2 | 8);
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    handle = LoadLibraryW(path);
                else
                {
                    try { handle = LinuxDlOpen2(path, 2 | 0x100); }
                    catch (DllNotFoundException) { handle = LinuxDlOpen(path, 2 | 0x100); }
                }
                if (handle == IntPtr.Zero) throw new VoiceException("本机无法加载 " + file.Name + " (" + GetCurrentRid() + ")");
                if (file.Name == "onnxruntime.dll" || file.Name == "libonnxruntime.dylib" || file.Name == "libonnxruntime.so")
                    _ortLibrary = handle;
            }
            _nativePreloaded = true;
        }

        public static void DownloadFromCandidates(IReadOnlyList<string> urls, string destPath, Action<long, long> progress, CancellationToken ct, Action<string> verify = null)
        {
            Exception lastError = null;
            foreach (string url in urls)
            {
                if (string.IsNullOrWhiteSpace(url)) continue;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    DownloadFile(url, destPath, progress, ct, verify);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            if (lastError != null)
                throw lastError;
            throw new InvalidOperationException("未配置有效下载源。");
        }

        private static void DownloadFile(string url, string destPath, Action<long, long> progress, CancellationToken ct, Action<string> verify = null)
        {
            string partPath = destPath + ".part." + Guid.NewGuid().ToString("N");
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.AllowAutoRedirect = true;
                req.Timeout = 20000;
                req.ReadWriteTimeout = 20000;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    long total = resp.ContentLength;
                    long received = 0;
                    byte[] buf = new byte[65536];
                    int read;
                    while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        fs.Write(buf, 0, read);
                        received += read;
                        progress?.Invoke(received, total);
                    }
                }

                ct.ThrowIfCancellationRequested();
                verify?.Invoke(partPath);
                if (File.Exists(destPath))
                    File.Replace(partPath, destPath, null);
                else
                    File.Move(partPath, destPath);
            }
            finally
            {
                if (File.Exists(partPath))
                    try { File.Delete(partPath); } catch { }
            }
        }

        internal static void DecodeWavPcm16(byte[] wav, out int sampleRate, out float[] samples)
        {
            using var ms = new MemoryStream(wav);
            using var br = new BinaryReader(ms);
            br.ReadBytes(12);
            sampleRate = 16000;
            short bitsPerSample = 16, channels = 1;
            byte[] pcmData = null;

            while (ms.Position + 8 <= ms.Length)
            {
                string chunkId = new string(br.ReadChars(4));
                int chunkSize = br.ReadInt32();
                if (chunkSize < 0 || ms.Position + chunkSize > ms.Length) break;

                if (chunkId == "fmt ")
                {
                    br.ReadInt16();
                    channels = br.ReadInt16();
                    sampleRate = br.ReadInt32();
                    br.ReadInt32();
                    br.ReadInt16();
                    bitsPerSample = br.ReadInt16();
                    if (chunkSize > 16) br.ReadBytes(chunkSize - 16);
                }
                else if (chunkId == "data")
                {
                    pcmData = br.ReadBytes(chunkSize);
                    break;
                }
                else
                {
                    br.ReadBytes(chunkSize);
                }
            }

            if (pcmData == null || bitsPerSample != 16 || channels < 1)
            {
                samples = Array.Empty<float>();
                return;
            }

            int frames = pcmData.Length / (2 * channels);
            samples = new float[frames];
            for (int frame = 0, offset = 0; frame < frames; frame++)
            {
                int sum = 0;
                for (int ch = 0; ch < channels; ch++, offset += 2)
                    sum += (short)(pcmData[offset] | pcmData[offset + 1] << 8);
                samples[frame] = sum / (32768f * channels);
            }
        }

        private static byte[] EncodeWavPcm16Bytes(float[] samples, int sampleRate)
        {
            int dataBytes = samples.Length * 2;
            using var ms = new MemoryStream(44 + dataBytes);
            using var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataBytes);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            bw.Write(dataBytes);
            for (int i = 0; i < samples.Length; i++)
            {
                float clamped = Math.Max(-1f, Math.Min(1f, samples[i]));
                bw.Write((short)Math.Round(clamped * 32767f));
            }
            return ms.ToArray();
        }
    }
}
