using System;
using System.Collections.Generic;
using System.Text;
using MiniAirwaysVoiceMod.Grammar;

namespace MiniAirwaysVoiceMod.Core
{
    // Per-utterance audio only. Never carry a recording or a decoder into the map snapshot.
    internal sealed class RadioAudio
    {
        readonly float[] samples;
        readonly int rate;
        readonly string[] tokens;
        readonly float[] times;
        readonly Func<float[], string> replay;
        readonly Func<float[], string> slower;
        readonly Func<MandarinEvidence> verify;

        internal RadioAudio(float[] samples, int rate, string[] tokens, float[] times, Func<float[], string> replay,
            Func<float[], string> slower = null, Func<MandarinEvidence> verify = null)
        {
            this.samples = samples;
            this.rate = rate;
            this.tokens = tokens;
            this.times = times;
            this.replay = replay;
            this.slower = slower;
            this.verify = verify;
        }

        bool Aligned => samples != null && rate >= 8000 && tokens != null && times != null && times.Length == tokens.Length;

        // A clipped correction can disappear entirely from the transcript.
        // Check only the audio AFTER the last decoded piece. A long word, a
        // pause between decoded words and a single click are not a second phrase.
        internal bool HasUntranscribedEnding()
        {
            if (!Aligned || rate > 96000) return false;
            int last = times.Length - 1;
            while (last >= 0 && string.IsNullOrWhiteSpace(tokens[last])) last--;
            if (last < 0 || !(times[last] >= 0 && times[last] < samples.Length / (double)rate)) return false;
            int origin = (int)Math.Round(times[last] * rate);
            if (samples.Length - origin < rate * .70) return false;
            int step = rate / 50, quiet = 0, voiced = 0;
            bool gap = false;
            for (int i = origin; i + step <= samples.Length; i += step)
            {
                float energy = AudioSignalProcessor.ChannelRms(samples, i, step, 1);
                if (!gap)
                {
                    quiet = energy < .006f ? quiet + 1 : 0;
                    gap = quiet >= 6;
                }
                else if (energy >= .012f && ++voiced >= 8 && i - origin >= rate * .55)
                    return true;
            }
            return false;
        }

        // Only cut when a complete token ends the callsign. Never use words from
        // a second pass to change an action, a heading or a destination.
        internal string ReplayCallsign(string syllables, bool checkEnding = false)
        {
            var decode = checkEnding ? slower : replay;
            if (!Aligned || decode == null || string.IsNullOrEmpty(syllables)) return null;
            var prefix = new StringBuilder();
            for (int i = 0; i + 1 < tokens.Length; i++)
            {
                prefix.Append(tokens[i]);
                if (PinyinPhonetics.BuildUtterance(prefix.ToString()) != syllables) continue;
                if (!(times[i] >= 0 && times[i + 1] > times[i] && times[i + 1] < 5)) return null;
                int end = Math.Min(samples.Length, (int)((times[i + 1] + .04) * rate));
                if (end < rate / 3) return null;
                var clip = new float[end + rate / 8];
                Array.Copy(samples, clip, end);
                try
                {
                    string words = decode(clip);
                    return words;
                }
                catch (VoiceException) { return null; }
            }
            return null;
        }

        // Keep the "way" syllable as context when rechecking a final niner.
        internal string ReplayRunway(string prefix)
        {
            if (!Aligned || replay == null) return null;
            string expected = RadioNormalizer.CompactAliasKey(prefix);
            var seen = new StringBuilder();
            for (int i = 0; i < tokens.Length; i++)
            {
                string part = RadioNormalizer.CompactAliasKey(tokens[i]);
                seen.Append(part);
                if (seen.Length < expected.Length) continue;
                if (seen.ToString() != expected || (part != "way" && part != "runway") ||
                    !(times[i] >= 0 && times[i] < samples.Length / (float)rate)) return null;
                int first = Math.Max(0, (int)((times[i] - .09) * rate));
                int count = samples.Length - first;
                if (count < rate / 4 || count > 3 * rate) return null;
                var clip = new float[count + rate / 8];
                Array.Copy(samples, first, clip, rate / 8, count);
                try
                {
                    string words = replay(clip);
                    return words;
                }
                catch (VoiceException) { return null; }
            }
            return null;
        }

        // If the last syllable still has energy at capture end, its pitch
        // contour may be incomplete. A falling 右 can look like a rising 左.
        internal bool OpenEnding
        {
            get
            {
                if (samples == null || rate < 8000 || samples.Length < rate / 20) return false;
                // A complete 450 ms pitch analysis window is not clipped.
                // A persistent noise floor after a finished word must not veto it.
                if (Aligned && times.Length > 0 && times[times.Length - 1] >= 0 &&
                    samples.Length / (double)rate - times[times.Length - 1] >= .45)
                    return false;
                int window = rate / 50;
                for (int n = 1; n <= 2; n++)
                {
                    int start = samples.Length - n * window;
                    float rms = AudioSignalProcessor.ChannelRms(samples, start, window, 1);
                    if (rms >= AudioSignalProcessor.QuietSpeechRms &&
                        !AudioSignalProcessor.OnlyLowHum(samples, start, 1, rate, rms, window)) return true;
                }
                return false;
            }
        }

