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

        public static float[] TrimRecordedSpeech(float[] data, int channels, int frequency)
        {
            if (channels < 1 || frequency < 1 || data.Length < channels) return null;
            int channel = channels == 1 ? 0 : LoudestChannel(data, channels, out _);
            int frames = data.Length / channels;
            int window = Math.Max(1, frequency / 50);
            float[] levels = new float[(frames + window - 1) / window];
            for (int n = 0; n < levels.Length; n++)
            {
                int start = n * window;
                levels[n] = ChannelRms(data, start * channels + channel, Math.Min(window, frames - start), channels);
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
            first = Math.Max(0, first - margin);
            end = Math.Min(frames, end + margin);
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
