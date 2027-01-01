using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using MiniAirwaysVoiceMod.Grammar;

namespace MiniAirwaysVoiceMod.Core
{
    // Secondary verification only. The main recognizer and Whisper remain on
    // sherpa-onnx. Use the ORT library already verified and loaded by that path.
    // The small subset below follows the stable OrtApi v14 table (one pointer
    // per field, onnxruntime_c_api.h); kept in sync by the ABI audit in QA.
    internal sealed class SenseVoiceOnnx : IDisposable
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr library, string name);
        [DllImport("libSystem.dylib", EntryPoint = "dlsym")]
        static extern IntPtr MacSymbol(IntPtr library, string name);
        [DllImport("libdl.so.2", EntryPoint = "dlsym")]
        static extern IntPtr LinuxSymbol2(IntPtr library, string name);
        [DllImport("libdl.so", EntryPoint = "dlsym")]
        static extern IntPtr LinuxSymbol(IntPtr library, string name);

        static IntPtr Api(IntPtr library)
        {
            if (library == IntPtr.Zero) throw new InvalidOperationException("Missing verified ORT library");
            const string entry = "OrtGetApiBase";
            IntPtr symbol;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) symbol = GetProcAddress(library, entry);
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) symbol = MacSymbol(library, entry);
            else
            {
                try { symbol = LinuxSymbol2(library, entry); }
                catch (DllNotFoundException) { symbol = LinuxSymbol(library, entry); }
            }
            if (symbol == IntPtr.Zero) throw new EntryPointNotFoundException(entry);
            var apiBase = Marshal.GetDelegateForFunctionPointer<GetBase>(symbol)();
            if (apiBase == IntPtr.Zero) throw new InvalidOperationException("Missing ORT API base");
            var ptr = Marshal.GetDelegateForFunctionPointer<GetApi>(Marshal.ReadIntPtr(apiBase))(14);
            if (ptr == IntPtr.Zero) throw new NotSupportedException("ORT API v14 is unavailable");
            return ptr;
        }

        // Default platform calling convention is ORT_API_CALL (stdcall on
        // Windows). Native size_t parameters use UIntPtr, including on x86.
        delegate IntPtr GetBase();
        delegate IntPtr GetApi(uint version);
        delegate IntPtr CreateEnv(int level, string logId, out IntPtr env);
        delegate IntPtr CreateSession(IntPtr env, byte[] path, IntPtr options, out IntPtr session);
        delegate IntPtr Create(out IntPtr result);
        delegate IntPtr SetOption(IntPtr options, int value);
        delegate IntPtr Config(IntPtr options, string key, string value);
        delegate IntPtr Output(IntPtr obj, out IntPtr result);
        delegate IntPtr Metadata(IntPtr metadata, IntPtr allocator, string key, out IntPtr value);
        delegate IntPtr Free(IntPtr allocator, IntPtr data);
        delegate IntPtr Tensor(IntPtr allocator, long[] dims, UIntPtr rank, int type, out IntPtr value);
        delegate IntPtr GetSize(IntPtr info, out UIntPtr size);
        delegate IntPtr GetTypeId(IntPtr info, out int type);
        delegate IntPtr Run(IntPtr session, IntPtr options, IntPtr[] names, IntPtr[] inputs, UIntPtr count,
            ref IntPtr name, UIntPtr outputCount, ref IntPtr result);
        delegate void Release(IntPtr obj);

        readonly IntPtr api;
        IntPtr session, env, allocator, outputName;
        readonly IntPtr[] names = new IntPtr[4];
        readonly SenseVoiceFeatures features;
        internal readonly string[] Tokens;
        readonly float[] frame;
        readonly int english, chinese, raw;
        T Fn<T>(int index) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(api, index * IntPtr.Size));

        void Check(IntPtr status)
        {
            if (status == IntPtr.Zero) return;
            Fn<Release>(93)(status);
            // Do not log native error messages: some include local paths.
            throw new InvalidOperationException("SenseVoice verifier unavailable");
        }

        internal SenseVoiceOnnx(IntPtr library, string modelPath, string tokensPath)
        {
            api = Api(library);
            IntPtr options = IntPtr.Zero, metadata = IntPtr.Zero;
            try
            {
                Check(Fn<CreateEnv>(3)(3, "VoiceFix", out env));
                Check(Fn<Create>(10)(out options));
                Check(Fn<SetOption>(24)(options, Math.Min(4, Math.Max(1, Environment.ProcessorCount / 2))));
                Check(Fn<Config>(130)(options, "session.intra_op.allow_spinning", "0"));
                var encoding = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? Encoding.Unicode : Encoding.UTF8;
                Check(Fn<CreateSession>(7)(env, encoding.GetBytes(modelPath + "\0"), options, out session));
                Check(Fn<Create>(78)(out allocator));
                Check(Fn<Output>(111)(session, out metadata));
                string Read(string key)
                {
                    Check(Fn<Metadata>(116)(metadata, allocator, key, out var p));
                    if (p == IntPtr.Zero) throw new InvalidDataException("Missing SenseVoice metadata");
                    try { return Marshal.PtrToStringAnsi(p); }
                    finally { Check(Fn<Free>(76)(allocator, p)); }
                }
                float[] Floats(string key) => Read(key).Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                if (Read("model_type") != "sense_voice_ctc" || Read("lfr_window_size") != "7" ||
                    Read("lfr_window_shift") != "6" || Read("normalize_samples") != "0")
                    throw new InvalidDataException("Unsupported SenseVoice feature format");
                english = int.Parse(Read("lang_en"), CultureInfo.InvariantCulture);
                chinese = int.Parse(Read("lang_zh"), CultureInfo.InvariantCulture);
                raw = int.Parse(Read("without_itn"), CultureInfo.InvariantCulture);
                features = new SenseVoiceFeatures(Floats("neg_mean"), Floats("inv_stddev"));
                Tokens = File.ReadAllLines(tokensPath, Encoding.UTF8);
                if (Tokens.Length != int.Parse(Read("vocab_size"), CultureInfo.InvariantCulture))
                    throw new InvalidDataException("Bad SenseVoice vocabulary");
                for (int i = 0; i < Tokens.Length; i++)
                {
                    int sep = Tokens[i].LastIndexOf(' ');
                    if (sep < 0 || int.Parse(Tokens[i].Substring(sep + 1), CultureInfo.InvariantCulture) != i)
                        throw new InvalidDataException("Bad SenseVoice token order");
                    Tokens[i] = Tokens[i].Substring(0, sep).Replace('▁', ' ');
                }
                frame = new float[Tokens.Length];
                string[] keys = { "x", "x_length", "language", "text_norm" };
                for (int i = 0; i < keys.Length; i++) names[i] = Marshal.StringToHGlobalAnsi(keys[i]);
                outputName = Marshal.StringToHGlobalAnsi("logits");
            }
            catch { Dispose(); throw; }
            finally
            {
                if (metadata != IntPtr.Zero) Fn<Release>(118)(metadata);
                if (options != IntPtr.Zero) Fn<Release>(100)(options);
            }
        }

        // Caller serializes use with the recognizer lock. The frame array is
        // reused, so a scorer must consume it before returning from its callback.
        internal string Decode(float[] samples, int rate, WaypointEvidence.Attempt attempt = null,
            bool alternateLanguageToken = false, Action<int, float[], int> observe = null)
        {
            var x = features.Extract(samples, rate);
            int n = x.Length / SenseVoiceFeatures.Dimensions;
            var input = new IntPtr[4];
            IntPtr output = IntPtr.Zero, info = IntPtr.Zero;
            try
            {
                var tensor = Fn<Tensor>(48);
                var data = Fn<Output>(51);
                Check(tensor(allocator, new long[] { 1, n, SenseVoiceFeatures.Dimensions }, (UIntPtr)3, 1, out input[0]));
                Check(data(input[0], out var dst));
                Marshal.Copy(x, 0, dst, x.Length);
                int[] values = { n, alternateLanguageToken ? chinese : english, raw };
                for (int i = 1; i <= 3; i++)
                {
                    Check(tensor(allocator, new long[] { 1 }, (UIntPtr)1, 6, out input[i]));
                    Check(data(input[i], out dst));
                    Marshal.WriteInt32(dst, values[i - 1]);
                }
                Check(Fn<Run>(9)(session, IntPtr.Zero, names, input, (UIntPtr)4, ref outputName, (UIntPtr)1, ref output));
                Check(Fn<Output>(65)(output, out info));
                Check(Fn<GetSize>(64)(info, out var count));
                Check(Fn<GetTypeId>(60)(info, out int type));
                // Four tags precede the speech frames (language, emotion,
                // event and inverse text normalization).
                if (type != 1 || count.ToUInt64() != (ulong)(n + 4) * (ulong)Tokens.Length)
                    throw new InvalidDataException("Unexpected SenseVoice output");
                Check(data(output, out var src));
                var text = new StringBuilder();
                int prev = 0;
                for (int i = 0; i < n; i++)
                {
                    Marshal.Copy(IntPtr.Add(src, checked((i + 4) * frame.Length * sizeof(float))), frame, 0, frame.Length);
                    int max = 0;
                    for (int j = 1; j < frame.Length; j++) if (frame[j] > frame[max]) max = j;
                    if (max != 0 && max != prev) text.Append(Tokens[max]);
                    prev = max;
                    attempt?.Observe(i, frame, max);
                    observe?.Invoke(i, frame, max);
                }
                // The best unconstrained transcript and aligned boundaries are
                // now known. Reuse the same inference output for the short tail.
                if (attempt != null)
                {
                    for (int i = attempt.BeginScoring(); i < n; i++)
                    {
                        Marshal.Copy(IntPtr.Add(src, checked((i + 4) * frame.Length * sizeof(float))), frame, 0, frame.Length);
                        attempt.Step(i, frame);
                    }
                }
                return text.ToString().Trim();
            }
            finally
            {
                if (info != IntPtr.Zero) Fn<Release>(99)(info);
                var release = Fn<Release>(96);
                if (output != IntPtr.Zero) release(output);
                foreach (IntPtr p in input) if (p != IntPtr.Zero) release(p);
            }
        }

        public void Dispose()
        {
            if (session != IntPtr.Zero) { Fn<Release>(95)(session); session = IntPtr.Zero; }
            if (env != IntPtr.Zero) { Fn<Release>(92)(env); env = IntPtr.Zero; }
            for (int i = 0; i < names.Length; i++)
                if (names[i] != IntPtr.Zero) { Marshal.FreeHGlobal(names[i]); names[i] = IntPtr.Zero; }
            if (outputName != IntPtr.Zero) { Marshal.FreeHGlobal(outputName); outputName = IntPtr.Zero; }
        }
    }
}
