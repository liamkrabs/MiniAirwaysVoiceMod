using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace MiniAirwaysVoiceMod.Core
{
    internal interface MicrophoneInput : IDisposable
    {
        int Channels { get; }
        int SampleRate { get; }
        int Capacity { get; }
        long Cursor { get; }
        bool Active { get; }
        bool Copy(float[] samples, long start);
    }

    public sealed class AudioRecorder
    {
        public const int SampleRate = 16000;
        public const int MaxSeconds = 15;
        private const float SilenceStopSeconds = 1.35f;
        private static string NoSignal => UI.VoiceModLocalization.TrKey("RecNoSignal");
        private static string SilentInput => UI.VoiceModLocalization.TrKey("RecSilentInput");
        private static string TooQuiet => UI.VoiceModLocalization.TrKey("RecTooQuiet");

        private MicrophoneInput _input;
        private string _activeDevice;
        private bool _isRecording;
        private float _startedAt;
        private float _lastVoiceAt;
        private int _voicedSamples;
        private bool _hasSignal;
        public bool StopAfterSilence { get; set; } = true;
        private long _startFrame;
        private int _framesRead;
        private bool _looping;
        public bool KeepInputOpen { get; private set; }
        public bool HasFrames => _framesRead > 0;
        internal bool InputActive => _input?.Active == true;
        public void SetKeepInputOpen(bool enabled)
        {
            KeepInputOpen = enabled;
            if (!enabled && !_isRecording) CloseInput();
        }

        public void CloseInput()
        {
            var input = _input;
            _input = null;
            _meterSamples = null;
            input?.Dispose();
        }

        private int ElapsedFrames(long cursor)
        {
            if (cursor < 0) return -1;
            long frames = cursor - _startFrame;
            if (_looping && frames < 0) frames += _input.Capacity;
            return frames >= 0 && frames <= _input.Capacity ? (int)frames : -1;
        }
        // A take owns its array. No worker ever reads Unity's AudioClip or a
        // native ring after release, even if a new press immediately follows.
        internal sealed class Take
        {
            private readonly float[] data;
            private readonly int channels;
            private readonly string quiet = TooQuiet, silent = SilentInput;
            internal readonly int Rate;

            internal Take(float[] data, int channels, int rate)
            {
                this.data = data;
                this.channels = channels;
                Rate = rate;
            }

            internal float[] Prepare(out float peak, out string error)
            {
                var speech = AudioSignalProcessor.TrimRecordedSpeech(data, channels, Rate);
                if (speech == null)
                {
                    peak = 0;
                    error = Array.Exists(data, sample => sample != 0) ? quiet : silent;
                    return null;
                }
                error = null;
                AudioSignalProcessor.NormalizeSpeechInPlace(speech, out peak, detectedSpeech: true);
                return speech;
            }
        }

        private Action<Take, string> _onCompleted;
        private float[] _meterSamples;

        public bool IsRecording => _isRecording;
        public float CurrentLevel01 { get; private set; }
        public float LastSpeechPeak01 { get; private set; }
        public float LastDurationSeconds { get; private set; }
        public string PreferredDevice { get; set; } = "";

        public static string[] GetDevices()
        {
            if (MicrophoneAccess.Check() != MicPermission.Authorized)
                return Array.Empty<string>();
            return Microphone.devices ?? Array.Empty<string>();
        }

        public string ResolveDevice()
        {
            // Unity uses an empty name to route to the default input.
            if (string.IsNullOrEmpty(PreferredDevice)) return "";
            return Array.IndexOf(GetDevices(), PreferredDevice) >= 0 ? PreferredDevice : null;
        }

        // The settings microphone test expects WAV and synchronous peak data.
        public bool Start(Action<byte[], string> onCompleted, out string error)
        {
            if (onCompleted == null) return StartCapture(null, out error);
            return StartCapture((take, failure) =>
            {
                if (take == null) { onCompleted(null, failure); return; }
                float[] speech = take.Prepare(out float peak, out string reason);
                if (speech == null) { onCompleted(null, reason); return; }
                LastSpeechPeak01 = peak;
                LastDurationSeconds = speech.Length / (float)take.Rate;
                onCompleted(EncodeWavPcm16(speech, take.Rate, 1), null);
            }, out error);
        }

        internal bool StartCapture(Action<Take, string> onCompleted, out string error)
        {
            error = null;
            if (_isRecording)
                Stop(deliverResult: false);

            var permission = MicrophoneAccess.Check(request: true);
            if (permission != MicPermission.Authorized)
            {
                CloseInput();
                string loc = UI.VoiceModLocalization.CurrentLocale;
                string msg = MicrophoneAccess.Message(permission, loc);
                error = loc == "ar" && UI.VoiceModLocalization.ShapeProvider != null
                    ? UI.VoiceModLocalization.ShapeProvider(msg, loc)
                    : msg;
                return false;
            }
            try
            {
                string dev = ResolveDevice();
                if (dev == null)
                {
                    CloseInput();
                    error = UI.VoiceModLocalization.TrKey("RecDisconnected");
                    return false;
                }
                if (_input != null && (_activeDevice != dev || !_looping || !_input.Active))
                    CloseInput();
                bool reusing = _input != null;
                if (_input == null)
                {
                    _activeDevice = dev;
                    _looping = KeepInputOpen;
                    _input = Application.platform == RuntimePlatform.OSXPlayer ? MacMicrophoneNative.OpenInput(dev) : UnityInput.Open(dev, _looping);
                    if (_input == null)
                    {
                        error = UI.VoiceModLocalization.TrKey("RecStartFailed");
                        return false;
                    }
                }
                // Begin at this press, never at the previous release. The buffer is longer than any allowed take.
                long start = _looping ? _input.Cursor : 0;
                if (reusing && start < 0)
                {
                    // A missing cursor on an existing ring must never include idle audio.
                    CloseInput();
                    error = UI.VoiceModLocalization.TrKey("RecDisconnected");
                    return false;
                }
                _startFrame = Math.Max(0, start);
                _isRecording = true;
                _startedAt = Time.realtimeSinceStartup;
                _lastVoiceAt = _startedAt;
                _voicedSamples = 0;
                _hasSignal = false;
                LastSpeechPeak01 = 0;
                LastDurationSeconds = 0;
                _framesRead = 0;
                CurrentLevel01 = 0f;
                _onCompleted = onCompleted;
                return true;
            }
            catch (Exception ex)
            {
                _isRecording = false;
                CloseInput();
                CurrentLevel01 = 0f;
                error = UI.VoiceModLocalization.TrKey("RecStartFailed") + ": " + ex.Message;
                return false;
            }
        }

        public void Tick()
        {
            if (_input == null) return;

            float elapsed = Time.realtimeSinceStartup - _startedAt;
            int pos;
            try
            {
                if (!_input.Active && (!_isRecording || HasFrames || elapsed >= 5f))
                {
                    FinishWithError(NoSignal);
                    return;
                }
                if (!_isRecording) return;
                pos = ElapsedFrames(_input.Cursor);
            }
            catch (Exception) { FinishWithError(NoSignal); return; }
            if (elapsed >= MaxSeconds)
            {
                FinishWithError(TimeoutMessage());
                return;
            }
            if (pos <= _framesRead)
            {
                if ((pos < _framesRead && HasFrames) || (_framesRead == 0 && elapsed >= 5f))
                    FinishWithError(NoSignal);
                return;
            }

            int delta = pos - _framesRead;
            int channels = _input.Channels;
            // Copy reads exactly buffer.Length, including on a wrapped device.
            int length = delta * channels;
            if (_meterSamples == null || _meterSamples.Length != length)
                _meterSamples = new float[length];
            float[] buf = _meterSamples;
            bool copied;
            try { copied = _input.Copy(buf, _startFrame + _framesRead); }
            catch (Exception) { copied = false; }
            if (!copied)
            {
                FinishWithError(UI.VoiceModLocalization.TrKey("RecReadFailed"));
                return;
            }
            AudioSignalProcessor.LoudestChannel(buf, channels, out float rms);
            _hasSignal |= rms > 0;
            if (!_hasSignal && elapsed >= 5f)
            {
                FinishWithError(SilentInput);
                return;
            }
            CurrentLevel01 = Mathf.Clamp01((20 * Mathf.Log10(Mathf.Max(rms, 0.0001f)) + 65) / 55);
            if (rms >= AudioSignalProcessor.QuietSpeechRms)
            {
                _voicedSamples += delta;
                _lastVoiceAt = Time.realtimeSinceStartup;
            }
            else if (StopAfterSilence && _voicedSamples >= _input.SampleRate * 0.12f &&
                     Time.realtimeSinceStartup - _lastVoiceAt >= SilenceStopSeconds)
            {
                _framesRead = pos;
                Stop(deliverResult: true);
                return;
            }

            _framesRead = pos;
        }

        public void Stop(bool deliverResult)
        {
            if (!_isRecording)
                return;

            _isRecording = false;
            CurrentLevel01 = 0f;
            var cb = _onCompleted;
            _onCompleted = null;

            float[] data = null;
            int channels = 0, frequency = 0;
            string error = null;
            try
            {
                if (deliverResult && _input != null)
                {
                    channels = _input.Channels;
                    frequency = _input.SampleRate;
                    if (Time.realtimeSinceStartup - _startedAt >= MaxSeconds)
                        error = TimeoutMessage();
                    else if (_input.Active)
                    {
                        int frames = ElapsedFrames(_input.Cursor);
                        if (frames >= _framesRead && frames > 0 && channels > 0)
                        {
                            data = new float[frames * channels];
                            if (!_input.Copy(data, _startFrame))
                                error = UI.VoiceModLocalization.TrKey("RecReadFailed");
                        }
                        else if (_framesRead > 0)
                            error = NoSignal;
                    }
                    else if (_framesRead > 0 || Time.realtimeSinceStartup - _startedAt >= 5f)
                        error = NoSignal;
                }
            }
            catch (Exception ex)
            {
                error = UI.VoiceModLocalization.TrKey("RecReadFailed") + ": " + ex.Message;
            }
            finally
            {
                if (!KeepInputOpen || !_looping || error != null) CloseInput();
            }
            if (!deliverResult || cb == null) return;
            if (error != null || data == null)
            {
                string noFrames = Time.realtimeSinceStartup - _startedAt < 2f
                    ? UI.VoiceModLocalization.TrKey("RecNotReady")
                    : NoSignal;
                cb(null, error ?? noFrames);
                return;
            }
            cb(new Take(data, channels, frequency), null);
        }

        private void FinishWithError(string message)
        {
            var cb = _onCompleted;
            Stop(deliverResult: false);
            CloseInput();
            cb?.Invoke(null, message);
        }

        private string TimeoutMessage()
        {
            if (!_hasSignal) return HasFrames ? SilentInput : NoSignal;
            if (_voicedSamples < _input.SampleRate * 0.12f) return TooQuiet;
            return UI.VoiceModLocalization.TrKey("RecTooLong");
        }

        private sealed class UnityInput : MicrophoneInput
        {
            private readonly string _device;
            private readonly AudioClip _clip;

            private UnityInput(string device, AudioClip clip) { _device = device; _clip = clip; }

            public static UnityInput Open(string device, bool loop)
            {
                Microphone.GetDeviceCaps(device, out int minHz, out int maxHz);
                int requestedHz = Math.Max(minHz, AudioRecorder.SampleRate);
                if (maxHz > 0) requestedHz = Math.Min(requestedHz, maxHz);
                var clip = Microphone.Start(device, loop, MaxSeconds + 1, requestedHz);
                return clip == null ? null : new UnityInput(device, clip);
            }

            public int Channels => _clip.channels;
            public int SampleRate => _clip.frequency;
            public int Capacity => _clip.samples;
            public long Cursor => Microphone.GetPosition(_device);
            public bool Active => Microphone.IsRecording(_device);
            public bool Copy(float[] samples, long start) => _clip.GetData(samples, (int)(start % Capacity));
            public void Dispose()
            {
                try { Microphone.End(_device); }
                catch (Exception) { }
                finally { UnityEngine.Object.Destroy(_clip); }
            }
        }

        public static byte[] EncodeWavPcm16(float[] samples, int sampleRate, int channels)
        {
            int dataBytes = samples.Length * 2;
            using var ms = new MemoryStream(44 + dataBytes);
            using var bw = new BinaryWriter(ms, Encoding.ASCII);

            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataBytes);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)channels);
            bw.Write(sampleRate);
            bw.Write(sampleRate * channels * 2);
            bw.Write((short)(channels * 2));
            bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataBytes);

            for (int i = 0; i < samples.Length; i++)
            {
                float clamped = Math.Max(-1f, Math.Min(1f, samples[i]));
                short pcm = (short)Math.Round(clamped * 32767f);
                bw.Write(pcm);
            }

            return ms.ToArray();
        }
    }
}
