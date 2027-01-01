using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniAirwaysVoiceMod.Grammar
{
    // Score the complete spoken name. These are competitors, not answers:
    // even names absent from the current airport can defeat a legal candidate.
    internal sealed class WaypointEvidence
    {
        sealed class State
        {
            internal int Token;
            internal int[] From;
        }

        readonly List<State> states = new List<State>();
        readonly Dictionary<string, int[]> ends = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<int>> pieces = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        readonly string[] tokens;

        internal WaypointEvidence(string[] vocabulary)
        {
            tokens = vocabulary;
            for (int id = 1; id < tokens.Length; id++)
            {
                string t = tokens[id];
                if (t.Length == 0 || t.Length > 16 || !Latin(t.TrimStart(' '))) continue;
                if (!pieces.TryGetValue(t, out var ids)) pieces.Add(t, ids = new List<int>());
                ids.Add(id);
            }
            AddState(0, Array.Empty<int>());
            foreach (string name in VoicePointNames.StandardNames) AddName(name);
        }

        static bool Latin(string text) => text.Length != 0 &&
            text.All(c => c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z');

        int AddState(int token, int[] from)
        {
            states.Add(new State { Token = token, From = from });
            return states.Count - 1;
        }

        // A word can be one token or many different subword sequences.
        // State j consumes the token ending at a particular letter boundary.
        // Adjacent identical tokens need an intervening blank, just as in CTC.
        void AddName(string name)
        {
            var boundaries = new List<int>[name.Length + 1];
            boundaries[0] = new List<int> { 0 };
            for (int end = 1; end <= name.Length; end++)
            {
                var current = boundaries[end] = new List<int>();
                for (int start = 0; start < end; start++)
                {
                    void Piece(string text)
                    {
                        if (!pieces.TryGetValue(text, out var ids)) return;
                        foreach (int id in ids)
                            current.Add(AddState(id, boundaries[start].Where(i => states[i].Token != id).ToArray()));
                    }
                    string part = name.Substring(start, end - start);
                    Piece(part);
                    if (start == 0) Piece(" " + part);
                }
                current.Add(AddState(0, current.ToArray()));
            }
            ends.Add(name, boundaries[name.Length].ToArray());
        }

        // Local Viterbi alignment of the entire action. Its beginning is free
        // (we do not re-decide the flight). Repeating the same token requires
        // a blank. The final state emits the last action token, not trailing silence.
        sealed class ActionAlignment
        {
            readonly int[] labels;
            readonly int prior;
            readonly double[] path;
            double best = double.NegativeInfinity;
            internal int End { get; private set; } = -1;

            internal ActionAlignment(string[] vocabulary, string[] action, int cue)
            {
                prior = cue;
                if (action == null || action.Length == 0 || action.Length > 10) return;
                var ids = action.Select(t => Array.IndexOf(vocabulary, t.Replace('▁', ' '))).ToArray();
                if (ids.Any(i => i < 1)) return;
                labels = new int[ids.Length * 2];
                for (int i = 0; i < ids.Length; i++) labels[2 * i + 1] = ids[i];
                path = Enumerable.Repeat(double.NegativeInfinity, labels.Length).ToArray();
                path[0] = 0;
            }

            internal void Observe(int index, float[] frame, int max)
            {
                if (labels == null || index < prior - 32 || index > prior + 4) return;
                for (int i = labels.Length - 1; i > 0; i--)
                {
                    double score = Math.Max(path[i], path[i - 1]);
                    if (i > 1 && labels[i] != 0 && labels[i] != labels[i - 2])
                        score = Math.Max(score, path[i - 2]);
                    path[i] = score + (frame[labels[i]] - frame[max]);
                }
                if (index < prior - 4) return;
                double end = path[path.Length - 1];
                double ranked = end - .04 * (index - prior) * (index - prior);
                if (ranked > best && end >= -3 - labels.Length && frame[labels[labels.Length - 1]] >= frame[max] - 4)
                {
                    best = ranked;
                    End = index;
                }
            }
        }

        // Sum all CTC paths spelling the free transcript. Its greedy path
        // alone can substantially underestimate a plausible unrelated word.
        sealed class FreeTranscript
        {
            readonly int[] labels;
            readonly double[] path;
            internal FreeTranscript(List<int> peaks, int start)
            {
                var sequence = new List<int> { 0 };
                for (int i = start; i < peaks.Count; i++)
                {
                    if (peaks[i] == 0 || (i > start && peaks[i - 1] == peaks[i])) continue;
                    sequence.Add(peaks[i]);
                    sequence.Add(0);
                }
                labels = sequence.ToArray();
                path = new double[labels.Length];
                path[0] = 1;
            }

            internal void Step(float[] frame, int best)
            {
                for (int i = labels.Length - 1; i >= 0; i--)
                {
                    double score = path[i];
                    if (i > 0) score += path[i - 1];
                    if (i > 1 && labels[i] != 0 && labels[i] != labels[i - 2]) score += path[i - 2];
                    path[i] = score * Math.Exp(frame[labels[i]] - frame[best]);
                }
            }

            internal double Score => path[path.Length - 1] + (path.Length > 1 ? path[path.Length - 2] : 0);
        }

        // A window contains scores relative to the unconstrained best path.
        // The common per-frame normalizer cancels from every likelihood ratio.
        sealed class Window
        {
            readonly WaypointEvidence graph;
            readonly FreeTranscript free;
            internal readonly int Start;
            double logTotal;
            double[] last, next;
            internal int Frames { get; private set; }
            internal Window(WaypointEvidence owner, List<int> peaks, int start)
            {
                graph = owner;
                Start = start;
                free = new FreeTranscript(peaks, start);
                last = new double[owner.states.Count];
                next = new double[last.Length];
                last[0] = 1;
            }

            internal void Step(float[] frame, int best, double logMass)
            {
                Frames++;
                logTotal += logMass;
                free.Step(frame, best);
                for (int i = 0; i < last.Length; i++)
                {
                    var s = graph.states[i];
                    double sum = last[i];
                    foreach (int p in s.From) sum += last[p];
                    next[i] = sum * Math.Exp(frame[s.Token] - frame[best]);
                }
                var temp = last; last = next; next = temp;
            }

            internal string Winner(bool corroborating, bool unanimous = false)
            {
                if (Frames < 4 || Frames > 50) return null;
                string winner = null;
                double first = 0, second = 0, known = last[0];
                foreach (var pair in graph.ends)
                {
                    double score = 0;
                    foreach (int i in pair.Value) score += last[i];
                    known += score;
                    if (score > first)
                    {
                        second = first;
                        first = score;
                        winner = pair.Key;
                    }
                    else if (score > second) second = score;
                }
                // Reject silence, off-vocabulary speech and close competitors.
                // A margin alone would turn an unfinished "direct to" into a name.
                if (!(first > 0) || double.IsInfinity(first)) return null;
                double log = Math.Log(first);
                double versusBlank = log - Math.Log(last[0]);
                double gap = log - Math.Log(second);
                double versusFree = log - Math.Log(free.Score);
                // All spellings of the standard names and the all-blank path
                // are disjoint. Their complement includes every unknown word,
                // partial name, extra syllable and arbitrary non-speech token.
                double remainder = Math.Max(0, 1 - known * Math.Exp(-logTotal));
                double versusUnknown = log - logTotal - Math.Log(remainder);
                if (!(versusFree >= (corroborating ? -7.5 : -6.5)) ||
                    !(versusUnknown >= (corroborating ? -11 : -10))) return null;
                // A smaller gap to the runner-up requires a much stronger
                // absolute score and agreement across all three aligned cuts.
                if (unanimous)
                    return log >= -3.5 && versusBlank >= -2.5 && versusFree >= -4 &&
                        versusUnknown >= -7 && gap >= 4.5 ? winner : null;
                // A weaker score can only be used when separate full-sentence
                // and isolated-word decodes agree at both boundaries.
                if (corroborating) return log >= -6.5 && versusBlank >= -5 && gap >= 4 ? winner : null;
                return log >= -5.5 && versusBlank >= -4 && gap >= 5 ? winner : null;
            }
        }

        internal sealed class Attempt
        {
            readonly WaypointEvidence graph;
            readonly ActionAlignment alignment;
            readonly List<int> peaks = new List<int>();
            readonly List<Window> windows = new List<Window>(3);
            readonly int start;
            internal int AlignedEnd => alignment.End;

            internal Attempt(WaypointEvidence graph, int firstFrame, string[] action = null)
            {
                this.graph = graph;
                start = firstFrame;
                alignment = new ActionAlignment(graph.tokens, action, start - 2);
            }

            internal void Observe(int index, float[] frame, int max)
            {
                peaks.Add(max);
                alignment.Observe(index, frame, max);
            }

            internal int BeginScoring()
            {
                int first = AlignedEnd >= 0 ? AlignedEnd + 1 : start;
                int count = AlignedEnd >= 0 ? 3 : 2;
                for (int i = first; i < first + count; i++)
                    if (i >= 0 && peaks.Count - i >= 4 && peaks.Count - i <= 50)
                        windows.Add(new Window(graph, peaks, i));
                return windows.Count >= 2 ? windows[0].Start : peaks.Count;
            }

            internal void Step(int index, float[] frame)
            {
                int max = peaks[index];
                double total = 0;
                for (int j = 0; j < frame.Length; j++)
                    total += Math.Exp(frame[j] - frame[max]);
                double logMass = Math.Log(total);
                foreach (var window in windows)
                    if (index >= window.Start) window.Step(frame, max, logMass);
            }

            internal string Match(IList<string> names, bool corroborating = false)
            {
                int votes = 0;
                string best = null;
                foreach (var window in windows)
                {
                    string name = window.Winner(corroborating);
                    if (name == null) continue;
                    if (best != null && name != best) return null;
                    best = name;
                    votes++;
                }
                if (votes < 2)
                {
                    if (corroborating || AlignedEnd < 0 || windows.Count != 3) return null;
                    foreach (var window in windows)
                    {
                        string name = window.Winner(false, unanimous: true);
                        if (name == null || (best != null && name != best)) return null;
                        best = name;
                    }
                }
                // Only recover a unique, standard, single-word name. A nearby
                // player-defined name or a compound starting with it vetoes repair.
                string found = null;
                foreach (string name in names)
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.Equals(best, StringComparison.OrdinalIgnoreCase))
                    {
                        if (found != null) return null;
                        found = name;
                    }
                    else if (name.StartsWith(best, StringComparison.OrdinalIgnoreCase) ||
                             best.StartsWith(name, StringComparison.OrdinalIgnoreCase) ||
                             name.Length <= best.Length + 2 && !VoicePointNames.StandardNames.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                             CommandParser.EditDistance(name.ToLowerInvariant(), best.ToLowerInvariant()) <= 2)
                        return null;
                }
                return found;
            }
        }
    }
}
