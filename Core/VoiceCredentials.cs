using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MiniAirwaysVoiceMod.Core
{
    public static class VoiceCredentials
    {
        private static readonly MacKeychain MacStore = new MacKeychain("MiniAirwaysVoiceMod");
        private const string ServiceFolder = "MiniAirwaysVoiceMod";
        private const string EnvPrefix = "MINIAIRWAYS_VOICEMOD_";
        private static readonly byte[] UnixMagic = { (byte)'M', (byte)'A', (byte)'V', (byte)'1' };
        private static readonly byte[] UnixKdfSalt = Encoding.UTF8.GetBytes("MiniAirwaysVoiceMod.UnixVault.Salt.v1");

        private static readonly Regex ModelRegex = new Regex(@"^[A-Za-z0-9_.:/@+-]{1,180}$", RegexOptions.Compiled);
        private static readonly Regex GeminiModelRegex = new Regex(@"^[\w.-]+$", RegexOptions.Compiled);

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string szDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            ref DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            ref DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
        private static extern int UnixChmod(string pathname, int mode);

        private static readonly object StoreLock = new object();

        internal sealed class ProviderSettings
        {
            [JsonProperty("key")] public string Key { get; set; } = "";
            [JsonProperty("keyBase")] public string KeyBase { get; set; } = "";
            [JsonProperty("base")] public string BaseUrl { get; set; } = "";
            [JsonProperty("model")] public string Model { get; set; }
            [JsonProperty("mode")] public string Mode { get; set; } = "auto";
            [JsonProperty("fallback")] public string Fallback { get; set; } = "";

            [JsonProperty("streamingEndpoint", NullValueHandling = NullValueHandling.Ignore)]
            internal string StreamingEndpoint { get; set; }

            [JsonProperty("legacyProtocol", NullValueHandling = NullValueHandling.Ignore)]
            internal string LegacyProtocol { get; set; }

            internal bool HasCustomSettings => !string.IsNullOrEmpty(BaseUrl) || !string.IsNullOrEmpty(Model) ||
                !string.IsNullOrEmpty(Key) || !string.IsNullOrEmpty(Fallback) || Mode != "auto";

            internal string Endpoint(ProviderPreset preset) =>
                (string.IsNullOrWhiteSpace(BaseUrl) ? preset.BaseUrl ?? "" : BaseUrl).Trim().TrimEnd('/');

            internal string BoundKey(ProviderPreset preset) =>
                string.Equals(KeyBase, Endpoint(preset), StringComparison.Ordinal) ? Key ?? "" : "";

            internal VoiceProfile Profile(ProviderPreset preset)
            {
                // Keep the native wire format of migrated non-compatible servers
                // only on the same endpoint. Editing the address selects normal custom routing.
                if (preset.Code == ProviderCatalog.Custom && (LegacyProtocol == "gemini" || LegacyProtocol == "dashscope") &&
                    Endpoint(preset) == ProviderCatalog.GetPreset(LegacyProtocol).BaseUrl)
                    return Validate(LegacyProtocol, BoundKey(preset), BaseUrl, Model, Mode, Fallback);
                var profile = Validate(preset.Code, BoundKey(preset), BaseUrl, Model, Mode, Fallback);
                profile.PreferStreaming = preset.Code == ProviderCatalog.Custom && StreamingEndpoint == profile.BaseUrl;
                return profile;
            }
        }

        internal sealed class Settings
        {
            [JsonProperty("active")] public string Active { get; set; } = "local";
            [JsonProperty("online")] public string Online { get; set; } = ProviderCatalog.Custom;
            [JsonProperty("profiles")] public Dictionary<string, ProviderSettings> Profiles { get; set; } = new Dictionary<string, ProviderSettings>();

            [JsonProperty("previousCustom", NullValueHandling = NullValueHandling.Ignore)]
            internal ProviderSettings PreviousCustom { get; set; }

            internal void MergeCustomProfiles()
            {
                if (Profiles.TryGetValue(ProviderCatalog.LegacyStreaming, out var streaming) && streaming != null)
                {
                    Profiles.TryGetValue(ProviderCatalog.Custom, out var plain);
                    streaming.StreamingEndpoint = streaming.Endpoint(ProviderCatalog.GetPreset(ProviderCatalog.Custom));
                    bool useStreaming = plain == null || Active == ProviderCatalog.LegacyStreaming ||
                        (Active != ProviderCatalog.Custom && Online == ProviderCatalog.LegacyStreaming) ||
                        !plain.HasCustomSettings;
                    Profiles[ProviderCatalog.Custom] = useStreaming ? streaming : plain;
                    var previous = useStreaming ? plain : streaming;
                    PreviousCustom = previous?.HasCustomSettings == true ? previous : null;
                }
                Profiles.Remove(ProviderCatalog.LegacyStreaming);
                Active = ProviderCatalog.CanonicalCode(Active);
                Online = ProviderCatalog.CanonicalCode(Online);
                string previousCode = Active == "local" ? Online : Active;
                // Never merge credentials across endpoints or replace a player's custom record.
                // Retain the original profile in the encrypted store for older installations.
                if (previousCode != ProviderCatalog.Custom && previousCode != "local" &&
                    Profiles.TryGetValue(previousCode, out var saved) && saved?.HasCustomSettings == true &&
                    (!Profiles.TryGetValue(ProviderCatalog.Custom, out var current) || current?.HasCustomSettings != true))
                {
                    var source = ProviderCatalog.GetPreset(previousCode);
                    Profiles[ProviderCatalog.Custom] = new ProviderSettings
                    {
                        BaseUrl = saved.Endpoint(source), Model = saved.Model ?? source.DefaultModel,
                        Mode = saved.Mode, Fallback = saved.Fallback, Key = saved.Key, KeyBase = saved.KeyBase,
                        LegacyProtocol = previousCode == "gemini" || previousCode == "dashscope" ? previousCode : null
                    };
                }
                Online = ProviderCatalog.Custom;
                if (Active != "local") Active = Online;
            }

            // Keep both configurations from older installs intact. Re-entering the
            // other endpoint (or its model on the same endpoint) restores that whole record.
            internal bool TryRestoreCustom(ProviderPreset preset, string value, bool address)
            {
                if (preset.Code != ProviderCatalog.Custom || PreviousCustom == null) return false;
                var current = For(preset.Code);
                string other = PreviousCustom.Endpoint(preset), here = current.Endpoint(preset);
                bool matches = address ? other != here && other == value
                    : other == here && PreviousCustom.Model == value && current.Model != value;
                if (!matches) return false;
                Profiles[preset.Code] = PreviousCustom;
                PreviousCustom = current;
                return true;
            }

            internal ProviderSettings For(string code)
            {
                if (!Profiles.TryGetValue(code, out var settings) || settings == null)
                    Profiles[code] = settings = new ProviderSettings();
                return settings;
            }

            internal void Select(string code)
            {
                Active = ProviderCatalog.CanonicalCode(code);
                if (Active != "local") Online = Active;
            }
        }

        public static string GetConfigDirectory()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, ServiceFolder);
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrEmpty(home)) home = Environment.GetEnvironmentVariable("HOME") ?? ".";
                return Path.Combine(home, "Library", "Application Support", ServiceFolder);
            }

            string xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
                return Path.Combine(xdg, ServiceFolder);

            string unixHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(unixHome)) unixHome = Environment.GetEnvironmentVariable("HOME") ?? ".";
            return Path.Combine(unixHome, ".config", ServiceFolder);
        }

        public static string AccountFilePath => Path.Combine(GetConfigDirectory(), "account.bin");

        public static (string url, bool isLoopback) ValidateBaseUrl(string value)
        {
            value = (value ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(value) || value.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '\\' }) >= 0)
                throw new ArgumentException("请填写完整的服务基础地址，不含空格或反斜杠。");

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
                throw new ArgumentException("服务基础地址格式无效。");

            if (string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("请填写完整的服务基础地址，不含账号、查询参数或片段。");

            bool isLoopback = string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
            if (!isLoopback && IPAddress.TryParse(uri.Host, out var ip))
                isLoopback = IPAddress.IsLoopback(ip);

            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) &&
                !(string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) && isLoopback))
                throw new ArgumentException("云端服务请使用 HTTPS；本机回环地址可以使用 HTTP。");

            return (value, isLoopback);
        }

        public static VoiceProfile Validate(string provider, string key, string baseUrl = null, string model = null, string mode = "auto", string fallback = "")
        {
            if (!ProviderCatalog.TryGetPreset(provider, out var preset) || !ProviderCatalog.ValidModes.Contains(mode ?? ""))
                throw new ArgumentException("请选择服务商和识别方式。");

            if (preset.Protocol == "local")
            {
                return new VoiceProfile
                {
                    Provider = provider,
                    Key = "",
                    BaseUrl = "",
                    Model = model == OfflineFile.Whisper ? OfflineFile.Whisper : preset.DefaultModel,
                    Mode = "asr",
                    FallbackModel = ""
                };
            }

            string rawBase = string.IsNullOrWhiteSpace(baseUrl) ? preset.BaseUrl : baseUrl;
            var (endpoint, isLoopback) = ValidateBaseUrl(rawBase);

            string resolvedModel = ValidateModel(preset, model, fallback);
            string resolvedFallback = (fallback ?? "").Trim();
            string resolvedKey = ValidateKey(key);
            if (string.IsNullOrEmpty(resolvedKey) && !isLoopback)
                throw new ArgumentException("远程服务需要填写对应的 API Key。");

            return new VoiceProfile
            {
                Provider = preset.Code,
                PreferStreaming = provider == ProviderCatalog.LegacyStreaming,
                Key = resolvedKey,
                BaseUrl = endpoint,
                Model = resolvedModel,
                Mode = mode,
                FallbackModel = resolvedFallback
            };
        }

        internal static string ValidateModel(ProviderPreset preset, string model, string fallback = "")
        {
            string resolvedModel = (model == null ? preset.DefaultModel : model).Trim();
            string resolvedFallback = (fallback ?? "").Trim();

            if (string.IsNullOrEmpty(resolvedModel) || !ModelRegex.IsMatch(resolvedModel) ||
                (!string.IsNullOrEmpty(resolvedFallback) && !ModelRegex.IsMatch(resolvedFallback)))
                throw new ArgumentException("请填写服务商提供的有效模型 ID。");

            if (preset.Protocol == "gemini" && !GeminiModelRegex.IsMatch(resolvedModel))
                throw new ArgumentException("Gemini 模型 ID 请使用模型简称。");

            if (ProviderCatalog.IsKnownTextOnlyModel(resolvedModel))
                throw new ArgumentException($"所填模型「{resolvedModel}」是纯文本聊天模型，不支持听取语音！请改填语音识别/音频模型（如 FunAudioLLM/SenseVoiceSmall、whisper-large-v3-turbo、qwen3-omni-flash）。");

            return resolvedModel;
        }

        internal static string ValidateKey(string key)
        {
            string resolvedKey = (key ?? "").Trim();
            foreach (char c in resolvedKey)
            {
                if (c < 33 || c > 126)
                    throw new ArgumentException("API Key 包含非法字符。");
            }

            return resolvedKey;
        }

        // One active profile only. A saved edit, a forgotten account or leaving
        // voice mode detaches the whole scope, including any in-flight reader.
        // Public settings reads stay uncached and never expose this snapshot.
        private sealed class ProfileScope { internal VoiceProfile Current; }
        private static ProfileScope scope;
        internal static void OpenSession() => System.Threading.Interlocked.Exchange(ref scope, new ProfileScope());
        internal static void CloseSession() => System.Threading.Interlocked.Exchange(ref scope, null);

        internal static void InvalidateSession()
        {
            var previous = System.Threading.Volatile.Read(ref scope);
            if (previous != null)
                System.Threading.Interlocked.CompareExchange(ref scope, new ProfileScope(), previous);
        }

        internal static bool TryReadSessionProfile(out VoiceProfile profile)
        {
            var active = System.Threading.Volatile.Read(ref scope);
            if (active == null) return TryReadProfile(out profile);
            lock (active)
            {
                profile = active.Current;
                if (profile == null && !TryReadProfile(out profile)) return false;
                if (active != System.Threading.Volatile.Read(ref scope))
                {
                    profile = null;
                    return false;
                }
                active.Current = profile;
                return true;
            }
        }

        public static bool TryReadProfile(out VoiceProfile profile)
        {
            profile = null;
            try
            {
                profile = ReadProfile();
                return profile != null;
            }
            catch
            {
                return false;
            }
        }

        public static VoiceProfile ReadProfile()
        {
            string envProvider = Environment.GetEnvironmentVariable(EnvPrefix + "PROVIDER");
            if (!string.IsNullOrWhiteSpace(envProvider))
            {
                return Validate(
                    envProvider.Trim(),
                    Environment.GetEnvironmentVariable(EnvPrefix + "KEY") ?? "",
                    Environment.GetEnvironmentVariable(EnvPrefix + "BASE"),
                    Environment.GetEnvironmentVariable(EnvPrefix + "MODEL"),
                    Environment.GetEnvironmentVariable(EnvPrefix + "MODE") ?? "auto",
                    Environment.GetEnvironmentVariable(EnvPrefix + "FALLBACK") ?? ""
                );
            }

            lock (StoreLock)
            {
                var settings = ReadSettingsCore();
                if (settings == null && !LocalSenseVoiceRecognizer.Instance.IsOfflineReady())
                    throw new FileNotFoundException("未配置语音服务。", AccountFilePath);
                settings ??= new Settings();
                return settings.For(settings.Active).Profile(ProviderCatalog.GetPreset(settings.Active));
            }
        }

        internal static Settings LoadSettings()
        {
            lock (StoreLock) return ReadSettingsCore() ?? new Settings();
        }

        internal static Settings UpdateSettings(Action<Settings> change)
        {
            lock (StoreLock)
            {
                var settings = ReadSettingsCore(forWrite: true) ?? new Settings();
                change(settings);
                try { WriteSettings(settings); }
                finally { InvalidateSession(); }
                return settings;
            }
        }

        private static Settings ReadSettingsCore(bool forWrite = false)
        {
            bool mac = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
            if (mac)
            {
                byte[] stored = null;
                try { stored = MacStore.Read(); }
                catch (IOException) when (!forWrite && (File.Exists(AccountFilePath) || LocalSenseVoiceRecognizer.Instance.IsOfflineReady())) { }
                if (stored != null)
                {
                    try { return DecodeSettings(stored); }
                    finally { Array.Clear(stored, 0, stored.Length); }
                }
            }
            string path = AccountFilePath;
            if (!File.Exists(path)) return null;

            byte[] encrypted = File.ReadAllBytes(path);
            byte[] plain = UnprotectBytes(encrypted);
            // Reading a legacy profile is side-effect free. The next explicit
            // settings edit still migrates it via WriteSettings and verifies the copy.
            try { return DecodeSettings(plain); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private static void SaveMacProfile(byte[] plain)
        {
            MacStore.Write(plain);
            var copy = MacStore.Read();
            try
            {
                if (copy == null || !System.Linq.Enumerable.SequenceEqual(copy, plain))
                    throw new IOException("钥匙串写入验证失败");
                if (File.Exists(AccountFilePath)) File.Delete(AccountFilePath);
            }
            finally { if (copy != null) Array.Clear(copy, 0, copy.Length); }
        }

        internal static Settings DecodeSettings(byte[] plain)
        {
            var json = JObject.Parse(Encoding.UTF8.GetString(plain));
            if (json["profiles"] != null)
            {
                var settings = json.ToObject<Settings>();
                if (settings?.Profiles == null || !ProviderCatalog.TryGetPreset(settings.Active, out _) ||
                    !ProviderCatalog.TryGetPreset(settings.Online, out var online) || online.Protocol == "local")
                    throw new InvalidDataException("凭据文件损坏。");
                settings.MergeCustomProfiles();
                return settings;
            }

            // Read the original single-provider format without changing it until the next edit.
            string code = (string)json["provider"];
            if (code == null || !ProviderCatalog.TryGetPreset(code, out var preset))
                throw new InvalidDataException("凭据文件损坏。");
            var legacy = json.ToObject<ProviderSettings>();
            legacy.KeyBase = legacy.Endpoint(preset);
            var migrated = new Settings();
            migrated.Select(code);
            if (code == ProviderCatalog.LegacyStreaming) legacy.StreamingEndpoint = legacy.KeyBase;
            migrated.Profiles[preset.Code] = legacy;
            migrated.MergeCustomProfiles();
            return migrated;
        }

        public static VoiceProfile SaveProfile(string provider, string key, string baseUrl, string model, string mode, string fallback)
        {
            VoiceProfile profile = null;
            UpdateSettings(settings =>
            {
                var preset = ProviderCatalog.GetPreset(provider);
                var entry = settings.For(preset.Code);
                entry.BaseUrl = baseUrl;
                profile = Validate(provider, string.IsNullOrWhiteSpace(key) ? entry.BoundKey(preset) : key, baseUrl, model, mode, fallback);
                if (profile.PreferStreaming) entry.StreamingEndpoint = profile.BaseUrl;
                else profile.PreferStreaming = preset.Code == ProviderCatalog.Custom && entry.StreamingEndpoint == profile.BaseUrl;
                entry.Model = profile.Model;
                entry.BaseUrl = entry.KeyBase = profile.BaseUrl;
                entry.Key = profile.Key;
                entry.Mode = profile.Mode;
                entry.Fallback = profile.FallbackModel;
                settings.Select(provider);
            });
            return profile;
        }

        private static void WriteSettings(Settings settings)
        {
            byte[] plain = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(settings));
            byte[] encrypted;
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    SaveMacProfile(plain);
                    return;
                }
                encrypted = ProtectBytes(plain);
            }
            finally { Array.Clear(plain, 0, plain.Length); }

            string path = AccountFilePath;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    try { UnixChmod(dir, 0x1C0); } catch { } // 0700
                }
            }

            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(tmp, encrypted);
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    try { UnixChmod(tmp, 0x180); } catch { } // 0600

                if (File.Exists(path))
                    File.Replace(tmp, path, null);
                else
                    File.Move(tmp, path);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }

        public static void ForgetProfile()
        {
            lock (StoreLock)
            {
                InvalidateSession();
                string path = AccountFilePath;
                if (File.Exists(path)) File.Delete(path);
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) MacStore.Delete();
            }
        }

        public static byte[] ProtectBytes(byte[] plain)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return DpapiTransform(plain, encrypt: true);
            return ProtectUnixAes(plain);
        }

        public static byte[] UnprotectBytes(byte[] blob)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !HasUnixMagic(blob))
                return DpapiTransform(blob, encrypt: false);
            return UnprotectUnixAes(blob);
        }

        public static byte[] TestCrossPlatformAesRoundtrip(byte[] plain, bool tamperCiphertext = false)
        {
            byte[] encrypted = ProtectUnixAes(plain);
            if (tamperCiphertext && encrypted.Length > 25)
                encrypted[25] ^= 0xFF;
            return UnprotectUnixAes(encrypted);
        }

        private static bool HasUnixMagic(byte[] blob)
        {
            return blob != null && blob.Length >= 4 &&
                   blob[0] == UnixMagic[0] && blob[1] == UnixMagic[1] &&
                   blob[2] == UnixMagic[2] && blob[3] == UnixMagic[3];
        }

        private static void DeriveUnixKeys(out byte[] encKey, out byte[] macKey)
        {
            string seed = $"{Environment.UserName}@{Environment.MachineName}|MiniAirwaysVoiceMod.v1";
            using var kdf = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(seed), UnixKdfSalt, 10000);
            encKey = kdf.GetBytes(32);
            macKey = kdf.GetBytes(32);
        }

        private static byte[] ProtectUnixAes(byte[] plain)
        {
            DeriveUnixKeys(out byte[] encKey, out byte[] macKey);
            byte[] iv;
            byte[] cipher;
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.GenerateIV();
                iv = aes.IV;
                using var enc = aes.CreateEncryptor();
                cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
            }

            // Format: MAV1 (4) + IV (16) + Cipher (N) + HMAC-SHA256 (32)
            byte[] body = new byte[4 + iv.Length + cipher.Length];
            Buffer.BlockCopy(UnixMagic, 0, body, 0, 4);
            Buffer.BlockCopy(iv, 0, body, 4, iv.Length);
            Buffer.BlockCopy(cipher, 0, body, 4 + iv.Length, cipher.Length);

            using var hmac = new HMACSHA256(macKey);
            byte[] tag = hmac.ComputeHash(body);
            byte[] result = new byte[body.Length + tag.Length];
            Buffer.BlockCopy(body, 0, result, 0, body.Length);
            Buffer.BlockCopy(tag, 0, result, body.Length, tag.Length);
            return result;
        }

        private static byte[] UnprotectUnixAes(byte[] blob)
        {
            if (blob == null || blob.Length < 4 + 16 + 16 + 32 || !HasUnixMagic(blob))
                throw new IOException("Invalid encrypted credential format.");

            DeriveUnixKeys(out byte[] encKey, out byte[] macKey);
            int bodyLen = blob.Length - 32;
            byte[] expectedTag;
            using (var hmac = new HMACSHA256(macKey))
                expectedTag = hmac.ComputeHash(blob, 0, bodyLen);

            int diff = 0;
            for (int i = 0; i < 32; i++)
                diff |= expectedTag[i] ^ blob[bodyLen + i];
            if (diff != 0)
                throw new CryptographicException("Credential integrity check failed.");

            byte[] iv = new byte[16];
            Buffer.BlockCopy(blob, 4, iv, 0, 16);
            int cipherLen = bodyLen - 20;

            using var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = encKey;
            aes.IV = iv;
            using var dec = aes.CreateDecryptor();
            return dec.TransformFinalBlock(blob, 20, cipherLen);
        }

        private static byte[] DpapiTransform(byte[] input, bool encrypt)
        {
            var inBlob = new DataBlob();
            var outBlob = new DataBlob();
            inBlob.cbData = input.Length;
            inBlob.pbData = Marshal.AllocHGlobal(input.Length);
            try
            {
                Marshal.Copy(input, 0, inBlob.pbData, input.Length);
                bool ok = encrypt
                    ? CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref outBlob)
                    : CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref outBlob);

                if (!ok)
                    throw new IOException("Windows DPAPI credential protection failed (error " + Marshal.GetLastWin32Error() + ")");

                byte[] result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero)
                    Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero)
                    LocalFree(outBlob.pbData);
            }
        }
    }
}
