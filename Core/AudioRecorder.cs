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
        internal bool ProtectEdges { get; private set; }
        internal const int PaddingMs = 240;
        private long _earliestFrame;
        private int _preRoll, _heldFrames, _tailChecked, _quietTail;
        private float _releasedAt;
        private float _lowRms, _highRms;
        private bool _protectTake;
        private float[] _window;
        public bool HasFrames => _framesRead > 0;
        internal bool InputActive => _input?.Active == true;

        internal void SetPreventClipping(bool enabled)
        {
            SetKeepInputOpen(enabled);
            if (enabled) SetEdgeProtection(true);
        }

        public void SetKeepInputOpen(bool enabled)
        {
            KeepInputOpen = enabled;
            if (!enabled) SetEdgeProtection(false);
            if (!enabled && !_isRecording) CloseInput();
        }

        internal void SetEdgeProtection(bool enabled)
        {
            ProtectEdges = enabled && KeepInputOpen;
            if (!ProtectEdges)
            {
                _protectTake = false;
                _preRoll = 0;
                FlushTail();
            }
            // Prime only on an explicit opt-in with permission already granted.
            // A first cold press still works when the input is not ready yet.
            else if (_input == null && !_isRecording && MicrophoneAccess.Check() == MicPermission.Authorized &&
                     StartCapture(null, out _))
                Stop(false);
            else if (!_isRecording) ForgetContext();
        }

        internal void ForgetContext()
        {
            if (_input == null) return;
            try
            {
                _earliestFrame = _input.Cursor;
                if (_earliestFrame < 0) CloseInput();
            }
            catch (Exception) { CloseInput(); }
        }

        public void CloseInput()
        {
            var input = _input;
            _input = null;
            _meterSamples = null;
            _window = null;
            _earliestFrame = 0;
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
            private readonly int heldStart, heldFrames;
            private readonly string quiet = TooQuiet, silent = SilentInput;
            internal readonly int Rate;

            internal Take(float[] data, int channels, int rate)
                : this(data, channels, rate, 0, data.Length / channels) { }

            internal Take(float[] data, int channels, int rate, int heldStart, int heldFrames)
            {
                this.data = data;
                this.channels = channels;
                this.heldStart = heldStart;
                this.heldFrames = heldFrames;
                Rate = rate;
            }

            internal float[] Prepare(out float peak, out string error)
            {
                var speech = AudioSignalProcessor.TrimRecordedSpeech(data, channels, Rate, heldStart, heldFrames);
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

        internal bool StartPttCapture(bool offline, Action<Take, string> onCompleted, out string error)
        {
            FlushTail();
            var previous = _input;
            if (!StartCapture(onCompleted, out error)) return false;
            _protectTake = offline && ProtectEdges && _looping;
            if (_protectTake && previous == _input)
                _preRoll = (int)Math.Min(_input.SampleRate * PaddingMs / 1000, Math.Max(0, _startFrame - _earliestFrame));
            return true;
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
                // The press itself is always the origin for the meter and saved samples.
                long start = _looping ? _input.Cursor : 0;
                if (reusing && start < 0)
                {
                    // A missing cursor on an existing ring must never include idle audio.
                    CloseInput();
                    error = UI.VoiceModLocalization.TrKey("RecDisconnected");
                    return false;
                }
                _startFrame = Math.Max(0, start);
                _preRoll = _heldFrames = _tailChecked = _quietTail = 0;
                _lowRms = float.MaxValue;
                _highRms = 0;
                _protectTake = false;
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
                if (!_input.Active && (!_isRecording || _heldFrames > 0 || HasFrames || elapsed >= 5f))
                {
                    FinishWithError(NoSignal);
                    return;
                }
                if (!_isRecording) return;
                pos = ElapsedFrames(_input.Cursor);
                if (_heldFrames > 0)
                {
                    if (pos < _heldFrames + _tailChecked) FinishWithError(NoSignal);
                    else if (TailComplete(pos)) Stop(true);
                    return;
                }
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
            if (_protectTake && delta >= _input.SampleRate / 100)
            {
                _lowRms = Math.Min(_lowRms, rms);
                _highRms = Math.Max(_highRms, rms);
            }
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

        // Check the two most recent 20 ms windows. A natural release after
        // silence is synchronous. Stop as soon as the live syllable ends.
        private bool Voiced(int start, int count)
        {
            int length = count * _input.Channels;
            if (_window == null || _window.Length != length) _window = new float[length];
            if (!_input.Copy(_window, _startFrame + start)) throw new IOException();
            int channel = AudioSignalProcessor.LoudestChannel(_window, _input.Channels, out float rms);
            if (rms < .04f && _highRms > 2 * rms &&
                AudioSignalProcessor.OnlyLowHum(_window, channel, _input.Channels, _input.SampleRate, rms, count))
                return false;
            // A steady input hiss above the absolute gate should not force
            // the full tail. Only raise the gate after observing clear contrast.
            float floor = _highRms > _lowRms * 3 ? Math.Min(.012f, _lowRms * 2) : 0;
            return rms >= Math.Max(floor, AudioSignalProcessor.QuietSpeechRms);
        }

        internal void ReleasePtt()
        {
            if (!_isRecording || _heldFrames > 0) return;
            if (_protectTake && _input != null)
            {
                try
                {
                    int held = ElapsedFrames(_input.Cursor);
                    int window = Math.Max(1, _input.SampleRate / 50);
                    _releasedAt = Time.realtimeSinceStartup;
                    if (_input.Active && held > 0 && held >= _framesRead && _releasedAt - _startedAt < MaxSeconds)
                    {
                        // Pin the exact key-up cursor before checking the tail.
                        // A device callback can arrive during either copy.
                        _heldFrames = held;
                        if (held >= window * 6 &&
                            (Voiced(held - window, window) || Voiced(held - 2 * window, window)))
                        {
                            CurrentLevel01 = 0;
                            return;
                        }
                        _protectTake = false;
                    }
                }
                catch (Exception) { FinishWithError(NoSignal); return; }
            }
            Stop(true);
        }

        private bool TailComplete(int pos)
        {
            int window = Math.Max(1, _input.SampleRate / 50);
            int limit = _input.SampleRate * PaddingMs / 1000;
            while (_tailChecked + window <= Math.Min(limit, pos - _heldFrames))
            {
                _quietTail = Voiced(_heldFrames + _tailChecked, window) ? 0 : _quietTail + 1;
                _tailChecked += window;
                // A fricative can straddle key-up and dip below the gate
                // for the first 40 ms. One more window separates it from a
                // completed word. An already quiet release still costs zero.
                if (_quietTail >= 2 && _tailChecked >= 3 * window) return true;
            }
            return pos - _heldFrames >= limit || Time.realtimeSinceStartup - _releasedAt >= PaddingMs / 1000f;
        }

        internal void FlushTail()
        {
            if (_heldFrames > 0) Stop(true);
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
            int held = _heldFrames;
            _heldFrames = 0;
            string error = null;
            try
            {
                if (deliverResult && _input != null)
                {
                    channels = _input.Channels;
                    frequency = _input.SampleRate;
                    if (held == 0 && Time.realtimeSinceStartup - _startedAt >= MaxSeconds)
                        error = TimeoutMessage();
                    else if (_input.Active)
                    {
                        int frames = ElapsedFrames(_input.Cursor);
                        if (held > 0)
                        {
                            int extra = !_protectTake ? 0 : _quietTail >= 2 ? _tailChecked : frequency * PaddingMs / 1000;
                            frames = Math.Min(frames, held + extra);
                        }
                        else held = frames;
                        if (frames >= Math.Max(_framesRead, held) && frames > 0 && channels > 0)
                        {
                            data = new float[(frames + _preRoll) * channels];
                            if (!_input.Copy(data, _startFrame - _preRoll))
                                error = UI.VoiceModLocalization.TrKey("RecReadFailed");
                        }
                        else if (_framesRead > 0 || held > 0)
                            error = NoSignal;
                    }
                    else if (held > 0 || _framesRead > 0 || Time.realtimeSinceStartup - _startedAt >= 5f)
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
                else ForgetContext();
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
            cb(new Take(data, channels, frequency, _preRoll, held), null);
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
            private int _lastPosition;
            private long _base;
            public long Cursor
            {
                get
                {
                    int position = Microphone.GetPosition(_device);
                    if (position < 0) return -1;
                    if (position < _lastPosition) _base += Capacity;
                    _lastPosition = position;
                    return _base + position;
                }
            }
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