        internal string ConfirmSide(string prefix, char syllable)
        {
            if (!Aligned || verify == null) return null;
            int index = Array.FindLastIndex(tokens, t => !string.IsNullOrEmpty(RadioNormalizer.CompactAliasKey(t)));
            if (index < 0 || tokens[index] != syllable.ToString() ||
                RadioNormalizer.CompactAliasKey(string.Join("", tokens, 0, index)) != RadioNormalizer.CompactAliasKey(prefix))
                return null;
            return verify()?.Side(times[index]);
        }

        internal string RunwaySide(string prefix, char syllable)
        {
            if (!Aligned) return null;
            string expected = RadioNormalizer.CompactAliasKey(prefix);
            int count = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                string part = RadioNormalizer.CompactAliasKey(tokens[i]);
                if (part.Length == 0) continue;
                if (count == expected.Length)
                {
                    if (part != RadioNormalizer.CompactAliasKey(syllable.ToString())) return null;
                    float start = times[i];
                    float end = i + 1 < tokens.Length ? times[i + 1] : samples.Length / (float)rate;
                    if (!(start >= 0 && end > start && start < samples.Length / (float)rate)) return null;
                    return PitchSide(samples, rate, start, end);
                }
                if (count + part.Length > expected.Length ||
                    string.CompareOrdinal(expected, count, part, 0, part.Length) != 0) return null;
                count += part.Length;
            }
            return null;
        }

        // Compare relative pitch, not a fixed male/female frequency threshold.
        // The middle of a third tone can be very low or briefly unvoiced.
        internal static string PitchSide(float[] pcm, int hz, float start, float end)
        {
            if (pcm == null || hz < 8000 || !(start >= 0 && end > start)) return null;
            int stop = Math.Min(pcm.Length, (int)(Math.Min(end, start + .45f) * hz));
            int frame = hz * 40 / 1000;
            var pitch = new List<double>();
            var reference = new List<double>();
            for (int i = Math.Max(0, (int)((start - .22) * hz)); i + frame <= stop; i += hz / 100)
            {
                double f = Frequency(pcm, i, frame, hz);
                if (f <= 0) continue;
                var track = i + frame / 2 < (int)(start * hz) ? reference : pitch;
                track.Add(12 * Math.Log(f, 2));
            }
            if (pitch.Count < 7) return null;
            int span = Math.Max(2, pitch.Count / 3);
            double a = Median(pitch, 0, span);
            double b = Median(pitch, (pitch.Count - span) / 2, span);
            double c = Median(pitch, pitch.Count - span, span);
            // Low, broken voicing near the floor of the speaker's range is
            // common on a sentence-final third tone, even without a full rise.
            bool broken = pitch.Count < (stop - start * hz) * 70 / hz;
            if (broken && reference.Count >= 5 && Median(reference, 0, reference.Count) - c > 11 &&
                (b < a - 2.4 && c < a || Math.Abs(a - c) < 1.2 && Math.Abs(b - c) < 1.2)) return "L";
            if (Math.Abs(a - b) > 9 || Math.Abs(c - b) > 9) return null;
            double finish = Median(pitch, pitch.Count - 3, 3);
            if (finish - Math.Min(a, b) >= 1.55 && finish - b >= 1.15 && c >= b) return "L";
            if (a - c >= 2.1 && b >= c - .4) return "R";
            if (Math.Max(a, Math.Max(b, c)) - Math.Min(a, Math.Min(b, c)) <= 1.2 &&
                Math.Abs(finish - a) <= 1.1) return "R";
            return null;
        }

        static double Median(List<double> values, int first, int length)
        {
            var sorted = values.GetRange(first, length);
            sorted.Sort();
            return sorted[length / 2];
        }

        // Normalized autocorrelation on 40 ms windows. Reject low energy and
        // non-periodic frames, then prefer the first strong local maximum.
        static double Frequency(float[] pcm, int start, int size, int hz)
        {
            int step = Math.Max(1, hz / 8000);
            double mean = 0;
            int n = size / step;
            for (int i = 0; i < n; i++) mean += pcm[start + i * step];
            mean /= n;
            double energy = 0;
            for (int i = 0; i < n; i++) { double s = pcm[start + i * step] - mean; energy += s * s; }
            if (energy < n * .000016) return 0;
            int lo = hz / step / 420, hi = hz / step / 72;
            double best = 0;
            int peak = 0;
            double prev = 0, last = 0;
            for (int lag = lo - 1; lag <= hi + 1; lag++)
            {
                double xy = 0, xx = 0, yy = 0;
                for (int j = 0; j + lag < n; j++)
                {
                    double x = pcm[start + j * step] - mean;
                    double y = pcm[start + (j + lag) * step] - mean;
                    xy += x * y;
                    xx += x * x;
                    yy += y * y;
                }
                double corr = xx * yy > 0 ? xy / Math.Sqrt(xx * yy) : 0;
                if (lag > lo && last >= .64 && last > prev && last >= corr && last > best + .08)
                {
                    best = last;
                    peak = lag - 1;
                }
                prev = last;
                last = corr;
            }
            return peak == 0 ? 0 : hz / (double)(step * peak);
        }
    }
}
