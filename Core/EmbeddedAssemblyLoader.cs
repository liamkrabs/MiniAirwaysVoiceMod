using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace MiniAirwaysVoiceMod.Core
{
    /// <summary>
    /// Resolves managed dependencies and embedded assets inside MiniAirwaysVoiceMod.dll
    /// so the plugin can be distributed as a single-file BepInEx DLL.
    /// </summary>
    public static class EmbeddedAssemblyLoader
    {
        private const string SampleResourceName = "MiniAirwaysVoiceMod.Embedded.radio-check-zh.wav";
        private const string GtcrnResourceName = "MiniAirwaysVoiceMod.Embedded.gtcrn_simple.onnx.gz";

        private static readonly Dictionary<string, string> ResourceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "TinyPinyin", "MiniAirwaysVoiceMod.Embedded.TinyPinyin.dll" },
            { "sherpa-onnx", "MiniAirwaysVoiceMod.Embedded.sherpa-onnx.dll" }
        };

        private static readonly object SyncRoot = new object();
        private static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private static bool _registered;

        public static void Register()
        {
            lock (SyncRoot)
            {
                if (_registered) return;
                AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
                _registered = true;
            }
        }

        public static byte[] GetSampleWavBytes(string fallbackPath = null, bool chinese = true, bool guide = false)
        {
            Assembly asm = typeof(EmbeddedAssemblyLoader).Assembly;
            string resource = !chinese ? "MiniAirwaysVoiceMod.Guide.en-0.wav" : guide ? "MiniAirwaysVoiceMod.Guide.zh-0.wav" : SampleResourceName;
            using (Stream s = asm.GetManifestResourceStream(resource))
            {
                if (s != null)
                {
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }

            if (!string.IsNullOrEmpty(fallbackPath) && File.Exists(fallbackPath))
                return File.ReadAllBytes(fallbackPath);

            throw new FileNotFoundException("找不到内置或外部示例音频文件 radio-check-zh.wav。", SampleResourceName);
        }

        public static bool EnsureGtcrnModelExtracted(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath))
                return false;

            try
            {
                var existing = new FileInfo(targetPath);
                if (existing.Exists && existing.Length > 500000)
                    return true;
            }
            catch { }

            Assembly asm = typeof(EmbeddedAssemblyLoader).Assembly;
            using (Stream rawStream = asm.GetManifestResourceStream(GtcrnResourceName))
            {
                if (rawStream == null)
                    return false;

                string dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string partPath = targetPath + ".part." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var gz = new GZipStream(rawStream, CompressionMode.Decompress))
                    using (var outFs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        gz.CopyTo(outFs);
                    }

                    if (File.Exists(targetPath))
                        File.Replace(partPath, targetPath, null);
                    else
                        File.Move(partPath, targetPath);

                    return new FileInfo(targetPath).Length > 500000;
                }
                finally
                {
                    if (File.Exists(partPath))
                        try { File.Delete(partPath); } catch { }
                }
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            if (string.IsNullOrEmpty(args?.Name))
                return null;

            string simpleName;
            try
            {
                simpleName = new AssemblyName(args.Name).Name;
            }
            catch
            {
                int comma = args.Name.IndexOf(',');
                simpleName = comma > 0 ? args.Name.Substring(0, comma) : args.Name;
            }

            if (string.IsNullOrEmpty(simpleName) || !ResourceMap.TryGetValue(simpleName, out string resourceName))
                return null;

            lock (SyncRoot)
            {
                if (Loaded.TryGetValue(simpleName, out Assembly cached))
                    return cached;

                Assembly self = typeof(EmbeddedAssemblyLoader).Assembly;
                using (Stream stream = self.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                        return null;

                    byte[] bytes = new byte[stream.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = stream.Read(bytes, offset, bytes.Length - offset);
                        if (read <= 0) break;
                        offset += read;
                    }

                    Assembly loaded = Assembly.Load(bytes);
                    Loaded[simpleName] = loaded;
                    return loaded;
                }
            }
        }
    }
}
