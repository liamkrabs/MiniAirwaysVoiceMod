using System;

namespace MiniAirwaysVoiceMod.Core
{
    /// <summary>
    /// Pure C# speech signal conditioning: DC offset removal and noise-gated, gain-capped
    /// peak normalization to improve low-volume microphone accuracy without amplifying silence hiss.
    /// </summary>
    public static class AudioSignalProcessor
    {
        public const float NoiseGatePeak = 0.03f;
        public const float TargetPeak = 0.85f;
        public const float MaxGain = 7.0f;

        // Use signal variation rather than DC offset. Multi-input interfaces may
        // carry speech on one channel only, or carry opposite-polarity channels.
        public static float ChannelRms(float[] data, int offset, int frames, int stride)
        {
            if (frames == 0) return 0;
            double sum = 0, squares = 0;
            for (int i = 0; i < frames; i++)
            {
                double v = data[offset + i * stride];
                sum += v;
                squares += v * v;
            }
            double mean = sum / frames;
            return (float)Math.Sqrt(Math.Max(0, squares / frames - mean * mean));
        }

        public static int LoudestChannel(float[] data, int channels, out float level)
        {
            int selected = 0;
            level = 0;
            for (int c = 0; c < channels; c++)
            {
                float rms = ChannelRms(data, c, data.Length / channels, channels);
                if (rms > level)
                {
                    selected = c;
                    level = rms;
                }
            }
            return selected;
        }

        internal const float QuietSpeechRms = 0.003f;

        // Distinguish low steady hum from a live syllable when deciding
        // whether to wait at key-up. For a sinusoid, RMS(first difference)
        // / RMS(signal) is about 2*pi*f/sampleRate. A small amount of high
        // frequency speech raises this ratio. Never filter the stored audio.
        internal static bool OnlyLowHum(float[] data, int offset, int channels, int rate, float rms, int frames)
        {
            if (rms < QuietSpeechRms || rate < 8000) return false;
            double bound = 2 * Math.PI * 65 * rms / rate;
            double limit = bound * bound * (frames - 1), power = 0;
            for (int i = offset + channels; i < offset + frames * channels; i += channels)
            {
                double delta = data[i] - data[i - channels];
                power += delta * delta;
                if (power > limit) return false;
            }
            return frames > 1;
        }

        public static float[] TrimRecordedSpeech(float[] data, int channels, int frequency)
            => TrimRecordedSpeech(data, channels, frequency, 0, channels > 0 ? data.Length / channels : 0);

        // Only speech inside the key-down interval can qualify a command or
        // select the input channel. Optional padding is context for that speech.
        internal static float[] TrimRecordedSpeech(float[] data, int channels, int frequency, int heldStart, int frames)
        {
            if (channels < 1 || frequency < 1 || frames <= 0 || heldStart < 0 ||
                heldStart > data.Length / channels - frames) return null;
            int channel = 0;
            float loudest = 0;
            for (int c = 0; channels > 1 && c < channels; c++)
            {
                float rms = ChannelRms(data, heldStart * channels + c, frames, channels);
                if (rms > loudest) { loudest = rms; channel = c; }
            }
            int window = Math.Max(1, frequency / 50);
            float[] levels = new float[(frames + window - 1) / window];
            for (int n = 0; n < levels.Length; n++)
            {
                int start = n * window;
                levels[n] = ChannelRms(data, (heldStart + start) * channels + channel, Math.Min(window, frames - start), channels);
            }

            var sorted = (float[])levels.Clone();
            Array.Sort(sorted);
            float threshold = Math.Min(0.012f, Math.Max(QuietSpeechRms, sorted[sorted.Length / 5] * 2));
            int first = -1, end = 0, voicedFrames = 0;
            for (int n = 0; n < levels.Length; n++)
            {
                if (levels[n] < threshold) continue;
                if (first < 0) first = n * window;
                end = Math.Min(frames, (n + 1) * window);
                voicedFrames += end - n * window;
            }
            if (first < 0 || voicedFrames < frequency * 0.12f) return null;
            int margin = (int)(frequency * 0.18f);
            int edge = frequency * AudioRecorder.PaddingMs / 1000;
            // Do not reach across a quiet gap to pick up an earlier word.
            int before = heldStart;
            if (heldStart > 0 && first < window * 3)
            {
                int quiet = first;
                bool voicedPrefix = false;
                while (before >= window && quiet < window * 3)
                {
                    before -= window;
                    if (ChannelRms(data, before * channels + channel, window, channels) >= threshold)
                    {
                        voicedPrefix = true;
                        quiet = 0;
                    }
                    else quiet += window;
                }
                // Padding with silence alone shifts the model's feature frames
                // and can change a perfectly complete command.
                if (!voicedPrefix) before = heldStart;
            }
            // A larger margin is only meaningful when the recorder returned
            // connected speech beyond a key boundary. Preserve frame alignment
            // for ordinary complete utterances, including online recognition.
            first = Math.Max(before, heldStart + first - (before < heldStart ? edge : margin));
            end = Math.Min(data.Length / channels, heldStart + end +
                (heldStart + frames < data.Length / channels && frames - end <= window * 2 ? edge : margin));
            var mono = new float[end - first];
            for (int i = 0; i < mono.Length; i++)
                mono[i] = data[(first + i) * channels + channel];
            return mono;
        }

        public static float NormalizeSpeechInPlace(float[] samples, out float rawPeak01)
            => NormalizeSpeechInPlace(samples, out rawPeak01, false);

        public static float NormalizeSpeechInPlace(float[] samples, out float rawPeak01, bool detectedSpeech)
        {
            rawPeak01 = 0f;
            if (samples == null || samples.Length == 0)
                return 1f;

            double sum = 0.0;
            for (int i = 0; i < samples.Length; i++)
                sum += samples[i];
            float mean = (float)(sum / samples.Length);

            float peak = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float centered = samples[i] - mean;
                samples[i] = centered;
                float abs = Math.Abs(centered);
                if (abs > peak) peak = abs;
            }

            rawPeak01 = Math.Max(0f, Math.Min(1f, peak));
            if (peak <= 0f || (!detectedSpeech && peak < NoiseGatePeak) || peak >= TargetPeak)
            {
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = Math.Max(-1f, Math.Min(1f, samples[i]));
                return 1f;
            }

            float gain = Math.Min(MaxGain, TargetPeak / peak);
            for (int i = 0; i < samples.Length; i++)
            {
                float v = samples[i] * gain;
                samples[i] = Math.Max(-1f, Math.Min(1f, v));
            }
            return gain;
        }
    }
}
