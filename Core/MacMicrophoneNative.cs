using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MiniAirwaysVoiceMod.Core
{
    internal static class MacMicrophoneNative
    {
        const string LibSystem = "/usr/lib/libSystem.B.dylib";
        const string LibraryName = "libMiniAirwaysMicrophone.dylib";
        [DllImport(LibSystem)] static extern IntPtr mkdtemp([In, Out] byte[] template);
        [DllImport(LibSystem)] static extern IntPtr dlopen(string path, int mode);
        [DllImport(LibSystem)] static extern IntPtr dlsym(IntPtr library, string symbol);
        [DllImport(LibSystem)] static extern IntPtr dlerror();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int Query(int request);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate IntPtr Open([MarshalAs(UnmanagedType.LPStr)] string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int IsOpen(IntPtr input);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate long Position(IntPtr input);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int ReadFrames(IntPtr input, long start, [Out] float[] frames, int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void Close(IntPtr input);
        static readonly Lazy<IntPtr> library = new Lazy<IntPtr>(Load);
        static readonly Lazy<Query> query = new Lazy<Query>(() => Symbol<Query>("MAVoiceMicrophoneAccess"));

        static IntPtr Load()
        {
            // mkdtemp creates a private 0700 directory even if TMPDIR is shared.
            var template = System.Text.Encoding.UTF8.GetBytes(Path.Combine(Path.GetTempPath(), "ma-voice-XXXXXX") + "\0");
            if (mkdtemp(template) == IntPtr.Zero) throw new IOException("Cannot create a private directory for the microphone bridge.");
            var dir = System.Text.Encoding.UTF8.GetString(template, 0, template.Length - 1);
            var path = Path.Combine(dir, LibraryName);
            try
            {
                using (var stream = typeof(MacMicrophoneNative).Assembly.GetManifestResourceStream("MiniAirwaysVoiceMod.Embedded." + LibraryName))
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    (stream ?? throw new FileNotFoundException(LibraryName)).CopyTo(file);
                // Retain the mapping for the process lifetime (including outstanding OS callbacks).
                var handle = dlopen(path, 2 /* RTLD_NOW */ | 4 /* RTLD_LOCAL */);
                if (handle == IntPtr.Zero) throw new DllNotFoundException(Marshal.PtrToStringAnsi(dlerror()));
                return handle;
            }
            finally
            {
                File.Delete(path);
                Directory.Delete(dir);
            }
        }

        static T Symbol<T>(string name) where T : Delegate
        {
            var ptr = dlsym(library.Value, name);
            if (ptr == IntPtr.Zero) throw new EntryPointNotFoundException(name);
            return Marshal.GetDelegateForFunctionPointer<T>(ptr);
        }

        internal static MicPermission Read(bool request) => (MicPermission)query.Value(request ? 1 : 0);

        internal static MicrophoneInput OpenInput(string device)
        {
            var handle = Capture.OpenDevice(device);
            return handle == IntPtr.Zero ? null : new Capture(handle);
        }

        private sealed class Capture : MicrophoneInput
        {
            internal static readonly Open OpenDevice = Symbol<Open>("MAVoiceInputOpen");
            private static readonly IsOpen IsDeviceOpen = Symbol<IsOpen>("MAVoiceInputIsOpen");
            private static readonly Position GetPosition = Symbol<Position>("MAVoiceInputPosition");
            private static readonly ReadFrames CopyFrames = Symbol<ReadFrames>("MAVoiceInputRead");
            private static readonly Close CloseDevice = Symbol<Close>("MAVoiceInputClose");
            private IntPtr handle;

            internal Capture(IntPtr device) => handle = device;
            public int Channels => 1;
            public int SampleRate => AudioRecorder.SampleRate;
            public int Capacity => SampleRate * (AudioRecorder.MaxSeconds + 1);
            public long Cursor => GetPosition(handle);
            public bool Active => IsDeviceOpen(handle) != 0;
            public bool Copy(float[] samples, long start) => CopyFrames(handle, start, samples, samples.Length) != 0;

            public void Dispose()
            {
                if (handle == IntPtr.Zero) return;
                CloseDevice(handle);
                handle = IntPtr.Zero;
            }
        }
    }
}
