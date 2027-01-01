using System;
using System.Collections.Generic;
using MiniAirwaysVoiceMod.Grammar;

namespace MiniAirwaysVoiceMod.Core
{
    // An utterance-local CTC lattice for the *verified* SenseVoice vocabulary.
    // Keep sparse alternatives, not a second copy of the [time, vocabulary] tensor.
    internal sealed class MandarinEvidence
    {
        internal const double Missing = double.NegativeInfinity;
        readonly List<Dictionary<char, double>> frames = new List<Dictionary<char, double>>();
        readonly string[] vocabulary;

        internal MandarinEvidence(string[] vocabulary) => this.vocabulary = vocabulary;

        internal void Observe(int index, float[] logits, int best)
        {
            var frame = new Dictionary<char, double>();
            double max = logits[best];
            if (double.IsInfinity(max) || double.IsNaN(max) || index != frames.Count)
                throw new InvalidOperationException("Invalid acoustic frame");
            frame['\0'] = logits[0] - max;
            for (int i = 1; i < logits.Length; i++)
            {
                double score = logits[i] - max;
                if (!(score >= -5.0)) continue;
                string token = vocabulary[i];
                if (token.Length != 1) continue;
                char c = token[0];
                if (char.IsWhiteSpace(c) || char.IsPunctuation(c)) c = '\0';
                if (!frame.TryGetValue(c, out double old) || old < score) frame[c] = score;
            }
            frames.Add(frame);
        }

        // Only a numeric slot can use these alternatives. Literal Chinese
        // syllables elsewhere must not become digits (e.g. a carrier name).
        static readonly string[] RadioDigits = {
            "0零〇洞栋动", "1幺腰一壹么", "2两二兩俩", "3三叁", "4四肆",
            "5五伍", "6六陆", "7拐七", "8八捌", "9九勾玖"
        };

        // A second pass must hear the radio pronunciation independently.
        // Ordinary numerals and normalized ASR digits cannot supply a lost
        // 洞, 幺, 两 or 拐. This restriction ends at the callsign boundary.
        static readonly string[] StrictFlightDigits = {
            "洞栋动冬冻東东盾顿钝", "幺腰么要药", "两兩俩梁量", RadioDigits[3], RadioDigits[4],
            RadioDigits[5], RadioDigits[6], "拐乖怪", RadioDigits[8], RadioDigits[9]
        };

        static double Emission(Dictionary<char, double> frame, char c, bool strictFlight = false)
        {
            if (c < '0' || c > '9') return frame.TryGetValue(c, out double p) ? p : Missing;
            double best = Missing;
            foreach (char digit in (strictFlight ? StrictFlightDigits : RadioDigits)[c - '0'])
                if (frame.TryGetValue(digit, out double score)) best = Math.Max(best, score);
            return best;
        }

        // Viterbi path relative to the unrestricted greedy path. A repeated
        // digit needs an intervening blank. Silence cannot supply a missing word.
        internal double Score(string phrase, int strictFlightEnd = 0)
        {
            if (string.IsNullOrEmpty(phrase) || phrase.Length > 40 || frames.Count < phrase.Length) return Missing;
            var path = new double[phrase.Length * 2 + 1];
            for (int i = 1; i < path.Length; i++) path[i] = Missing;
            foreach (var frame in frames)
            {
                for (int i = path.Length - 1; i >= 0; i--)
                {
                    bool blank = (i & 1) == 0;
                    int label = i / 2;
                    double prev = i == 0 ? path[0] : Math.Max(path[i], path[i - 1]);
                    if (!blank && i > 1 && phrase[label] != phrase[label - 1])
                        prev = Math.Max(prev, path[i - 2]);
                    path[i] = prev + Emission(frame, blank ? '\0' : phrase[label], label < strictFlightEnd);
                }
            }
            return Math.Max(path[path.Length - 1], path[path.Length - 2]);
        }

        // Only evaluate the actual final syllable. Require evidence for a side
        // even when the map has just one matching runway. Do not score a digit
        // as "right" simply because 六 happens to sound similar in context.
        internal string Side(double timestamp)
        {
            if (!(timestamp >= 0 && timestamp <= AudioRecorder.MaxSeconds)) return null;
            int center = (int)Math.Round(timestamp / SenseVoiceFeatures.SecondsPerFrame);
            double left = Missing, right = Missing, middle = Missing;
            for (int n = Math.Max(0, center - 1); n <= center + 1 && n < frames.Count; n++)
            {
                var f = frames[n];
                if (f['\0'] >= -.3) continue;
                left = Math.Max(left, Emission(f,'左'));
                right = Math.Max(right, Math.Max(Emission(f,'右'), Emission(f,'又')));
                middle = Math.Max(middle, Emission(f,'中'));
            }
            if (left >= -1.8 && left - Math.Max(right, middle) >= 2.5) return "L";
            if (right >= -1.8 && right - Math.Max(left, middle) >= 2.5) return "R";
            return null;
        }
    }
}
