using System;

namespace MiniAirwaysVoiceMod.Core
{
    // Input contract of the hash-checked SenseVoiceSmall model. The main
    // recognizer continues to use sherpa's audio frontend. Only the secondary
    // verifier uses these features, since sherpa's C API does not return logits.
    internal sealed class SenseVoiceFeatures
    {
        const int Rate = 16000, Width = 400, Hop = 160, Fft = 512, Bins = 80;
        const int Stack = 7, Stride = 6;
        internal const int Dimensions = Bins * Stack;
        internal const double SecondsPerFrame = Hop * Stride / (double)Rate;
        readonly float[] offset, scale;
        readonly float[] window = new float[Width], cosine = new float[Fft / 2], sine = new float[Fft / 2];
        readonly int[] reversed = new int[Fft];
        readonly int[] lower = new int[Fft / 2];
        readonly float[] fraction = new float[Fft / 2];

        internal SenseVoiceFeatures(float[] negMean, float[] invStddev)
        {
            if (negMean.Length != Dimensions || invStddev.Length != Dimensions)
                throw new ArgumentException("Unexpected SenseVoice feature dimensions");
            offset = negMean;
            scale = invStddev;
            for (int i = 0; i < Width; i++)
                window[i] = (float)(0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (Width - 1)));
            for (int i = 1; i < Fft; i++)
                reversed[i] = reversed[i >> 1] / 2 + (i & 1) * (Fft / 2);

            double Mel(double hz) => Math.Log(1 + hz / 700);
            double low = Mel(20), step = (Mel(Rate / 2) - low) / (Bins + 1);
            for (int i = 0; i < Fft / 2; i++)
            {
                cosine[i] = (float)Math.Cos(2 * Math.PI * i / Fft);
                sine[i] = (float)-Math.Sin(2 * Math.PI * i / Fft);
                double position = (Mel(i * (double)Rate / Fft) - low) / step - 1;
                lower[i] = (int)Math.Floor(position);
                fraction[i] = (float)(position - lower[i]);
            }
        }

        // Band-limited conversion for devices which ignore Unity's 16 kHz
        // request. Reuse a small polyphase table within this utterance.
        internal static float[] Resample(float[] data, int frequency)
        {
            if (frequency == Rate) return data;
            if (frequency < 8000 || frequency > 96000) throw new ArgumentOutOfRangeException(nameof(frequency));
            const int phases = 128;
            double ratio = frequency / (double)Rate;
            double cutoff = Math.Min(1, 1 / ratio) * 0.97;
            int radius = (int)Math.Ceiling(6 / cutoff);
            int taps = radius * 2;
            var table = new float[phases * taps];
            for (int k = 0; k < phases; k++)
            {
                double sum = 0;
                for (int j = 0; j < taps; j++)
                {
                    double x = j - radius + 1 - k / (double)phases;
                    double t = Math.PI * cutoff * x;
                    double value = (Math.Abs(t) < 1e-9 ? 1 : Math.Sin(t) / t) *
                                   (0.5 + 0.5 * Math.Cos(Math.PI * x / radius));
                    table[k * taps + j] = (float)value;
                    sum += value;
                }
                for (int j = 0; j < taps; j++) table[k * taps + j] /= (float)sum;
            }
            var result = new float[(int)Math.Round(data.Length / ratio)];
            for (int i = 0; i < result.Length; i++)
            {
                double x = i * ratio;
                int start = (int)x - radius + 1;
                int pos = (int)((x - (int)x) * phases) * taps;
                float sum = 0;
                for (int j = Math.Max(0, -start); j < Math.Min(taps, data.Length - start); j++)
                    sum += data[start + j] * table[pos + j];
                result[i] = sum;
            }
            return result;
        }

        internal float[] Extract(float[] pcm, int frequency)
        {
            var data = Resample(pcm, frequency);
            if (data.Length < Width) throw new ArgumentException("Audio too short");
            int count = 1 + (data.Length - Width) / Hop;
            var mel = new float[count * Bins];
            var real = new float[Fft];
            var imag = new float[Fft];
            for (int i = 0; i < count; i++)
            {
                Array.Clear(real, 0, Fft);
                Array.Clear(imag, 0, Fft);
                int start = i * Hop;
                double sum = 0;
                for (int j = 0; j < Width; j++) sum += data[start + j];
                float mean = (float)(sum / Width);
                float last = data[start] - mean;
                for (int j = 0; j < Width; j++)
                {
                    float sample = data[start + j] - mean;
                    real[reversed[j]] = (sample - 0.97f * last) * 32768f * window[j];
                    last = sample;
                }
                Transform(real, imag);
                for (int j = 0; j < Fft / 2; j++)
                {
                    float power = real[j] * real[j] + imag[j] * imag[j];
                    int b = lower[j];
                    if ((uint)b < Bins) mel[i * Bins + b] += power * (1 - fraction[j]);
                    if ((uint)(b + 1) < Bins) mel[i * Bins + b + 1] += power * fraction[j];
                }
                for (int j = i * Bins; j < (i + 1) * Bins; j++)
                    mel[j] = (float)Math.Log(Math.Max(1.1920929e-7f, mel[j]));
            }
            int frames = (count + Stride - 1) / Stride;
            var features = new float[frames * Dimensions];
            for (int i = 0; i < frames; i++)
                for (int k = 0; k < Stack; k++)
                {
                    int src = Math.Min(count - 1, Math.Max(0, i * Stride + k - Stack / 2)) * Bins;
                    for (int j = 0; j < Bins; j++)
                    {
                        int d = k * Bins + j;
                        features[i * Dimensions + d] = (mel[src + j] + offset[d]) * scale[d];
                    }
                }
            return features;
        }

        // Input is already in bit-reversed order.
        void Transform(float[] real, float[] imag)
        {
            for (int half = 1; half < Fft; half *= 2)
            {
                int step = Fft / (2 * half);
                for (int start = 0; start < Fft; start += 2 * half)
                    for (int j = 0; j < half; j++)
                    {
                        int a = start + j, b = a + half;
                        float c = cosine[j * step], s = sine[j * step];
                        float r = c * real[b] - s * imag[b];
                        float t = s * real[b] + c * imag[b];
                        real[b] = real[a] - r;
                        imag[b] = imag[a] - t;
                        real[a] += r;
                        imag[a] += t;
                    }
            }
        }
    }
}
