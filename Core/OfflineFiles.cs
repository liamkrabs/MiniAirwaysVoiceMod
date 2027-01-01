using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MiniAirwaysVoiceMod.Core
{
    internal sealed class OfflineFile
    {
        internal readonly string Name;
        internal readonly long Length;
        private readonly string sha256;

        private OfflineFile(string name, long length, string sha256)
        {
            Name = name;
            Length = length;
            this.sha256 = sha256;
        }

        internal bool Present(string path) => File.Exists(path) && new FileInfo(path).Length == Length;

        internal bool Matches(string path)
        {
            if (!Present(path)) return false;
            using var stream = File.OpenRead(path);
            return string.Equals(BitConverter.ToString(FileDigest(stream)).Replace("-", ""),
                sha256, StringComparison.OrdinalIgnoreCase);
        }

        // Verify every byte on every load, including language changes. Mono's
        // managed implementation takes several seconds on the 239 MB model.
        const string BCrypt = "bcrypt.dll";
        [DllImport(BCrypt, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr provider, string algorithm, string implementation, uint flags);
        [DllImport(BCrypt)] static extern int BCryptCloseAlgorithmProvider(IntPtr provider, uint flags);
        [DllImport(BCrypt)] static extern int BCryptCreateHash(IntPtr provider, out IntPtr hash, IntPtr storage, uint storageSize, IntPtr secret, uint secretSize, uint flags);
        [DllImport(BCrypt)] static extern int BCryptHashData(IntPtr hash, [In] byte[] data, uint count, uint flags);
        [DllImport(BCrypt)] static extern int BCryptFinishHash(IntPtr hash, [Out] byte[] digest, uint count, uint flags);
        [DllImport(BCrypt)] static extern int BCryptDestroyHash(IntPtr hash);

        private static byte[] WindowsDigest(Stream stream)
        {
            if (BCryptOpenAlgorithmProvider(out var provider, "SHA256", null, 0) != 0) return null;
            try
            {
                if (BCryptCreateHash(provider, out var handle, IntPtr.Zero, 0, IntPtr.Zero, 0, 0) != 0) return null;
                try
                {
                    var buffer = new byte[128 * 1024];
                    int count;
                    while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                        if (BCryptHashData(handle, buffer, (uint)count, 0) != 0) return null;
                    var digest = new byte[32];
                    return BCryptFinishHash(handle, digest, (uint)digest.Length, 0) == 0 ? digest : null;
                }
                finally { BCryptDestroyHash(handle); }
            }
            finally { BCryptCloseAlgorithmProvider(provider, 0); }
        }

        // CommonDigest.h defines CC_SHA256_CTX as 2 + 8 + 16 uint32_t fields.
        const string CommonCrypto = "/usr/lib/system/libcommonCrypto.dylib";
        [DllImport(CommonCrypto)] static extern int CC_SHA256_Init([In, Out] uint[] context);
        [DllImport(CommonCrypto)] static extern int CC_SHA256_Update([In, Out] uint[] context, byte[] data, uint count);
        [DllImport(CommonCrypto)] static extern int CC_SHA256_Final([Out] byte[] digest, [In, Out] uint[] context);

        internal static byte[] FileDigest(Stream stream)
        {
            if (stream.CanSeek && (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ||
                                  RuntimeInformation.IsOSPlatform(OSPlatform.OSX)))
            {
                long start = stream.Position;
                try
                {
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        var digest = WindowsDigest(stream);
                        if (digest != null) return digest;
                    }
                    else
                    {
                        var state = new uint[26];
                        if (CC_SHA256_Init(state) == 1)
                        {
                            var buffer = new byte[128 * 1024];
                            int count;
                            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                                if (CC_SHA256_Update(state, buffer, (uint)count) != 1) break;
                            var digest = new byte[32];
                            if (count == 0 && CC_SHA256_Final(digest, state) == 1) return digest;
                        }
                    }
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (BadImageFormatException) { }
                // An unavailable native API cannot skip even part of a file.
                stream.Position = start;
            }
            using var hash = SHA256.Create();
            return hash.ComputeHash(stream);
        }

        internal void Verify(string path)
        {
            if (!Matches(path)) throw new InvalidDataException("离线文件校验失败 / Invalid offline file: " + Name);
        }

        internal static readonly OfflineFile Model = new OfflineFile("model.int8.onnx", 239233841, "c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51");
        internal static readonly OfflineFile Tokens = new OfflineFile("tokens.txt", 315894, "f449eb28dc567533d7fa59be34e2abca8784f771850c78a47fb731a31429a1dc");

        internal const string SenseVoice = "SenseVoiceSmall";
        internal const string Whisper = "Whisper Tiny";
        internal static readonly OfflineFile[] SenseVoiceFiles = { Tokens, Model };
        internal static readonly OfflineFile[] WhisperFiles =
        {
            new OfflineFile("tiny-tokens.txt", 816730, "b34b360dbb493e781e479794586d661700670d65564001f23024971d1f2fa126"),
            new OfflineFile("tiny-encoder.int8.onnx", 12937772, "d24fb083ae3b1041fc24e97971d60e280c9342201fbb67b0ab428a8b4a51a434"),
            new OfflineFile("tiny-decoder.int8.onnx", 89855401, "d2fece8dd42771f1df975c6c0445770d0c292bf7547c2cae04a6c0cc57540925")
        };
        internal static OfflineFile[] ForModel(string model) => model == Whisper ? WhisperFiles : SenseVoiceFiles;

        // Native assets from the published sherpa-onnx 2.0.3 runtime packages. Load ONNX first.
        private static readonly Dictionary<string, OfflineFile[]> Runtimes = new Dictionary<string, OfflineFile[]>
        {
            ["linux-arm64"] = new[]
            {
                new OfflineFile("libonnxruntime.so", 34606912, "cfc800d4438f15e8d9017521326776ca7117d8783cb847ccccc2fc61ac4d540f"),
                new OfflineFile("libsherpa-onnx-c-api.so", 5236496, "3aa964fa128df4a6cf23a48d03802c7f216c3ecdb6c27fe92b5f6c183dd0c3cc"),
            },
            ["linux-x64"] = new[]
            {
                new OfflineFile("libonnxruntime.so", 27026609, "4b3607aebd1784b26b6f9b20e4bd974c7ab8287043e4d095cb7d2cb40b5e566e"),
                new OfflineFile("libsherpa-onnx-c-api.so", 5801096, "641cea8ebc697d550212f781852d400a58295b51f4f55ee7854e84a82020fb4e"),
            },
            ["osx-arm64"] = new[]
            {
                new OfflineFile("libonnxruntime.dylib", 29006384, "b0613d0ae53199a83b05fa48e169211498e9d40d54beaa372068ebe5ec5b0929"),
                new OfflineFile("libsherpa-onnx-c-api.dylib", 4972856, "0a7562cab532282d3dda62d36fdb42b3fc472ac842b97a05e5f068d3fa8ee8fd"),
            },
            ["osx-x64"] = new[]
            {
                new OfflineFile("libonnxruntime.dylib", 32315856, "2bf27180c09e6fd3f407c9ab25205ebf1ff95f2d53bfa35e35409b5849e0ac70"),
                new OfflineFile("libsherpa-onnx-c-api.dylib", 5336384, "e00ef7d7a9a2cf267845a909f8511e4e44683448b55e0b33c2fff34a64382df6"),
            },
            ["win-arm64"] = new[]
            {
                new OfflineFile("onnxruntime.dll", 17635328, "968d081836cad9af537105f59e34d4997bca2ce6d78ff39d3e47660620e8a642"),
                new OfflineFile("sherpa-onnx-c-api.dll", 4767232, "c796501344d6586907cab3bbfa819eb2d2d1aebe3a55766fd6306826701982ab"),
            },
            ["win-x64"] = new[]
            {
                new OfflineFile("onnxruntime.dll", 17799168, "7f66f939a881baf4f46a2216496798edf4a1429878b646d12674aa62f27d8a25"),
                new OfflineFile("sherpa-onnx-c-api.dll", 4795392, "7e68a48e07aec932f19193e9a6e11edf3b7de6ee80b5275c61ae2e1a59df99f6"),
            },
            ["win-x86"] = new[]
            {
                new OfflineFile("onnxruntime.dll", 15285760, "f97ee62a7b275bd660d5247d8921755f7bc31cccf8f6c4675d1e185fde8440f9"),
                new OfflineFile("sherpa-onnx-c-api.dll", 4077568, "2208225bedfa773a5f8172b927acf5a73f5c853fb06ec720d33b8ff100bc1388"),
            },
        };

        internal static OfflineFile[] ForRuntime(string rid) => Runtimes.TryGetValue(rid, out var files)
            ? files : throw new PlatformNotSupportedException(rid);
    }
}
